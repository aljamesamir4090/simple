using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Runtime.InteropServices.ComTypes;

namespace Simple;

public partial class PerformanceOverlayWindow : Window
{
    private static readonly string[] PubgPackages =
    [
        "com.tencent.ig",
        "com.pubg.krmobile",
        "com.vng.pubgmobile",
        "com.rekoo.pubgm",
        "com.pubg.imobile"
    ];

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExNoActivate = 0x08000000L;
    private readonly string? _gameLoopRoot;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private int _metricTick;
    private long _previousIdle;
    private long _previousKernel;
    private long _previousUser;
    private bool _hasPreviousCpuSample;
    private bool _fpsReadInProgress;
    private int _fpsPollCount;

    public PerformanceOverlayWindow(string? gameLoopRoot, string? position)
    {
        InitializeComponent();
        _gameLoopRoot = gameLoopRoot;
        _position = position;

        _timer.Interval = TimeSpan.FromMilliseconds(40);
        _timer.Tick += MetricsTimer_Tick;
        Loaded += (_, _) =>
        {
            SetMousePassthrough();
            UpdateGameLoopAttachment();
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private string? _position;

    public void PositionAt(string? position)
    {
        _position = position;
        UpdateGameLoopAttachment();
    }

    private void SetMousePassthrough()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var current = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(current | WsExTransparent | WsExNoActivate));
    }

    private void MetricsTimer_Tick(object? sender, EventArgs e)
    {
        UpdateGameLoopAttachment();
        if (++_metricTick % 25 != 0) return;
        ReadHostMetrics();
        if (_fpsReadInProgress || ++_fpsPollCount % 2 != 0) return;

        _fpsReadInProgress = true;
        _ = Task.Run(ReadGameFrameRate).ContinueWith(task => Dispatcher.InvokeAsync(() =>
        {
            _fpsReadInProgress = false;
            var reading = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
            FpsValueText.Text = reading is { } fps ? fps.ToString(CultureInfo.InvariantCulture) : "—";
            FpsDetailText.Text = reading is null ? "No frame data" : "Presented";
            OverlayConnectionText.Text = reading is null ? "Waiting for game" : "Game active";
        }));
    }

    private void UpdateGameLoopAttachment()
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foreground == IntPtr.Zero || foregroundThread == 0)
        {
            Hide();
            return;
        }
        GetWindowThreadProcessId(foreground, out var activeProcessId);

        Process? gameLoop = null;
        foreach (var name in new[] { "GameLoop", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "AppMarket", "Tenstore" })
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                try
                {
                    if (process.Id == activeProcessId && process.MainWindowHandle != IntPtr.Zero)
                    {
                        gameLoop = process;
                        break;
                    }
                    process.Dispose();
                }
                catch { process.Dispose(); }
            }
            if (gameLoop is not null) break;
        }

        if (gameLoop is null || !GetWindowRect(gameLoop.MainWindowHandle, out var bounds))
        {
            gameLoop?.Dispose();
            Hide();
            return;
        }

        using (gameLoop)
        {
            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice;
            var topLeft = transform?.Transform(new Point(bounds.Left, bounds.Top)) ?? new Point(bounds.Left, bounds.Top);
            var bottomRight = transform?.Transform(new Point(bounds.Right, bounds.Bottom)) ?? new Point(bounds.Right, bounds.Bottom);
            var right = _position?.Contains("right", StringComparison.OrdinalIgnoreCase) != false;
            var bottom = _position?.Contains("bottom", StringComparison.OrdinalIgnoreCase) == true;
            Left = right ? bottomRight.X - Width - 14 : topLeft.X + 14;
            Top = bottom ? bottomRight.Y - Height - 14 : topLeft.Y + 14;
            if (!IsVisible) Show();
            Topmost = true;
        }
    }

    private void ReadHostMetrics()
    {
        if (GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var idleTicks = ToInt64(idle);
            var kernelTicks = ToInt64(kernel);
            var userTicks = ToInt64(user);
            if (_hasPreviousCpuSample)
            {
                var idleDelta = idleTicks - _previousIdle;
                var totalDelta = (kernelTicks - _previousKernel) + (userTicks - _previousUser);
                var percent = totalDelta <= 0 ? 0 : Math.Clamp(100d * (1d - idleDelta / (double)totalDelta), 0d, 100d);
                CpuValueText.Text = $"{percent:0}%";
            }
            else
            {
                CpuValueText.Text = "—";
            }

            _previousIdle = idleTicks;
            _previousKernel = kernelTicks;
            _previousUser = userTicks;
            _hasPreviousCpuSample = true;
        }

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref memory) && memory.TotalPhys > 0)
        {
            var usedBytes = memory.TotalPhys - memory.AvailPhys;
            RamValueText.Text = $"{usedBytes / 1073741824d:0.0} GB";
            RamDetailText.Text = $"{memory.MemoryLoad}% of {memory.TotalPhys / 1073741824d:0.#} GB";
        }
    }

    private int? ReadGameFrameRate()
    {
        var adbPath = FindAdbPath(_gameLoopRoot);
        if (adbPath is null) return null;

        var serial = FindConnectedDevice(adbPath);
        if (serial is null) return null;

        var layers = RunAdb(adbPath, serial, ["shell", "dumpsys", "SurfaceFlinger", "--list"], 3000);
        var matchingLayers = layers.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(layer => PubgPackages.Any(packageName => layer.Contains(packageName, StringComparison.OrdinalIgnoreCase)))
            .Where(IsSafeLayerName)
            .OrderByDescending(layer => layer.Contains("SurfaceView", StringComparison.OrdinalIgnoreCase))
            .ThenBy(layer => layer.Length)
            .Take(6)
            .ToArray();

        foreach (var layer in matchingLayers)
        {
            var output = RunAdb(adbPath, serial, ["shell", "dumpsys", "SurfaceFlinger", "--latency", layer], 3000);
            var timestamps = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Skip(1)
                .Select(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                .Where(parts => parts.Length >= 3 && long.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                .Select(parts => long.Parse(parts[2], CultureInfo.InvariantCulture))
                .Where(value => value > 0 && value < long.MaxValue - 1)
                .Distinct()
                .OrderBy(value => value)
                .TakeLast(45)
                .ToArray();

            if (timestamps.Length < 5) continue;
            var elapsedNs = timestamps[^1] - timestamps[0];
            if (elapsedNs <= 0) continue;
            var fps = (timestamps.Length - 1) * 1_000_000_000d / elapsedNs;
            if (fps is >= 1 and <= 300) return (int)Math.Round(fps);
        }

        return null;
    }

    private static string? FindConnectedDevice(string adbPath)
    {
        var output = RunAdb(adbPath, null, ["devices"], 3000);
        var serial = ParseConnectedDevice(output);
        if (serial is not null) return serial;

        RunAdb(adbPath, null, ["connect", "127.0.0.1:5555"], 3000);
        output = RunAdb(adbPath, null, ["devices"], 3000);
        return ParseConnectedDevice(output);
    }

    private static string? ParseConnectedDevice(string output)
    {
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length >= 2 && columns[1] == "device" &&
                Regex.IsMatch(columns[0], @"^[A-Za-z0-9._:-]+$"))
                return columns[0];
        }
        return null;
    }

    private static bool IsSafeLayerName(string value) =>
        Regex.IsMatch(value, @"^[A-Za-z0-9._/:#\[\]()+ -]{1,300}$");

    private static string RunAdb(string executable, string? serial, IEnumerable<string> arguments, int timeoutMs)
    {
        try
        {
            var startInfo = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (!string.IsNullOrWhiteSpace(serial))
            {
                startInfo.ArgumentList.Add("-s");
                startInfo.ArgumentList.Add(serial);
            }
            foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

            using var process = Process.Start(startInfo);
            if (process is null) return "";
            var stdout = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return "";
            }
            return stdout.GetAwaiter().GetResult();
        }
        catch
        {
            return "";
        }
    }

    private static string? FindAdbPath(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var candidates = new List<string>
        {
            Path.Combine(root, "ui", "adb.exe"),
            Path.Combine(root, "Application", "adb.exe")
        };
        var applicationDirectory = Path.Combine(root, "Application");
        try
        {
            if (Directory.Exists(applicationDirectory))
                candidates.AddRange(Directory.EnumerateDirectories(applicationDirectory)
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, "adb.exe")));
        }
        catch { }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static long ToInt64(FILETIME fileTime) => ((long)(uint)fileTime.dwHighDateTime << 32) | (uint)fileTime.dwLowDateTime;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out FILETIME idleTime, out FILETIME kernelTime, out FILETIME userTime);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }
}

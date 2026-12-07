// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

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

    // Strictly GameLoop emulator / game render host processes (excludes store/launcher apps & all other windows)
    private static readonly HashSet<string> GameLoopGameProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "AndroidEmulatorEn",
        "AndroidEmulatorEx",
        "AndroidEmulator",
        "GameLoopEmulator",
        "aow_exe",
        "GameLoop"
    };

    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const int BarCount = 20;

    private static readonly Brush BarNormalBrush = Freeze(new SolidColorBrush(Color.FromRgb(54, 60, 70)));
    private static readonly Brush BarIdleBrush = Freeze(new SolidColorBrush(Color.FromRgb(36, 40, 48)));
    private static readonly Brush BarPeakBrush = Freeze(new SolidColorBrush(Color.FromRgb(242, 84, 45)));
    private static readonly Brush BarMinBrush = Freeze(new SolidColorBrush(Color.FromRgb(123, 97, 255)));
    private static readonly Brush BarLatestBrush = Freeze(new SolidColorBrush(Color.FromRgb(24, 212, 107)));

    private readonly string? _gameLoopRoot;
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background);
    private readonly Border[] _bars = new Border[BarCount];
    private readonly Queue<int> _fpsHistory = new(BarCount);

    private string? _position;
    private string _style = "Telemetry";
    private double _scale = 1.0;
    private int _opacityPercent = 96;
    private double? _lastCpuPercent;
    private double? _lastRamGb;
    private int _metricTick;
    private long _previousIdle;
    private long _previousKernel;
    private long _previousUser;
    private bool _hasPreviousCpuSample;
    private bool _fpsReadInProgress;
    private int _fpsPollCount;
    private bool _isAttachedToGame;

    public event Action<int?, double?, double?>? MetricsSampled;

    public PerformanceOverlayWindow(string? gameLoopRoot, string? position, string? style = "Telemetry", int sizePercent = 100, int opacityPercent = 96)
    {
        InitializeComponent();
        _gameLoopRoot = gameLoopRoot;
        _position = position;

        TelemetryIconHost.Content = LucideIcons.Create("activity", 15, Color.FromRgb(136, 146, 160));
        InitializeBars();
        SetScalePercent(sizePercent);
        SetOpacityPercent(opacityPercent);
        SetOverlayStyle(style);

        _timer.Interval = TimeSpan.FromMilliseconds(50);
        _timer.Tick += MetricsTimer_Tick;

        SourceInitialized += (_, _) => ApplyOverlayWindowStyles();
        Closed += (_, _) => _timer.Stop();
    }

    private static Brush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void InitializeBars()
    {
        TelemetryBarsGrid.Children.Clear();
        for (var i = 0; i < BarCount; i++)
        {
            var bar = new Border
            {
                Width = 4,
                Height = 5,
                CornerRadius = new CornerRadius(2),
                Background = BarIdleBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            _bars[i] = bar;
            TelemetryBarsGrid.Children.Add(bar);
        }
    }

    public void StartMonitoring()
    {
        UpdateGameLoopAttachment();
        if (!_timer.IsEnabled) _timer.Start();
    }

    public void PositionAt(string? position)
    {
        _position = position;
        UpdateGameLoopAttachment();
    }

    public void SetOverlayStyle(string? style)
    {
        _style = string.Equals(style, "Split", StringComparison.OrdinalIgnoreCase) ? "Split" : "Telemetry";
        var isSplit = _style == "Split";
        TelemetryCardRoot.Visibility = isSplit ? Visibility.Collapsed : Visibility.Visible;
        SplitCardRoot.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;
        ApplyWindowDimensions();
    }

    public void SetScalePercent(int sizePercent)
    {
        _scale = Math.Clamp(sizePercent, 70, 140) / 100d;
        if (OverlayScaleTransform is not null)
        {
            OverlayScaleTransform.ScaleX = _scale;
            OverlayScaleTransform.ScaleY = _scale;
        }
        ApplyWindowDimensions();
    }

    public void SetOpacityPercent(int opacityPercent)
    {
        _opacityPercent = Math.Clamp(opacityPercent, 35, 100);
        Opacity = _opacityPercent / 100d;
    }

    private void ApplyWindowDimensions()
    {
        var baseWidth = _style == "Split" ? 248d : 252d;
        var baseHeight = _style == "Split" ? 166d : 174d;
        Width = Math.Ceiling(baseWidth * _scale);
        Height = Math.Ceiling(baseHeight * _scale);
        if (_isAttachedToGame) UpdateGameLoopAttachment();
    }

    private void ApplyOverlayWindowStyles()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle == IntPtr.Zero) return;
        var current = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(current | WsExTransparent | WsExToolWindow | WsExNoActivate));
    }

    private void MetricsTimer_Tick(object? sender, EventArgs e)
    {
        UpdateGameLoopAttachment();
        if (!_isAttachedToGame) return;

        if (++_metricTick % 20 != 0) return;
        ReadHostMetrics();
        if (_fpsReadInProgress || ++_fpsPollCount % 2 != 0) return;

        _fpsReadInProgress = true;
        _ = Task.Run(ReadGameFrameRate).ContinueWith(task => Dispatcher.InvokeAsync(() =>
        {
            _fpsReadInProgress = false;
            var reading = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
            UpdateFpsDisplay(reading);
            MetricsSampled?.Invoke(reading, _lastCpuPercent, _lastRamGb);
        }));
    }

    private void UpdateFpsDisplay(int? reading)
    {
        var fpsLabel = reading is { } fps ? fps.ToString(CultureInfo.InvariantCulture) : "—";
        TelemetryFpsText.Text = fpsLabel;
        SplitFpsText.Text = fpsLabel;
        SplitStatusLabel.Text = reading is null ? "Waiting for PUBG" : "Frame rate";

        if (reading is { } value)
        {
            if (_fpsHistory.Count >= BarCount) _fpsHistory.Dequeue();
            _fpsHistory.Enqueue(value);
        }

        RenderFpsBars();
    }

    private void RenderFpsBars()
    {
        if (_fpsHistory.Count == 0)
        {
            TelemetryPeakText.Text = "—";
            TelemetryMinText.Text = "—";
            for (var i = 0; i < BarCount; i++)
            {
                _bars[i].Height = 5;
                _bars[i].Background = BarIdleBrush;
            }
            return;
        }

        var samples = _fpsHistory.ToArray();
        var peak = samples.Max();
        var min = samples.Min();
        var scaleMax = Math.Max(60, Math.Max(peak, 120));

        TelemetryPeakText.Text = peak.ToString(CultureInfo.InvariantCulture);
        TelemetryMinText.Text = min.ToString(CultureInfo.InvariantCulture);

        var peakIndex = Array.LastIndexOf(samples, peak);
        var minIndex = Array.LastIndexOf(samples, min);
        var latestIndex = samples.Length - 1;
        var offset = BarCount - samples.Length;

        for (var i = 0; i < BarCount; i++)
        {
            if (i < offset)
            {
                _bars[i].Height = 5;
                _bars[i].Background = BarIdleBrush;
                continue;
            }

            var sampleIndex = i - offset;
            var normalized = Math.Clamp(samples[sampleIndex] / (double)scaleMax, 0.12, 1.0);
            _bars[i].Height = Math.Round(6 + normalized * 34);

            if (sampleIndex == latestIndex)
                _bars[i].Background = BarLatestBrush;
            else if (sampleIndex == peakIndex && peak != min)
                _bars[i].Background = BarPeakBrush;
            else if (sampleIndex == minIndex && peak != min)
                _bars[i].Background = BarMinBrush;
            else
                _bars[i].Background = BarNormalBrush;
        }
    }

    private void UpdateGameLoopAttachment()
    {
        var foreground = GetForegroundWindow();
        if (foreground == IntPtr.Zero || IsIconic(foreground))
        {
            HideOverlay();
            return;
        }

        var selfHandle = new WindowInteropHelper(this).Handle;
        if (selfHandle != IntPtr.Zero && foreground == selfHandle)
            return;

        _ = GetWindowThreadProcessId(foreground, out var foregroundPid);
        if (foregroundPid == 0 || !IsGameLoopGameProcess(foregroundPid))
        {
            HideOverlay();
            return;
        }

        // Always anchor to the main emulator render window (even if a GameLoop keymap/dialog popup has focus)
        var targetHwnd = FindPrimaryGameLoopWindow(foreground);
        if (targetHwnd == IntPtr.Zero || IsIconic(targetHwnd) || !GetWindowRect(targetHwnd, out var bounds))
        {
            HideOverlay();
            return;
        }

        var pixelWidth = bounds.Right - bounds.Left;
        var pixelHeight = bounds.Bottom - bounds.Top;
        if (pixelWidth < 420 || pixelHeight < 280)
        {
            HideOverlay();
            return;
        }

        var dpi = GetWindowDpiScale(targetHwnd);
        var leftDip = bounds.Left / dpi;
        var topDip = bounds.Top / dpi;
        var rightDip = bounds.Right / dpi;
        var bottomDip = bounds.Bottom / dpi;

        // Detect windowed vs fullscreen so we never cover GameLoop's titlebar (- □ ×) or right sidebar
        var screenW = GetSystemMetrics(0);
        var screenH = GetSystemMetrics(1);
        var isFullscreen = pixelWidth >= screenW - 16 && pixelHeight >= screenH - 40;

        var topInset = isFullscreen ? 12d : 44d;
        var rightInset = isFullscreen ? 12d : 54d;
        var leftInset = 12d;
        var bottomInset = 12d;

        var right = _position?.Contains("right", StringComparison.OrdinalIgnoreCase) != false;
        var bottom = _position?.Contains("bottom", StringComparison.OrdinalIgnoreCase) == true;

        Left = right ? rightDip - Width - rightInset : leftDip + leftInset;
        Top = bottom ? bottomDip - Height - bottomInset : topDip + topInset;

        _isAttachedToGame = true;
        if (!IsVisible)
        {
            Show();
            ApplyOverlayWindowStyles();
        }
        Topmost = true;
    }

    private static IntPtr FindPrimaryGameLoopWindow(IntPtr fallbackForeground)
    {
        foreach (var name in new[] { "GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "aow_exe" })
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var handle = proc.MainWindowHandle;
                    if (handle != IntPtr.Zero && !IsIconic(handle) && GetWindowRect(handle, out var rect))
                    {
                        if (rect.Right - rect.Left >= 420 && rect.Bottom - rect.Top >= 280)
                        {
                            proc.Dispose();
                            return handle;
                        }
                    }
                    proc.Dispose();
                }
                catch { proc.Dispose(); }
            }
        }
        return fallbackForeground;
    }

    private void HideOverlay()
    {
        _isAttachedToGame = false;
        if (IsVisible) Hide();
    }

    private static bool IsGameLoopGameProcess(uint pid)
    {
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return GameLoopGameProcesses.Contains(process.ProcessName);
        }
        catch
        {
            return false;
        }
    }

    private double GetWindowDpiScale(IntPtr hwnd)
    {
        try
        {
            var dpi = GetDpiForWindow(hwnd);
            if (dpi > 0) return dpi / 96d;
        }
        catch { }

        var source = PresentationSource.FromVisual(this);
        if (source?.CompositionTarget is not null)
            return source.CompositionTarget.TransformToDevice.M11;

        return 1d;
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
                _lastCpuPercent = percent;
                var cpuText = $"{percent:0}%";
                TelemetryCpuText.Text = cpuText;
                SplitCpuText.Text = cpuText;
            }
            else
            {
                TelemetryCpuText.Text = "—";
                SplitCpuText.Text = "—";
            }

            _previousIdle = idleTicks;
            _previousKernel = kernelTicks;
            _previousUser = userTicks;
            _hasPreviousCpuSample = true;
        }

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref memory) && memory.TotalPhys > 0)
        {
            var usedGb = (memory.TotalPhys - memory.AvailPhys) / 1073741824d;
            _lastRamGb = usedGb;
            TelemetryRamText.Text = $"{usedGb:0.0}G";
            SplitRamText.Text = $"{usedGb:0.0} GB";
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
            .OrderByDescending(layer => layer.Contains("(BLAST)", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(layer => layer.Contains("SurfaceView", StringComparison.OrdinalIgnoreCase))
            .ThenBy(layer => layer.Length)
            .Take(6)
            .ToArray();

        foreach (var layer in matchingLayers)
        {
            // Single-quote layer name so Android /system/bin/sh doesn't choke on (BLAST) or [...]
            var quotedCommand = $"dumpsys SurfaceFlinger --latency '{layer.Replace("'", "")}'";
            var output = RunAdb(adbPath, serial, ["shell", quotedCommand], 3000);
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
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr handle);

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

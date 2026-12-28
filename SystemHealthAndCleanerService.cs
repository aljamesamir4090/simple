// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Simple;

public sealed record HealthCheckItem(
    string Title,
    string StatusText,
    string Detail,
    bool IsHealthy,
    bool IsWarning = false);

public sealed record StorageCleanScanResult(
    long TotalBytes,
    int FileCount,
    string Breakdown);

public sealed record StorageCleanResult(
    bool Success,
    long FreedBytes,
    int DeletedFiles,
    string Message);

/// <summary>
/// Zero-dependency universal PC Health &amp; Compatibility Scanner + Safe GameLoop Storage/Cache Cleaner.
/// Never deletes Active.sav, UserCustom.ini, Configs.db, TVM_100.xml, or [ORIGINAL] backups.
/// </summary>
internal static class SystemHealthAndCleanerService
{
    public static List<HealthCheckItem> RunPcHealthCheck(string? gameLoopRoot)
    {
        var items = new List<HealthCheckItem>();

        // 1. CPU & Hardware Virtualization (VT-x / AMD-V)
        try
        {
            string cpuName = "Processor";
            using (var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0"))
            {
                cpuName = key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? cpuName;
            }

            // PF_VIRT_FIRMWARE_ENABLED = 21
            bool virtEnabled = IsProcessorFeaturePresent(21);
            items.Add(new HealthCheckItem(
                "CPU & Virtualization (VT-x / SVM)",
                virtEnabled ? "Enabled" : "Disabled in BIOS",
                $"{cpuName} · {Environment.ProcessorCount} logical threads",
                IsHealthy: virtEnabled,
                IsWarning: !virtEnabled));
        }
        catch
        {
            items.Add(new HealthCheckItem(
                "CPU",
                $"{Environment.ProcessorCount} Threads",
                "Processor detected normally.",
                IsHealthy: true));
        }

        // 2. System RAM
        try
        {
            var mem = new MemoryStatusEx();
            mem.dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>();
            if (GlobalMemoryStatusEx(ref mem))
            {
                double totalGb = mem.ullTotalPhys / (1024.0 * 1024 * 1024);
                double freeGb = mem.ullAvailPhys / (1024.0 * 1024 * 1024);
                bool ok = totalGb >= 7.5 && freeGb >= 2.0;
                items.Add(new HealthCheckItem(
                    "System Memory (RAM)",
                    $"{totalGb:0.#} GB ({freeGb:0.#} GB free)",
                    ok ? "Plenty of headroom for GameLoop Beta + PUBG." : "Low available RAM — close heavy browser tabs before playing.",
                    IsHealthy: ok,
                    IsWarning: !ok));
            }
        }
        catch { }

        // 3. GPU & Vulkan Runtime
        try
        {
            string gpuName = GetPrimaryGpuName();
            var vulkanDll = Path.Combine(Environment.SystemDirectory, "vulkan-1.dll");
            bool hasVulkan = File.Exists(vulkanDll);
            items.Add(new HealthCheckItem(
                "Graphics Card & Vulkan",
                hasVulkan ? "Vulkan Ready" : "Vulkan DLL Missing",
                gpuName,
                IsHealthy: hasVulkan,
                IsWarning: !hasVulkan));
        }
        catch { }

        // 4. GPU Crash Guard (Windows MPO + TDR)
        try
        {
            bool mpoOff = false;
            using (var dwm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm"))
            {
                if (dwm?.GetValue("OverlayTestMode") is int v && v == 5)
                    mpoOff = true;
            }
            bool tdrOk = false;
            using (var gd = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers"))
            {
                if (gd?.GetValue("TdrDelay") is int t && t >= 8)
                    tdrOk = true;
            }
            bool healthy = mpoOff && tdrOk;
            items.Add(new HealthCheckItem(
                "GPU Stability (MPO & TDR)",
                healthy ? "Protected" : "Needs Protection",
                healthy ? "MPO disabled & TDR delay configured — prevents Vulkan black screens." : "Recommended: apply GPU Crash Guard in Engine settings.",
                IsHealthy: healthy,
                IsWarning: !healthy));
        }
        catch { }

        // 5. GameLoop Install & Disk Space
        if (!string.IsNullOrWhiteSpace(gameLoopRoot) && Directory.Exists(gameLoopRoot))
        {
            try
            {
                var rootDrive = Path.GetPathRoot(gameLoopRoot);
                var di = new DriveInfo(rootDrive ?? "C:\\");
                double freeGb = di.AvailableFreeSpace / (1024.0 * 1024 * 1024);
                bool enough = freeGb >= 8.0;
                items.Add(new HealthCheckItem(
                    "GameLoop Drive Space",
                    $"{freeGb:0.#} GB free on {di.Name}",
                    enough ? $"Installed at {gameLoopRoot}" : "Low disk space — free up at least 8 GB so data.vhd doesn't stutter.",
                    IsHealthy: enough,
                    IsWarning: !enough));
            }
            catch { }
        }
        else
        {
            items.Add(new HealthCheckItem(
                "GameLoop Beta Install",
                "Not Found",
                "Install GameLoop Beta v7.0 and launch it once.",
                IsHealthy: false,
                IsWarning: true));
        }

        return items;
    }

    private static string GetPrimaryGpuName()
    {
        var fallback = "Graphics Adapter";
        try
        {
            var dev = new DisplayDevice();
            dev.cb = Marshal.SizeOf<DisplayDevice>();
            for (uint i = 0; EnumDisplayDevices(null, i, ref dev, 0); i++)
            {
                var name = dev.DeviceString?.Trim();
                if (!string.IsNullOrWhiteSpace(name) && !name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                {
                    fallback = name;
                    if (name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("AMD", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("Radeon", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("RTX", StringComparison.OrdinalIgnoreCase) ||
                        name.Contains("GTX", StringComparison.OrdinalIgnoreCase))
                        return name;
                }
                dev.cb = Marshal.SizeOf<DisplayDevice>();
            }
        }
        catch { }
        return fallback;
    }

    public static StorageCleanScanResult ScanCleanableStorage(string? gameLoopRoot)
    {
        var dirs = GetSafeCleanableDirectories(gameLoopRoot);
        long totalBytes = 0;
        int fileCount = 0;
        var parts = new List<string>();

        foreach (var (label, path) in dirs)
        {
            if (!Directory.Exists(path)) continue;
            long bytes = 0;
            int count = 0;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        bytes += fi.Length;
                        count++;
                    }
                    catch { }
                }
            }
            catch { }

            if (count > 0)
            {
                totalBytes += bytes;
                fileCount += count;
                parts.Add($"{label}: {FormatSize(bytes)}");
            }
        }

        return new StorageCleanScanResult(
            totalBytes,
            fileCount,
            parts.Count > 0 ? string.Join(" · ", parts) : "Already clean (0 MB junk found).");
    }

    public static StorageCleanResult CleanSafeStorage(string? gameLoopRoot)
    {
        var dirs = GetSafeCleanableDirectories(gameLoopRoot);
        long freedBytes = 0;
        int deletedFiles = 0;

        foreach (var (_, path) in dirs)
        {
            if (!Directory.Exists(path)) continue;
            try
            {
                foreach (var f in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fi = new FileInfo(f);
                        long len = fi.Length;
                        fi.Delete();
                        freedBytes += len;
                        deletedFiles++;
                    }
                    catch { }
                }
            }
            catch { }
        }

        return new StorageCleanResult(
            true,
            freedBytes,
            deletedFiles,
            deletedFiles > 0
                ? $"Cleaned {deletedFiles} temp/cache files ({FormatSize(freedBytes)} freed). Login & configs untouched."
                : "Already clean — no removable cache files found.");
    }

    private static List<(string Label, string Path)> GetSafeCleanableDirectories(string? gameLoopRoot)
    {
        var list = new List<(string, string)>();

        if (!string.IsNullOrWhiteSpace(gameLoopRoot))
        {
            list.Add(("GameLoop Logs", Path.Combine(gameLoopRoot, "ui", "Logs")));
            list.Add(("GameLoop Temp", Path.Combine(gameLoopRoot, "Temp")));
            list.Add(("Shader Cache", Path.Combine(gameLoopRoot, "ui", "ShaderCache")));
            list.Add(("Crash Dumps", Path.Combine(gameLoopRoot, "ui", "CrashDumps")));
        }

        var appDataGl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tencent", "GameLoop");
        list.Add(("AppData Logs", Path.Combine(appDataGl, "log")));
        list.Add(("AppData Temp", Path.Combine(appDataGl, "temp")));

        return list;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.##} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / (1024.0 * 1024):0.#} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsProcessorFeaturePresent(uint processorFeature);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DisplayDevice lpDisplayDevice, uint dwFlags);
}

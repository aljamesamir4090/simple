// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Simple;

internal sealed record HostHardwareInfo(int PhysicalCores, int LogicalThreads, int TotalRamGb);
internal sealed record VmResourceValues(int CpuCores, int RamMb, bool MultiThreadOptimized);
internal sealed record VmDeviceProfile(string Brand, string Manufacturer, string Model, string Board);

internal static class GameLoopVmConfig
{
    public static HostHardwareInfo GetHostHardware()
    {
        var logical = Math.Max(2, Environment.ProcessorCount);
        var physical = CountPhysicalCores();
        if (physical <= 0 || physical > logical)
            physical = Math.Max(2, logical / 2);

        var ramGb = 8;
        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0)
            ramGb = Math.Max(4, (int)Math.Round(mem.TotalPhys / 1073741824d));

        return new HostHardwareInfo(physical, logical, ramGb);
    }

    public static string[] FindAboxFiles(string? gameLoopRoot)
    {
        if (string.IsNullOrWhiteSpace(gameLoopRoot)) return [];

        var results = new List<string>();
        void AddImageDir(string imageDir)
        {
            if (!Directory.Exists(imageDir)) return;

            foreach (var fileName in new[] { "androws.abox", "androws_vdi.abox" })
            {
                var rootFile = Path.Combine(imageDir, fileName);
                if (File.Exists(rootFile)) results.Add(rootFile);
            }

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(imageDir)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    foreach (var fileName in new[] { "androws.abox", "androws_vdi.abox" })
                    {
                        var nested = Path.Combine(subDir, fileName);
                        if (File.Exists(nested)) results.Add(nested);
                    }
                }
            }
            catch { }
        }

        AddImageDir(Path.Combine(gameLoopRoot, "Image"));

        // GameLoop Beta v7.0.19.12 also keeps an Image\androws.abox under Application\<engine-ver>\
        var appDir = Path.Combine(gameLoopRoot, "Application");
        try
        {
            if (Directory.Exists(appDir))
            {
                foreach (var verDir in Directory.EnumerateDirectories(appDir)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    AddImageDir(Path.Combine(verDir, "Image"));
                }
            }
        }
        catch { }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static VmResourceValues? ReadCurrent(string? gameLoopRoot)
    {
        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0) return null;

        // Prefer Image\<ver>\androws_vdi.abox (used when VDIImageDiscType=1 on Beta 7.0.19.12), then versioned androws.abox
        var target = files
            .OrderByDescending(path => path.Contains($"{Path.DirectorySeparatorChar}Image{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                                       !path.Contains($"{Path.DirectorySeparatorChar}Application{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path.EndsWith("androws_vdi.abox", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .First();
        try
        {
            var doc = XDocument.Load(target);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var cpu = doc.Descendants(ns + "CPU").FirstOrDefault();
            var mem = doc.Descendants(ns + "Memory").FirstOrDefault();
            var vpid = cpu?.Element(ns + "HardwareVirtExVPID")?.Attribute("enabled")?.Value;
            var largePages = cpu?.Element(ns + "HardwareVirtExLargePages")?.Attribute("enabled")?.Value;

            var cores = int.TryParse(cpu?.Attribute("count")?.Value, out var c) ? c : 4;
            var ramMb = int.TryParse(mem?.Attribute("RAMSize")?.Value, out var r) ? r : 4096;
            var multiThread = string.Equals(vpid, "true", StringComparison.OrdinalIgnoreCase)
                              || string.Equals(largePages, "true", StringComparison.OrdinalIgnoreCase);

            return new VmResourceValues(cores, ramMb, multiThread);
        }
        catch
        {
            return null;
        }
    }

    public static VmDeviceProfile? ReadDeviceProfile(string? gameLoopRoot)
    {
        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0) return null;

        var target = files
            .OrderByDescending(path => path.Contains($"{Path.DirectorySeparatorChar}Image{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                                       !path.Contains($"{Path.DirectorySeparatorChar}Application{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path.EndsWith("androws_vdi.abox", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .First();

        try
        {
            var doc = XDocument.Load(target);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            string GetProp(string name, string fallback) =>
                doc.Descendants(ns + "GuestProperty")
                    .FirstOrDefault(e => string.Equals(e.Attribute("name")?.Value, name, StringComparison.OrdinalIgnoreCase))
                    ?.Attribute("value")?.Value ?? fallback;

            return new VmDeviceProfile(
                Brand: GetProp("sys_tencent_brand", "SAMSUNG"),
                Manufacturer: GetProp("sys_tencent_manufacturer", "SAMSUNG"),
                Model: GetProp("sys_tencent_model", "Androws"),
                Board: GetProp("sys_tencent_board", "SM-G988N"));
        }
        catch
        {
            return null;
        }
    }

    public static bool? ReadAdbEnabled(string? gameLoopRoot)
    {
        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0) return null;

        var target = files
            .OrderByDescending(path => path.Contains($"{Path.DirectorySeparatorChar}Image{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase) &&
                                       !path.Contains($"{Path.DirectorySeparatorChar}Application{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path.EndsWith("androws_vdi.abox", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(path => path, StringComparer.OrdinalIgnoreCase)
            .First();

        try
        {
            var doc = XDocument.Load(target);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;
            var val = doc.Descendants(ns + "GuestProperty")
                .FirstOrDefault(e => string.Equals(e.Attribute("name")?.Value, "sys_tencent_adb", StringComparison.OrdinalIgnoreCase))
                ?.Attribute("value")?.Value;
            return val is null ? null : val == "1" || string.Equals(val, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return null;
        }
    }

    public static void ApplyDeviceAndAdb(string? gameLoopRoot, VmDeviceProfile? deviceProfile, bool? setAdbEnabled)
    {
        if (deviceProfile is null && setAdbEnabled is null) return;

        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0)
            throw new InvalidOperationException("GameLoop VM config (androws.abox / androws_vdi.abox) was not found.");

        Directory.CreateDirectory(GameLoopMaintenance.BackupDirectory);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");
        var utf8NoBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        foreach (var path in files)
        {
            var parentName = Path.GetFileName(Path.GetDirectoryName(path)) ?? "root";
            var fileName = Path.GetFileName(path);
            File.Copy(path, Path.Combine(GameLoopMaintenance.BackupDirectory, $"{stamp}-dev-{parentName}-{fileName}"), overwrite: true);

            var content = File.ReadAllText(path, utf8NoBom);

            if (deviceProfile is not null)
            {
                content = ReplaceGuestProperty(content, "sys_tencent_brand", SanitizeXmlValue(deviceProfile.Brand, "SAMSUNG"));
                content = ReplaceGuestProperty(content, "sys_tencent_manufacturer", SanitizeXmlValue(deviceProfile.Manufacturer, "SAMSUNG"));
                content = ReplaceGuestProperty(content, "sys_tencent_model", SanitizeXmlValue(deviceProfile.Model, "Androws"));
                content = ReplaceGuestProperty(content, "sys_tencent_board", SanitizeXmlValue(deviceProfile.Board, "SM-G988N"));
            }

            if (setAdbEnabled.HasValue)
            {
                content = ReplaceGuestProperty(content, "sys_tencent_adb", setAdbEnabled.Value ? "1" : "0");
            }

            File.WriteAllText(path, content, utf8NoBom);
        }
    }

    private static string ReplaceGuestProperty(string xml, string propName, string newValue)
    {
        var escapedName = System.Text.RegularExpressions.Regex.Escape(propName);
        return System.Text.RegularExpressions.Regex.Replace(
            xml,
            $@"(<GuestProperty\b[^>]*\bname=""{escapedName}""[^>]*\bvalue="")[^""]*("")",
            $"${{1}}{newValue}${{2}}",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    private static string SanitizeXmlValue(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        var clean = System.Text.RegularExpressions.Regex.Replace(value.Trim(), @"[""<>'&]", "");
        return string.IsNullOrWhiteSpace(clean) ? fallback : clean[..Math.Min(clean.Length, 48)];
    }

    public static void Apply(string? gameLoopRoot, int cpuCores, int ramGb, bool multiThreadEnabled)
    {
        var host = GetHostHardware();
        // Hard safety cap: never exceed physical cores inside the VM
        var clampedCores = Math.Clamp(cpuCores, 2, Math.Max(2, host.PhysicalCores));
        var maxSafeRamGb = Math.Max(4, Math.Min(12, host.TotalRamGb - 4));
        var clampedRamMb = Math.Clamp(ramGb, 2, maxSafeRamGb) * 1024;

        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0)
            throw new InvalidOperationException("GameLoop VM config (androws.abox) was not found.");

        Directory.CreateDirectory(GameLoopMaintenance.BackupDirectory);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmssfff");

        foreach (var path in files)
        {
            var parentName = Path.GetFileName(Path.GetDirectoryName(path)) ?? "root";
            var fileName = Path.GetFileName(path);
            var backupName = $"{stamp}-{parentName}-{fileName}";
            File.Copy(path, Path.Combine(GameLoopMaintenance.BackupDirectory, backupName), overwrite: true);

            // Preserve exact original XML declaration & encoding (UTF-8 without BOM) so GameLoop's C++ XML parser accepts it
            var utf8NoBom = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            var content = File.ReadAllText(path, utf8NoBom);

            content = System.Text.RegularExpressions.Regex.Replace(
                content,
                @"(<CPU\b[^>]*\bcount="")\d+("")",
                $"${{1}}{clampedCores}${{2}}");

            content = System.Text.RegularExpressions.Regex.Replace(
                content,
                @"(<Memory\b[^>]*\bRAMSize="")\d+("")",
                $"${{1}}{clampedRamMb}${{2}}");

            var flag = multiThreadEnabled ? "true" : "false";
            content = System.Text.RegularExpressions.Regex.Replace(
                content,
                @"(<HardwareVirtExVPID\b[^>]*\benabled="")(true|false)("")",
                $"${{1}}{flag}${{3}}",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            content = System.Text.RegularExpressions.Regex.Replace(
                content,
                @"(<HardwareVirtExLargePages\b[^>]*\benabled="")(true|false)("")",
                $"${{1}}{flag}${{3}}",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);

            File.WriteAllText(path, content, utf8NoBom);
        }
    }

    private static int CountPhysicalCores()
    {
        try
        {
            uint len = 0;
            GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref len);
            if (len == 0) return 0;

            var buffer = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref len))
                    return 0;

                int count = 0;
                int offset = 0;
                while (offset < len)
                {
                    var relation = Marshal.ReadInt32(buffer, offset);
                    var size = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0) break;
                    if (relation == RelationProcessorCore) count++;
                    offset += size;
                }
                return count;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch
        {
            return 0;
        }
    }

    private const int RelationProcessorCore = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationshipType, IntPtr buffer, ref uint returnedLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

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

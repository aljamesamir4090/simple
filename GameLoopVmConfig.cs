using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Xml.Linq;

namespace Simple;

internal sealed record HostHardwareInfo(int PhysicalCores, int LogicalThreads, int TotalRamGb);
internal sealed record VmResourceValues(int CpuCores, int RamMb, bool MultiThreadOptimized);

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
        var imageDir = Path.Combine(gameLoopRoot, "Image");
        if (!Directory.Exists(imageDir)) return [];

        var results = new List<string>();
        var rootAbox = Path.Combine(imageDir, "androws.abox");
        if (File.Exists(rootAbox)) results.Add(rootAbox);

        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(imageDir))
            {
                var nested = Path.Combine(subDir, "androws.abox");
                if (File.Exists(nested)) results.Add(nested);
            }
        }
        catch { }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static VmResourceValues? ReadCurrent(string? gameLoopRoot)
    {
        var files = FindAboxFiles(gameLoopRoot);
        if (files.Length == 0) return null;

        // Prefer the versioned Image\<ver>\androws.abox if present, otherwise root androws.abox
        var target = files.Last();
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
            var backupName = $"{stamp}-{Path.GetFileName(Path.GetDirectoryName(path))}-androws.abox";
            File.Copy(path, Path.Combine(GameLoopMaintenance.BackupDirectory, backupName), overwrite: true);

            var doc = XDocument.Load(path);
            var ns = doc.Root?.Name.Namespace ?? XNamespace.None;

            var cpu = doc.Descendants(ns + "CPU").FirstOrDefault();
            if (cpu is not null)
            {
                cpu.SetAttributeValue("count", clampedCores);
                SetChildFlag(cpu, ns + "HardwareVirtExVPID", multiThreadEnabled);
                SetChildFlag(cpu, ns + "HardwareVirtExLargePages", multiThreadEnabled);
            }

            var mem = doc.Descendants(ns + "Memory").FirstOrDefault();
            mem?.SetAttributeValue("RAMSize", clampedRamMb);

            doc.Save(path);
        }
    }

    private static void SetChildFlag(XElement parent, XName name, bool enabled)
    {
        var el = parent.Element(name);
        if (el is null)
        {
            el = new XElement(name);
            parent.Add(el);
        }
        el.SetAttributeValue("enabled", enabled ? "true" : "false");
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

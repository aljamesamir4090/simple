// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics.Eventing.Reader;
using System.Text;
using Microsoft.Win32;

namespace Simple;

public sealed record GpuStabilityStatus(
    bool MpoDisabled,
    bool UlpsDisabled,
    bool HasAmdUlpsKey,
    int TdrDelaySeconds,
    int TdrDdiDelaySeconds,
    bool FastStartupDisabled,
    string AmdDriverSummary,
    string SummaryBadge,
    bool AllRecommendedApplied);

public sealed record GpuCrashLogEntry(
    DateTime Timestamp,
    string Code,
    string Source,
    string Detail);

/// <summary>
/// Safe, 100% reversible Windows registry guard for AMD Polaris (RX 580/570/590) &amp; general GPU black-screen crashes:
///   - MPO Disable (OverlayTestMode = 5)
///   - AMD ULPS Disable (EnableUlps = 0)
///   - TDR Timeout Extension (TdrDelay = 10s, TdrDdiDelay = 10s)
///   - Windows Fast Startup Disable (HiberbootEnabled = 0) — fixes 0x1B0 amdkmdag_failed_DdiAddDevice on boot
/// Also reads recent Windows Event Log LiveKernelEvent (141/1B0) &amp; Kernel-Power (41) entries cleanly.
/// </summary>
public static class WindowsGpuStabilityGuard
{
    private const string DwmKeyPath = @"SOFTWARE\Microsoft\Windows\Dwm";
    private const string GraphicsDriversKeyPath = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
    private const string PowerSessionKeyPath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Power";
    private const string DisplayClassKeyPath = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

    public static GpuStabilityStatus Inspect()
    {
        bool mpoDisabled = false;
        int tdrDelay = 2;
        int tdrDdiDelay = 5;
        bool fastStartupDisabled = false;
        bool hasAmdUlps = false;
        bool ulpsDisabled = true;
        string amdSummary = "No AMD display driver detected";

        try
        {
            using var dwm = Registry.LocalMachine.OpenSubKey(DwmKeyPath);
            if (dwm?.GetValue("OverlayTestMode") is object ov)
                mpoDisabled = Convert.ToInt32(ov) == 5;
        }
        catch { }

        try
        {
            using var gd = Registry.LocalMachine.OpenSubKey(GraphicsDriversKeyPath);
            if (gd?.GetValue("TdrDelay") is object td)
                tdrDelay = Convert.ToInt32(td);
            if (gd?.GetValue("TdrDdiDelay") is object tdd)
                tdrDdiDelay = Convert.ToInt32(tdd);
        }
        catch { }

        try
        {
            using var pwr = Registry.LocalMachine.OpenSubKey(PowerSessionKeyPath);
            if (pwr?.GetValue("HiberbootEnabled") is object hb)
                fastStartupDisabled = Convert.ToInt32(hb) == 0;
        }
        catch { }

        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKeyPath);
            if (cls is not null)
            {
                foreach (var subName in cls.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                    using var sub = cls.OpenSubKey(subName);
                    var desc = sub?.GetValue("DriverDesc") as string;
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    if (!desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var ver = sub?.GetValue("DriverVersion") as string ?? "";
                    amdSummary = string.IsNullOrWhiteSpace(ver) ? desc : $"{desc} · {ver}";
                    if (sub?.GetValue("EnableUlps") is object ulpsVal)
                    {
                        hasAmdUlps = true;
                        if (Convert.ToInt32(ulpsVal) != 0)
                            ulpsDisabled = false;
                    }
                }
            }
        }
        catch { }

        bool tdrOk = tdrDelay >= 8 && tdrDdiDelay >= 8;
        bool allOk = mpoDisabled && tdrOk && fastStartupDisabled && (!hasAmdUlps || ulpsDisabled);

        int missingCount = 0;
        if (!mpoDisabled) missingCount++;
        if (!tdrOk) missingCount++;
        if (!fastStartupDisabled) missingCount++;
        if (hasAmdUlps && !ulpsDisabled) missingCount++;

        string badge = allOk
            ? "Protected (Restart if just applied)"
            : $"{missingCount} instability risk(s) active";

        return new GpuStabilityStatus(
            mpoDisabled,
            !hasAmdUlps || ulpsDisabled,
            hasAmdUlps,
            tdrDelay,
            tdrDdiDelay,
            fastStartupDisabled,
            amdSummary,
            badge,
            allOk);
    }

    public static bool ApplyAllRecommended(out string message)
    {
        var applied = new List<string>();
        var errors = new List<string>();

        try
        {
            using var dwm = Registry.LocalMachine.CreateSubKey(DwmKeyPath, writable: true);
            dwm.SetValue("OverlayTestMode", 5, RegistryValueKind.DWord);
            applied.Add("MPO Off (OverlayTestMode=5)");
        }
        catch (Exception ex) { errors.Add($"MPO: {ex.Message}"); }

        try
        {
            using var gd = Registry.LocalMachine.CreateSubKey(GraphicsDriversKeyPath, writable: true);
            gd.SetValue("TdrDelay", 10, RegistryValueKind.DWord);
            gd.SetValue("TdrDdiDelay", 10, RegistryValueKind.DWord);
            applied.Add("TDR 10s");
        }
        catch (Exception ex) { errors.Add($"TDR: {ex.Message}"); }

        try
        {
            using var pwr = Registry.LocalMachine.CreateSubKey(PowerSessionKeyPath, writable: true);
            pwr.SetValue("HiberbootEnabled", 0, RegistryValueKind.DWord);
            applied.Add("Fast Startup Off");
        }
        catch (Exception ex) { errors.Add($"Fast Startup: {ex.Message}"); }

        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKeyPath, writable: false);
            if (cls is not null)
            {
                int ulpsFixed = 0;
                foreach (var subName in cls.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                    using var sub = Registry.LocalMachine.OpenSubKey($@"{DisplayClassKeyPath}\{subName}", writable: true);
                    var desc = sub?.GetValue("DriverDesc") as string;
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    if (!desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) &&
                        !desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (sub?.GetValue("EnableUlps") is not null)
                    {
                        sub.SetValue("EnableUlps", 0, RegistryValueKind.DWord);
                        ulpsFixed++;
                    }
                    if (sub?.GetValue("EnableUlps_NA") is not null)
                    {
                        sub.SetValue("EnableUlps_NA", "0", RegistryValueKind.String);
                    }
                }
                if (ulpsFixed > 0) applied.Add("AMD ULPS Off");
            }
        }
        catch (Exception ex) { errors.Add($"AMD ULPS: {ex.Message}"); }

        if (applied.Count > 0 && errors.Count == 0)
        {
            message = $"Applied: {string.Join(" · ", applied)}. Restart your PC once for kernel GPU driver stability to take effect!";
            return true;
        }

        message = applied.Count > 0
            ? $"Applied {string.Join(" · ", applied)}, but some failed: {string.Join("; ", errors)}"
            : $"Could not apply stability fixes (run Simple as Administrator): {string.Join("; ", errors)}";
        return applied.Count > 0;
    }

    public static bool RestoreWindowsDefaults(out string message)
    {
        var reverted = new List<string>();
        var errors = new List<string>();

        try
        {
            using var dwm = Registry.LocalMachine.OpenSubKey(DwmKeyPath, writable: true);
            dwm?.DeleteValue("OverlayTestMode", throwOnMissingValue: false);
            reverted.Add("MPO default");
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        try
        {
            using var gd = Registry.LocalMachine.OpenSubKey(GraphicsDriversKeyPath, writable: true);
            gd?.DeleteValue("TdrDelay", throwOnMissingValue: false);
            gd?.DeleteValue("TdrDdiDelay", throwOnMissingValue: false);
            reverted.Add("TDR default");
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        try
        {
            using var pwr = Registry.LocalMachine.OpenSubKey(PowerSessionKeyPath, writable: true);
            pwr?.SetValue("HiberbootEnabled", 1, RegistryValueKind.DWord);
            reverted.Add("Fast Startup default");
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        try
        {
            using var cls = Registry.LocalMachine.OpenSubKey(DisplayClassKeyPath, writable: false);
            if (cls is not null)
            {
                foreach (var subName in cls.GetSubKeyNames())
                {
                    if (subName.Length != 4 || !subName.All(char.IsDigit)) continue;
                    using var sub = Registry.LocalMachine.OpenSubKey($@"{DisplayClassKeyPath}\{subName}", writable: true);
                    var desc = sub?.GetValue("DriverDesc") as string;
                    if (desc is not null &&
                        (desc.Contains("AMD", StringComparison.OrdinalIgnoreCase) || desc.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) &&
                        sub?.GetValue("EnableUlps") is not null)
                    {
                        sub.SetValue("EnableUlps", 1, RegistryValueKind.DWord);
                        if (sub.GetValue("EnableUlps_NA") is not null)
                            sub.SetValue("EnableUlps_NA", "1", RegistryValueKind.String);
                        reverted.Add("AMD ULPS default");
                    }
                }
            }
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        message = errors.Count == 0
            ? $"Restored Windows defaults ({string.Join(" · ", reverted)}). Restart PC to apply."
            : $"Partially restored ({string.Join(" · ", reverted)}): {string.Join("; ", errors)}";
        return errors.Count == 0;
    }

    public static List<GpuCrashLogEntry> ReadRecentGpuCrashEvents(int maxEntries = 6)
    {
        var entries = new List<GpuCrashLogEntry>();

        // 1. Check System log for Kernel-Power 41 (hard reboot after black screen) & Display 4101
        try
        {
            var sysQuery = new EventLogQuery("System", PathType.LogName,
                "*[System[(EventID=41 and Provider[@Name='Microsoft-Windows-Kernel-Power']) or EventID=4101]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(sysQuery);
            int scanned = 0;
            while (scanned < 8 && reader.ReadEvent() is { } ev)
            {
                using (ev)
                {
                    scanned++;
                    var ts = ev.TimeCreated ?? DateTime.MinValue;
                    if (ts < DateTime.Now.AddDays(-7)) break;
                    var code = ev.Id == 41 ? "Kernel-Power 41" : "Display 4101";
                    var detail = ev.Id == 41
                        ? "Unexpected reboot / forced restart after black screen"
                        : "Display driver stopped responding and recovered";
                    entries.Add(new GpuCrashLogEntry(ts, code, ev.ProviderName ?? "System", detail));
                }
            }
        }
        catch { }

        // 2. Check Application log for LiveKernelEvent (141 / 1B0) GPU driver crashes
        try
        {
            var appQuery = new EventLogQuery("Application", PathType.LogName,
                "*[System[EventID=1001 and Provider[@Name='Windows Error Reporting']]]")
            {
                ReverseDirection = true
            };
            using var reader = new EventLogReader(appQuery);
            int scanned = 0;
            while (scanned < 60 && reader.ReadEvent() is { } ev)
            {
                using (ev)
                {
                    scanned++;
                    var ts = ev.TimeCreated ?? DateTime.MinValue;
                    if (ts < DateTime.Now.AddDays(-7)) break;
                    var msg = ev.FormatDescription() ?? "";
                    if (!msg.Contains("LiveKernelEvent", StringComparison.OrdinalIgnoreCase)) continue;

                    string code = msg.Contains("1b0", StringComparison.OrdinalIgnoreCase)
                        ? "LiveKernel 0x1B0"
                        : msg.Contains("141", StringComparison.OrdinalIgnoreCase)
                            ? "LiveKernel 0x141"
                            : "LiveKernelEvent";
                    string detail = msg.Contains("amdkmdag", StringComparison.OrdinalIgnoreCase)
                        ? "AMD driver (amdkmdag.sys) failed DdiAddDevice / crashed"
                        : code == "LiveKernel 0x141"
                            ? "GPU video engine hardware timeout (TDR black screen)"
                            : "Windows kernel graphics live dump";
                    entries.Add(new GpuCrashLogEntry(ts, code, "WER", detail));
                }
            }
        }
        catch { }

        return entries
            .OrderByDescending(e => e.Timestamp)
            .Take(maxEntries)
            .ToList();
    }

    public static string FormatCrashSummary(IReadOnlyList<GpuCrashLogEntry> entries)
    {
        if (entries.Count == 0)
            return "No GPU black-screen crashes (LiveKernel 141/1B0 or Kernel-Power 41) recorded in the last 7 days.";

        var sb = new StringBuilder();
        sb.AppendLine($"Recent GPU / black-screen events (last 7 days · {entries.Count} shown):");
        foreach (var e in entries)
            sb.AppendLine($"  • {e.Timestamp:dd MMM HH:mm}  [{e.Code}]  {e.Detail}");
        return sb.ToString().TrimEnd();
    }
}

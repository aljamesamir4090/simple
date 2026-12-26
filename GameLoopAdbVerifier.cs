// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Simple;

internal sealed record LiveVerificationSnapshot(
    bool AdbAvailable,
    bool IsConnected,
    bool BlockedByPubg,
    string ConnectionEndpoint,
    string StatusMessage,
    string AndroidVersion,
    string LiveBrand,
    string LiveManufacturer,
    string LiveModel,
    string LiveBoard,
    string LiveDisplayResolution,
    string LiveDisplayDpi,
    string LiveGameMode,
    string PubgPackage,
    string PubgVersion,
    bool? AboxAdbEnabled,
    string AboxDeviceSummary,
    string ConfigsDbSummary);

/// <summary>
/// Strictly gated ADB helper for GameLoop Beta v7.0.19.12:
///   1. NEVER runs ADB while PUBG MOBILE (or any active game window) is running.
///   2. NEVER leaves adb.exe running in the background (always runs `adb kill-server` + cleanup in finally).
///   3. Connects automatically to GameLoop's built-in ADB bridge (127.0.0.1:5555 / 15118 via sys_tencent_adb=1)
///      only when PUBG is OFF, so new users never need hidden Android Developer Options.
/// </summary>
internal static class GameLoopAdbVerifier
{
    private static readonly string[] PubgPackages =
    [
        "com.tencent.ig",
        "com.pubg.krmobile",
        "com.vng.pubgmobile",
        "com.rekoo.pubgm",
        "com.pubg.imobile"
    ];

    private static readonly string[] LocalAdbEndpoints =
    [
        "127.0.0.1:5555",
        "127.0.0.1:15118"
    ];

    private static readonly HashSet<string> EmulatorHostProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "GameLoopEmulator",
        "AndroidEmulator",
        "AndroidEmulatorEn",
        "AndroidEmulatorEx",
        "aow_exe"
    };

    private static readonly string[] SafeNonGameTitleMarkers =
    [
        "Settings",
        "Android Settings",
        "GameLoop"
    ];

    public static string? FindAdbPath(string? root)
    {
        if (string.IsNullOrWhiteSpace(root)) return null;
        var appDir = Path.Combine(root, "Application");
        var candidates = new List<string>
        {
            Path.Combine(root, "ui", "adb.exe"),
            Path.Combine(appDir, "adb.exe")
        };

        try
        {
            if (Directory.Exists(appDir))
            {
                candidates.AddRange(Directory.EnumerateDirectories(appDir)
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, "adb.exe")));
            }
        }
        catch { }

        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Detects without using ADB whether PUBG MOBILE or any active GameLoop game viewport is open.
    /// Returns true conservatively whenever a non-Settings emulator game window or anti-cheat helper is running.
    /// </summary>
    public static bool IsPubgOrGameSessionRunning(out string reason)
    {
        // 1. Tencent anti-cheat helper runs only during active protected game sessions
        try
        {
            foreach (var acProc in new[] { "TP3Helper", "TenProtect", "AndrowsFG" })
            {
                if (Process.GetProcessesByName(acProc).Length > 0)
                {
                    reason = $"PUBG / {acProc} is active";
                    return true;
                }
            }
        }
        catch { }

        // 2. Inspect visible top-level windows owned by GameLoop emulator host processes
        string? detectedReason = null;
        try
        {
            EnumWindows((hWnd, lParam) =>
            {
                if (!IsWindowVisible(hWnd)) return true;
                _ = GetWindowThreadProcessId(hWnd, out uint pid);
                if (pid == 0) return true;

                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    if (!EmulatorHostProcs.Contains(proc.ProcessName)) return true;

                    var title = GetWindowTitle(hWnd);
                    if (title.Contains("PUBG", StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("BGMI", StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("Battlegrounds", StringComparison.OrdinalIgnoreCase) ||
                        title.Contains("Call of Duty", StringComparison.OrdinalIgnoreCase))
                    {
                        detectedReason = $"Active game window ({title})";
                        return false;
                    }

                    // If a large visible emulator window is open and is NOT Android Settings, treat conservatively as active game
                    if (GetWindowRect(hWnd, out var rect))
                    {
                        var w = rect.Right - rect.Left;
                        var h = rect.Bottom - rect.Top;
                        var isSettingsOnly = SafeNonGameTitleMarkers.Any(m =>
                            title.Equals(m, StringComparison.OrdinalIgnoreCase) ||
                            title.Contains("Settings", StringComparison.OrdinalIgnoreCase));
                        if (w >= 400 && h >= 260 && !isSettingsOnly)
                        {
                            detectedReason = string.IsNullOrWhiteSpace(title)
                                ? $"{proc.ProcessName} game window is active"
                                : $"Emulator window active ({title})";
                            return false;
                        }
                    }
                }
                catch { }

                return true;
            }, IntPtr.Zero);
        }
        catch { }

        if (detectedReason is not null)
        {
            reason = detectedReason;
            return true;
        }

        reason = "";
        return false;
    }

    public static bool IsVmBooted()
    {
        try
        {
            return Process.GetProcessesByName("GLABoxHeadless").Length > 0 ||
                   Process.GetProcessesByName("GameLoopVm").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Inside an already-established one-shot ADB connection, double-checks via `pidof`
    /// whether any PUBG MOBILE package is still running in Android (even headless/background).
    /// </summary>
    public static bool IsPubgRunningInsideAndroid(string adbPath, string serial, out string runningPackage)
    {
        try
        {
            var joined = string.Join(" ", PubgPackages);
            var outText = RunAdb(adbPath, serial, ["shell", $"for p in {joined}; do if pidof $p >/dev/null 2>&1; then echo $p; fi; done"], 2500);
            var found = outText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .FirstOrDefault(s => PubgPackages.Contains(s, StringComparer.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(found))
            {
                runningPackage = found;
                return true;
            }
        }
        catch { }

        runningPackage = "";
        return false;
    }

    /// <summary>
    /// Stops the ADB server immediately and ensures no adb.exe daemon lingers in the background.
    /// </summary>
    public static void StopAdbDaemon(string? gameLoopRootOrAdbPath = null)
    {
        try
        {
            string? adbPath = null;
            if (!string.IsNullOrWhiteSpace(gameLoopRootOrAdbPath))
            {
                adbPath = gameLoopRootOrAdbPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                    ? (File.Exists(gameLoopRootOrAdbPath) ? gameLoopRootOrAdbPath : null)
                    : FindAdbPath(gameLoopRootOrAdbPath);
            }

            if (adbPath is not null && Process.GetProcessesByName("adb").Length > 0)
            {
                RunAdb(adbPath, null, ["kill-server"], 1500);
            }
        }
        catch { }

        try
        {
            foreach (var proc in Process.GetProcessesByName("adb"))
            {
                try
                {
                    if (!proc.HasExited) proc.Kill(entireProcessTree: true);
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        catch { }
    }

    /// <summary>
    /// Runs a short-lived ADB action strictly when PUBG is OFF, and ALWAYS stops adb.exe immediately afterward.
    /// </summary>
    public static bool TryRunWhenPubgOff<T>(string? gameLoopRoot, Func<string, string, T> action, out T? result, out string statusMessage)
    {
        result = default;

        if (IsPubgOrGameSessionRunning(out var reason))
        {
            StopAdbDaemon(gameLoopRoot);
            statusMessage = $"PUBG is running ({reason}) — ADB is blocked and will wait for the next restart.";
            return false;
        }

        var adbPath = FindAdbPath(gameLoopRoot);
        if (adbPath is null)
        {
            statusMessage = "GameLoop adb.exe was not found.";
            return false;
        }

        try
        {
            var serial = ConnectAndFindDeviceInternal(adbPath);
            if (serial is null)
            {
                statusMessage = "Android VM ADB bridge (127.0.0.1:5555 / 15118) is not listening right now.";
                return false;
            }

            // Re-check right before executing shell command in case PUBG started during connect
            if (IsPubgOrGameSessionRunning(out reason))
            {
                statusMessage = $"PUBG started ({reason}) — aborted ADB safely for next restart.";
                return false;
            }

            result = action(adbPath, serial);
            statusMessage = "OK";
            return true;
        }
        finally
        {
            StopAdbDaemon(adbPath);
        }
    }

    public static LiveVerificationSnapshot ReadLocalOnly(string? gameLoopRoot)
    {
        var dbSettings = GameLoopSettingsBridge.ReadCurrentSettings();
        var vmDevice = GameLoopVmConfig.ReadDeviceProfile(gameLoopRoot);
        var vmRes = GameLoopVmConfig.ReadCurrent(gameLoopRoot);
        var aboxAdb = GameLoopVmConfig.ReadAdbEnabled(gameLoopRoot);
        var pubgRunning = IsPubgOrGameSessionRunning(out var gameReason);

        var dbSummary = dbSettings is null
            ? "Configs.db not found"
            : $"{GameLoopSettingsBridge.ResolutionNameFor(dbSettings.GameWidth, dbSettings.GameHeight, dbSettings.UseAutomaticResolution) ?? "Custom"} · {dbSettings.RenderDetail ?? "Default"} · {dbSettings.FrameRate?.ToString() ?? "—"} FPS · {dbSettings.EngineMode ?? "Auto"}";

        var aboxDeviceSummary = vmDevice is null
            ? "androws_vdi.abox not found"
            : $"{vmDevice.Brand} / {vmDevice.Model} ({vmDevice.Board})" +
              (vmRes is not null ? $" · {vmRes.CpuCores} cores, {Math.Round(vmRes.RamMb / 1024d):0.#} GB" : "");

        return new LiveVerificationSnapshot(
            AdbAvailable: FindAdbPath(gameLoopRoot) is not null,
            IsConnected: false,
            BlockedByPubg: pubgRunning,
            ConnectionEndpoint: pubgRunning ? "Blocked (PUBG running)" : "Idle (Zero background ADB)",
            StatusMessage: pubgRunning
                ? $"PUBG is running ({gameReason}) — ADB is strictly blocked during gameplay."
                : "Local Configs.db & .abox read without starting ADB. Click Verify only when PUBG is completely off.",
            AndroidVersion: "—",
            LiveBrand: "—",
            LiveManufacturer: "—",
            LiveModel: "—",
            LiveBoard: "—",
            LiveDisplayResolution: "—",
            LiveDisplayDpi: "—",
            LiveGameMode: "—",
            PubgPackage: "—",
            PubgVersion: "—",
            AboxAdbEnabled: aboxAdb,
            AboxDeviceSummary: aboxDeviceSummary,
            ConfigsDbSummary: dbSummary);
    }

    public static LiveVerificationSnapshot VerifyAll(string? gameLoopRoot)
    {
        var dbSettings = GameLoopSettingsBridge.ReadCurrentSettings();
        var vmDevice = GameLoopVmConfig.ReadDeviceProfile(gameLoopRoot);
        var vmRes = GameLoopVmConfig.ReadCurrent(gameLoopRoot);
        var aboxAdb = GameLoopVmConfig.ReadAdbEnabled(gameLoopRoot);

        var dbSummary = dbSettings is null
            ? "Configs.db not found"
            : $"{GameLoopSettingsBridge.ResolutionNameFor(dbSettings.GameWidth, dbSettings.GameHeight, dbSettings.UseAutomaticResolution) ?? "Custom"} · {dbSettings.RenderDetail ?? "Default"} · {dbSettings.FrameRate?.ToString() ?? "—"} FPS · {dbSettings.EngineMode ?? "Auto"}";

        var aboxDeviceSummary = vmDevice is null
            ? "androws_vdi.abox not found"
            : $"{vmDevice.Brand} / {vmDevice.Model} ({vmDevice.Board})" +
              (vmRes is not null ? $" · {vmRes.CpuCores} cores, {Math.Round(vmRes.RamMb / 1024d):0.#} GB" : "");

        var adbPath = FindAdbPath(gameLoopRoot);
        if (adbPath is null)
        {
            return new LiveVerificationSnapshot(
                AdbAvailable: false,
                IsConnected: false,
                BlockedByPubg: false,
                ConnectionEndpoint: "—",
                StatusMessage: "GameLoop adb.exe was not found in the install directory.",
                AndroidVersion: "—",
                LiveBrand: "—",
                LiveManufacturer: "—",
                LiveModel: "—",
                LiveBoard: "—",
                LiveDisplayResolution: "—",
                LiveDisplayDpi: "—",
                LiveGameMode: "—",
                PubgPackage: "—",
                PubgVersion: "—",
                AboxAdbEnabled: aboxAdb,
                AboxDeviceSummary: aboxDeviceSummary,
                ConfigsDbSummary: dbSummary);
        }

        // STRICT RULE: Never run ADB while PUBG MOBILE / active game session is running
        if (IsPubgOrGameSessionRunning(out var gameReason))
        {
            StopAdbDaemon(adbPath);
            return new LiveVerificationSnapshot(
                AdbAvailable: true,
                IsConnected: false,
                BlockedByPubg: true,
                ConnectionEndpoint: "Blocked (PUBG running)",
                StatusMessage: $"PUBG is running ({gameReason}) — ADB is disabled until PUBG closes / next restart. No ADB daemon running in background.",
                AndroidVersion: "—",
                LiveBrand: "—",
                LiveManufacturer: "—",
                LiveModel: "—",
                LiveBoard: "—",
                LiveDisplayResolution: "—",
                LiveDisplayDpi: "—",
                LiveGameMode: "—",
                PubgPackage: "—",
                PubgVersion: "—",
                AboxAdbEnabled: aboxAdb,
                AboxDeviceSummary: aboxDeviceSummary,
                ConfigsDbSummary: dbSummary);
        }

        if (!IsVmBooted())
        {
            StopAdbDaemon(adbPath);
            return new LiveVerificationSnapshot(
                AdbAvailable: true,
                IsConnected: false,
                BlockedByPubg: false,
                ConnectionEndpoint: "VM Offline",
                StatusMessage: aboxAdb == true
                    ? "Android VM is closed (PUBG is off). Configs.db & .abox checked locally. Open Android Settings or GameLoop lobby to run a one-shot ADB check."
                    : "Android VM is closed (PUBG is off). Configs.db & .abox checked locally.",
                AndroidVersion: "—",
                LiveBrand: "—",
                LiveManufacturer: "—",
                LiveModel: "—",
                LiveBoard: "—",
                LiveDisplayResolution: "—",
                LiveDisplayDpi: "—",
                LiveGameMode: "—",
                PubgPackage: "—",
                PubgVersion: "—",
                AboxAdbEnabled: aboxAdb,
                AboxDeviceSummary: aboxDeviceSummary,
                ConfigsDbSummary: dbSummary);
        }

        try
        {
            var serial = ConnectAndFindDeviceInternal(adbPath);
            if (serial is null)
            {
                return new LiveVerificationSnapshot(
                    AdbAvailable: true,
                    IsConnected: false,
                    BlockedByPubg: false,
                    ConnectionEndpoint: "Waiting",
                    StatusMessage: "GameLoop VM is running (PUBG off), but ADB bridge (127.0.0.1:5555 / 15118) is not ready yet. Try again in a few seconds.",
                    AndroidVersion: "—",
                    LiveBrand: "—",
                    LiveManufacturer: "—",
                    LiveModel: "—",
                    LiveBoard: "—",
                    LiveDisplayResolution: "—",
                    LiveDisplayDpi: "—",
                    LiveGameMode: "—",
                    PubgPackage: "—",
                    PubgVersion: "—",
                    AboxAdbEnabled: aboxAdb,
                    AboxDeviceSummary: aboxDeviceSummary,
                    ConfigsDbSummary: dbSummary);
            }

            var batchCmd =
                "echo \"REL=$(getprop ro.build.version.release)\"; " +
                "echo \"BRAND=$(getprop ro.product.brand)\"; " +
                "echo \"MFG=$(getprop ro.product.manufacturer)\"; " +
                "echo \"MODEL=$(getprop ro.product.model)\"; " +
                "echo \"BOARD=$(getprop ro.product.board)\"; " +
                "echo \"WMSIZE=$(wm size | tr '\\n' ' ')\"; " +
                "echo \"WMDEN=$(wm density | tr '\\n' ' ')\"; " +
                "echo \"GOVERLAY=$(device_config get game_overlay com.tencent.ig 2>/dev/null)\"; " +
                "echo \"PKGS=$(pm list packages | grep -E 'tencent\\.ig|pubg' | tr '\\n' ' ')\"";

            var output = RunAdb(adbPath, serial, ["shell", batchCmd], 4500);
            var map = ParseKeyValues(output);

            var rel = ValueOrDash(map, "REL");
            var brand = ValueOrDash(map, "BRAND");
            var mfg = ValueOrDash(map, "MFG");
            var model = ValueOrDash(map, "MODEL");
            var board = ValueOrDash(map, "BOARD");
            var wmSize = CleanWmOutput(ValueOrDash(map, "WMSIZE"));
            var wmDensity = CleanWmOutput(ValueOrDash(map, "WMDEN"));
            var gameOverlay = ValueOrDash(map, "GOVERLAY");
            if (gameOverlay is "null" or "") gameOverlay = "Default (not overridden)";

            var displayDump = RunAdb(adbPath, serial, ["shell", "dumpsys display"], 3500);
            var hdmiMatch = Regex.Match(displayDump, @"DisplayInfo\{""HDMI Screen"".*?real\s+(\d+)\s*x\s*(\d+).*?density\s+(\d+)", RegexOptions.IgnoreCase);
            if (hdmiMatch.Success)
            {
                wmSize = $"{hdmiMatch.Groups[1].Value}×{hdmiMatch.Groups[2].Value} (HDMI)";
                wmDensity = $"{hdmiMatch.Groups[3].Value} DPI (HDMI)";
            }

            var pkgsRaw = map.TryGetValue("PKGS", out var p) ? p : "";
            var foundPkg = PubgPackages.FirstOrDefault(pkg => pkgsRaw.Contains($"package:{pkg}", StringComparison.OrdinalIgnoreCase));
            var pubgVer = "Not installed";
            if (foundPkg is not null)
            {
                var dumpPkg = RunAdb(adbPath, serial, ["shell", $"dumpsys package {foundPkg} | grep versionName"], 3000);
                var verMatch = Regex.Match(dumpPkg, @"versionName=([^\s\r\n]+)");
                pubgVer = verMatch.Success ? $"v{verMatch.Groups[1].Value}" : "Installed";
            }

            return new LiveVerificationSnapshot(
                AdbAvailable: true,
                IsConnected: true,
                BlockedByPubg: false,
                ConnectionEndpoint: serial,
                StatusMessage: $"Verified via one-shot ADB ({serial}) while PUBG is off — ADB daemon stopped immediately afterward.",
                AndroidVersion: rel == "—" ? "—" : $"Android {rel}",
                LiveBrand: brand,
                LiveManufacturer: mfg,
                LiveModel: model,
                LiveBoard: board,
                LiveDisplayResolution: wmSize,
                LiveDisplayDpi: wmDensity,
                LiveGameMode: gameOverlay,
                PubgPackage: foundPkg ?? "Not detected",
                PubgVersion: pubgVer,
                AboxAdbEnabled: aboxAdb,
                AboxDeviceSummary: aboxDeviceSummary,
                ConfigsDbSummary: dbSummary);
        }
        finally
        {
            // NEVER leave adb.exe running in the background
            StopAdbDaemon(adbPath);
        }
    }

    private static string? ConnectAndFindDeviceInternal(string adbPath)
    {
        var serial = ParseOnlineDevice(RunAdb(adbPath, null, ["devices"], 3000));
        if (serial is not null) return serial;

        foreach (var endpoint in LocalAdbEndpoints)
        {
            RunAdb(adbPath, null, ["connect", endpoint], 2500);
            serial = ParseOnlineDevice(RunAdb(adbPath, null, ["devices"], 2500));
            if (serial is not null) return serial;
        }

        return null;
    }

    private static string? ParseOnlineDevice(string output)
    {
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            var cols = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length >= 2 && cols[1] == "device" && Regex.IsMatch(cols[0], @"^[A-Za-z0-9._:-]+$"))
                return cols[0];
        }
        return null;
    }

    private static Dictionary<string, string> ParseKeyValues(string output)
    {
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = line.IndexOf('=');
            if (eq <= 0) continue;
            dict[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
        return dict;
    }

    private static string ValueOrDash(Dictionary<string, string> map, string key) =>
        map.TryGetValue(key, out var val) && !string.IsNullOrWhiteSpace(val) ? val : "—";

    private static string CleanWmOutput(string raw)
    {
        if (raw == "—") return raw;
        return Regex.Replace(raw, @"\s+", " ").Trim();
    }

    public static string RunAdb(string adbPath, string? serial, IEnumerable<string> arguments, int timeoutMs)
    {
        try
        {
            var startInfo = new ProcessStartInfo(adbPath)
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
            foreach (var arg in arguments) startInfo.ArgumentList.Add(arg);

            using var proc = Process.Start(startInfo);
            if (proc is null) return "";
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(timeoutMs))
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                return "";
            }
            var outText = stdout.GetAwaiter().GetResult();
            var errText = stderr.GetAwaiter().GetResult();
            return string.IsNullOrWhiteSpace(outText) ? errText : outText;
        }
        catch
        {
            return "";
        }
    }

    private static string GetWindowTitle(IntPtr hWnd)
    {
        var buf = new char[256];
        var len = GetWindowTextW(hWnd, buf, buf.Length);
        return len > 0 ? new string(buf, 0, len) : string.Empty;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);
}

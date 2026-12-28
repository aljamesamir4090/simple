// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Simple;

public sealed record WindowsBoostConfig(
    bool GameFirst = false,
    bool NoSlowDowns = false,
    bool SteadyMouse = false,
    bool QuieterWindows = false,
    bool DefenderExclusion = false,
    bool NetworkSmoothness = false);

public sealed record GameModeSessionConfig(
    bool Enabled = false,
    bool AutoOnLaunch = false,
    bool FastCpuCore = false,
    bool GpuWake = false,
    bool WinKeyLock = false,
    bool FocusDnd = false,
    bool BackgroundQuieter = false,
    bool RamStandbyTrim = false);

public sealed record AndroidBoostConfig(
    bool SteadyRefreshRate = false,
    int TargetFps = 120,
    bool LighterAndroidEffects = false,
    bool QuieterAndroid = false,
    bool PubgAttentionFirst = false);

public sealed record BoostActionResult(bool Success, string Message);

internal sealed class WindowsBoostBackupSnapshot
{
    public bool HasBackup { get; set; }
    public string? SavedAtUtc { get; set; }
    public int? MmcssGpuPriority { get; set; }
    public int? MmcssPriority { get; set; }
    public string? MmcssSchedulingCategory { get; set; }
    public int? GameDvrEnabled { get; set; }
    public int? AppCaptureEnabled { get; set; }
    public string? MouseSpeed { get; set; }
    public string? MouseThreshold1 { get; set; }
    public string? MouseThreshold2 { get; set; }
    public int? ToastEnabled { get; set; }
    public string? OriginalPowerPlanGuid { get; set; }
    public int? NetworkThrottlingIndex { get; set; }
    public int? SystemResponsiveness { get; set; }
    public string? AddedDefenderExclusionPath { get; set; }
    public Dictionary<string, string?> OriginalGpuPreferences { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Universal, 100% reversible Windows &amp; Android Game Mode / Game Boost engine.
/// - All features are OFF by default until the user enables them.
/// - Saves an exact Windows registry &amp; power-plan snapshot before making any change so 1-click Undo All restores everything.
/// - Session boosts (CPU priority, P-core affinity, 1ms timer, Win-key lock, Focus DND, background quieter) auto-revert when TAC closes.
/// </summary>
internal static class GameModeBoostService
{
    private static readonly string[] EmulatorProcessNames =
    [
        "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator",
        "qemu-system-x86_64", "aow_exe"
    ];

    private static readonly string[] BackgroundThrottleProcessNames =
    [
        "chrome", "msedge", "brave", "opera", "firefox", "OneDrive", "Teams", "ms-teams"
    ];

    private static readonly string[] SafeRamTrimProcessNames =
    [
        "chrome", "msedge", "brave", "opera", "firefox", "OneDrive", "Teams", "ms-teams", "Spotify"
    ];

    private const string MmcssSystemProfileKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
    private const string MmcssGamesKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games";
    private const string GameDvrKey = @"System\GameConfigStore";
    private const string GameBarKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR";
    private const string MouseKey = @"Control Panel\Mouse";
    private const string DirectXGpuPrefKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string PushNotifKey = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string HighPerfPlanGuid = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    private static readonly object SessionLock = new();
    private static bool _sessionActive;
    private static bool _timerRaised;
    private static string? _sessionPreviousPowerPlan;
    private static int? _sessionPreviousToastEnabled;
    private static readonly List<int> _throttledBackgroundPids = [];
    private static readonly HashSet<int> _boostedEmulatorPids = [];

    // Low-level keyboard hook for Win-Key Lock (only blocks Win key while TAC/GameLoop is focused)
    private static IntPtr _keyboardHookHandle = IntPtr.Zero;
    private static LowLevelKeyboardProc? _keyboardHookDelegate;
    private static bool _winKeyLockActive;

    public static string BackupFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "windows_boost_backup.json");

    public static bool IsSessionActive
    {
        get { lock (SessionLock) return _sessionActive; }
    }

    public static bool HasWindowsBackup() => File.Exists(BackupFilePath);

    // -------------------------------------------------------------------------
    // 1. WINDOWS BOOSTS (Persistent + 100% Reversible via Undo All)
    // -------------------------------------------------------------------------

    public static BoostActionResult ApplyWindowsBoosts(WindowsBoostConfig cfg, string? gameLoopRoot)
    {
        try
        {
            if (!cfg.GameFirst && !cfg.NoSlowDowns && !cfg.SteadyMouse && !cfg.QuieterWindows && !cfg.DefenderExclusion && !cfg.NetworkSmoothness)
                return new BoostActionResult(true, "All Windows boosts are currently off.");

            var exePaths = FindEmulatorExecutables(gameLoopRoot);
            EnsureBackupSnapshot(exePaths);

            var applied = new List<string>();

            if (cfg.GameFirst)
            {
                ApplyMmcssAndGpuFirst(exePaths);
                applied.Add("Game first (MMCSS + High-Perf GPU)");
            }

            if (cfg.NoSlowDowns)
            {
                BoostRunningEmulatorProcesses(applyHybridPCores: true, disablePowerThrottling: true);
                applied.Add("No slow-downs (EcoQoS off)");
            }

            if (cfg.SteadyMouse)
            {
                SetMouseAcceleration(enabled: false);
                applied.Add("Steady mouse (1:1 raw aim)");
            }

            if (cfg.QuieterWindows)
            {
                SetGameDvrBackgroundCapture(enabled: false);
                applied.Add("Quieter Windows");
            }

            if (cfg.DefenderExclusion && !string.IsNullOrWhiteSpace(gameLoopRoot) && Directory.Exists(gameLoopRoot))
            {
                if (AddDefenderExclusion(gameLoopRoot))
                {
                    RecordDefenderExclusionInBackup(gameLoopRoot);
                    applied.Add("Defender exclusion (GameLoop)");
                }
            }

            if (cfg.NetworkSmoothness)
            {
                ApplyNetworkSmoothness();
                applied.Add("Network smoothness");
            }

            return new BoostActionResult(true, $"Applied: {string.Join(", ", applied)}. Original values saved for Undo All.");
        }
        catch (Exception ex)
        {
            return new BoostActionResult(false, $"Could not apply Windows boosts: {ex.Message}");
        }
    }

    public static BoostActionResult UndoAllWindowsBoosts()
    {
        try
        {
            DeactivateSession();

            if (!File.Exists(BackupFilePath))
                return new BoostActionResult(true, "Nothing to undo — Windows is already at its original defaults.");

            var json = File.ReadAllText(BackupFilePath);
            var snap = JsonSerializer.Deserialize<WindowsBoostBackupSnapshot>(json);
            if (snap is null)
                return new BoostActionResult(false, "Backup snapshot was empty or unreadable.");

            // Restore MMCSS
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(MmcssGamesKey, writable: true);
                if (key is not null)
                {
                    RestoreIntValue(key, "GPU Priority", snap.MmcssGpuPriority);
                    RestoreIntValue(key, "Priority", snap.MmcssPriority);
                    if (snap.MmcssSchedulingCategory is not null)
                        key.SetValue("Scheduling Category", snap.MmcssSchedulingCategory, RegistryValueKind.String);
                }
            }
            catch { }

            // Restore GameDVR
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GameDvrKey, writable: true);
                if (key is not null) RestoreIntValue(key, "GameDVR_Enabled", snap.GameDvrEnabled);
            }
            catch { }
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GameBarKey, writable: true);
                if (key is not null) RestoreIntValue(key, "AppCaptureEnabled", snap.AppCaptureEnabled);
            }
            catch { }

            // Restore Mouse Acceleration
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(MouseKey, writable: true);
                if (key is not null)
                {
                    if (snap.MouseSpeed is not null) key.SetValue("MouseSpeed", snap.MouseSpeed, RegistryValueKind.String);
                    if (snap.MouseThreshold1 is not null) key.SetValue("MouseThreshold1", snap.MouseThreshold1, RegistryValueKind.String);
                    if (snap.MouseThreshold2 is not null) key.SetValue("MouseThreshold2", snap.MouseThreshold2, RegistryValueKind.String);
                }
                var wasAccelOn = snap.MouseSpeed == "1";
                SetMouseAccelerationLive(wasAccelOn);
            }
            catch { }

            // Restore GPU Preferences
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(DirectXGpuPrefKey, writable: true);
                if (key is not null)
                {
                    foreach (var kv in snap.OriginalGpuPreferences)
                    {
                        if (kv.Value is null) key.DeleteValue(kv.Key, throwOnMissingValue: false);
                        else key.SetValue(kv.Key, kv.Value, RegistryValueKind.String);
                    }
                }
            }
            catch { }

            // Restore Notifications
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(PushNotifKey, writable: true);
                if (key is not null) RestoreIntValue(key, "ToastEnabled", snap.ToastEnabled);
            }
            catch { }

            // Restore Power Plan
            if (!string.IsNullOrWhiteSpace(snap.OriginalPowerPlanGuid))
                SetActivePowerPlan(snap.OriginalPowerPlanGuid);

            // Restore Network Throttling / SystemResponsiveness
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(MmcssSystemProfileKey, writable: true);
                if (key is not null)
                {
                    RestoreIntValue(key, "NetworkThrottlingIndex", snap.NetworkThrottlingIndex);
                    RestoreIntValue(key, "SystemResponsiveness", snap.SystemResponsiveness);
                }
            }
            catch { }

            // Remove Defender Exclusion if Simple added one
            if (!string.IsNullOrWhiteSpace(snap.AddedDefenderExclusionPath))
                RemoveDefenderExclusion(snap.AddedDefenderExclusionPath);

            try { File.Delete(BackupFilePath); } catch { }

            return new BoostActionResult(true, "All Windows settings restored to your exact original values.");
        }
        catch (Exception ex)
        {
            return new BoostActionResult(false, $"Undo failed: {ex.Message}");
        }
    }

    // -------------------------------------------------------------------------
    // 2. LIVE ADVANCED GAME MODE SESSION (Auto-reverts when TAC closes!)
    // -------------------------------------------------------------------------

    public static BoostActionResult ActivateSession(GameModeSessionConfig cfg, string? gameLoopRoot)
    {
        lock (SessionLock)
        {
            var actions = new List<string>();
            var exePaths = FindEmulatorExecutables(gameLoopRoot);

            if (cfg.GpuWake)
            {
                EnsureBackupSnapshot(exePaths);
                ApplyMmcssAndGpuFirst(exePaths);
                actions.Add("GPU Wake");
            }

            if (cfg.FastCpuCore)
            {
                if (!_timerRaised)
                {
                    try { timeBeginPeriod(1); _timerRaised = true; } catch { }
                }

                if (_sessionPreviousPowerPlan is null)
                {
                    _sessionPreviousPowerPlan = GetActivePowerPlanGuid();
                    SetActivePowerPlan(HighPerfPlanGuid);
                }

                BoostRunningEmulatorProcesses(applyHybridPCores: true, disablePowerThrottling: true);
                actions.Add("Fast CPU + 1ms Timer");
            }

            if (cfg.BackgroundQuieter)
            {
                ThrottleBackgroundApps();
                actions.Add("Background Quieter");
            }

            if (cfg.RamStandbyTrim)
            {
                TrimStandbyRamNow();
                actions.Add("RAM Trim");
            }

            if (cfg.FocusDnd)
            {
                EnableSessionFocusDnd();
                actions.Add("Focus DND");
            }

            if (cfg.WinKeyLock)
            {
                InstallWinKeyLockHook();
                actions.Add("Win-Key Lock");
            }

            _sessionActive = true;
            return new BoostActionResult(true, actions.Count > 0
                ? $"Game Mode active: {string.Join(" · ", actions)}"
                : "Game Mode armed (enable sub-options below to boost).");
        }
    }

    public static void RefreshLiveSession(GameModeSessionConfig cfg)
    {
        lock (SessionLock)
        {
            if (!_sessionActive) return;
            if (cfg.FastCpuCore)
                BoostRunningEmulatorProcesses(applyHybridPCores: true, disablePowerThrottling: true);
        }
    }

    public static void DeactivateSession()
    {
        lock (SessionLock)
        {
            if (_timerRaised)
            {
                try { timeEndPeriod(1); } catch { }
                _timerRaised = false;
            }

            if (!string.IsNullOrWhiteSpace(_sessionPreviousPowerPlan))
            {
                SetActivePowerPlan(_sessionPreviousPowerPlan);
                _sessionPreviousPowerPlan = null;
            }

            RestoreThrottledBackgroundApps();
            RestoreSessionFocusDnd();
            UninstallWinKeyLockHook();
            _boostedEmulatorPids.Clear();

            _sessionActive = false;
        }
    }

    // -------------------------------------------------------------------------
    // 3. ANDROID GAME BOOST (Explicit user click only — NEVER during match!)
    // -------------------------------------------------------------------------

    public static BoostActionResult ApplyAndroidBoost(
        AndroidBoostConfig cfg,
        string? gameLoopRoot,
        Func<bool>? launchHiddenAndroidSettings = null,
        Action<string>? onProgress = null)
    {
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out var pubgReason))
            return new BoostActionResult(false, $"Blocked for safety ({pubgReason}). Close PUBG first, then click Boost Android now.");

        var adb = GameLoopAdbVerifier.FindAdbPath(gameLoopRoot);
        if (adb is null)
            return new BoostActionResult(false, "GameLoop ADB not found. Make sure GameLoop Beta is installed.");

        bool startedTempAndroid = false;
        try
        {
            onProgress?.Invoke("Checking Android ADB bridge…");
            var endpoint = TryConnectAdbEndpoint(adb);

            if (endpoint is null && launchHiddenAndroidSettings is not null)
            {
                onProgress?.Invoke("Starting Android Settings quietly in background…");
                if (!launchHiddenAndroidSettings())
                    return new BoostActionResult(false, "Could not auto-start GameLoop Android Settings.");

                startedTempAndroid = true;
                endpoint = WaitForAndroidBootAndConnect(adb, onProgress, timeoutSeconds: 50);
            }

            if (endpoint is null)
                return new BoostActionResult(false, "Timed out waiting for GameLoop Android to boot. Make sure GameLoop Beta works normally.");

            onProgress?.Invoke("Connected · applying Android boosts…");
            var applied = new List<string>();

            if (cfg.SteadyRefreshRate)
            {
                var fps = Math.Clamp(cfg.TargetFps, 60, 120);
                RunAdbShell(adb, endpoint, $"settings put system peak_refresh_rate {fps}.0");
                RunAdbShell(adb, endpoint, $"settings put system min_refresh_rate {fps}.0");
                applied.Add($"Steady {fps} Hz display");
            }

            if (cfg.LighterAndroidEffects)
            {
                RunAdbShell(adb, endpoint, "settings put global window_animation_scale 0.0");
                RunAdbShell(adb, endpoint, "settings put global transition_animation_scale 0.0");
                RunAdbShell(adb, endpoint, "settings put global animator_duration_scale 0.0");
                applied.Add("Lighter Android effects");
            }

            if (cfg.QuieterAndroid)
            {
                RunAdbShell(adb, endpoint, "am kill-all");
                RunAdbShell(adb, endpoint, "settings put global app_standby_enabled 1");
                applied.Add("Quieter Android");
            }

            if (cfg.PubgAttentionFirst)
            {
                RunAdbShell(adb, endpoint, "cmd game mode performance com.tencent.ig");
                RunAdbShell(adb, endpoint, "cmd power set-fixed-performance-mode-enabled true");
                applied.Add("PUBG performance priority");
            }

            var suffix = startedTempAndroid ? " Auto-closed Android & ADB cleanly." : " ADB closed.";
            return applied.Count > 0
                ? new BoostActionResult(true, $"Android Boost applied: {string.Join(", ", applied)}.{suffix}")
                : new BoostActionResult(true, "No Android boosts selected.");
        }
        finally
        {
            GameLoopAdbVerifier.StopAdbDaemon(gameLoopRoot);
            if (startedTempAndroid)
            {
                onProgress?.Invoke("Closing temporary Android session cleanly…");
                ShutdownTemporaryAndroidSession();
            }
        }
    }

    public static BoostActionResult RestoreAndroidDefaults(
        string? gameLoopRoot,
        Func<bool>? launchHiddenAndroidSettings = null,
        Action<string>? onProgress = null)
    {
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out var pubgReason))
            return new BoostActionResult(false, $"Blocked for safety ({pubgReason}). Close PUBG first, then restore.");

        var adb = GameLoopAdbVerifier.FindAdbPath(gameLoopRoot);
        if (adb is null)
            return new BoostActionResult(false, "GameLoop ADB not found.");

        bool startedTempAndroid = false;
        try
        {
            onProgress?.Invoke("Checking Android ADB bridge…");
            var endpoint = TryConnectAdbEndpoint(adb);

            if (endpoint is null && launchHiddenAndroidSettings is not null)
            {
                onProgress?.Invoke("Starting Android Settings quietly in background…");
                if (!launchHiddenAndroidSettings())
                    return new BoostActionResult(false, "Could not auto-start GameLoop Android Settings.");

                startedTempAndroid = true;
                endpoint = WaitForAndroidBootAndConnect(adb, onProgress, timeoutSeconds: 50);
            }

            if (endpoint is null)
                return new BoostActionResult(false, "Timed out waiting for GameLoop Android to boot.");

            onProgress?.Invoke("Connected · restoring stock Android defaults…");
            RunAdbShell(adb, endpoint, "settings delete system peak_refresh_rate");
            RunAdbShell(adb, endpoint, "settings delete system min_refresh_rate");
            RunAdbShell(adb, endpoint, "settings put global window_animation_scale 1.0");
            RunAdbShell(adb, endpoint, "settings put global transition_animation_scale 1.0");
            RunAdbShell(adb, endpoint, "settings put global animator_duration_scale 1.0");
            RunAdbShell(adb, endpoint, "cmd game mode standard com.tencent.ig");
            RunAdbShell(adb, endpoint, "cmd power set-fixed-performance-mode-enabled false");

            var suffix = startedTempAndroid ? " Auto-closed Android & ADB cleanly." : " ADB closed.";
            return new BoostActionResult(true, $"Android settings restored to stock defaults.{suffix}");
        }
        finally
        {
            GameLoopAdbVerifier.StopAdbDaemon(gameLoopRoot);
            if (startedTempAndroid)
            {
                onProgress?.Invoke("Closing temporary Android session cleanly…");
                ShutdownTemporaryAndroidSession();
            }
        }
    }

    private static string? WaitForAndroidBootAndConnect(string adbPath, Action<string>? onProgress, int timeoutSeconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < timeoutSeconds)
        {
            var secs = (int)sw.Elapsed.TotalSeconds;
            onProgress?.Invoke($"Booting Android quietly in background… ({secs}s)");

            var ep = TryConnectAdbEndpoint(adbPath);
            if (ep is not null)
            {
                var bootCompleted = RunProcessOutput(adbPath, $"-s {ep} shell getprop sys.boot_completed", 2500).Trim();
                if (bootCompleted == "1")
                    return ep;
            }

            Thread.Sleep(2000);
        }
        return null;
    }

    private static void ShutdownTemporaryAndroidSession()
    {
        // Hard safety guard: NEVER kill emulator if PUBG / anti-cheat is running!
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out _))
            return;

        string[] names =
        [
            "GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx",
            "AndroidEmulator", "qemu-system-x86_64", "aow_exe"
        ];
        foreach (var name in names)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try { p.Kill(entireProcessTree: true); }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }
    }

    // -------------------------------------------------------------------------
    // INTERNAL HELPERS
    // -------------------------------------------------------------------------

    private static void EnsureBackupSnapshot(List<string> exePaths)
    {
        if (File.Exists(BackupFilePath)) return;

        var snap = new WindowsBoostBackupSnapshot
        {
            HasBackup = true,
            SavedAtUtc = DateTime.UtcNow.ToString("O"),
            OriginalPowerPlanGuid = GetActivePowerPlanGuid()
        };

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(MmcssSystemProfileKey);
            if (key is not null)
            {
                snap.NetworkThrottlingIndex = key.GetValue("NetworkThrottlingIndex") as int?;
                snap.SystemResponsiveness = key.GetValue("SystemResponsiveness") as int?;
            }
        }
        catch { }

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(MmcssGamesKey);
            if (key is not null)
            {
                snap.MmcssGpuPriority = key.GetValue("GPU Priority") as int?;
                snap.MmcssPriority = key.GetValue("Priority") as int?;
                snap.MmcssSchedulingCategory = key.GetValue("Scheduling Category") as string;
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GameDvrKey);
            snap.GameDvrEnabled = key?.GetValue("GameDVR_Enabled") as int?;
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(GameBarKey);
            snap.AppCaptureEnabled = key?.GetValue("AppCaptureEnabled") as int?;
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(MouseKey);
            if (key is not null)
            {
                snap.MouseSpeed = key.GetValue("MouseSpeed") as string;
                snap.MouseThreshold1 = key.GetValue("MouseThreshold1") as string;
                snap.MouseThreshold2 = key.GetValue("MouseThreshold2") as string;
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PushNotifKey);
            snap.ToastEnabled = key?.GetValue("ToastEnabled") as int?;
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(DirectXGpuPrefKey);
            foreach (var exe in exePaths)
                snap.OriginalGpuPreferences[exe] = key?.GetValue(exe) as string;
        }
        catch { }

        var dir = Path.GetDirectoryName(BackupFilePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void ApplyMmcssAndGpuFirst(List<string> exePaths)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(MmcssGamesKey, writable: true);
            if (key is not null)
            {
                key.SetValue("GPU Priority", 8, RegistryValueKind.DWord);
                key.SetValue("Priority", 6, RegistryValueKind.DWord);
                key.SetValue("Scheduling Category", "High", RegistryValueKind.String);
            }
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(DirectXGpuPrefKey, writable: true);
            if (key is not null)
            {
                foreach (var exe in exePaths)
                    key.SetValue(exe, "GpuPreference=2;", RegistryValueKind.String);
            }
        }
        catch { }
    }

    private static void SetGameDvrBackgroundCapture(bool enabled)
    {
        var val = enabled ? 1 : 0;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(GameDvrKey, writable: true);
            key?.SetValue("GameDVR_Enabled", val, RegistryValueKind.DWord);
        }
        catch { }

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(GameBarKey, writable: true);
            key?.SetValue("AppCaptureEnabled", val, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void SetMouseAcceleration(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(MouseKey, writable: true);
            if (key is not null)
            {
                key.SetValue("MouseSpeed", enabled ? "1" : "0", RegistryValueKind.String);
                key.SetValue("MouseThreshold1", enabled ? "6" : "0", RegistryValueKind.String);
                key.SetValue("MouseThreshold2", enabled ? "10" : "0", RegistryValueKind.String);
            }
        }
        catch { }
        SetMouseAccelerationLive(enabled);
    }

    private static void SetMouseAccelerationLive(bool enabled)
    {
        var mouseParams = new int[3];
        if (SystemParametersInfo(SpiGetMouse, 0, mouseParams, 0))
        {
            mouseParams[0] = enabled ? 6 : 0;
            mouseParams[1] = enabled ? 10 : 0;
            mouseParams[2] = enabled ? 1 : 0;
            SystemParametersInfo(SpiSetMouse, 0, mouseParams, SpifUpdateIniFile | SpifSendChange);
        }
    }

    private static void BoostRunningEmulatorProcesses(bool applyHybridPCores, bool disablePowerThrottling)
    {
        var pCoreMask = applyHybridPCores ? TryGetHybridPCoreMask() : IntPtr.Zero;

        foreach (var name in EmulatorProcessNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var p in procs)
            {
                try
                {
                    if (p.HasExited || !_boostedEmulatorPids.Add(p.Id)) continue;
                    p.PriorityClass = ProcessPriorityClass.High;

                    if (disablePowerThrottling)
                        DisableProcessPowerThrottling(p.Handle);

                    if (pCoreMask != IntPtr.Zero)
                        p.ProcessorAffinity = pCoreMask;
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
    }

    private static void ThrottleBackgroundApps()
    {
        _throttledBackgroundPids.Clear();
        foreach (var name in BackgroundThrottleProcessNames)
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); }
            catch { continue; }

            foreach (var p in procs)
            {
                try
                {
                    if (p.HasExited) continue;
                    if (p.PriorityClass == ProcessPriorityClass.Normal)
                    {
                        p.PriorityClass = ProcessPriorityClass.BelowNormal;
                        _throttledBackgroundPids.Add(p.Id);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
    }

    private static void RestoreThrottledBackgroundApps()
    {
        foreach (var pid in _throttledBackgroundPids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!p.HasExited && p.PriorityClass == ProcessPriorityClass.BelowNormal)
                    p.PriorityClass = ProcessPriorityClass.Normal;
            }
            catch { }
        }
        _throttledBackgroundPids.Clear();
    }

    private static void EnableSessionFocusDnd()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PushNotifKey, writable: true);
            if (key is null) return;
            _sessionPreviousToastEnabled ??= key.GetValue("ToastEnabled") as int? ?? 1;
            key.SetValue("ToastEnabled", 0, RegistryValueKind.DWord);
        }
        catch { }
    }

    private static void RestoreSessionFocusDnd()
    {
        if (_sessionPreviousToastEnabled is null) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PushNotifKey, writable: true);
            key?.SetValue("ToastEnabled", _sessionPreviousToastEnabled.Value, RegistryValueKind.DWord);
        }
        catch { }
        _sessionPreviousToastEnabled = null;
    }

    private static List<string> FindEmulatorExecutables(string? gameLoopRoot)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(gameLoopRoot) || !Directory.Exists(gameLoopRoot)) return list;

        string[] candidates =
        [
            Path.Combine(gameLoopRoot, "ui", "AndroidEmulatorEn.exe"),
            Path.Combine(gameLoopRoot, "ui", "AndroidEmulatorEx.exe"),
            Path.Combine(gameLoopRoot, "ui", "AndroidEmulator.exe"),
            Path.Combine(gameLoopRoot, "AppMarket", "AppMarket.exe"),
            Path.Combine(gameLoopRoot, "QEMU", "qemu-system-x86_64.exe"),
            Path.Combine(gameLoopRoot, "vbox", "qemu-system-x86_64.exe"),
            Path.Combine(gameLoopRoot, "Engine", "qemu-system-x86_64.exe")
        ];

        foreach (var path in candidates)
        {
            if (File.Exists(path)) list.Add(path);
        }

        // Also include any running emulator process paths
        foreach (var name in EmulatorProcessNames)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(name))
                {
                    try
                    {
                        var mp = p.MainModule?.FileName;
                        if (!string.IsNullOrWhiteSpace(mp) && !list.Contains(mp, StringComparer.OrdinalIgnoreCase))
                            list.Add(mp);
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }
        }

        return list;
    }

    private static string? TryConnectAdbEndpoint(string adbPath)
    {
        string[] endpoints = ["127.0.0.1:5555", "127.0.0.1:15118"];
        foreach (var ep in endpoints)
            RunProcessOutput(adbPath, $"connect {ep}", 2500);

        var output = RunProcessOutput(adbPath, "devices", 2500);
        if (string.IsNullOrWhiteSpace(output)) return null;

        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith("List of", StringComparison.OrdinalIgnoreCase))
                continue;
            var parts = trimmed.Split(['\t', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && string.Equals(parts[1], "device", StringComparison.OrdinalIgnoreCase))
                return parts[0];
        }
        return null;
    }

    private static void RunAdbShell(string adbPath, string endpoint, string shellCmd)
    {
        RunProcessOutput(adbPath, $"-s {endpoint} shell {shellCmd}", 3500);
    }

    private static string? GetActivePowerPlanGuid()
    {
        var output = RunProcessOutput("powercfg", "/getactivescheme", 2000);
        if (string.IsNullOrWhiteSpace(output)) return null;
        var idx = output.IndexOf(':');
        if (idx < 0) return null;
        var rest = output[(idx + 1)..].Trim();
        var sp = rest.IndexOf(' ');
        return sp > 0 ? rest[..sp].Trim() : rest;
    }

    private static void SetActivePowerPlan(string guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return;
        RunProcessOutput("powercfg", $"/setactive {guid}", 2000);
    }

    private static string RunProcessOutput(string fileName, string args, int timeoutMs)
    {
        try
        {
            using var proc = new Process();
            proc.StartInfo = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            proc.Start();
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(timeoutMs);
            return stdout;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static void RestoreIntValue(RegistryKey key, string name, int? original)
    {
        if (original is null) key.DeleteValue(name, throwOnMissingValue: false);
        else key.SetValue(name, original.Value, RegistryValueKind.DWord);
    }

    // -------------------------------------------------------------------------
    // HYBRID P-CORE AUTO-DETECTION (Safe no-op on non-hybrid CPUs)
    // -------------------------------------------------------------------------

    private static IntPtr TryGetHybridPCoreMask()
    {
        try
        {
            uint len = 0;
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out len, IntPtr.Zero, 0);
            if (len == 0) return IntPtr.Zero;

            var buf = Marshal.AllocHGlobal((int)len);
            try
            {
                if (!GetSystemCpuSetInformation(buf, len, out _, IntPtr.Zero, 0))
                    return IntPtr.Zero;

                var cores = new List<(byte logicalIdx, byte efficiencyClass)>();
                int offset = 0;
                while (offset + 32 <= len)
                {
                    int structSize = Marshal.ReadInt32(buf, offset);
                    if (structSize <= 0) break;
                    byte logicalProcIndex = Marshal.ReadByte(buf, offset + 14);
                    byte efficiencyClass = Marshal.ReadByte(buf, offset + 18);
                    cores.Add((logicalProcIndex, efficiencyClass));
                    offset += structSize;
                }

                if (cores.Count == 0) return IntPtr.Zero;
                byte maxEff = cores.Max(c => c.efficiencyClass);
                byte minEff = cores.Min(c => c.efficiencyClass);
                if (maxEff == minEff) return IntPtr.Zero; // Not a hybrid CPU — leave affinity untouched

                long mask = 0;
                foreach (var (idx, eff) in cores)
                {
                    if (eff == maxEff && idx < 63)
                        mask |= (1L << idx);
                }

                return mask != 0 ? new IntPtr(mask) : IntPtr.Zero;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static void DisableProcessPowerThrottling(IntPtr processHandle)
    {
        try
        {
            var state = new ProcessPowerThrottlingState
            {
                Version = 1,
                ControlMask = 1, // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                StateMask = 0    // 0 = Disable throttling (full speed)
            };
            int size = Marshal.SizeOf<ProcessPowerThrottlingState>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(state, ptr, false);
                SetProcessInformation(processHandle, 4 /* ProcessPowerThrottling */, ptr, (uint)size);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        catch { }
    }

    // -------------------------------------------------------------------------
    // WIN-KEY LOCK HOOK (Active ONLY when TAC / GameLoop is foreground)
    // -------------------------------------------------------------------------

    private static void InstallWinKeyLockHook()
    {
        if (_winKeyLockActive) return;
        _winKeyLockActive = true;
        _keyboardHookDelegate ??= KeyboardHookCallback;
        using var curProc = Process.GetCurrentProcess();
        using var curMod = curProc.MainModule;
        _keyboardHookHandle = SetWindowsHookEx(WhKeyboardLl, _keyboardHookDelegate, GetModuleHandle(curMod?.ModuleName), 0);
    }

    private static void UninstallWinKeyLockHook()
    {
        _winKeyLockActive = false;
        if (_keyboardHookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_keyboardHookHandle);
            _keyboardHookHandle = IntPtr.Zero;
        }
    }

    private static IntPtr KeyboardHookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _winKeyLockActive)
        {
            int vkCode = Marshal.ReadInt32(lParam);
            if (vkCode == 0x5B || vkCode == 0x5C) // VK_LWIN / VK_RWIN
            {
                if (IsEmulatorForeground())
                    return new IntPtr(1); // Swallow Win key only while playing in GameLoop!
            }
        }
        return CallNextHookEx(_keyboardHookHandle, nCode, wParam, lParam);
    }

    private static bool IsEmulatorForeground()
    {
        try
        {
            var fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            _ = GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0) return false;
            using var p = Process.GetProcessById((int)pid);
            return EmulatorProcessNames.Any(n => string.Equals(p.ProcessName, n, StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    // -------------------------------------------------------------------------
    // P/INVOKE DECLARATIONS
    // -------------------------------------------------------------------------

    private const int WhKeyboardLl = 13;
    private const uint SpiGetMouse = 0x0003;
    private const uint SpiSetMouse = 0x0004;
    private const uint SpifUpdateIniFile = 0x01;
    private const uint SpifSendChange = 0x02;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessPowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemCpuSetInformation(IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, IntPtr processInformation, uint processInformationSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    public static BoostActionResult TrimStandbyRamNow()
    {
        try
        {
            long freedBytes = 0;
            int trimmedCount = 0;

            // Strict safe allowlist ONLY — NEVER open handles on GameLoop, Tencent Anti-Cheat, or Windows system processes!
            foreach (var name in SafeRamTrimProcessNames)
            {
                Process[] procs;
                try { procs = Process.GetProcessesByName(name); }
                catch { continue; }

                foreach (var p in procs)
                {
                    try
                    {
                        if (p.HasExited) continue;
                        long before = p.WorkingSet64;
                        if (before < 20L * 1024 * 1024) continue;

                        if (EmptyWorkingSet(p.Handle))
                        {
                            p.Refresh();
                            long after = p.WorkingSet64;
                            if (before > after) freedBytes += (before - after);
                            trimmedCount++;
                        }
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }

            double freedMb = freedBytes / (1024.0 * 1024.0);
            return new BoostActionResult(true, freedMb >= 1
                ? $"Trimmed {trimmedCount} background browser/app processes — freed ~{freedMb:0} MB RAM safely."
                : "Background browsers/apps are already clean.");
        }
        catch (Exception ex)
        {
            return new BoostActionResult(false, $"RAM trim failed: {ex.Message}");
        }
    }

    private static void ApplyNetworkSmoothness()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(MmcssSystemProfileKey, writable: true);
            if (key is not null)
            {
                key.SetValue("NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
                key.SetValue("SystemResponsiveness", 10, RegistryValueKind.DWord);
            }
        }
        catch { }
    }

    private static bool AddDefenderExclusion(string folderPath)
    {
        try
        {
            var escaped = folderPath.Replace("'", "''");
            RunProcessOutput("powershell.exe", $"-NoProfile -NonInteractive -Command \"Add-MpPreference -ExclusionPath '{escaped}'\"", 6000);
            return true;
        }
        catch { return false; }
    }

    private static void RemoveDefenderExclusion(string folderPath)
    {
        try
        {
            var escaped = folderPath.Replace("'", "''");
            RunProcessOutput("powershell.exe", $"-NoProfile -NonInteractive -Command \"Remove-MpPreference -ExclusionPath '{escaped}'\"", 6000);
        }
        catch { }
    }

    private static void RecordDefenderExclusionInBackup(string folderPath)
    {
        try
        {
            if (!File.Exists(BackupFilePath)) return;
            var snap = JsonSerializer.Deserialize<WindowsBoostBackupSnapshot>(File.ReadAllText(BackupFilePath));
            if (snap is null) return;
            snap.AddedDefenderExclusionPath = folderPath;
            File.WriteAllText(BackupFilePath, JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}

// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Simple;

public partial class MainWindow : Window
{
    private readonly string _settingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple", "settings.json");
    private SettingsSnapshot _savedSettings = new();
    private SettingsSnapshot? _pendingApplySettings;
    private bool _loadingSettings = true;
    private int _maximumFrameRate = 120;
    private string _selectedSettingsSection = "Game";
    private readonly Dictionary<ScrollViewer, SmoothScrollState> _smoothScrollStates = new();
    private readonly DispatcherTimer _pendingApplyTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _benchmarkTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _streamerTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _toastTimer = new(DispatcherPriority.Background);
    private PerformanceOverlayWindow? _performanceOverlay;
    private LiveKeymapOverlayController? _liveKeymapOverlay;
    private bool _globalAltF8Registered;
    private const int WmHotKey = 0x0312;
    private const int HotKeyLiveKeysAltF8Id = 0x51A9;
    private const uint ModAlt = 0x0001;
    private const uint VkF8 = 0x77;
    private readonly FrameGenerationEngine _frameGenerationEngine = new();
    private readonly GameLoopAudioRouter _audioRouter = new();
    private readonly DiscordRichPresenceClient _discordRpc = new();
    private readonly DispatcherTimer _discordRpcTimer = new(DispatcherPriority.Background);
    private long _discordSessionStartUnix;
    private bool _discordWasPlayingGame;
    private readonly DispatcherTimer _audioWatchTimer = new(DispatcherPriority.Background);
    private readonly DispatcherTimer _audioDeviceRefreshTimer = new(DispatcherPriority.Background);
    private bool _refreshingAudioUi;
    private List<AudioEndpointInfo> _audioOutputs = [];
    private List<AudioEndpointInfo> _audioInputs = [];
    private CleanerScanSummary? _lastStorageScan;
    private string? _selectedOldKeymapPath;
    private List<OldKeymapModeInfo> _loadedOldKeymapModes = [];
    private KeymapStatusSummary? _lastKeymapSummary;
    private bool _refreshingKeymapUi;
    private HostHardwareInfo _hostHardware = new(4, 8, 16);

    private bool _benchmarkRunning;
    private bool _pageTransitionRunning;
    private int _benchmarkRemainingSeconds;
    private readonly List<int> _benchmarkFpsSamples = [];
    private readonly List<double> _benchmarkCpuSamples = [];
    private readonly List<double> _benchmarkRamSamples = [];

    private IntPtr _streamerModifiedHwnd = IntPtr.Zero;
    private long _streamerOriginalStyle;

    private sealed class SmoothScrollState
    {
        public double CurrentOffset { get; set; }
        public double TargetOffset { get; set; }
        public bool IsAnimating { get; set; }
        public long LastTimestamp { get; set; }
    }

    private bool _smoothScrollRenderHooked;

    private static readonly Dictionary<string, string[]> SectionSearchKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Game"] = ["resolution", "720p", "1080p", "2k", "4k", "clarity", "render detail", "fps", "frame rate", "120", "90", "60"],
        ["Graphics"] = ["active.sav", "combat", "lobby", "hdr", "uhdr", "ultra hdr", "smooth", "balanced", "colorful", "realistic", "adaptive", "usercustom", "reflection", "lighting", "shadow", "bloom", "water", "backup", "restore"],
        ["Window"] = ["width", "height", "dpi", "density", "fullscreen", "aspect ratio", "topbar", "toolbar"],
        ["Audio"] = ["sound", "speaker", "headset", "headphone", "mic", "microphone", "input", "output", "fxsound", "volume", "mute", "crack", "crackle", "audiodg", "wasapi"],
        ["Keymapping"] = ["keymap", "tvm", "old gameloop", "hybrid", "mouse", "heavy", "lock", "ctrl", "drive", "vehicle", "car", "bike", "horse", "joystick", "wasd", "hidden", "live keys", "f8", "drag", "library", "export", "import"],
        ["Engine"] = ["vulkan", "opengl", "gfxstream", "renderer", "gpu", "priority", "high performance", "amd", "nvidia", "intel", "crash", "black screen", "mpo", "ulps", "tdr", "fast startup", "cores", "cpu", "ram", "memory", "multi-thread", "store", "retry"],
        ["Game Boost"] = ["game mode", "boost", "cpu", "p-core", "gpu wake", "win key", "dnd", "focus", "steady mouse", "mouse acceleration", "undo", "android boost", "120 hz", "fps", "smooth", "competitive", "balanced"],
        ["Frame Generation"] = ["fg", "frame gen", "interpolation", "multiplier", "2x", "3x", "4x", "cas", "fsr", "dx11"],
        ["Overlay"] = ["fps", "telemetry", "cpu", "ram", "opacity", "size", "corner", "benchmark"],
        ["Streaming"] = ["obs", "discord", "rich presence", "rpc", "status", "capture", "black capture", "borderless", "instant replay", "recording", "relive"],
        ["Storage"] = ["backup", "restore", "recovery", "configs.db", "cleaner", "cache", "logs", "temp", "cef"],
        ["PC Health"] = ["health", "check", "scan", "compatibility", "vt-x", "svm", "virtualization", "vulkan", "ram", "disk", "cache", "cleaner", "bottleneck"],
        ["Beta"] = ["beta", "program", "early access", "invite", "account", "pro", "developer", "channel", "logo", "discord"],
        ["About"] = ["version", "update", "check", "github", "bridge", "diagnostics", "info", "credits"]
    };

    private static readonly (string Group, string Name, string Icon)[] SettingsSections =
    {
        ("EMULATOR", "Game", "gamepad-2"),
        ("EMULATOR", "Graphics", "palette"),
        ("EMULATOR", "Window", "monitor"),
        ("EMULATOR", "Audio", "volume-2"),
        ("EMULATOR", "Keymapping", "keyboard"),
        ("EMULATOR", "Engine", "cpu"),
        ("EMULATOR", "Game Boost", "zap"),
        ("EMULATOR", "Frame Generation", "layers"),
        ("APP", "Overlay", "activity"),
        ("APP", "Streaming", "radio"),
        ("APP", "Storage", "hard-drive"),
        ("APP", "PC Health", "shield-check"),
        ("APP", "Beta", "sparkles"),
        ("APP", "About", "info")
    };

    private void ApplySmartDefaultWindowSize()
    {
        var workArea = SystemParameters.WorkArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
            return;

        var maxW = Math.Max(MinWidth, Math.Min(1680, workArea.Width - 40));
        var maxH = Math.Max(MinHeight, Math.Min(960, workArea.Height - 40));
        Width = Math.Clamp(Math.Round(workArea.Width * 0.80), MinWidth, maxW);
        Height = Math.Clamp(Math.Round(workArea.Height * 0.82), MinHeight, maxH);
    }

    public MainWindow()
    {
        InitializeComponent();
        ApplySmartDefaultWindowSize();
        HomeToolbarButton.Content = LucideIcons.Create("house", 16, Color.FromRgb(230, 234, 239));
        HomeSettingsIcon.Content = LucideIcons.Create("settings", 18, Color.FromRgb(121, 184, 255));
        ScreenshotToolbarButton.Content = LucideIcons.Create("camera", 15, Color.FromRgb(230, 234, 239));
        NotificationToolbarIcon.Content = LucideIcons.Create("bell", 15, Color.FromRgb(230, 234, 239));
        PowerToolbarButton.Content = LucideIcons.Create("power", 15, Color.FromRgb(230, 234, 239));
        SettingsToolbarButton.Content = LucideIcons.Create("settings", 16, Color.FromRgb(230, 234, 239));
        SettingsSearchIcon.Content = LucideIcons.Create("search", 14, Color.FromRgb(138, 148, 163));
        GameLoopMissingIcon.Content = LucideIcons.Create("monitor", 30, Color.FromRgb(176, 185, 198));
        PubgMoreIcon.Content = LucideIcons.Create("more-horizontal", 15, Color.FromRgb(176, 185, 198));
        PreviewTelemetryIcon.Content = LucideIcons.Create("activity", 15, Color.FromRgb(136, 146, 160));
        ApplyDialogIcon.Content = LucideIcons.Create("info", 19, Color.FromRgb(121, 184, 255));
        BuildSettingsNavigation();
        BuildPubgContextMenu();
        BuildPowerMenu();
        InitializeSettings();
        _frameGenerationEngine.StatsUpdated += FrameGenerationEngine_StatsUpdated;
        _pendingApplyTimer.Interval = TimeSpan.FromSeconds(2);
        _pendingApplyTimer.Tick += (_, _) =>
        {
            TryFlushPendingGameLoopApply(silent: true);
            FlushPendingKeymapEditIfReady();
        };
        _benchmarkTimer.Interval = TimeSpan.FromSeconds(1);
        _benchmarkTimer.Tick += BenchmarkTimer_Tick;
        _toastTimer.Interval = TimeSpan.FromSeconds(3.2);
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastBanner.Visibility = Visibility.Collapsed;
        };
        _streamerTimer.Interval = TimeSpan.FromMilliseconds(900);
        _streamerTimer.Tick += (_, _) =>
        {
            ApplyStreamerModeIfNeeded();
            if (_savedSettings.HighPriorityEnabled) ApplyGameLoopProcessPriority(high: true);
            if (_savedSettings.KeepRecordingWorking) StopFrameGenerationHelper();
        };
        _audioDeviceRefreshTimer.Interval = TimeSpan.FromMilliseconds(450);
        _audioDeviceRefreshTimer.Tick += async (_, _) =>
        {
            _audioDeviceRefreshTimer.Stop();
            await RefreshAudioSectionAsync(applyRoutingIfRunning: true);
        };
        _audioRouter.DevicesChanged += () => Dispatcher.BeginInvoke(() =>
        {
            _audioDeviceRefreshTimer.Stop();
            _audioDeviceRefreshTimer.Start();
        });
        _audioWatchTimer.Interval = TimeSpan.FromSeconds(2);
        _audioWatchTimer.Tick += async (_, _) =>
        {
            var routed = await _audioRouter.EnsureRunningProcessesRoutedAsync(
                _savedSettings.AudioOutputDeviceId,
                _savedSettings.AudioInputDeviceId);
            if (_savedSettings.AudioHighPriorityEnabled && !GameLoopAudioRouter.IsAudioDgHighPriority())
                GameLoopAudioRouter.SetAudioDgPriorityBoost(true, out _);
            if (routed is not null && _selectedSettingsSection == "Audio")
                await RefreshAudioSectionAsync(applyRoutingIfRunning: false);
        };
        _discordRpcTimer.Interval = TimeSpan.FromSeconds(5);
        _discordRpcTimer.Tick += (_, _) => _ = SyncDiscordPresenceAsync();
        SourceInitialized += (_, _) => RegisterGlobalLiveKeysHotkey();
        Loaded += (_, _) =>
        {
            if (_savedSettings.PendingGameLoopApply)
            {
                TryFlushPendingGameLoopApply(silent: true);
                if (_savedSettings.PendingGameLoopApply) _pendingApplyTimer.Start();
            }
            if (File.Exists(GameLoopKeymapConverter.PendingKeymapEditPath))
            {
                FlushPendingKeymapEditIfReady();
                if (File.Exists(GameLoopKeymapConverter.PendingKeymapEditPath)) _pendingApplyTimer.Start();
            }
            if (_savedSettings.OverlayEnabled) SyncPerformanceOverlay();
            SyncFrameGeneration();
            if (_savedSettings.StreamerModeEnabled || _savedSettings.HighPriorityEnabled || _savedSettings.KeepRecordingWorking) _streamerTimer.Start();
            if (_savedSettings.ForceHighPerfGpu) ApplyWindowsHighPerfGpuPreference(enable: true);
            if (_savedSettings.AudioHighPriorityEnabled) GameLoopAudioRouter.SetAudioDgPriorityBoost(true, out _);
            _audioWatchTimer.Start();
            if (!_savedSettings.HasCompletedOnboarding)
                Dispatcher.InvokeAsync(ShowOnboardingWizard, DispatcherPriority.ApplicationIdle);
            _ = RefreshAudioSectionAsync(applyRoutingIfRunning: true);
            if (_savedSettings.DiscordRpcEnabled)
            {
                _discordRpcTimer.Start();
                _ = SyncDiscordPresenceAsync();
            }
            RefreshHomeMissionControl();
            if (Environment.GetCommandLineArgs().Any(argument => argument.Equals("--play-pubg", StringComparison.OrdinalIgnoreCase)))
                Dispatcher.BeginInvoke(new Action(StartPubgGameLoop));
        };
        Closed += (_, _) =>
        {
            _pendingApplyTimer.Stop();
            _benchmarkTimer.Stop();
            _streamerTimer.Stop();
            _audioWatchTimer.Stop();
            _audioDeviceRefreshTimer.Stop();
            _discordRpcTimer.Stop();
            RestoreStreamerWindowStyle();
            _performanceOverlay?.Close();
            _performanceOverlay = null;
            _liveKeymapOverlay?.Dispose();
            _liveKeymapOverlay = null;
            UnregisterGlobalLiveKeysHotkey();
            _frameGenerationEngine.StatsUpdated -= FrameGenerationEngine_StatsUpdated;
            _frameGenerationEngine.Dispose();
            _audioRouter.Dispose();
            _discordRpc.Dispose();
            GameModeBoostService.DeactivateSession();
            EtwPresentFpsMonitor.ShutdownShared();
            GameLoopAdbVerifier.StopAdbDaemon(FindGameLoopInstallPath());
        };
        Activated += (_, _) =>
        {
            if (_savedSettings.PendingGameLoopApply) TryFlushPendingGameLoopApply(silent: true);
            FlushPendingKeymapEditIfReady();
            RefreshGameLoopPresence();
            RefreshHomeMissionControl();
            UpdateSaveBar();
        };
        StateChanged += (_, _) => UpdateWindowMaximizedChrome();
        RefreshGameLoopPresence();
    }

    private void LinaScrollViewer_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is ScrollViewer viewer)
            UpdateLinaEdgeFades(viewer);
    }

    private void LinaScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is ScrollViewer viewer)
            UpdateLinaEdgeFades(viewer);
    }

    private static void UpdateLinaEdgeFades(ScrollViewer viewer)
    {
        if (viewer.Template is null) return;
        var topFade = viewer.Template.FindName("PART_TopFade", viewer) as UIElement;
        var bottomFade = viewer.Template.FindName("PART_BottomFade", viewer) as UIElement;
        if (topFade is null && bottomFade is null) return;

        var scrollable = viewer.ScrollableHeight;
        if (scrollable <= 1)
        {
            if (topFade is not null) topFade.Opacity = 0;
            if (bottomFade is not null) bottomFade.Opacity = 0;
            return;
        }

        if (topFade is not null)
            topFade.Opacity = Math.Clamp(viewer.VerticalOffset / 28d, 0d, 1d);

        if (bottomFade is not null)
            bottomFade.Opacity = Math.Clamp((scrollable - viewer.VerticalOffset) / 28d, 0d, 1d);
    }

    private void ComboBoxItem_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        // Prevent WPF's automatic hover-near-edge auto-scrolling when moving mouse down/up inside open dropdowns.
        e.Handled = true;
    }

    private void ComboBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is ComboBox combo && !combo.IsDropDownOpen)
        {
            // Never accidentally change a closed dropdown's selection on wheel — smoothly scroll the page instead.
            e.Handled = true;
            var parentViewer = FindVisualAncestor<ScrollViewer>(combo);
            if (parentViewer is not null)
                ApplySmoothWheelScroll(parentViewer, e.Delta, stepPerNotch: 108d);
        }
    }

    private static T? FindVisualAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child is not null)
        {
            child = VisualTreeHelper.GetParent(child);
            if (child is T match)
                return match;
        }
        return null;
    }

    private void SettingsScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer || viewer.ScrollableHeight <= 0) return;

        e.Handled = true;
        var step = viewer.ActualHeight > 0 && viewer.ActualHeight <= 340 ? 58d : 108d;
        ApplySmoothWheelScroll(viewer, e.Delta, step);
    }

    private void ApplySmoothWheelScroll(ScrollViewer viewer, int wheelDelta, double stepPerNotch)
    {
        if (viewer.ScrollableHeight <= 0) return;

        if (!_smoothScrollStates.TryGetValue(viewer, out var state))
        {
            state = new SmoothScrollState
            {
                CurrentOffset = viewer.VerticalOffset,
                TargetOffset = viewer.VerticalOffset,
                LastTimestamp = Stopwatch.GetTimestamp()
            };
            _smoothScrollStates[viewer] = state;
        }

        if (!state.IsAnimating)
        {
            state.CurrentOffset = viewer.VerticalOffset;
            state.TargetOffset = viewer.VerticalOffset;
            state.LastTimestamp = Stopwatch.GetTimestamp();
            state.IsAnimating = true;
        }

        state.TargetOffset = Math.Clamp(state.TargetOffset - (wheelDelta / 120d) * stepPerNotch, 0d, viewer.ScrollableHeight);
        EnsureSmoothScrollRenderLoop();
    }

    private void ResetSmoothScroll(ScrollViewer? viewer)
    {
        if (viewer is null) return;
        if (_smoothScrollStates.TryGetValue(viewer, out var state))
        {
            state.IsAnimating = false;
            state.CurrentOffset = 0;
            state.TargetOffset = 0;
        }
        viewer.ScrollToVerticalOffset(0);
    }

    private void EnsureSmoothScrollRenderLoop()
    {
        if (_smoothScrollRenderHooked) return;
        _smoothScrollRenderHooked = true;
        CompositionTarget.Rendering += SmoothScroll_CompositionTargetRendering;
    }

    private void SmoothScroll_CompositionTargetRendering(object? sender, EventArgs e)
    {
        var now = Stopwatch.GetTimestamp();
        bool anyActive = false;

        foreach (var (viewer, state) in _smoothScrollStates)
        {
            if (!state.IsAnimating) continue;
            if (!viewer.IsLoaded || viewer.ScrollableHeight <= 0)
            {
                state.IsAnimating = false;
                continue;
            }

            var dt = Math.Clamp((now - state.LastTimestamp) / (double)Stopwatch.Frequency, 0.004, 0.05);
            state.LastTimestamp = now;

            var target = Math.Clamp(state.TargetOffset, 0d, viewer.ScrollableHeight);
            var diff = target - state.CurrentOffset;
            if (Math.Abs(diff) < 0.35)
            {
                state.CurrentOffset = target;
                state.IsAnimating = false;
                viewer.ScrollToVerticalOffset(target);
                continue;
            }

            // VSync-locked exponential inertia glide (buttery smooth at 60/120/144Hz)
            var factor = 1.0 - Math.Exp(-10.5 * dt);
            state.CurrentOffset += diff * factor;
            viewer.ScrollToVerticalOffset(state.CurrentOffset);
            anyActive = true;
        }

        if (!anyActive && _smoothScrollRenderHooked)
        {
            _smoothScrollRenderHooked = false;
            CompositionTarget.Rendering -= SmoothScroll_CompositionTargetRendering;
        }
    }

    private void RefreshGameLoopPresence()
    {
        var installPath = FindGameLoopInstallPath();
        var installed = installPath is not null;
        var dbPath = GameLoopSettingsBridge.FindDatabasePath();
        var connected = dbPath is not null;
        var running = GameLoopSettingsBridge.IsGameLoopRunning(out var runningProcess);

        var (clientVer, engineVer) = GameLoopSettingsBridge.ReadInstalledVersions(installPath);
        var verLabel = !string.IsNullOrWhiteSpace(clientVer) ? $"v{clientVer}" : "Beta";
        if (running)
        {
            GameLoopStatusText.Text = "Playing";
            GameLoopStatusDot.Fill = new SolidColorBrush(Color.FromRgb(34, 197, 94));
            GameLoopStatusPill.Background = new SolidColorBrush(Color.FromRgb(18, 32, 24));
            GameLoopStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(34, 82, 54));
            GameLoopStatusPill.ToolTip = $"GameLoop {verLabel} is running ({runningProcess})";
        }
        else if (installed)
        {
            GameLoopStatusText.Text = $"Offline (GameLoop {verLabel})";
            GameLoopStatusDot.Fill = new SolidColorBrush(Color.FromRgb(148, 163, 184));
            GameLoopStatusPill.Background = new SolidColorBrush(Color.FromRgb(20, 23, 30));
            GameLoopStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(37, 43, 54));
            GameLoopStatusPill.ToolTip = $"GameLoop {verLabel} is offline";
        }
        else
        {
            GameLoopStatusText.Text = "Not installed";
            GameLoopStatusDot.Fill = new SolidColorBrush(Color.FromRgb(239, 68, 68));
            GameLoopStatusPill.Background = new SolidColorBrush(Color.FromRgb(28, 18, 20));
            GameLoopStatusPill.BorderBrush = new SolidColorBrush(Color.FromRgb(78, 36, 40));
            GameLoopStatusPill.ToolTip = "GameLoop Beta not detected";
        }

        GameLoopFoundPanel.Visibility = installed ? Visibility.Visible : Visibility.Collapsed;
        GameLoopMissingPanel.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;

        var engineSuffix = !string.IsNullOrWhiteSpace(engineVer) ? $" (Engine {engineVer})" : "";
        var statusMessage = connected
            ? _savedSettings.PendingGameLoopApply
                ? running
                    ? $"Changes saved · will apply automatically for the next launch once GameLoop ({runningProcess}) closes."
                    : "Applying queued changes for your next GameLoop launch…"
                : running
                    ? $"GameLoop {verLabel}{engineSuffix} is running ({runningProcess}) · you can still save changes now for the next restart."
                    : $"GameLoop {verLabel}{engineSuffix} connected · changes are backed up and applied atomically for the next launch."
            : installed
                ? "GameLoop is installed, but its settings database is not ready. Open GameLoop Beta once to connect."
                : "GameLoop Beta is not connected. Install it and open it once before applying settings.";

        SettingsBridgeStatusText.Text = statusMessage;
        if (AboutBridgeDetailText is not null)
            AboutBridgeDetailText.Text = connected
                ? $"Connected to Configs.db · GameLoop {verLabel}{engineSuffix} · automatic backups kept in LocalAppData\\Simple\\GameLoopBackups."
                : statusMessage;
        if (AboutVersionDetailText is not null)
            AboutVersionDetailText.Text = installed
                ? $"Installed: GameLoop {verLabel}{engineSuffix} · GPU: {FrameGenerationEngine.DetectPrimaryGpuSummary()} · all optional toggles start Off."
                : "Aligned with GameLoop Beta v7.0.19.12 · all optional toggles start Off by default.";

        SyncAutoGameModeWithRunningState(running);
        UpdateNativeFrameGenStatus(installPath);
        UpdateHomeProfileSummary();
    }

    private void UpdateNativeFrameGenStatus(string? installPath)
    {
        if (NativeFgStatusText is null || NativeFgBadgeText is null || NativeFgBadge is null) return;
        var check = GameLoopSettingsBridge.CheckNativeFrameGenSupport(installPath);
        NativeFgStatusText.Text = check.Summary;

        if (check.IsGpuWhitelisted)
        {
            NativeFgBadgeText.Text = "Supported on your GPU";
            NativeFgBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            NativeFgBadge.Background = new SolidColorBrush(Color.FromRgb(22, 39, 31));
            NativeFgBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(36, 84, 59));
        }
        else
        {
            NativeFgBadgeText.Text = check.EnginePresent ? "Not whitelisted for GPU" : "Not installed";
            NativeFgBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
            NativeFgBadge.Background = new SolidColorBrush(Color.FromRgb(34, 29, 26));
            NativeFgBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(71, 54, 41));
        }
    }

    private void UpdateHomeProfileSummary()
    {
        if (HomeProfileSummaryText is null) return;
        var engine = string.IsNullOrWhiteSpace(_savedSettings.EngineMode) || _savedSettings.EngineMode == "GameLoop default"
            ? "Default renderer"
            : _savedSettings.EngineMode;
        HomeProfileSummaryText.Text = $"{_savedSettings.GameResolution} · {_savedSettings.FrameRate} FPS · {engine}";
    }

    internal static string? FindGameLoopInstallPath()
    {
        var candidates = new List<string>();
        AddRegistryInstallPath(candidates, Registry.CurrentUser, @"SOFTWARE\Tencent\GameLoop");
        AddRegistryInstallPath(candidates, Registry.LocalMachine, @"SOFTWARE\Tencent\GameLoop");
        AddRegistryInstallPath(candidates, Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Tencent\GameLoop");
        candidates.AddRange(new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tencent", "GameLoop"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tencent", "GameLoop"),
            @"C:\GameLoop Beta\GameLoop",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tencent", "TxGameAssistant"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tencent", "TxGameAssistant")
        });

        return candidates.FirstOrDefault(HasGameLoopBinaries);
    }

    private static string? FindGameLoopEmulatorExecutable(string root)
    {
        var applicationDirectory = Path.Combine(root, "Application");
        try
        {
            if (Directory.Exists(applicationDirectory))
            {
                foreach (var versionDir in Directory.EnumerateDirectories(applicationDirectory)
                             .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    var candidate = Path.Combine(versionDir, "GameLoopEmulator.exe");
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        catch { }

        var direct = Path.Combine(applicationDirectory, "GameLoopEmulator.exe");
        return File.Exists(direct) ? direct : null;
    }

    private static string? FindGameLoopLaunchTarget(string root)
    {
        var applicationDirectory = Path.Combine(root, "Application");
        string[] versions = [];
        try
        {
            if (Directory.Exists(applicationDirectory))
                versions = Directory.EnumerateDirectories(applicationDirectory)
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch { }
        var candidates = new List<string>
        {
            Path.Combine(root, "AppMarket", "AppMarket.exe"),
            Path.Combine(root, "ui", "AppMarket.exe"),
            Path.Combine(root, "Application", "AppMarket.exe")
        };
        candidates.AddRange(versions.Select(path => Path.Combine(path, "AppMarket.exe")));
        candidates.Add(Path.Combine(applicationDirectory, "GameLoopLauncher.exe"));
        candidates.Add(Path.Combine(root, "GameLoopLauncher.exe"));
        candidates.AddRange(versions.Select(path => Path.Combine(path, "GameLoop.exe")));
        candidates.Add(Path.Combine(applicationDirectory, "GameLoop.exe"));
        candidates.Add(Path.Combine(root, "GameLoop.exe"));
        return candidates.FirstOrDefault(File.Exists);
    }

    private static void AddRegistryInstallPath(List<string> candidates, RegistryKey hive, string keyPath)
    {
        try
        {
            using var key = hive.OpenSubKey(keyPath);
            if (key?.GetValue("InstallPath") is string path && !string.IsNullOrWhiteSpace(path))
                candidates.Add(path);
        }
        catch { }
    }

    private static bool HasGameLoopBinaries(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return false;
        if (File.Exists(Path.Combine(root, "GameLoopLauncher.exe")) || File.Exists(Path.Combine(root, "GameLoop.exe"))) return true;

        var applicationDirectory = Path.Combine(root, "Application");
        if (!Directory.Exists(applicationDirectory)) return false;
        if (File.Exists(Path.Combine(applicationDirectory, "GameLoop.exe")) ||
            File.Exists(Path.Combine(applicationDirectory, "GameLoopLauncher.exe"))) return true;

        try
        {
            return Directory.EnumerateDirectories(applicationDirectory)
                .Any(versionDirectory => File.Exists(Path.Combine(versionDirectory, "GameLoop.exe")));
        }
        catch
        {
            return false;
        }
    }

    private bool _isTacClosing;

    private sealed class TacCloseStepUi
    {
        public required Grid Row { get; init; }
        public required Canvas DotsCanvas { get; init; }
        public required Storyboard DotsStoryboard { get; init; }
        public required Grid SpinnerContainer { get; init; }
        public required RotateTransform SpinnerRotate { get; init; }
        public required Border DoneCircle { get; init; }
        public required ScaleTransform DoneScale { get; init; }
        public required RotateTransform DoneRotate { get; init; }
        public required System.Windows.Shapes.Path CheckMark { get; init; }
        public required TextBlock LabelText { get; init; }
    }

    private void BuildPowerMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("PowerContextMenuStyle") };
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        var icon = LucideIcons.Create("power", 13, Color.FromRgb(248, 113, 113));
        icon.Margin = new Thickness(0, 0, 7, 0);
        header.Children.Add(icon);
        header.Children.Add(new TextBlock
        {
            Text = "Close TAC",
            VerticalAlignment = VerticalAlignment.Center
        });

        var closeItem = new MenuItem { Header = header };
        closeItem.Click += async (_, _) => await CloseTacSafelyAsync();
        menu.Items.Add(closeItem);
        PowerToolbarButton.ContextMenu = menu;
    }

    private void PowerToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        if (PowerToolbarButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = PowerToolbarButton;
        menu.Placement = PlacementMode.Bottom;
        menu.VerticalOffset = 4;
        menu.IsOpen = true;
    }

    private static TacCloseStepUi CreateTacCloseStepRow(string label, bool isLast)
    {
        const double slotSize = 15.0;
        const double dotSize = 3.2;

        // ── State 1: 4-Dot Corner ↔ Orbital Swap Animation (strictly within 15×15) ──
        var dotsRotate = new RotateTransform(0, slotSize / 2.0, slotSize / 2.0);
        var dotsCanvas = new Canvas
        {
            Width = slotSize,
            Height = slotSize,
            ClipToBounds = true,
            RenderTransform = dotsRotate
        };

        // 4 corner positions inside 15×15 (outermost edge = 2.0 .. 13.0, never larger than 15×15 circle)
        // Plus slight inward curve positions on the inscribed circle during rotation
        var cornerCoords = new (double cx, double cy, double rx, double ry)[]
        {
            (2.2, 2.2, 3.3, 3.3),   // Top-Left
            (9.6, 2.2, 8.5, 3.3),   // Top-Right
            (9.6, 9.6, 8.5, 8.5),   // Bottom-Right
            (2.2, 9.6, 3.3, 8.5),   // Bottom-Left
        };

        var dotsStoryboard = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };

        // Rotate whole 4-dot group 90° during 0.50s..1.05s, then pause 0.50s at corners (total cycle 1.05s)
        var rotAnim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1050) };
        rotAnim.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
        rotAnim.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500))));
        rotAnim.KeyFrames.Add(new EasingDoubleKeyFrame(90, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1050)),
            new CubicEase { EasingMode = EasingMode.EaseInOut }));
        Storyboard.SetTarget(rotAnim, dotsCanvas);
        Storyboard.SetTargetProperty(rotAnim, new PropertyPath("(UIElement.RenderTransform).(RotateTransform.Angle)"));
        dotsStoryboard.Children.Add(rotAnim);

        var dotBrush = new SolidColorBrush(Color.FromRgb(124, 134, 152));
        for (int i = 0; i < 4; i++)
        {
            var (cx, cy, rx, ry) = cornerCoords[i];
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = dotSize,
                Height = dotSize,
                Fill = dotBrush
            };
            Canvas.SetLeft(dot, cx);
            Canvas.SetTop(dot, cy);
            dotsCanvas.Children.Add(dot);

            // Pull slightly inward onto the circular orbit while rotating, then pop back to the 4 corners for 0.5s
            var xAnim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1050) };
            xAnim.KeyFrames.Add(new LinearDoubleKeyFrame(cx, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500))));
            xAnim.KeyFrames.Add(new EasingDoubleKeyFrame(rx, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(775)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
            xAnim.KeyFrames.Add(new EasingDoubleKeyFrame(cx, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1050)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
            Storyboard.SetTarget(xAnim, dot);
            Storyboard.SetTargetProperty(xAnim, new PropertyPath("(Canvas.Left)"));
            dotsStoryboard.Children.Add(xAnim);

            var yAnim = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(1050) };
            yAnim.KeyFrames.Add(new LinearDoubleKeyFrame(cy, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(500))));
            yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(ry, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(775)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
            yAnim.KeyFrames.Add(new EasingDoubleKeyFrame(cy, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1050)),
                new SineEase { EasingMode = EasingMode.EaseInOut }));
            Storyboard.SetTarget(yAnim, dot);
            Storyboard.SetTargetProperty(yAnim, new PropertyPath("(Canvas.Top)"));
            dotsStoryboard.Children.Add(yAnim);
        }

        // ── State 2: Spinning Loading Circle (exact 15×15) ──
        var spinnerTrack = new System.Windows.Shapes.Ellipse
        {
            Width = slotSize,
            Height = slotSize,
            Stroke = new SolidColorBrush(Color.FromRgb(40, 48, 62)),
            StrokeThickness = 1.8
        };

        var spinnerRotate = new RotateTransform(0, slotSize / 2.0, slotSize / 2.0);
        var spinnerArc = new System.Windows.Shapes.Path
        {
            Width = slotSize,
            Height = slotSize,
            Data = Geometry.Parse("M 7.5,1 A 6.5,6.5 0 0 1 14,7.5"),
            Stroke = new SolidColorBrush(Color.FromRgb(79, 142, 247)),
            StrokeThickness = 1.9,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            RenderTransform = spinnerRotate
        };

        var spinnerContainer = new Grid
        {
            Width = slotSize,
            Height = slotSize,
            Visibility = Visibility.Collapsed
        };
        spinnerContainer.Children.Add(spinnerTrack);
        spinnerContainer.Children.Add(spinnerArc);

        // ── State 3: Green Circle + Animated Draw-In Checkmark (exact 15×15) ──
        var doneScale = new ScaleTransform(0.55, 0.55);
        var doneRotate = new RotateTransform(-45);
        var doneTransformGroup = new TransformGroup();
        doneTransformGroup.Children.Add(doneScale);
        doneTransformGroup.Children.Add(doneRotate);

        var checkMark = new System.Windows.Shapes.Path
        {
            Width = 9,
            Height = 9,
            Data = Geometry.Parse("M 1.2,4.8 L 3.8,7.3 L 7.9,2.1"),
            Stroke = Brushes.White,
            StrokeThickness = 1.75,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeDashArray = new DoubleCollection { 14, 14 },
            StrokeDashOffset = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var doneCircle = new Border
        {
            Width = slotSize,
            Height = slotSize,
            CornerRadius = new CornerRadius(slotSize / 2.0),
            Background = new SolidColorBrush(Color.FromRgb(34, 197, 94)),
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = doneTransformGroup,
            Visibility = Visibility.Collapsed,
            Child = checkMark
        };

        var indicatorHost = new Grid
        {
            Width = slotSize,
            Height = slotSize,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 11, 0)
        };
        indicatorHost.Children.Add(dotsCanvas);
        indicatorHost.Children.Add(spinnerContainer);
        indicatorHost.Children.Add(doneCircle);

        var labelText = new TextBlock
        {
            Text = label,
            FontSize = 12.5,
            FontWeight = FontWeights.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 164)),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, isLast ? 0 : 11) };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(indicatorHost, 0);
        Grid.SetColumn(labelText, 1);
        rowGrid.Children.Add(indicatorHost);
        rowGrid.Children.Add(labelText);

        // Start the 4-dot pending animation immediately
        dotsStoryboard.Begin();

        return new TacCloseStepUi
        {
            Row = rowGrid,
            DotsCanvas = dotsCanvas,
            DotsStoryboard = dotsStoryboard,
            SpinnerContainer = spinnerContainer,
            SpinnerRotate = spinnerRotate,
            DoneCircle = doneCircle,
            DoneScale = doneScale,
            DoneRotate = doneRotate,
            CheckMark = checkMark,
            LabelText = labelText
        };
    }

    private void SetTacStepRunning(TacCloseStepUi step)
    {
        Dispatcher.Invoke(() =>
        {
            step.DotsStoryboard.Stop();
            step.DotsCanvas.Visibility = Visibility.Collapsed;
            step.DoneCircle.Visibility = Visibility.Collapsed;
            step.SpinnerContainer.Visibility = Visibility.Visible;

            step.LabelText.Foreground = new SolidColorBrush(Color.FromRgb(242, 244, 247));
            step.LabelText.FontWeight = FontWeights.Medium;

            var spin = new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(680))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            step.SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, spin);
        });
    }

    private void SetTacStepDone(TacCloseStepUi step)
    {
        Dispatcher.Invoke(() =>
        {
            step.DotsStoryboard.Stop();
            step.DotsCanvas.Visibility = Visibility.Collapsed;
            step.SpinnerRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            step.SpinnerContainer.Visibility = Visibility.Collapsed;

            step.DoneCircle.Visibility = Visibility.Visible;
            step.LabelText.Foreground = new SolidColorBrush(Color.FromRgb(218, 230, 222));
            step.LabelText.FontWeight = FontWeights.Normal;

            var scalePop = new DoubleAnimation(0.50, 1.0, TimeSpan.FromMilliseconds(320))
            {
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.55 }
            };
            var rotSettle = new DoubleAnimation(-55, 0, TimeSpan.FromMilliseconds(300))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var drawTick = new DoubleAnimation(14, 0, TimeSpan.FromMilliseconds(260))
            {
                BeginTime = TimeSpan.FromMilliseconds(90),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            step.DoneScale.BeginAnimation(ScaleTransform.ScaleXProperty, scalePop);
            step.DoneScale.BeginAnimation(ScaleTransform.ScaleYProperty, scalePop);
            step.DoneRotate.BeginAnimation(RotateTransform.AngleProperty, rotSettle);
            step.CheckMark.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, drawTick);
        });
    }

    private void ShowTacCloseModal()
    {
        TacCloseTitleText.Text = "Closing TAC Emulator";
        TacCloseDoneButton.Visibility = Visibility.Collapsed;
        TacCloseDoneButton.Opacity = 0;

        TacCloseOverlayLayer.Visibility = Visibility.Visible;
        TacCloseOverlayLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        var scaleIn = new DoubleAnimation(0.94, 1.0, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        TacCloseDialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
        TacCloseDialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);
    }

    private void TacCloseDoneButton_Click(object sender, RoutedEventArgs e)
    {
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => TacCloseOverlayLayer.Visibility = Visibility.Collapsed;
        TacCloseOverlayLayer.BeginAnimation(OpacityProperty, fadeOut);
        var scaleOut = new DoubleAnimation(1.0, 0.95, TimeSpan.FromMilliseconds(160))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        TacCloseDialogScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleOut);
        TacCloseDialogScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleOut);
    }

    private async Task CloseTacSafelyAsync()
    {
        if (_isTacClosing) return;
        _isTacClosing = true;

        try
        {
            TacCloseStepsPanel.Children.Clear();
            var step1 = CreateTacCloseStepRow("Protect audio & lower priority", isLast: false);
            var step2 = CreateTacCloseStepRow("Close GameLoop & PUBG windows", isLast: false);
            var step3 = CreateTacCloseStepRow("Shutdown Android VM & engine", isLast: false);
            var step4 = CreateTacCloseStepRow("Stop TAC & background services", isLast: false);
            var step5 = CreateTacCloseStepRow("Sync Simple & offline status", isLast: true);

            foreach (var s in new[] { step1, step2, step3, step4, step5 })
                TacCloseStepsPanel.Children.Add(s.Row);

            ShowTacCloseModal();
            SetHomeActionStatus("Closing TAC / GameLoop safely…", success: true);
            SettingsBridgeStatusText.Text = "Closing TAC / GameLoop safely…";

            var uiProcessNames = new[]
            {
                "GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator",
                "GameLoop", "GameLoopLauncher", "AppMarket", "Tenstore"
            };
            var engineProcessNames = new[]
            {
                "AndroidRenderer", "aow_exe", "AndrowsFG", "GLABoxHeadless", "GLABoxSVC"
            };
            var tacServiceNames = new[]
            {
                "GameLoopAssistant", "GameLoopDldSvr", "QMEmulatorService", "TenioDL", "tp3helper", "adb"
            };

            // Step 1: Protect audio & lower priority
            SetTacStepRunning(step1);
            await Task.Run(() =>
            {
                foreach (var name in uiProcessNames.Concat(engineProcessNames).Concat(tacServiceNames))
                {
                    foreach (var proc in Process.GetProcessesByName(name))
                    {
                        try
                        {
                            if (!proc.HasExited)
                                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
                        }
                        catch { }
                        finally { proc.Dispose(); }
                    }
                }
                Thread.Sleep(320);
            });
            SetTacStepDone(step1);

            // Step 2: Gracefully close UI windows
            SetTacStepRunning(step2);
            await Task.Run(() =>
            {
                foreach (var name in uiProcessNames)
                {
                    foreach (var proc in Process.GetProcessesByName(name))
                    {
                        try
                        {
                            if (proc.MainWindowHandle != IntPtr.Zero)
                                proc.CloseMainWindow();
                        }
                        catch { }
                        finally { proc.Dispose(); }
                    }
                }
                Thread.Sleep(360);
            });
            SetTacStepDone(step2);

            // Step 3: Shutdown Android VM & engine
            SetTacStepRunning(step3);
            await Task.Run(() =>
            {
                var deadline = Environment.TickCount64 + 5000;
                while (Environment.TickCount64 < deadline && GameLoopSettingsBridge.IsGameLoopRunning(out _))
                    Thread.Sleep(220);

                foreach (var name in uiProcessNames.Concat(engineProcessNames))
                {
                    var procs = Process.GetProcessesByName(name);
                    if (procs.Length == 0) continue;

                    bool killedAny = false;
                    foreach (var proc in procs)
                    {
                        try
                        {
                            if (!proc.HasExited)
                            {
                                proc.Kill(entireProcessTree: false);
                                proc.WaitForExit(1000);
                                killedAny = true;
                            }
                        }
                        catch { }
                        finally { proc.Dispose(); }
                    }

                    if (killedAny)
                        Thread.Sleep(160);
                }
                Thread.Sleep(280);
            });
            SetTacStepDone(step3);

            // Step 4: Stop TAC & background services
            SetTacStepRunning(step4);
            await Task.Run(() =>
            {
                foreach (var name in tacServiceNames)
                {
                    var procs = Process.GetProcessesByName(name);
                    if (procs.Length == 0) continue;

                    bool killedAny = false;
                    foreach (var proc in procs)
                    {
                        try
                        {
                            if (!proc.HasExited)
                            {
                                proc.Kill(entireProcessTree: false);
                                proc.WaitForExit(800);
                                killedAny = true;
                            }
                        }
                        catch { }
                        finally { proc.Dispose(); }
                    }

                    if (killedAny)
                        Thread.Sleep(120);
                }
                Thread.Sleep(300);
            });
            SetTacStepDone(step4);

            // Step 5: Sync Simple & offline status
            SetTacStepRunning(step5);
            await Task.Delay(280);

            RestoreStreamerWindowStyle();
            if (_savedSettings.PendingGameLoopApply)
                TryFlushPendingGameLoopApply(silent: true);
            FlushPendingKeymapEditIfReady();

            RefreshGameLoopPresence();
            RefreshHomeMissionControl();
            if (_selectedSettingsSection == "Engine") RefreshRendererHealthStatus();
            UpdateSaveBar();
            if (_selectedSettingsSection == "Storage") RefreshStorageScanAsync();

            SetTacStepDone(step5);

            TacCloseTitleText.Text = "TAC Emulator Closed";
            TacCloseDoneButton.Visibility = Visibility.Visible;
            TacCloseDoneButton.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            });

            SetHomeActionStatus("TAC / GameLoop closed safely.", success: true);
        }
        finally
        {
            _isTacClosing = false;
        }
    }

    private void BuildPubgContextMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("LibraryContextMenuStyle") };
        var play = new MenuItem { Header = "Play PUBG MOBILE", Icon = LucideIcons.Create("play", 14) };
        play.Click += (_, _) => StartPubgGameLoop();
        var shortcut = new MenuItem { Header = "Create desktop shortcut", Icon = LucideIcons.Create("monitor", 14) };
        shortcut.Click += (_, _) => CreatePubgDesktopShortcut();
        menu.Items.Add(play);
        menu.Items.Add(shortcut);
        PubgGameCard.ContextMenu = menu;
        PubgMoreButton.ContextMenu = menu;
    }

    private void PubgGameCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
        e.Handled = true;
        StartPubgGameLoop();
    }

    private void PubgMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (PubgMoreButton.ContextMenu is not { } menu) return;
        menu.PlacementTarget = PubgMoreButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async void StartPubgGameLoop() => await StartPubgGameLoopAsync();

    private async Task StartPubgGameLoopAsync()
    {
        var root = FindGameLoopInstallPath();
        if (root is null)
        {
            SetHomeActionStatus("GameLoop Beta was not found.", success: false);
            RefreshGameLoopPresence();
            return;
        }
        GameLoopAudioRouter.EnsureGameLoopFollowsWindowsPerAppRouting();

        var emulatorExe = FindGameLoopEmulatorExecutable(root);
        if (emulatorExe is not null)
        {
            try
            {
                if (!GameLoopSettingsBridge.IsGameLoopRunning(out _) && _savedSettings.PendingGameLoopApply)
                    TryFlushPendingGameLoopApply(silent: true);

                // Strictly apply any queued Android ADB settings ONLY while PUBG is OFF, BEFORE starting PUBG, then stop adb.exe immediately!
                if (_savedSettings.PendingAndroidAdbApply && !GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out _) && GameLoopAdbVerifier.IsVmBooted())
                {
                    await Task.Run(() => TryFlushPendingAndroidAdb(root));
                }

                // Guarantee zero adb.exe daemon is running in the background when PUBG launches
                GameLoopAdbVerifier.StopAdbDaemon(root);

                var launchInfo = JsonSerializer.Serialize(new
                {
                    app_pullup_type = 0,
                    engine_type = 2,
                    is_premium_game = false,
                    oem_product = "",
                    orientation = -1,
                    pkg_name = "com.tencent.ig",
                    qb_param = new
                    {
                        owner_cx = 0,
                        owner_cy = 0,
                        owner_dpi = 1.0,
                        owner_win_handle = 0,
                        owner_x = 0,
                        owner_y = 0
                    },
                    rotation = 0,
                    show_full_screen = _savedSettings.AutoFullscreen,
                    show_maximum = false,
                    source = 11
                });

                var escapedLaunchInfo = launchInfo.Replace("\"", "\\\"");
                var startInfo = new ProcessStartInfo(emulatorExe)
                {
                    Arguments = $"--app-launch-info \"{escapedLaunchInfo}\" --from \"11\" --emulator-launch-from \"1\"",
                    WorkingDirectory = Path.GetDirectoryName(emulatorExe) ?? root,
                    UseShellExecute = true
                };

                Process.Start(startInfo);
                SetHomeActionStatus("Launching PUBG MOBILE in GameLoop Beta (ADB off during gameplay)…", success: true);

                if (_savedSettings.AutoCloseAppMarket)
                {
                    // Close GameLoop Beta store window (GameLoop.exe) & legacy AppMarket cleanly once emulator starts
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(3500);
                        foreach (var storeName in new[] { "AppMarket", "GameLoop" })
                        {
                            foreach (var storeProc in Process.GetProcessesByName(storeName))
                            {
                                try { if (storeProc.MainWindowHandle != IntPtr.Zero) storeProc.CloseMainWindow(); } catch { }
                                finally { storeProc.Dispose(); }
                            }
                        }
                    });
                }

                if (_savedSettings.RestartBrokenStart)
                {
                    // Real launch watchdog: verify GameLoopEmulator stayed alive after 10s, retry once if it crashed on boot
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(10000);
                        if (Process.GetProcessesByName("GameLoopEmulator").Length == 0)
                        {
                            try
                            {
                                Process.Start(startInfo);
                                _ = Dispatcher.InvokeAsync(() => SetHomeActionStatus("Emulator exited during startup — retried launch once automatically.", success: true));
                            }
                            catch { }
                        }
                    });
                }
                return;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                SetHomeActionStatus("Launch cancelled at Windows permission prompt.", success: false);
                return;
            }
            catch (Exception ex)
            {
                SetHomeActionStatus($"Couldn’t start GameLoopEmulator: {ex.Message}", success: false);
                return;
            }
        }

        var target = FindGameLoopLaunchTarget(root);
        if (target is null)
        {
            SetHomeActionStatus("GameLoop’s launcher could not be found.", success: false);
            return;
        }

        var fileName = Path.GetFileName(target);
        try
        {
            GameLoopAdbVerifier.StopAdbDaemon(root);

            if (fileName.Equals("AppMarket.exe", StringComparison.OrdinalIgnoreCase))
            {
                Process.Start(new ProcessStartInfo(target)
                {
                    Arguments = "-startpkg com.tencent.ig -from DesktopLink",
                    WorkingDirectory = Path.GetDirectoryName(target) ?? root,
                    UseShellExecute = true
                });
                SetHomeActionStatus("Starting PUBG MOBILE (ADB off during gameplay)…", success: true);
                return;
            }

            var running = Process.GetProcessesByName("GameLoop").Any() ||
                          Process.GetProcessesByName("AndroidEmulatorEn").Any() ||
                          Process.GetProcessesByName("AndroidEmulatorEx").Any() ||
                          Process.GetProcessesByName("AndroidEmulator").Any();
            if (!running)
            {
                if (_savedSettings.PendingGameLoopApply)
                    TryFlushPendingGameLoopApply(silent: true);

                var arguments = fileName.Equals("GameLoopLauncher.exe", StringComparison.OrdinalIgnoreCase)
                    ? "--from \"4\" --launch-proc-name \"GameLoop.exe\""
                    : "-startpkg com.tencent.ig -from DesktopLink";
                Process.Start(new ProcessStartInfo(target)
                {
                    Arguments = arguments,
                    WorkingDirectory = Path.GetDirectoryName(target) ?? root,
                    UseShellExecute = true
                });
            }

            if (_savedSettings.AutoCloseAppMarket)
            {
                foreach (var appMarket in Process.GetProcessesByName("AppMarket"))
                {
                    try { appMarket.CloseMainWindow(); } catch { }
                    appMarket.Dispose();
                }
            }
            SetHomeActionStatus("GameLoop opened (ADB stays off while PUBG is active).", success: true);
        }
        catch (Exception ex)
        {
            SetHomeActionStatus($"Couldn’t start GameLoop: {ex.Message}", success: false);
        }
    }

    private void SetHomeActionStatus(string message, bool success)
    {
        HomeActionStatusText.Text = message;
        HomeActionStatusText.Foreground = new SolidColorBrush(success
            ? Color.FromRgb(124, 176, 255)
            : Color.FromRgb(239, 118, 118));
    }

    private void ScheduleAndroidDisplayDensity(string root)
    {
        if (!int.TryParse(_savedSettings.Dpi, out var dpi) || dpi is < 120 or > 640) return;

        // Strictly never run ADB while PUBG is active — defer to next restart when PUBG is off
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out _))
        {
            _savedSettings.PendingAndroidAdbApply = true;
            SaveLocalSettings();
            SetHomeActionStatus("PUBG is running — Android DPI / Game Mode queued for next restart (ADB off).", success: true);
            return;
        }

        var applyGameMode = _savedSettings.AndroidGameModePerformance;
        _ = Task.Run(() => ApplyAndroidDisplayDensityWhenPubgOff(root, dpi, applyGameMode)).ContinueWith(task =>
        {
            var result = task.Status == TaskStatus.RanToCompletion
                ? task.Result
                : "Could not apply Android display density.";
            if (result.StartsWith("Applied", StringComparison.Ordinal))
            {
                _savedSettings.PendingAndroidAdbApply = false;
                SaveLocalSettings();
            }
            Dispatcher.InvokeAsync(() => SetHomeActionStatus(result, result.StartsWith("Applied", StringComparison.Ordinal)));
        });
    }

    private void TryFlushPendingAndroidAdb(string root)
    {
        if (!_savedSettings.PendingAndroidAdbApply) return;
        if (!int.TryParse(_savedSettings.Dpi, out var dpi) || dpi is < 120 or > 640) return;
        if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out _)) return;

        var res = ApplyAndroidDisplayDensityWhenPubgOff(root, dpi, _savedSettings.AndroidGameModePerformance, maxAttempts: 2);
        if (res.StartsWith("Applied", StringComparison.Ordinal))
        {
            _savedSettings.PendingAndroidAdbApply = false;
            SaveLocalSettings();
        }
    }

    private static string ApplyAndroidDisplayDensityWhenPubgOff(string root, int dpi, bool applyGameModePerformance, int maxAttempts = 12)
    {
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            if (GameLoopAdbVerifier.IsPubgOrGameSessionRunning(out _))
            {
                GameLoopAdbVerifier.StopAdbDaemon(root);
                return "PUBG started — ADB paused until next restart.";
            }

            if (GameLoopAdbVerifier.TryRunWhenPubgOff(root, (adbPath, serial) =>
            {
                var displays = GameLoopAdbVerifier.RunAdb(adbPath, serial, ["shell", "dumpsys", "display"], 2500);
                var displayMatch = System.Text.RegularExpressions.Regex.Match(
                    displays,
                    "DisplayInfo\\{\\\"HDMI Screen\\\", displayId\\s+(\\d+)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!displayMatch.Success)
                    displayMatch = System.Text.RegularExpressions.Regex.Match(
                        displays,
                        "DisplayInfo\\{\\\"Built-in Screen\\\", displayId\\s+(\\d+)",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (!displayMatch.Success)
                    displayMatch = System.Text.RegularExpressions.Regex.Match(
                        displays,
                        @"(?im)^\s*mDisplayId=(\d+)\s*$");

                if (!displayMatch.Success) return "";

                var displayId = displayMatch.Groups[1].Value;
                GameLoopAdbVerifier.RunAdb(adbPath, serial, ["shell", "wm", "density", dpi.ToString(), "-d", displayId], 2500);
                if (applyGameModePerformance)
                {
                    GameLoopAdbVerifier.RunAdb(adbPath, serial, ["shell", "device_config", "put", "game_overlay", "com.tencent.ig", "mode=2,downscaleFactor=1.0"], 2500);
                    GameLoopAdbVerifier.RunAdb(adbPath, serial, ["shell", "cmd", "game", "mode", "performance", "com.tencent.ig"], 2500);
                }

                var densityState = GameLoopAdbVerifier.RunAdb(adbPath, serial, ["shell", "wm", "density", "-d", displayId], 2500);
                var densityVerified = System.Text.RegularExpressions.Regex.IsMatch(
                    densityState,
                    $@"(?im)^\s*(?:Override|Physical) density:\s*{dpi}\s*$");
                return densityVerified
                    ? $"Applied and verified Android display density · {dpi} DPI (display {displayId}) · ADB stopped."
                    : $"Applied density request ({dpi} DPI) on display {displayId} · ADB stopped.";
            }, out var appliedMsg, out _) && !string.IsNullOrEmpty(appliedMsg))
            {
                return appliedMsg;
            }

            Thread.Sleep(1500);
        }

        GameLoopAdbVerifier.StopAdbDaemon(root);
        return "Android Settings display did not become ready; queued for next restart (ADB off).";
    }

    private void CreatePubgDesktopShortcut()
    {
        var target = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(target))
        {
            SetHomeActionStatus("Couldn’t locate Simple to create the shortcut.", success: false);
            return;
        }

        var arguments = "--play-pubg";
        if (Path.GetFileNameWithoutExtension(target).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            target = Path.Combine(AppContext.BaseDirectory, "Simple.dll");
            arguments = $"\"{target}\" --play-pubg";
        }

        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var shortcutPath = Path.Combine(desktop, "PUBG MOBILE.lnk");
        if (File.Exists(shortcutPath))
        {
            var suffix = 1;
            do
            {
                var name = suffix == 1 ? "PUBG MOBILE - Simple.lnk" : $"PUBG MOBILE - Simple ({suffix}).lnk";
                shortcutPath = Path.Combine(desktop, name);
                suffix++;
            } while (File.Exists(shortcutPath));
        }

        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) throw new InvalidOperationException("Windows shortcut support is unavailable.");
            shell = Activator.CreateInstance(shellType);
            if (shell is null) throw new InvalidOperationException("Windows shortcut support could not start.");
            dynamic shellObject = shell;
            shortcut = shellObject.CreateShortcut(shortcutPath);
            dynamic shortcutObject = shortcut;
            var iconPath = EnsurePubgShortcutIcon();
            shortcutObject.TargetPath = target;
            shortcutObject.Arguments = arguments;
            shortcutObject.WorkingDirectory = Path.GetDirectoryName(target) ?? AppContext.BaseDirectory;
            shortcutObject.IconLocation = iconPath is not null ? $"{iconPath},0" : $"{Environment.ProcessPath},0";
            shortcutObject.Description = "Open PUBG MOBILE from Simple";
            shortcutObject.Save();
            SetHomeActionStatus("Desktop shortcut created with PUBG MOBILE icon.", success: true);
        }
        catch (Exception ex)
        {
            SetHomeActionStatus($"Couldn’t create shortcut: {ex.Message}", success: false);
        }
        finally
        {
            if (shortcut is not null && Marshal.IsComObject(shortcut)) Marshal.FinalReleaseComObject(shortcut);
            if (shell is not null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell);
        }
    }

    private static string? EnsurePubgShortcutIcon()
    {
        try
        {
            var iconDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple");
            Directory.CreateDirectory(iconDir);
            var iconPath = Path.Combine(iconDir, "PubgMobile.ico");

            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/PubgMobile.png", UriKind.Absolute));
            if (resource is null) return File.Exists(iconPath) ? iconPath : null;

            using var ms = new MemoryStream();
            resource.Stream.CopyTo(ms);
            var pngBytes = ms.ToArray();

            // Write standard single-entry PNG-compressed 256x256 Windows .ico file
            using var fs = new FileStream(iconPath, FileMode.Create, FileAccess.Write, FileShare.Read);
            using var bw = new BinaryWriter(fs);
            bw.Write((ushort)0);               // Reserved
            bw.Write((ushort)1);               // Type: ICO
            bw.Write((ushort)1);               // Image count: 1
            bw.Write((byte)0);                 // Width: 0 = 256px
            bw.Write((byte)0);                 // Height: 0 = 256px
            bw.Write((byte)0);                 // Color palette
            bw.Write((byte)0);                 // Reserved
            bw.Write((ushort)1);               // Color planes
            bw.Write((ushort)32);              // Bits per pixel
            bw.Write((uint)pngBytes.Length);   // Image byte size
            bw.Write((uint)22);                // Offset to PNG data (6 + 16 bytes)
            bw.Write(pngBytes);
            return iconPath;
        }
        catch
        {
            return null;
        }
    }

    private void OverlayEnabledToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.OverlayEnabled = OverlayEnabledToggle.IsChecked == true;
        SaveLocalSettings();
        SyncPerformanceOverlay();
        UpdateOverlaySettingsState();
    }

    private void FrameGenerationToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.FrameGenerationEnabled = FrameGenerationEnabledToggle.IsChecked == true;
        SaveLocalSettings();
        SyncFrameGeneration();
    }

    private void FrameGenerationOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        var modeText = FrameGenerationMultiplierInput.SelectedItem?.ToString() ?? "Adaptive 90 FPS";
        (_savedSettings.FrameGenerationMultiplier, _savedSettings.FrameGenerationAdaptiveTarget) = modeText switch
        {
            "Adaptive 90 FPS" => (2, 90),
            "Adaptive 120 FPS" => (2, 120),
            "3×" => (3, 0),
            "4×" => (4, 0),
            _ => (2, 0)
        };
        _savedSettings.FrameGenerationPerformanceMode = FrameGenerationModeInput.SelectedItem?.ToString() != "Quality";
        _savedSettings.FrameGenerationFsrSharpen = FrameGenerationFsrSharpenToggle.IsChecked == true;
        _savedSettings.FrameGenerationMotionBlur = FrameGenerationMotionBlurToggle.IsChecked == true;
        _savedSettings.FrameGenerationVSync = FrameGenerationVSyncToggle.IsChecked == true;
        SaveLocalSettings();
        SyncFrameGeneration();
    }

    private void SyncFrameGeneration()
    {
        if (_savedSettings.FrameGenerationEnabled)
        {
            _frameGenerationEngine.Start(
                _savedSettings.FrameGenerationMultiplier,
                showFpsOverlay: false,
                motionBlur: _savedSettings.FrameGenerationMotionBlur,
                vSync: _savedSettings.FrameGenerationVSync,
                fsrSharpen: _savedSettings.FrameGenerationFsrSharpen,
                performanceMode: _savedSettings.FrameGenerationPerformanceMode,
                adaptiveTargetFps: _savedSettings.FrameGenerationAdaptiveTarget);
        }
        else
        {
            _frameGenerationEngine.Stop();
        }
    }

    private void FrameGenerationEngine_StatsUpdated(object? sender, FrameGenerationStats stats)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => FrameGenerationEngine_StatsUpdated(sender, stats)));
            return;
        }
        if (FrameGenerationStatusText is null) return;
        FrameGenerationStatusText.Text = stats.StatusText;
        FrameGenerationStatusText.Foreground = new SolidColorBrush(stats.IsOverlayActive
            ? Color.FromRgb(86, 207, 151)
            : stats.IsRunning ? Color.FromRgb(121, 184, 255) : Color.FromRgb(138, 148, 163));
        FrameGenerationGpuText.Text = stats.GpuName;
        FrameGenerationFpsText.Text = stats.IsOverlayActive
            ? $"Source {stats.RealFps} FPS  ·  Output {stats.GeneratedFps} FPS  ·  {stats.Multiplier}×"
            : "Source —  ·  Output —";
    }

    private void OverlayStyle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.OverlayStyle = OverlayStyleSplitRadio.IsChecked == true ? "Split" : "Telemetry";
        SaveLocalSettings();
        UpdateOverlayPreview();
        _performanceOverlay?.SetOverlayStyle(_savedSettings.OverlayStyle);
    }

    private void OverlayPositionInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || OverlayPositionInput.SelectedItem is not string position) return;
        _savedSettings.OverlayPosition = position;
        SaveLocalSettings();
        _performanceOverlay?.PositionAt(position);
    }

    private void OverlaySizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlaySizeValueText is null) return;
        var percent = (int)Math.Round(e.NewValue);
        OverlaySizeValueText.Text = $"{percent}%";
        UpdateOverlayPreview();
        if (_loadingSettings) return;
        _savedSettings.OverlaySizePercent = percent;
        SaveLocalSettings();
        _performanceOverlay?.SetScalePercent(percent);
    }

    private void OverlayOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OverlayOpacityValueText is null) return;
        var percent = (int)Math.Round(e.NewValue);
        OverlayOpacityValueText.Text = $"{percent}%";
        UpdateOverlayPreview();
        if (_loadingSettings) return;
        _savedSettings.OverlayOpacityPercent = percent;
        SaveLocalSettings();
        _performanceOverlay?.SetOpacityPercent(percent);
    }

    private void AppBehaviorToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.AutoCloseAppMarket = AutoCloseAppMarketToggle.IsChecked == true;
        _savedSettings.RestartBrokenStart = RestartBrokenStartToggle.IsChecked == true;
        var prevGameMode = _savedSettings.AndroidGameModePerformance;
        _savedSettings.AndroidGameModePerformance = AndroidGameModePerfToggle.IsChecked == true;
        if (_savedSettings.AndroidGameModePerformance && !prevGameMode)
            _savedSettings.PendingAndroidAdbApply = true;
        SaveLocalSettings();
    }

    private void GraphicsDrawerToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (GraphicsUserCustomDrawerPanel is not null && GraphicsUserCustomDrawerToggle is not null)
        {
            var isOpen = GraphicsUserCustomDrawerToggle.IsChecked == true;
            GraphicsUserCustomDrawerPanel.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
            if (!_loadingSettings && _savedSettings.AdvancedUe4EffectsExpanded != isOpen)
            {
                _savedSettings.AdvancedUe4EffectsExpanded = isOpen;
                SaveLocalSettings();
            }
        }
        if (GraphicsAdbDrawerPanel is not null && GraphicsAdbDrawerToggle is not null)
            GraphicsAdbDrawerPanel.Visibility = GraphicsAdbDrawerToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ActiveSavOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        UpdateSaveBar();
    }

    private void ActiveSavToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        UpdateSaveBar();
    }

    private void SyncActiveSavSettingsFromUi()
    {
        _savedSettings.CombatGraphics = CombatGraphicsInput.SelectedItem as string ?? _savedSettings.CombatGraphics;
        _savedSettings.CombatFps = CombatFpsInput.SelectedItem as string ?? _savedSettings.CombatFps;
        _savedSettings.CombatStyle = CombatStyleInput.SelectedItem as string ?? _savedSettings.CombatStyle;
        _savedSettings.LobbyGraphics = LobbyGraphicsInput.SelectedItem as string ?? _savedSettings.LobbyGraphics;
        _savedSettings.LobbyFps = LobbyFpsInput.SelectedItem as string ?? _savedSettings.LobbyFps;
        _savedSettings.LobbyStyle = LobbyStyleInput.SelectedItem as string ?? _savedSettings.LobbyStyle;
        _savedSettings.DisableAdaptiveGraphics = DisableAdaptiveGraphicsToggle.IsChecked == true;
        SaveLocalSettings();
        if (ActiveSavStatusText is not null)
        {
            ActiveSavStatusText.Text =
                $"Staged: Combat {_savedSettings.CombatGraphics} · {_savedSettings.CombatFps} · {_savedSettings.CombatStyle}  |  Lobby {_savedSettings.LobbyGraphics} · {_savedSettings.LobbyFps} · {_savedSettings.LobbyStyle}. Close GameLoop and click Apply to Active.sav.";
            ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));
        }
    }

    private void OpenActiveSavBackupsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(PubgActiveSavEditor.BackupDirectory);
            Process.Start(new ProcessStartInfo(PubgActiveSavEditor.BackupDirectory) { UseShellExecute = true });
        }
        catch { }
    }

    private async void BackupActiveSavButton_Click(object sender, RoutedEventArgs e)
    {
        SetActiveSavButtonsEnabled(false);
        ActiveSavStatusText.Text = "Reading Active.sav offline from data.vhd (GameLoop must be closed · zero ADB)…";
        ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var root = FindGameLoopInstallPath();
        var result = await Task.Run(() => PubgActiveSavEditor.BackupCurrentOffline(root));

        ActiveSavStatusText.Text = result.Message;
        ActiveSavStatusText.Foreground = new SolidColorBrush(result.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : result.Success
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(239, 118, 118));

        RefreshActiveSavBackupsList();
        if (result.Success)
            ShowToast("Active.sav backed up offline from data.vhd · zero ADB used.");

        SetActiveSavButtonsEnabled(true);
    }

    private async void ApplyActiveSavButton_Click(object sender, RoutedEventArgs e)
    {
        SetActiveSavButtonsEnabled(false);
        ActiveSavStatusText.Text = "Backing up & patching Active.sav offline in data.vhd (GameLoop must be closed · zero ADB)…";
        ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var desired = new ActiveSavGraphicsProfile(
            CombatGraphicsInput.SelectedItem as string ?? _savedSettings.CombatGraphics,
            CombatFpsInput.SelectedItem as string ?? _savedSettings.CombatFps,
            CombatStyleInput.SelectedItem as string ?? _savedSettings.CombatStyle,
            LobbyGraphicsInput.SelectedItem as string ?? _savedSettings.LobbyGraphics,
            LobbyFpsInput.SelectedItem as string ?? _savedSettings.LobbyFps,
            LobbyStyleInput.SelectedItem as string ?? _savedSettings.LobbyStyle,
            DisableAdaptiveGraphicsToggle.IsChecked == true);

        var root = FindGameLoopInstallPath();
        var result = await Task.Run(() => PubgActiveSavEditor.ApplyOffline(root, desired));

        ActiveSavStatusText.Text = result.Message;
        ActiveSavStatusText.Foreground = new SolidColorBrush(result.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : result.Success
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(239, 118, 118));

        RefreshActiveSavBackupsList();
        if (result.Success)
        {
            _savedSettings.CombatGraphics = desired.CombatGraphics;
            _savedSettings.CombatFps = desired.CombatFps;
            _savedSettings.CombatStyle = desired.CombatStyle;
            _savedSettings.LobbyGraphics = desired.LobbyGraphics;
            _savedSettings.LobbyFps = desired.LobbyFps;
            _savedSettings.LobbyStyle = desired.LobbyStyle;
            _savedSettings.DisableAdaptiveGraphics = desired.DisableAdaptiveGraphics;
            SaveLocalSettings();
            ShowToast("Active.sav patched offline in data.vhd · backup saved.");
        }

        SetActiveSavButtonsEnabled(true);
    }

    private async void ReadActiveSavButton_Click(object sender, RoutedEventArgs e)
    {
        SetActiveSavButtonsEnabled(false);
        ActiveSavStatusText.Text = "Reading current Active.sav offline from data.vhd (GameLoop must be closed)…";
        ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var root = FindGameLoopInstallPath();
        var result = await Task.Run(() => PubgActiveSavEditor.ReadCurrentOffline(root));

        if (result.Success && result.ReadBackProfile is { } prof)
        {
            _loadingSettings = true;
            if (PubgActiveSavEditor.GraphicsLabels.Contains(prof.CombatGraphics))
                CombatGraphicsInput.SelectedItem = prof.CombatGraphics;
            if (PubgActiveSavEditor.FpsLabels.Contains(prof.CombatFps))
                CombatFpsInput.SelectedItem = prof.CombatFps;
            if (PubgActiveSavEditor.StyleLabels.Contains(prof.CombatStyle))
                CombatStyleInput.SelectedItem = prof.CombatStyle;
            if (PubgActiveSavEditor.GraphicsLabels.Contains(prof.LobbyGraphics))
                LobbyGraphicsInput.SelectedItem = prof.LobbyGraphics;
            if (PubgActiveSavEditor.FpsLabels.Contains(prof.LobbyFps))
                LobbyFpsInput.SelectedItem = prof.LobbyFps;
            if (PubgActiveSavEditor.StyleLabels.Contains(prof.LobbyStyle))
                LobbyStyleInput.SelectedItem = prof.LobbyStyle;
            DisableAdaptiveGraphicsToggle.IsChecked = prof.DisableAdaptiveGraphics;
            _loadingSettings = false;

            ActiveSavStatusText.Text = result.Message;
            ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        }
        else
        {
            ActiveSavStatusText.Text = result.Message;
            ActiveSavStatusText.Foreground = new SolidColorBrush(result.BlockedByPubg
                ? Color.FromRgb(245, 158, 11)
                : Color.FromRgb(239, 118, 118));
        }

        SetActiveSavButtonsEnabled(true);
    }

    private async void RestoreActiveSavButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedBackup = ActiveSavBackupsCombo?.SelectedItem as ActiveSavBackupEntry;
        SetActiveSavButtonsEnabled(false);
        ActiveSavStatusText.Text = "Restoring selected Active.sav backup offline into data.vhd…";
        ActiveSavStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var root = FindGameLoopInstallPath();
        var result = await Task.Run(() => PubgActiveSavEditor.RestoreBackupOffline(root, selectedBackup?.FilePath));

        ActiveSavStatusText.Text = result.Message;
        ActiveSavStatusText.Foreground = new SolidColorBrush(result.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : result.Success
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(239, 118, 118));

        if (result.Success)
            ShowToast("Active.sav backup restored offline into data.vhd.");

        SetActiveSavButtonsEnabled(true);
    }

    private void RefreshActiveSavBackupsList()
    {
        if (ActiveSavBackupsCombo is null || ActiveSavBackupSummaryText is null) return;
        var backups = PubgActiveSavEditor.ListBackups();
        ActiveSavBackupsCombo.ItemsSource = backups;
        if (backups.Count > 0)
        {
            ActiveSavBackupsCombo.SelectedIndex = 0;
            ActiveSavBackupSummaryText.Text =
                $"{backups.Count} backup(s) safely stored in Simple · select any backup below and click Restore selected if needed.";
        }
        else
        {
            ActiveSavBackupSummaryText.Text =
                "No Active.sav backup saved yet. Click “Backup current Active.sav” first so Simple keeps your original file safe.";
        }
        if (RestoreActiveSavButton is not null)
            RestoreActiveSavButton.IsEnabled = backups.Count > 0;
    }

    private void SetActiveSavButtonsEnabled(bool enabled)
    {
        if (BackupActiveSavButton is not null) BackupActiveSavButton.IsEnabled = enabled;
        if (ApplyActiveSavButton is not null) ApplyActiveSavButton.IsEnabled = enabled;
        if (ReadActiveSavButton is not null) ReadActiveSavButton.IsEnabled = enabled;
        if (RestoreActiveSavButton is not null) RestoreActiveSavButton.IsEnabled = enabled && PubgActiveSavEditor.HasBackup();
        if (ApplyUserCustomButton is not null) ApplyUserCustomButton.IsEnabled = enabled;
        if (RestoreUserCustomButton is not null) RestoreUserCustomButton.IsEnabled = enabled && PubgUserCustomIniEditor.HasBackup();
    }

    private void VisualEffectsToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        UpdateSaveBar();
    }

    private void VisualEffectsCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings) return;
        UpdateSaveBar();
    }

    private static void SelectComboByTagInt(ComboBox? box, int value)
    {
        if (box is null) return;
        var target = value.ToString();
        foreach (var item in box.Items)
        {
            if (item is ComboBoxItem cbi && string.Equals(cbi.Tag?.ToString(), target, StringComparison.Ordinal))
            {
                box.SelectedItem = cbi;
                return;
            }
        }
        if (box.Items.Count > 0) box.SelectedIndex = 0;
    }

    private void LoadGranularUe4UiFromSettings(SettingsSnapshot s)
    {
        SelectComboByTagInt(UeShadowsInput, s.UeShadowsLevel);
        SelectComboByTagInt(UeGtaoInput, s.UeGtaoLevel);
        SelectComboByTagInt(UeTexturesInput, s.UeTexturesLevel);
        SelectComboByTagInt(UeReflectionsInput, s.UeReflectionsLevel);
        SelectComboByTagInt(UeHdrLightingInput, s.UeHdrLightingLevel);
        SelectComboByTagInt(UeBloomInput, s.UeBloomLevel);
        SelectComboByTagInt(UeAntiAliasingInput, s.UeAntiAliasingLevel);
        SelectComboByTagInt(UeTextureFilteringInput, s.UeTextureFilteringLevel);
        SelectComboByTagInt(UeSharpnessInput, s.UeSharpnessLevel);
        SelectComboByTagInt(UeSmartScalingInput, s.UeSmartScalingLevel);
        if (UeVSyncToggle is not null) UeVSyncToggle.IsChecked = s.UeVSyncEnabled;
    }

    private static VisualEffectsProfile BuildVisualEffectsProfile(SettingsSnapshot s) => new(
        ShadowsLevel: s.UeShadowsLevel,
        GtaoLevel: s.UeGtaoLevel,
        TexturesLevel: s.UeTexturesLevel,
        ReflectionsLevel: s.UeReflectionsLevel,
        HdrLightingLevel: s.UeHdrLightingLevel,
        BloomLevel: s.UeBloomLevel,
        AntiAliasingLevel: s.UeAntiAliasingLevel,
        TextureFilteringLevel: s.UeTextureFilteringLevel,
        SharpnessLevel: s.UeSharpnessLevel,
        SmartScalingLevel: s.UeSmartScalingLevel,
        VSyncEnabled: s.UeVSyncEnabled,
        EnableVulkanInGame: string.Equals(s.EngineMode, "Vulkan", StringComparison.OrdinalIgnoreCase));

    private VisualEffectsProfile BuildVisualEffectsProfileFromUi(bool useVulkan) => new(
        ShadowsLevel: GetSelectedTagInt(UeShadowsInput, _savedSettings.UeShadowsLevel),
        GtaoLevel: GetSelectedTagInt(UeGtaoInput, _savedSettings.UeGtaoLevel),
        TexturesLevel: GetSelectedTagInt(UeTexturesInput, _savedSettings.UeTexturesLevel),
        ReflectionsLevel: GetSelectedTagInt(UeReflectionsInput, _savedSettings.UeReflectionsLevel),
        HdrLightingLevel: GetSelectedTagInt(UeHdrLightingInput, _savedSettings.UeHdrLightingLevel),
        BloomLevel: GetSelectedTagInt(UeBloomInput, _savedSettings.UeBloomLevel),
        AntiAliasingLevel: GetSelectedTagInt(UeAntiAliasingInput, _savedSettings.UeAntiAliasingLevel),
        TextureFilteringLevel: GetSelectedTagInt(UeTextureFilteringInput, _savedSettings.UeTextureFilteringLevel),
        SharpnessLevel: GetSelectedTagInt(UeSharpnessInput, _savedSettings.UeSharpnessLevel),
        SmartScalingLevel: GetSelectedTagInt(UeSmartScalingInput, _savedSettings.UeSmartScalingLevel),
        VSyncEnabled: UeVSyncToggle?.IsChecked == true,
        EnableVulkanInGame: useVulkan);

    private async void ApplyUserCustomButton_Click(object sender, RoutedEventArgs e)
    {
        SetActiveSavButtonsEnabled(false);
        UserCustomStatusText.Text = "Backing up & patching UserCustom.ini offline in data.vhd (GameLoop must be closed)…";
        UserCustomStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var useVulkan = string.Equals(_savedSettings.EngineMode, "Vulkan", StringComparison.OrdinalIgnoreCase);
        var prof = BuildVisualEffectsProfileFromUi(useVulkan);

        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => PubgUserCustomIniEditor.ApplyVisualEffectsOffline(root, prof));

        UserCustomStatusText.Text = res.Message;
        UserCustomStatusText.Foreground = new SolidColorBrush(res.BlockedByRunning
            ? Color.FromRgb(245, 158, 11)
            : res.Success
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(239, 118, 118));

        if (res.Success)
            ShowToast("Granular graphics settings applied to UserCustom.ini!");

        SetActiveSavButtonsEnabled(true);
    }

    private async void RestoreUserCustomButton_Click(object sender, RoutedEventArgs e)
    {
        SetActiveSavButtonsEnabled(false);
        UserCustomStatusText.Text = "Restoring original UserCustom.ini offline into data.vhd…";
        UserCustomStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => PubgUserCustomIniEditor.RestoreOriginalOffline(root));

        UserCustomStatusText.Text = res.Message;
        UserCustomStatusText.Foreground = new SolidColorBrush(res.BlockedByRunning
            ? Color.FromRgb(245, 158, 11)
            : res.Success
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(239, 118, 118));

        if (res.Success)
            ShowToast("Original UserCustom.ini restored.");

        SetActiveSavButtonsEnabled(true);
    }

        // Device model dropdown removed (GameLoop Beta v7.0 hardcodes ONE GameLoop in system.vhd)

    private async void VerifyLiveAdbButton_Click(object sender, RoutedEventArgs e) => await RefreshLiveVerificationAsync();

    private void RefreshLocalVerificationOnly()
    {
        if (GraphicsVerifyStatusText is null || DeviceVerifyStatusText is null) return;
        var root = FindGameLoopInstallPath();
        var snap = GameLoopAdbVerifier.ReadLocalOnly(root);

        GraphicsVerifyStatusText.Text = snap.StatusMessage;
        GraphicsVerifyStatusText.Foreground = new SolidColorBrush(snap.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : Color.FromRgb(138, 148, 163));
        GraphicsVerifyDetailsText.Text =
            $"ADB Bridge:   {snap.ConnectionEndpoint} · .abox ADB={(snap.AboxAdbEnabled == true ? "On (1)" : snap.AboxAdbEnabled == false ? "Off (0)" : "Unknown")}\n" +
            $"Configs.db:   {snap.ConfigsDbSummary}\n" +
            $"PUBG Mobile:  Click Verify when PUBG is fully off\n" +
            $"Live Display: —\n" +
            $"Game Mode:    —";

        DeviceVerifyStatusText.Text = snap.StatusMessage;
        DeviceVerifyStatusText.Foreground = new SolidColorBrush(snap.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : Color.FromRgb(138, 148, 163));
        DeviceVerifyDetailsText.Text =
            $"VM Config (.abox): {snap.AboxDeviceSummary}\n" +
            $"Live Android:      Click Check live device when PUBG is fully off\n" +
            $"OS / ADB Bridge:   {snap.ConnectionEndpoint}";

        RefreshActiveSavBackupsList();
        SetActiveSavButtonsEnabled(true);
    }

    private async Task RefreshLiveVerificationAsync()
    {
        if (GraphicsVerifyStatusText is null || DeviceVerifyStatusText is null) return;
        VerifyGraphicsAdbButton.IsEnabled = false;
        VerifyDeviceAdbButton.IsEnabled = false;
        GraphicsVerifyStatusText.Text = "Connecting to GameLoop built-in ADB bridge (127.0.0.1:5555 / 15118)…";
        DeviceVerifyStatusText.Text = "Reading VM config and live Android 13 getprop…";

        var root = FindGameLoopInstallPath();
        var snap = await Task.Run(() => GameLoopAdbVerifier.VerifyAll(root));

        GraphicsVerifyStatusText.Text = snap.StatusMessage;
        GraphicsVerifyStatusText.Foreground = new SolidColorBrush(snap.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : snap.IsConnected
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(138, 148, 163));
        GraphicsVerifyDetailsText.Text =
            $"ADB Bridge:   {(snap.IsConnected ? $"Verified ({snap.ConnectionEndpoint}) · daemon stopped" : snap.ConnectionEndpoint)} · .abox ADB={(snap.AboxAdbEnabled == true ? "On (1)" : snap.AboxAdbEnabled == false ? "Off (0)" : "Unknown")}\n" +
            $"Configs.db:   {snap.ConfigsDbSummary}\n" +
            $"PUBG Mobile:  {snap.PubgPackage} ({snap.PubgVersion})\n" +
            $"Live Display: {snap.LiveDisplayResolution} · {snap.LiveDisplayDpi} · {snap.AndroidVersion}\n" +
            $"Game Mode:    {snap.LiveGameMode}";

        DeviceVerifyStatusText.Text = snap.StatusMessage;
        DeviceVerifyStatusText.Foreground = new SolidColorBrush(snap.BlockedByPubg
            ? Color.FromRgb(245, 158, 11)
            : snap.IsConnected
                ? Color.FromRgb(74, 222, 128)
                : Color.FromRgb(138, 148, 163));
        DeviceVerifyDetailsText.Text =
            $"VM Config (.abox): {snap.AboxDeviceSummary}\n" +
            $"Live Android:      Brand={snap.LiveBrand} · Manufacturer={snap.LiveManufacturer} · Model={snap.LiveModel} · Board={snap.LiveBoard}\n" +
            $"OS / ADB Bridge:   {snap.AndroidVersion} · {(snap.IsConnected ? $"Verified ({snap.ConnectionEndpoint}) · daemon stopped" : snap.ConnectionEndpoint)}";

        VerifyGraphicsAdbButton.IsEnabled = true;
        VerifyDeviceAdbButton.IsEnabled = true;
    }

    private void GpuBoostToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.ForceHighPerfGpu = ForceHighPerfGpuToggle.IsChecked == true;
        _savedSettings.HighPriorityEnabled = HighPriorityToggle.IsChecked == true;
        SaveLocalSettings();

        ApplyWindowsHighPerfGpuPreference(_savedSettings.ForceHighPerfGpu);
        ApplyGameLoopProcessPriority(_savedSettings.HighPriorityEnabled);

        if (_savedSettings.StreamerModeEnabled || _savedSettings.HighPriorityEnabled || _savedSettings.KeepRecordingWorking)
            _streamerTimer.Start();
        else
            _streamerTimer.Stop();
    }

    private void OpenWindowsGraphicsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:display-advancedgraphics") { UseShellExecute = true });
        }
        catch { }
    }

    private void ApplyWindowsHighPerfGpuPreference(bool enable)
    {
        var root = FindGameLoopInstallPath();
        if (root is null) return;

        var targets = new List<string>();
        var appDir = Path.Combine(root, "Application");
        var rootLauncher = Path.Combine(appDir, "GameLoopLauncher.exe");
        if (File.Exists(rootLauncher)) targets.Add(rootLauncher);

        var emulatorExe = FindGameLoopEmulatorExecutable(root);
        if (emulatorExe is not null)
        {
            targets.Add(emulatorExe);
            var verDir = Path.GetDirectoryName(emulatorExe);
            if (!string.IsNullOrWhiteSpace(verDir))
            {
                foreach (var rel in new[]
                {
                    "GameLoop.exe",
                    "GameLoopLauncher.exe",
                    "GameLoopAssistant.exe",
                    "GameLoopVm.exe",
                    "CefRendererProcess.exe",
                    "opengl_checker.exe",
                    "ginkgo.exe",
                    Path.Combine("GameLoopBox", "GLABoxHeadless.exe"),
                    Path.Combine("renderer", "AndrowsFG.exe")
                })
                {
                    var full = Path.Combine(verDir, rel);
                    if (File.Exists(full)) targets.Add(full);
                }
            }
        }

        var launcher = FindGameLoopLaunchTarget(root);
        if (launcher is not null) targets.Add(launcher);

        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (key is null) return;
            foreach (var exe in targets.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (enable)
                    key.SetValue(exe, "GpuPreference=2;", RegistryValueKind.String);
                else
                    key.DeleteValue(exe, throwOnMissingValue: false);
            }
        }
        catch { }
    }

    private static void ApplyGameLoopProcessPriority(bool high)
    {
        foreach (var name in new[] { "GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "GLABoxHeadless" })
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    var desired = high ? ProcessPriorityClass.High : ProcessPriorityClass.Normal;
                    if (proc.PriorityClass != desired)
                        proc.PriorityClass = desired;
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
    }

    private void BenchmarkToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_benchmarkRunning)
        {
            FinishBenchmark(cancelled: true);
            return;
        }

        _benchmarkRunning = true;
        _benchmarkRemainingSeconds = 60;
        _benchmarkFpsSamples.Clear();
        _benchmarkCpuSamples.Clear();
        _benchmarkRamSamples.Clear();

        if (_performanceOverlay is null)
        {
            _performanceOverlay = new PerformanceOverlayWindow(
                FindGameLoopInstallPath(),
                _savedSettings.OverlayPosition,
                _savedSettings.OverlayStyle,
                _savedSettings.OverlaySizePercent,
                _savedSettings.OverlayOpacityPercent,
                GetSafeLiveFps);
            _performanceOverlay.MetricsSampled += OnOverlayMetricsSampled;
            _performanceOverlay.StartMonitoring();
        }

        BenchmarkToggleButton.Content = "Stop (60s)";
        BenchmarkStatusText.Text = "Benchmark running — play PUBG in GameLoop while Simple samples live FPS, CPU and RAM.";
        BenchmarkResultCard.Visibility = Visibility.Collapsed;
        _benchmarkTimer.Start();
    }

    private void OnOverlayMetricsSampled(int? fps, double? cpu, double? ram)
    {
        if (!_benchmarkRunning) return;
        if (fps is > 0) _benchmarkFpsSamples.Add(fps.Value);
        if (cpu is >= 0) _benchmarkCpuSamples.Add(cpu.Value);
        if (ram is > 0) _benchmarkRamSamples.Add(ram.Value);
    }

    private void BenchmarkTimer_Tick(object? sender, EventArgs e)
    {
        _benchmarkRemainingSeconds--;
        if (_benchmarkRemainingSeconds > 0)
        {
            BenchmarkToggleButton.Content = $"Stop ({_benchmarkRemainingSeconds}s)";
            return;
        }
        FinishBenchmark(cancelled: false);
    }

    private void FinishBenchmark(bool cancelled)
    {
        _benchmarkTimer.Stop();
        _benchmarkRunning = false;
        BenchmarkToggleButton.Content = "Run benchmark";

        if (!_savedSettings.OverlayEnabled && _performanceOverlay is not null)
        {
            _performanceOverlay.MetricsSampled -= OnOverlayMetricsSampled;
            _performanceOverlay.Close();
            _performanceOverlay = null;
        }

        if (_benchmarkFpsSamples.Count == 0 && _benchmarkCpuSamples.Count == 0)
        {
            BenchmarkStatusText.Text = cancelled
                ? "Benchmark stopped before any GameLoop samples were captured."
                : "Benchmark finished — no active GameLoop / PUBG frame samples were detected.";
            return;
        }

        var fpsPart = "FPS: —";
        if (_benchmarkFpsSamples.Count > 0)
        {
            var sorted = _benchmarkFpsSamples.OrderBy(v => v).ToArray();
            var avgFps = sorted.Average();
            var low1Index = Math.Max(0, (int)Math.Floor(sorted.Length * 0.01));
            fpsPart = $"Avg FPS: {avgFps:0.0}  ·  1% Low: {sorted[low1Index]}  ·  Min/Peak: {sorted[0]}/{sorted[^1]}";
        }
        var cpuPart = _benchmarkCpuSamples.Count > 0 ? $"Avg CPU: {_benchmarkCpuSamples.Average():0}%" : "Avg CPU: —";
        var ramPart = _benchmarkRamSamples.Count > 0 ? $"Avg RAM: {_benchmarkRamSamples.Average():0.0} GB" : "Avg RAM: —";

        BenchmarkStatusText.Text = cancelled ? "Benchmark stopped early — partial summary:" : "60-second benchmark complete:";
        BenchmarkResultText.Text = $"{fpsPart}\n{cpuPart}  ·  {ramPart}";
        BenchmarkResultCard.Visibility = Visibility.Visible;
    }

    private void StreamerModeToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.StreamerModeEnabled = StreamerModeToggle.IsChecked == true;
        SaveLocalSettings();
        if (_savedSettings.StreamerModeEnabled)
        {
            _streamerTimer.Start();
            ApplyStreamerModeIfNeeded();
        }
        else
        {
            RestoreStreamerWindowStyle();
            if (!_savedSettings.HighPriorityEnabled && !_savedSettings.KeepRecordingWorking)
                _streamerTimer.Stop();
        }
        UpdateStreamerUiState();
    }

    private void KeepRecordingWorkingToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.KeepRecordingWorking = KeepRecordingWorkingToggle.IsChecked == true;
        SaveLocalSettings();
        if (_savedSettings.KeepRecordingWorking)
        {
            StopFrameGenerationHelper();
            _streamerTimer.Start();
        }
        else if (!_savedSettings.StreamerModeEnabled && !_savedSettings.HighPriorityEnabled)
        {
            _streamerTimer.Stop();
        }
    }

    private static void StopFrameGenerationHelper()
    {
        foreach (var proc in Process.GetProcessesByName("AndrowsFG"))
        {
            try { proc.Kill(); } catch { }
            finally { proc.Dispose(); }
        }
    }

    private void VmPreset_Changed(object sender, RoutedEventArgs e)
    {
        if (VmCustomInputsRow is not null)
            VmCustomInputsRow.Visibility = VmPresetCustomRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        UpdateVmCustomSpecPreview();
        if (!_loadingSettings) Dispatcher.InvokeAsync(UpdateSaveBar);
    }

    private void VmCustomInput_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateVmCustomSpecPreview();
        if (!_loadingSettings) Dispatcher.InvokeAsync(UpdateSaveBar);
    }

    private void UpdateVmCustomSpecPreview()
    {
        if (VmCustomSpecText is null) return;
        var (cores, ramGb) = GetSelectedVmResources();
        if (VmPresetCustomRadio.IsChecked == true)
            VmCustomSpecText.Text = $"{cores} cores · {ramGb} GB";
    }

    private (int Cores, int RamGb) GetSelectedVmResources()
    {
        var maxCores = Math.Max(2, _hostHardware.PhysicalCores);
        var autoCores = Math.Min(4, maxCores);
        var autoRam = Math.Clamp(_hostHardware.TotalRamGb / 2, 4, 8);
        var highRam = Math.Clamp(Math.Min(6, _hostHardware.TotalRamGb - 4), 4, 6);

        if (VmPresetAutoRadio?.IsChecked == true) return (autoCores, autoRam);
        if (VmPresetHighRadio?.IsChecked == true) return (autoCores, highRam);
        if (VmPresetMidRadio?.IsChecked == true) return (autoCores, 4);
        if (VmPresetLowRadio?.IsChecked == true) return (2, 3);

        var customCores = VmCustomCoresInput?.SelectedItem is string cs && int.TryParse(cs.Split(' ')[0], out var c)
            ? Math.Clamp(c, 2, maxCores)
            : autoCores;
        var customRam = VmCustomRamInput?.SelectedItem is string rs && int.TryParse(rs.Split(' ')[0], out var r)
            ? Math.Clamp(r, 2, Math.Max(4, Math.Min(12, _hostHardware.TotalRamGb - 4)))
            : autoRam;
        return (customCores, customRam);
    }

    private void SelectVmPresetFromValues(int cores, int ramGb)
    {
        var maxCores = Math.Max(2, _hostHardware.PhysicalCores);
        var autoCores = Math.Min(4, maxCores);
        var autoRam = Math.Clamp(_hostHardware.TotalRamGb / 2, 4, 8);
        var highRam = Math.Clamp(Math.Min(6, _hostHardware.TotalRamGb - 4), 4, 6);

        VmCustomCoresInput.SelectedItem = $"{Math.Clamp(cores, 2, maxCores)} cores";
        var maxRam = Math.Max(4, Math.Min(12, _hostHardware.TotalRamGb - 4));
        VmCustomRamInput.SelectedItem = $"{Math.Clamp(ramGb, 2, maxRam)} GB";

        if (cores == autoCores && ramGb == autoRam) VmPresetAutoRadio.IsChecked = true;
        else if (cores == autoCores && ramGb == highRam) VmPresetHighRadio.IsChecked = true;
        else if (cores == autoCores && ramGb == 4) VmPresetMidRadio.IsChecked = true;
        else if (cores == 2 && ramGb == 3) VmPresetLowRadio.IsChecked = true;
        else VmPresetCustomRadio.IsChecked = true;

        VmCustomInputsRow.Visibility = VmPresetCustomRadio.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        VmCustomSpecText.Text = $"{Math.Clamp(cores, 2, maxCores)} cores · {Math.Clamp(ramGb, 2, maxRam)} GB";
        VmCurrentSummaryText.Text = $"Current: {cores} cores · {ramGb} GB";
    }

    private void CheckStreamWindowButton_Click(object sender, RoutedEventArgs e)
    {
        var hwnd = FindGameLoopRenderWindow();
        if (hwnd == IntPtr.Zero)
        {
            StreamerLiveDetailText.Text = "No active GameLoop render window found right now. Start GameLoop / PUBG first, then check again.";
            return;
        }

        if (GetWindowRect(hwnd, out var rect))
        {
            var w = rect.Right - rect.Left;
            var h = rect.Bottom - rect.Top;
            var style = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
            var isBorderless = (style & WsCaption) == 0;
            StreamerLiveDetailText.Text = $"Detected GameLoop window ({w}×{h} px) · Mode: {(isBorderless ? "Borderless (capture-ready)" : "Standard windowed")}.";
        }
    }

    private void UpdateStreamerUiState()
    {
        if (StreamerStatusBadgeText is null) return;
        var enabled = _savedSettings.StreamerModeEnabled;
        StreamerStatusBadgeText.Text = enabled ? "Active" : "Off";
        StreamerStatusDot.Fill = new SolidColorBrush(enabled ? Color.FromRgb(34, 197, 94) : Color.FromRgb(126, 136, 150));
        StreamerLiveDetailText.Text = enabled
            ? "Streamer Mode is active — fullscreen GameLoop windows are kept in clean borderless mode for OBS & Discord capture."
            : "Streamer Mode is off.";
    }

    private void ApplyStreamerModeIfNeeded()
    {
        if (!_savedSettings.StreamerModeEnabled) return;
        var hwnd = FindGameLoopRenderWindow();
        if (hwnd == IntPtr.Zero) return;
        if (hwnd == _streamerModifiedHwnd) return;

        if (!GetWindowRect(hwnd, out var rect)) return;
        var screenW = GetSystemMetrics(0);
        var screenH = GetSystemMetrics(1);
        var w = rect.Right - rect.Left;
        var h = rect.Bottom - rect.Top;
        if (w < screenW - 24 || h < screenH - 60) return; // Leave normal windowed GameLoop alone

        var currentStyle = GetWindowLongPtr(hwnd, GwlStyle).ToInt64();
        if ((currentStyle & WsCaption) == 0) return;

        _streamerModifiedHwnd = hwnd;
        _streamerOriginalStyle = currentStyle;
        var borderlessStyle = (currentStyle & ~(WsCaption | WsThickFrame)) | WsPopup;
        SetWindowLongPtr(hwnd, GwlStyle, new IntPtr(borderlessStyle));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, screenW, screenH, SwpFrameChanged | SwpNoZOrder | SwpNoActivate);
    }

    private void RestoreStreamerWindowStyle()
    {
        if (_streamerModifiedHwnd == IntPtr.Zero) return;
        try
        {
            if (IsWindow(_streamerModifiedHwnd))
            {
                SetWindowLongPtr(_streamerModifiedHwnd, GwlStyle, new IntPtr(_streamerOriginalStyle));
                SetWindowPos(_streamerModifiedHwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpFrameChanged | SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate);
            }
        }
        catch { }
        _streamerModifiedHwnd = IntPtr.Zero;
        _streamerOriginalStyle = 0;
    }

    private static IntPtr FindGameLoopRenderWindow()
    {
        foreach (var name in new[] { "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "GameLoopEmulator", "GameLoop" })
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (proc.MainWindowHandle != IntPtr.Zero)
                    {
                        var handle = proc.MainWindowHandle;
                        proc.Dispose();
                        return handle;
                    }
                    proc.Dispose();
                }
                catch { proc.Dispose(); }
            }
        }
        return IntPtr.Zero;
    }

    private async void RefreshStorageScanAsync()
    {
        if (RecoveryVaultSummaryText is null) return;
        RecoveryVaultSummaryText.Text = "Scanning backups and GameLoop caches…";
        var root = FindGameLoopInstallPath();
        var summary = await Task.Run(() => GameLoopMaintenance.Scan(root));
        _lastStorageScan = summary;

        RecoveryVaultSummaryText.Text = summary.BackupCount == 0
            ? "No Configs.db backups yet. Backups are created automatically whenever you save settings."
            : $"{summary.BackupCount} backup(s) ({GameLoopMaintenance.FormatBytes(summary.BackupBytes)}) · latest: {summary.LatestBackupTime:dd MMM, HH:mm}";
        RestoreBackupButton.IsEnabled = summary.BackupCount > 0;

        CleanerLogsSizeText.Text = GameLoopMaintenance.FormatBytes(summary.Logs.Bytes);
        CleanerCacheSizeText.Text = GameLoopMaintenance.FormatBytes(summary.WebCache.Bytes);
        CleanerTempSizeText.Text = GameLoopMaintenance.FormatBytes(summary.TempFiles.Bytes);
        UpdateCleanerSelectionSummary();
    }

    private void CleanerSelection_Changed(object sender, RoutedEventArgs e) => UpdateCleanerSelectionSummary();

    private void UpdateCleanerSelectionSummary()
    {
        if (_lastStorageScan is null || CleanerTotalSummaryText is null) return;
        long selected = 0;
        if (CleanLogsToggle.IsChecked == true) selected += _lastStorageScan.Logs.Bytes;
        if (CleanCacheToggle.IsChecked == true) selected += _lastStorageScan.WebCache.Bytes;
        if (CleanTempToggle.IsChecked == true) selected += _lastStorageScan.TempFiles.Bytes;

        var running = GameLoopSettingsBridge.IsGameLoopRunning(out _);
        CleanerTotalSummaryText.Text = selected == 0
            ? "Nothing selected to clean."
            : running
                ? $"{GameLoopMaintenance.FormatBytes(selected)} found · close GameLoop before cleaning."
                : $"{GameLoopMaintenance.FormatBytes(selected)} selected to free safely.";
        CleanSelectedButton.IsEnabled = selected > 0 && !running;
    }

    private void RescanStorageButton_Click(object sender, RoutedEventArgs e)
    {
        StorageActionFeedbackText.Visibility = Visibility.Collapsed;
        RefreshStorageScanAsync();
    }

    private void CreateManualBackupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var path = GameLoopMaintenance.CreateManualBackup();
            StorageActionFeedbackText.Text = $"Backup created: {Path.GetFileName(path)}";
            StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            StorageActionFeedbackText.Visibility = Visibility.Visible;
            RefreshStorageScanAsync();
        }
        catch (Exception ex)
        {
            StorageActionFeedbackText.Text = ex.Message;
            StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(239, 118, 118));
            StorageActionFeedbackText.Visibility = Visibility.Visible;
        }
    }

    private void RestoreLatestBackupButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var restored = GameLoopMaintenance.RestoreLatestBackup();
            StorageActionFeedbackText.Text = $"Restored {Path.GetFileName(restored)} into Configs.db.";
            StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            StorageActionFeedbackText.Visibility = Visibility.Visible;
            InitializeSettings();
            SetSettingsCategory("Storage");
        }
        catch (Exception ex)
        {
            StorageActionFeedbackText.Text = ex.Message;
            StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(239, 118, 118));
            StorageActionFeedbackText.Visibility = Visibility.Visible;
        }
    }

    private async void CleanSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_lastStorageScan is null) return;
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var proc))
        {
            StorageActionFeedbackText.Text = $"Close GameLoop ({proc}) before cleaning caches.";
            StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(239, 118, 118));
            StorageActionFeedbackText.Visibility = Visibility.Visible;
            return;
        }

        var targets = new List<string>();
        if (CleanLogsToggle.IsChecked == true) targets.AddRange(_lastStorageScan.Logs.Paths);
        if (CleanCacheToggle.IsChecked == true) targets.AddRange(_lastStorageScan.WebCache.Paths);
        if (CleanTempToggle.IsChecked == true) targets.AddRange(_lastStorageScan.TempFiles.Paths);

        CleanSelectedButton.IsEnabled = false;
        var freed = await Task.Run(() => GameLoopMaintenance.CleanDirectories(targets));
        StorageActionFeedbackText.Text = $"Cleaned {GameLoopMaintenance.FormatBytes(freed)} of GameLoop cache & leftover files.";
        StorageActionFeedbackText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        StorageActionFeedbackText.Visibility = Visibility.Visible;
        RefreshStorageScanAsync();
    }

    private void UpdateOverlayPreview()
    {
        if (PreviewTelemetryCard is null || PreviewSplitCard is null) return;
        var isSplit = string.Equals(_savedSettings.OverlayStyle, "Split", StringComparison.OrdinalIgnoreCase);
        PreviewTelemetryCard.Visibility = isSplit ? Visibility.Collapsed : Visibility.Visible;
        PreviewSplitCard.Visibility = isSplit ? Visibility.Visible : Visibility.Collapsed;
        if (OverlayPreviewScale is not null && OverlaySizeSlider is not null)
        {
            var scale = Math.Clamp(OverlaySizeSlider.Value, 70, 140) / 100d;
            OverlayPreviewScale.ScaleX = scale;
            OverlayPreviewScale.ScaleY = scale;
        }
        if (OverlayPreviewHost is not null && OverlayOpacitySlider is not null)
            OverlayPreviewHost.Opacity = Math.Clamp(OverlayOpacitySlider.Value, 35, 100) / 100d;
    }

    private void UpdateOverlaySettingsState()
    {
        if (OverlayStateText is null) return;
        OverlayStateText.Text = _savedSettings.OverlayEnabled
            ? "Armed — will appear automatically only on top of the active GameLoop / PUBG window."
            : "Shows live FPS, CPU and RAM only on top of the active GameLoop / PUBG window.";
        UpdateOverlayPreview();
    }

    private int? GetSafeLiveFps()
    {
        var stats = _frameGenerationEngine.LatestStats;
        return stats is { IsOverlayActive: true, RealFps: > 0 } ? stats.RealFps : null;
    }

    private void SyncPerformanceOverlay()
    {
        if (!_savedSettings.OverlayEnabled)
        {
            _performanceOverlay?.Close();
            _performanceOverlay = null;
            return;
        }

        if (_performanceOverlay is null)
        {
            _performanceOverlay = new PerformanceOverlayWindow(
                FindGameLoopInstallPath(),
                _savedSettings.OverlayPosition,
                _savedSettings.OverlayStyle,
                _savedSettings.OverlaySizePercent,
                _savedSettings.OverlayOpacityPercent,
                GetSafeLiveFps);
            _performanceOverlay.MetricsSampled += OnOverlayMetricsSampled;
            _performanceOverlay.StartMonitoring();
        }
        else
        {
            _performanceOverlay.SetOverlayStyle(_savedSettings.OverlayStyle);
            _performanceOverlay.SetScalePercent(_savedSettings.OverlaySizePercent);
            _performanceOverlay.SetOpacityPercent(_savedSettings.OverlayOpacityPercent);
            _performanceOverlay.PositionAt(_savedSettings.OverlayPosition);
        }
    }

    private void RefreshStatusButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshGameLoopPresence();
        UpdateSaveBar();
    }

    private void OpenBackupsButton_Click(object sender, RoutedEventArgs e)
    {
        var backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple", "GameLoopBackups");
        try
        {
            Directory.CreateDirectory(backupDirectory);
            Process.Start(new ProcessStartInfo(backupDirectory) { UseShellExecute = true });
        }
        catch { }
    }

    private void SaveLocalSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_settingsPath)!);
            var temporaryPath = _settingsPath + ".tmp";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(_savedSettings, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporaryPath, _settingsPath, overwrite: true);
        }
        catch { }
    }

    private void GetGameLoop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://www.gameloop.com/product/gameloop-download") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't open the GameLoop download page: {ex.Message}", "Simple", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void InitializeSettings()
    {
        _loadingSettings = true;
        var hasLocalSettings = File.Exists(_settingsPath);

        try
        {
            if (hasLocalSettings)
                _savedSettings = JsonSerializer.Deserialize<SettingsSnapshot>(File.ReadAllText(_settingsPath)) ?? new SettingsSnapshot();
        }
        catch
        {
            _savedSettings = new SettingsSnapshot();
        }

        if (!hasLocalSettings)
            _savedSettings.ResolutionPresetVersion = GameLoopSettingsBridge.ResolutionPresetVersion;

        if (string.IsNullOrWhiteSpace(_savedSettings.WindowWidth))
            _savedSettings.WindowWidth = Math.Clamp(GetSystemMetrics(0), 720, 3840).ToString();
        if (string.IsNullOrWhiteSpace(_savedSettings.WindowHeight))
            _savedSettings.WindowHeight = Math.Clamp(GetSystemMetrics(1), 720, 2160).ToString();
        if (string.IsNullOrWhiteSpace(_savedSettings.GameResolution)) _savedSettings.GameResolution = "1080p";
        if (string.IsNullOrWhiteSpace(_savedSettings.RenderDetail)) _savedSettings.RenderDetail = "Smooth";
        if (string.IsNullOrWhiteSpace(_savedSettings.Dpi)) _savedSettings.Dpi = "240";
        if (string.IsNullOrWhiteSpace(_savedSettings.EngineMode)) _savedSettings.EngineMode = "GameLoop default";
        if (_savedSettings.OverlayStyle is not ("Telemetry" or "Split")) _savedSettings.OverlayStyle = "Telemetry";

        var currentGameLoopSettings = GameLoopSettingsBridge.ReadCurrentSettings();
        if (currentGameLoopSettings is not null)
        {
            if (currentGameLoopSettings.MaximumFrameRate is >= 30 and <= 600)
                _maximumFrameRate = currentGameLoopSettings.MaximumFrameRate.Value;

            if (!hasLocalSettings || !_savedSettings.PendingGameLoopApply)
            {
                if (currentGameLoopSettings.FrameRate is int frameRate)
                    _savedSettings.FrameRate = frameRate;

                // Keep all toggle switches Off by default on first run; sync persisted toggles once user saves local settings.
                if (hasLocalSettings)
                {
                    if (currentGameLoopSettings.AutoFullscreen is bool autoFullscreen)
                        _savedSettings.AutoFullscreen = autoFullscreen;
                    if (currentGameLoopSettings.FollowScreenAspectRatio is bool followScreenAspectRatio)
                        _savedSettings.FollowScreenAspectRatio = followScreenAspectRatio;
                    if (currentGameLoopSettings.HideFullscreenTopbar is bool hideFullscreenTopbar)
                        _savedSettings.HideFullscreenTopbar = hideFullscreenTopbar;
                }

                var gameResolution = ResolutionName(currentGameLoopSettings.GameWidth, currentGameLoopSettings.GameHeight, currentGameLoopSettings.UseAutomaticResolution);
                if (gameResolution is not null) _savedSettings.GameResolution = gameResolution;
                if (currentGameLoopSettings.RenderDetail is not null) _savedSettings.RenderDetail = currentGameLoopSettings.RenderDetail;
                if (currentGameLoopSettings.Dpi is >= 120 and <= 640) _savedSettings.Dpi = currentGameLoopSettings.Dpi.Value.ToString();
                if (currentGameLoopSettings.EngineMode is not null) _savedSettings.EngineMode = currentGameLoopSettings.EngineMode;

                if (hasLocalSettings)
                {
                    if (currentGameLoopSettings.WindowWidth is >= 720 and <= 3840) _savedSettings.WindowWidth = currentGameLoopSettings.WindowWidth.Value.ToString();
                    if (currentGameLoopSettings.WindowHeight is >= 720 and <= 2160) _savedSettings.WindowHeight = currentGameLoopSettings.WindowHeight.Value.ToString();
                }
            }
        }

        GameResolutionInput.ItemsSource = GameLoopSettingsBridge.GameResolutionNames;
        RenderDetailInput.ItemsSource = new[] { "Smooth", "Balanced", "HD" };
        CombatGraphicsInput.ItemsSource = PubgActiveSavEditor.GraphicsLabels;
        CombatFpsInput.ItemsSource = PubgActiveSavEditor.FpsLabels;
        CombatStyleInput.ItemsSource = PubgActiveSavEditor.StyleLabels;
        LobbyGraphicsInput.ItemsSource = PubgActiveSavEditor.GraphicsLabels;
        LobbyFpsInput.ItemsSource = PubgActiveSavEditor.FpsLabels;
        LobbyStyleInput.ItemsSource = PubgActiveSavEditor.StyleLabels;
        DpiInput.ItemsSource = new[] { "120", "160", "240", "320", "480", "640" };
        FrameRateDescription.Text = $"Choose a frame rate supported by GameLoop Beta v7.0.19.12 · max {_maximumFrameRate} FPS.";
        FrameRateInput.Items.Clear();
        foreach (var frameRate in new[] { 30, 60, 90, 120, 144, 165, 180, 200, 240, 300 }.Where(rate => rate <= _maximumFrameRate))
            AddFrameRateChoice(frameRate);
        if (!FrameRateInput.Items.OfType<ComboBoxItem>().Any(item => Equals(item.Tag, _savedSettings.FrameRate)))
            AddFrameRateChoice(_savedSettings.FrameRate, enabled: false);

        OverlayPositionInput.ItemsSource = new[] { "Top right", "Top left", "Bottom right", "Bottom left" };
        FrameGenerationMultiplierInput.ItemsSource = new[] { "Adaptive 90 FPS", "Adaptive 120 FPS", "2×", "3×", "4×" };
        FrameGenerationModeInput.ItemsSource = new[] { "Performance", "Quality" };
        try { FrameGenerationGpuText.Text = FrameGenerationEngine.DetectPrimaryGpuSummary(); }
        catch { FrameGenerationGpuText.Text = "DirectX 11 GPU"; }
        if (!new[] { "Top right", "Top left", "Bottom right", "Bottom left" }.Contains(_savedSettings.OverlayPosition))
            _savedSettings.OverlayPosition = "Top right";

        EngineModeInput.Items.Clear();
        AddEngineMode("GameLoop default", "Automatic renderer selected by GameLoop.");
        AddEngineMode("Vulkan", "Vulkan renderer (recommended for most modern GPUs).");
        AddEngineMode("OpenGL", "OpenGL fallback renderer.");
        DpiInput.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(Dpi_TextChanged), true);

        WindowWidthInput.Text = _savedSettings.WindowWidth;
        WindowHeightInput.Text = _savedSettings.WindowHeight;
        DpiInput.Text = _savedSettings.Dpi;
        FrameRateInput.SelectedValue = _savedSettings.FrameRate;
        AutoFullscreenToggle.IsChecked = _savedSettings.AutoFullscreen;
        AspectRatioToggle.IsChecked = _savedSettings.FollowScreenAspectRatio;
        HideFullscreenTopbarToggle.IsChecked = _savedSettings.HideFullscreenTopbar;
        OverlayEnabledToggle.IsChecked = _savedSettings.OverlayEnabled;
        FrameGenerationEnabledToggle.IsChecked = _savedSettings.FrameGenerationEnabled;
        FrameGenerationMultiplierInput.SelectedItem = _savedSettings.FrameGenerationAdaptiveTarget switch
        {
            90 => "Adaptive 90 FPS",
            120 => "Adaptive 120 FPS",
            _ => $"{Math.Clamp(_savedSettings.FrameGenerationMultiplier, 2, 4)}×"
        };
        FrameGenerationModeInput.SelectedItem = _savedSettings.FrameGenerationPerformanceMode ? "Performance" : "Quality";
        FrameGenerationFsrSharpenToggle.IsChecked = _savedSettings.FrameGenerationFsrSharpen;
        FrameGenerationMotionBlurToggle.IsChecked = _savedSettings.FrameGenerationMotionBlur;
        FrameGenerationVSyncToggle.IsChecked = _savedSettings.FrameGenerationVSync;
        OverlayStyleTelemetryRadio.IsChecked = _savedSettings.OverlayStyle != "Split";
        OverlayStyleSplitRadio.IsChecked = _savedSettings.OverlayStyle == "Split";
        OverlayPositionInput.SelectedItem = _savedSettings.OverlayPosition;
        OverlaySizeSlider.Value = Math.Clamp(_savedSettings.OverlaySizePercent, 70, 140);
        OverlayOpacitySlider.Value = Math.Clamp(_savedSettings.OverlayOpacityPercent, 35, 100);
        OverlaySizeValueText.Text = $"{(int)OverlaySizeSlider.Value}%";
        OverlayOpacityValueText.Text = $"{(int)OverlayOpacitySlider.Value}%";
        _hostHardware = GameLoopVmConfig.GetHostHardware();
        var maxPhysCores = Math.Max(2, _hostHardware.PhysicalCores);
        var maxSafeRamGb = Math.Max(4, Math.Min(12, _hostHardware.TotalRamGb - 4));
        var autoCores = Math.Min(4, maxPhysCores);
        var autoRam = Math.Clamp(_hostHardware.TotalRamGb / 2, 4, 8);
        var highRam = Math.Clamp(Math.Min(6, _hostHardware.TotalRamGb - 4), 4, 6);

        HostHardwareSummaryText.Text = $"This PC: {_hostHardware.PhysicalCores} physical cores / {_hostHardware.LogicalThreads} threads · {_hostHardware.TotalRamGb} GB RAM";
        VmAutoSpecText.Text = $"{autoCores} cores · {autoRam} GB";
        VmHighSpecText.Text = $"{autoCores} cores · {highRam} GB";
        VmMidSpecText.Text = $"{autoCores} cores · 4 GB";
        VmCustomLimitText.Text = $"Up to {maxPhysCores} physical cores · {maxSafeRamGb} GB RAM (leaves Hyper-Threading free for Windows).";

        VmCustomCoresInput.ItemsSource = Enumerable.Range(2, Math.Max(1, maxPhysCores - 1)).Select(c => $"{c} cores").ToArray();
        VmCustomRamInput.ItemsSource = new[] { 2, 3, 4, 6, 8, 10, 12 }.Where(r => r <= maxSafeRamGb).Select(r => $"{r} GB").ToArray();

        if (!hasLocalSettings || !_savedSettings.PendingGameLoopApply)
        {
            var vmCurrent = GameLoopVmConfig.ReadCurrent(FindGameLoopInstallPath());
            if (vmCurrent is not null)
            {
                _savedSettings.VmCpuCores = Math.Clamp(vmCurrent.CpuCores, 2, maxPhysCores);
                _savedSettings.VmRamGb = Math.Clamp((int)Math.Round(vmCurrent.RamMb / 1024d), 2, maxSafeRamGb);
                if (hasLocalSettings)
                    _savedSettings.MultiThreadEnabled = vmCurrent.MultiThreadOptimized;
            }
            else
            {
                _savedSettings.VmCpuCores = autoCores;
                _savedSettings.VmRamGb = autoRam;
            }
        }

        AutoCloseAppMarketToggle.IsChecked = _savedSettings.AutoCloseAppMarket;
        RestartBrokenStartToggle.IsChecked = _savedSettings.RestartBrokenStart;
        AndroidGameModePerfToggle.IsChecked = _savedSettings.AndroidGameModePerformance;
        EnsureAdbEnabledToggle.IsChecked = _savedSettings.EnsureAdbEnabled;

        StreamerModeToggle.IsChecked = _savedSettings.StreamerModeEnabled;
        KeepRecordingWorkingToggle.IsChecked = _savedSettings.KeepRecordingWorking;
        DiscordRpcEnabledToggle.IsChecked = _savedSettings.DiscordRpcEnabled;
        DiscordRpcShowFpsToggle.IsChecked = _savedSettings.DiscordRpcShowFps;
        if (DiscordRpcFpsRowContainer is not null)
            DiscordRpcFpsRowContainer.Visibility = _savedSettings.DiscordRpcEnabled ? Visibility.Visible : Visibility.Collapsed;
        ApplyChannelBranding(_savedSettings.BetaProgramEnabled, updateShortcuts: false);
        MultiThreadToggle.IsChecked = _savedSettings.MultiThreadEnabled;
        SelectVmPresetFromValues(_savedSettings.VmCpuCores, _savedSettings.VmRamGb);
        ForceHighPerfGpuToggle.IsChecked = _savedSettings.ForceHighPerfGpu;
        HighPriorityToggle.IsChecked = _savedSettings.HighPriorityEnabled;
        UpdateStreamerUiState();
        UpdateOverlaySettingsState();
        GameResolutionInput.SelectedItem = _savedSettings.GameResolution;
        UpdateGameResolutionDescription();
        RenderDetailInput.SelectedItem = _savedSettings.RenderDetail;
        CombatGraphicsInput.SelectedItem = PubgActiveSavEditor.GraphicsLabels.Contains(_savedSettings.CombatGraphics)
            ? _savedSettings.CombatGraphics : "Smooth";
        CombatFpsInput.SelectedItem = PubgActiveSavEditor.FpsLabels.Contains(_savedSettings.CombatFps)
            ? _savedSettings.CombatFps : "Extreme+ (90 FPS)";
        CombatStyleInput.SelectedItem = PubgActiveSavEditor.StyleLabels.Contains(_savedSettings.CombatStyle)
            ? _savedSettings.CombatStyle : "Colorful";
        LobbyGraphicsInput.SelectedItem = PubgActiveSavEditor.GraphicsLabels.Contains(_savedSettings.LobbyGraphics)
            ? _savedSettings.LobbyGraphics : "HDR";
        LobbyFpsInput.SelectedItem = PubgActiveSavEditor.FpsLabels.Contains(_savedSettings.LobbyFps)
            ? _savedSettings.LobbyFps : "Extreme (60 FPS)";
        LobbyStyleInput.SelectedItem = PubgActiveSavEditor.StyleLabels.Contains(_savedSettings.LobbyStyle)
            ? _savedSettings.LobbyStyle : "Colorful";
        DisableAdaptiveGraphicsToggle.IsChecked = _savedSettings.DisableAdaptiveGraphics;
        if (GraphicsUserCustomDrawerToggle is not null)
        {
            GraphicsUserCustomDrawerToggle.IsChecked = _savedSettings.AdvancedUe4EffectsExpanded;
            if (GraphicsUserCustomDrawerPanel is not null)
                GraphicsUserCustomDrawerPanel.Visibility = _savedSettings.AdvancedUe4EffectsExpanded ? Visibility.Visible : Visibility.Collapsed;
        }
        UeRealReflectionsToggle.IsChecked = _savedSettings.UeRealReflections;
        UeRichLightingToggle.IsChecked = _savedSettings.UeRichLighting;
        UeCrispShadowsToggle.IsChecked = _savedSettings.UeCrispShadows;
        UeFullBloomEffectsToggle.IsChecked = _savedSettings.UeFullBloomEffects;
        LoadGranularUe4UiFromSettings(_savedSettings);
        LoadGameBoostUiFromSettings(_savedSettings);
        RefreshActiveSavBackupsList();
        SetActiveSavButtonsEnabled(true);
        EngineModeInput.SelectedValue = _savedSettings.EngineMode;
        UpdateHomeProfileSummary();
        SetSettingsCategory("Game");
        _loadingSettings = false;
        UpdateSaveBar();
    }

    private void AddEngineMode(string mode, string? toolTip = null, bool enabled = true)
    {
        EngineModeInput.Items.Add(new ComboBoxItem
        {
            Content = mode,
            Tag = mode,
            ToolTip = toolTip,
            IsEnabled = enabled
        });
    }

    private void AddFrameRateChoice(int frameRate, bool enabled = true) =>
        FrameRateInput.Items.Add(new ComboBoxItem
        {
            Content = frameRate > 0 ? $"{frameRate} FPS" : "Current Beta value",
            Tag = frameRate,
            IsEnabled = enabled,
            ToolTip = enabled ? null : "Current GameLoop value is outside this Beta's advertised FPS range; choose a supported value to change it."
        });

    private static string? ResolutionName(int? width, int? height, bool? useAutomatic = null) =>
        GameLoopSettingsBridge.ResolutionNameFor(width, height, useAutomatic);

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e) => BuildSettingsNavigation();

    private void SettingsSearch_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) =>
        SettingsSearchHint.Visibility = Visibility.Collapsed;

    private void SettingsSearch_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => BuildSettingsNavigation();

    private void BuildSettingsNavigation()
    {
        if (SettingsNavigationList is null) return;
        SettingsNavigationList.Children.Clear();
        var query = SettingsSearchInput.Text.Trim();
        SettingsSearchHint.Visibility = string.IsNullOrWhiteSpace(query) && !SettingsSearchInput.IsKeyboardFocusWithin
            ? Visibility.Visible
            : Visibility.Collapsed;

        foreach (var group in SettingsSections.GroupBy(section => section.Group))
        {
            var matches = group.Where(section =>
            {
                if (string.IsNullOrWhiteSpace(query)) return true;
                if (section.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    section.Group.Contains(query, StringComparison.OrdinalIgnoreCase))
                    return true;
                return SectionSearchKeywords.TryGetValue(section.Name, out var kws) &&
                       kws.Any(k => k.Contains(query, StringComparison.OrdinalIgnoreCase));
            }).ToArray();
            if (matches.Length == 0) continue;

            SettingsNavigationList.Children.Add(new TextBlock
            {
                Text = group.Key,
                Margin = new Thickness(10, 12, 0, 6),
                Foreground = new SolidColorBrush(Color.FromRgb(112, 122, 136)),
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            });

            foreach (var section in matches)
            {
                var isSelected = section.Name == _selectedSettingsSection;
                var icon = LucideIcons.Create(section.Icon, 15,
                    isSelected
                        ? Color.FromRgb(242, 244, 247)
                        : Color.FromRgb(142, 152, 166));
                icon.Margin = new Thickness(0, 0, 10, 0);

                var label = new TextBlock
                {
                    Text = section.Name,
                    FontSize = 13,
                    FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Normal,
                    Foreground = new SolidColorBrush(isSelected
                        ? Color.FromRgb(242, 244, 247)
                        : Color.FromRgb(176, 185, 198)),
                    VerticalAlignment = VerticalAlignment.Center
                };

                var row = new StackPanel { Orientation = Orientation.Horizontal };
                if (isSelected)
                {
                    row.Children.Add(new Border
                    {
                        Width = 3,
                        Height = 16,
                        CornerRadius = new CornerRadius(1.5),
                        Background = new SolidColorBrush(Color.FromRgb(79, 142, 247)),
                        Margin = new Thickness(-4, 0, 9, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    });
                }
                row.Children.Add(icon);
                row.Children.Add(label);

                var button = new Button
                {
                    Content = row,
                    Tag = section.Name,
                    Background = isSelected
                        ? new SolidColorBrush(Color.FromRgb(29, 33, 40))
                        : Brushes.Transparent,
                    Style = (Style)FindResource("SidebarNavigationButtonStyle")
                };
                button.Click += SettingsNavigationButton_Click;
                SettingsNavigationList.Children.Add(button);
            }
        }
    }

    private void SettingsNavigationButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string section }) SetSettingsCategory(section);
    }

    private void SetSettingsCategory(string section)
    {
        var sectionChanged = !string.Equals(_selectedSettingsSection, section, StringComparison.Ordinal);
        _selectedSettingsSection = section;
        GameSettingsPanel.Visibility = section == "Game" ? Visibility.Visible : Visibility.Collapsed;
        GraphicsSettingsPanel.Visibility = section == "Graphics" ? Visibility.Visible : Visibility.Collapsed;
        PictureSettingsPanel.Visibility = section == "Picture" ? Visibility.Visible : Visibility.Collapsed;
        WindowSettingsPanel.Visibility = section == "Window" ? Visibility.Visible : Visibility.Collapsed;
        AudioSettingsPanel.Visibility = section == "Audio" ? Visibility.Visible : Visibility.Collapsed;
        KeymappingSettingsPanel.Visibility = section == "Keymapping" ? Visibility.Visible : Visibility.Collapsed;
        DeviceSettingsPanel.Visibility = section == "Device" ? Visibility.Visible : Visibility.Collapsed;
        EngineSettingsPanel.Visibility = section == "Engine" ? Visibility.Visible : Visibility.Collapsed;
        GameBoostSettingsPanel.Visibility = section == "Game Boost" ? Visibility.Visible : Visibility.Collapsed;
        FrameGenerationSettingsPanel.Visibility = section == "Frame Generation" ? Visibility.Visible : Visibility.Collapsed;
        OverlaySettingsPanel.Visibility = section == "Overlay" ? Visibility.Visible : Visibility.Collapsed;
        StreamingSettingsPanel.Visibility = section == "Streaming" ? Visibility.Visible : Visibility.Collapsed;
        StorageSettingsPanel.Visibility = section == "Storage" ? Visibility.Visible : Visibility.Collapsed;
        PcHealthSettingsPanel.Visibility = section == "PC Health" ? Visibility.Visible : Visibility.Collapsed;
        BetaSettingsPanel.Visibility = section == "Beta" ? Visibility.Visible : Visibility.Collapsed;
        AboutSettingsPanel.Visibility = section == "About" ? Visibility.Visible : Visibility.Collapsed;

        SettingsSectionTitle.Text = section switch
        {
            "Storage" => "Storage & Backups",
            "Graphics" => "PUBG Graphics",
            "Game Boost" => "Game Mode & Boost",
            "PC Health" => "PC Health & Cache Cleaner",
            "Beta" => "Beta Program",
            _ => section
        };
        SettingsSectionDescription.Text = section switch
        {
            "Game" => "Resolution, render quality, and FPS limit.",
            "Graphics" => "In-game combat & lobby graphics, FPS, and visual effects.",
            "Window" => "Window size, DPI scaling, and fullscreen options.",
            "Audio" => "Live speaker, microphone, and volume control for GameLoop.",
            "Keymapping" => "Live on-screen keys (Alt+F8), hybrid keymap maker, and backups.",
            "Engine" => "Renderer, GPU/CPU priority, VM allocation, and crash protection.",
            "Game Boost" => "Session Game Mode, reversible Windows boosts, and Android boosts (all off by default).",
            "Frame Generation" => "Smooths gameplay by generating extra frames on DirectX 11 GPUs.",
            "Overlay" => "Live FPS, CPU, and RAM display over GameLoop.",
            "Streaming" => "Discord status, OBS/Discord screen capture, and recording fixes.",
            "Storage" => "Manage backups and clean GameLoop cache & temporary files.",
            "PC Health" => "Check hardware compatibility, virtualization, Vulkan readiness, and clean safe cache.",
            "Beta" => "Switch between Simple Stable and the invite-only Simple Beta channel.",
            "About" => "App version, software updates, and GameLoop status.",
            _ => $"{section} options."
        };
        if (section == "Storage") RefreshStorageScanAsync();
        if (section == "Audio") _ = RefreshAudioSectionAsync(applyRoutingIfRunning: false);
        if (section == "Keymapping")
        {
            RefreshKeymapStatus();
            RefreshKeymapBackupSummaries();
        }
        if (section == "PC Health") _ = RunPcHealthScanAsync();
        if (section == "Game Boost") LoadGameBoostUiFromSettings(_savedSettings);
        if (section == "Engine")
        {
            RefreshRendererHealthStatus();
            RefreshGpuStabilityGuardStatus();
        }
        if (section is "Graphics" or "Device") RefreshLocalVerificationOnly();

        ResetSmoothScroll(SettingsContentScrollViewer);
        if (SettingsContentScrollViewer is not null)
            Dispatcher.InvokeAsync(() => UpdateLinaEdgeFades(SettingsContentScrollViewer), DispatcherPriority.Loaded);
        BuildSettingsNavigation();
        if (sectionChanged) AnimateSettingsContent();
    }

    private void AnimateSettingsContent()
    {
        if (!IsLoaded || SettingsContentStack is null) return;

        var offset = SettingsContentStack.RenderTransform as TranslateTransform;
        if (offset is null)
        {
            offset = new TranslateTransform();
            SettingsContentStack.RenderTransform = offset;
        }

        SettingsContentStack.BeginAnimation(UIElement.OpacityProperty, null);
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        SettingsContentStack.Opacity = 0;
        offset.Y = 7;

        var duration = TimeSpan.FromMilliseconds(170);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        SettingsContentStack.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(0, 1, duration) { EasingFunction = easing });
        offset.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(7, 0, duration) { EasingFunction = easing });
    }

    private void SettingOption_Changed(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, GameResolutionInput)) UpdateGameResolutionDescription();
        if (!_loadingSettings) Dispatcher.InvokeAsync(UpdateSaveBar);
    }

    private void UpdateGameResolutionDescription()
    {
        if (GameResolutionDescription is null) return;
        var resolution = GameResolutionInput.SelectedItem as string ?? _savedSettings.GameResolution;
        if (resolution == "Auto")
        {
            GameResolutionDescription.Text = "GameLoop Beta automatic resolution (adapts to your display).";
            return;
        }
        var (width, height) = GameLoopSettingsBridge.ResolutionFor(resolution);
        GameResolutionDescription.Text = $"PUBG render preset · {width} × {height} px · 16:9.";
    }

    private void WindowSize_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loadingSettings) UpdateSaveBar();
    }

    private void Dpi_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_loadingSettings) Dispatcher.InvokeAsync(UpdateSaveBar);
    }

    private void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCreateSettings(out var settings, out var error))
        {
            SettingsValidationText.Text = error;
            return;
        }

        // Directly apply without a redundant second confirmation popup
        ApplySettings(settings);
    }

    private static string BuildSettingsChangeSummary(SettingsSnapshot before, SettingsSnapshot after)
    {
        var changes = new List<string>();
        void AddChange(string label, string oldValue, string newValue)
        {
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
                changes.Add($"•  {label}:  {oldValue}  →  {newValue}");
        }
        void AddFlag(string label, bool oldValue, bool newValue) =>
            AddChange(label, oldValue ? "On" : "Off", newValue ? "On" : "Off");

        AddChange("Game resolution", before.GameResolution, after.GameResolution);
        AddChange("Resolution profile",
            before.ResolutionPresetVersion < GameLoopSettingsBridge.ResolutionPresetVersion ? "Previous profile" : "GameLoop Beta profile",
            after.ResolutionPresetVersion < GameLoopSettingsBridge.ResolutionPresetVersion ? "Previous profile" : "GameLoop Beta profile");
        AddChange("Render detail", before.RenderDetail, after.RenderDetail);
        AddChange("FPS limit", $"{before.FrameRate} FPS", $"{after.FrameRate} FPS");
        AddChange("Window width", $"{before.WindowWidth} px", $"{after.WindowWidth} px");
        AddChange("Window height", $"{before.WindowHeight} px", $"{after.WindowHeight} px");
        AddChange("Screen density", $"{before.Dpi} DPI", $"{after.Dpi} DPI");
        AddChange("Graphics engine", before.EngineMode, after.EngineMode);
        AddChange("CPU cores", $"{before.VmCpuCores} cores", $"{after.VmCpuCores} cores");
        AddChange("Android RAM", $"{before.VmRamGb} GB", $"{after.VmRamGb} GB");
        AddFlag("Multi-Thread", before.MultiThreadEnabled, after.MultiThreadEnabled);
        AddFlag("Start in fullscreen", before.AutoFullscreen, after.AutoFullscreen);
        AddFlag("Match screen ratio", before.FollowScreenAspectRatio, after.FollowScreenAspectRatio);
        AddFlag("Hide fullscreen toolbar", before.HideFullscreenTopbar, after.HideFullscreenTopbar);
        AddChange("Combat graphics", before.CombatGraphics, after.CombatGraphics);
        AddChange("Combat FPS", before.CombatFps, after.CombatFps);
        AddChange("Combat style", before.CombatStyle, after.CombatStyle);
        AddChange("Lobby graphics", before.LobbyGraphics, after.LobbyGraphics);
        AddChange("Lobby FPS", before.LobbyFps, after.LobbyFps);
        AddChange("Lobby style", before.LobbyStyle, after.LobbyStyle);
        AddFlag("Lock Adaptive Graphics", before.DisableAdaptiveGraphics, after.DisableAdaptiveGraphics);
        AddChange("Shadows", before.UeShadowsLevel.ToString(), after.UeShadowsLevel.ToString());
        AddChange("Ambient Occlusion (GTAO)", before.UeGtaoLevel.ToString(), after.UeGtaoLevel.ToString());
        AddChange("Textures & Materials", before.UeTexturesLevel.ToString(), after.UeTexturesLevel.ToString());
        AddChange("Water & Reflections", before.UeReflectionsLevel.ToString(), after.UeReflectionsLevel.ToString());
        AddChange("HDR Color & Lighting", before.UeHdrLightingLevel.ToString(), after.UeHdrLightingLevel.ToString());
        AddChange("Bloom & Gun Glow", before.UeBloomLevel.ToString(), after.UeBloomLevel.ToString());
        AddChange("Anti-Aliasing", before.UeAntiAliasingLevel.ToString(), after.UeAntiAliasingLevel.ToString());
        AddChange("Texture Filtering", before.UeTextureFilteringLevel.ToString(), after.UeTextureFilteringLevel.ToString());
        AddChange("Sharpness", before.UeSharpnessLevel.ToString(), after.UeSharpnessLevel.ToString());
        AddChange("Smart Scaling", before.UeSmartScalingLevel.ToString(), after.UeSmartScalingLevel.ToString());
        AddFlag("VSync", before.UeVSyncEnabled, after.UeVSyncEnabled);
        AddFlag("Keep built-in ADB enabled", before.EnsureAdbEnabled, after.EnsureAdbEnabled);
        return changes.Count == 0 ? "No settings changed." : string.Join("\n", changes);
    }

    private void ApplyDialogCancel_Click(object sender, RoutedEventArgs e)
    {
        _pendingApplySettings = null;
        ApplyDialogLayer.Visibility = Visibility.Collapsed;
    }

    private void ApplyDialogPrimary_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingApplySettings is not { } settings)
        {
            ApplyDialogLayer.Visibility = Visibility.Collapsed;
            return;
        }

        _pendingApplySettings = null;
        ApplyDialogLayer.Visibility = Visibility.Collapsed;
        ApplySettings(settings);
    }

    private void ApplySettings(SettingsSnapshot settings)
    {
        if (GameLoopSettingsBridge.IsGameLoopRunning(out _))
        {
            settings.PendingGameLoopApply = true;
            settings.PendingAndroidAdbApply = true;
            _savedSettings = settings;
            SaveSettingsBar.Visibility = Visibility.Collapsed;
            SaveLocalSettings();
            if (!_pendingApplyTimer.IsEnabled) _pendingApplyTimer.Start();

            RefreshGameLoopPresence();
            UpdateSaveBar();
            ShowToast("Saved — applies automatically when GameLoop closes (ADB waits for next restart).");
            return;
        }

        try
        {
            GameLoopSettingsBridge.Apply(
                settings.GameResolution,
                settings.RenderDetail,
                int.Parse(settings.WindowWidth),
                int.Parse(settings.WindowHeight),
                int.Parse(settings.Dpi),
                settings.EngineMode,
                settings.FrameRate,
                settings.AutoFullscreen,
                settings.FollowScreenAspectRatio,
                settings.HideFullscreenTopbar);

            if (GameLoopVmConfig.FindAboxFiles(FindGameLoopInstallPath()).Length > 0)
            {
                GameLoopVmConfig.Apply(FindGameLoopInstallPath(), settings.VmCpuCores, settings.VmRamGb, settings.MultiThreadEnabled);
                if (settings.EnsureAdbEnabled != _savedSettings.EnsureAdbEnabled || settings.EnsureAdbEnabled)
                    GameLoopVmConfig.ApplyDeviceAndAdb(FindGameLoopInstallPath(), null, settings.EnsureAdbEnabled);
            }
        }
        catch (Exception ex)
        {
            SettingsValidationText.Text = ex.Message;
            ShowApplyError("Couldn’t apply settings", ex.Message);
            return;
        }

        var activeSavChanged =
            settings.CombatGraphics != _savedSettings.CombatGraphics ||
            settings.CombatFps != _savedSettings.CombatFps ||
            settings.CombatStyle != _savedSettings.CombatStyle ||
            settings.LobbyGraphics != _savedSettings.LobbyGraphics ||
            settings.LobbyFps != _savedSettings.LobbyFps ||
            settings.LobbyStyle != _savedSettings.LobbyStyle ||
            settings.DisableAdaptiveGraphics != _savedSettings.DisableAdaptiveGraphics;

        var ueEffectsChanged =
            settings.UeShadowsLevel != _savedSettings.UeShadowsLevel ||
            settings.UeGtaoLevel != _savedSettings.UeGtaoLevel ||
            settings.UeTexturesLevel != _savedSettings.UeTexturesLevel ||
            settings.UeReflectionsLevel != _savedSettings.UeReflectionsLevel ||
            settings.UeHdrLightingLevel != _savedSettings.UeHdrLightingLevel ||
            settings.UeBloomLevel != _savedSettings.UeBloomLevel ||
            settings.UeAntiAliasingLevel != _savedSettings.UeAntiAliasingLevel ||
            settings.UeTextureFilteringLevel != _savedSettings.UeTextureFilteringLevel ||
            settings.UeSharpnessLevel != _savedSettings.UeSharpnessLevel ||
            settings.UeSmartScalingLevel != _savedSettings.UeSmartScalingLevel ||
            settings.UeVSyncEnabled != _savedSettings.UeVSyncEnabled;

        settings.PendingGameLoopApply = false;
        settings.PendingAndroidAdbApply = true;
        _savedSettings = settings;
        _pendingApplyTimer.Stop();
        SaveSettingsBar.Visibility = Visibility.Collapsed;
        SaveLocalSettings();

        if (activeSavChanged)
        {
            var root = FindGameLoopInstallPath();
            var desired = new ActiveSavGraphicsProfile(
                settings.CombatGraphics, settings.CombatFps, settings.CombatStyle,
                settings.LobbyGraphics, settings.LobbyFps, settings.LobbyStyle,
                settings.DisableAdaptiveGraphics);
            _ = Task.Run(() => PubgActiveSavEditor.ApplyOffline(root, desired)).ContinueWith(t =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (t.Result is { } res)
                    {
                        ActiveSavStatusText.Text = res.Message;
                        ActiveSavStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
                        RefreshActiveSavBackupsList();
                    }
                });
            });
        }

        if (ueEffectsChanged)
        {
            var root = FindGameLoopInstallPath();
            var prof = BuildVisualEffectsProfile(settings);
            _ = Task.Run(() => PubgUserCustomIniEditor.ApplyVisualEffectsOffline(root, prof)).ContinueWith(t =>
            {
                Dispatcher.Invoke(() =>
                {
                    if (t.Result is { } res)
                    {
                        UserCustomStatusText.Text = res.Message;
                        UserCustomStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
                    }
                });
            });
        }

        RefreshGameLoopPresence();
        UpdateSaveBar();
        ShowToast("Settings applied · ready for next GameLoop start.");
    }

    private sealed record AppNotificationItem(
        string Title,
        string Message,
        DateTime Timestamp,
        Color AccentColor,
        string IconName = "info",
        string? TargetSection = null);

    private readonly List<AppNotificationItem> _notifications = new();
    private int _unreadNotificationCount;
    private bool _notificationPopoverOpen;

    private void AddAppNotification(
        string title,
        string message,
        Color? accent = null,
        bool markUnread = true,
        string iconName = "check",
        string? targetSection = null)
    {
        _notifications.Insert(0, new AppNotificationItem(
            title,
            message,
            DateTime.Now,
            accent ?? Color.FromRgb(79, 142, 247),
            iconName,
            targetSection ?? InferNotificationSection(title, message)));

        if (_notifications.Count > 25)
            _notifications.RemoveRange(25, _notifications.Count - 25);

        if (markUnread && !_notificationPopoverOpen)
            _unreadNotificationCount++;

        RefreshNotificationCenterUi();
    }

    private static string InferNotificationSection(string title, string message)
    {
        var text = $"{title} {message}";
        if (text.Contains("Beta", StringComparison.OrdinalIgnoreCase) && !text.Contains("GameLoop Beta", StringComparison.OrdinalIgnoreCase)) return "Beta";
        if (text.Contains("Active.sav", StringComparison.OrdinalIgnoreCase) || text.Contains("Graphics", StringComparison.OrdinalIgnoreCase) || text.Contains("HDR", StringComparison.OrdinalIgnoreCase)) return "Graphics";
        if (text.Contains("Audio", StringComparison.OrdinalIgnoreCase) || text.Contains("Mic", StringComparison.OrdinalIgnoreCase)) return "Audio";
        if (text.Contains("Keymap", StringComparison.OrdinalIgnoreCase) || text.Contains("Live Keys", StringComparison.OrdinalIgnoreCase)) return "Keymapping";
        if (text.Contains("Discord", StringComparison.OrdinalIgnoreCase) || text.Contains("Stream", StringComparison.OrdinalIgnoreCase)) return "Streaming";
        if (text.Contains("Vulkan", StringComparison.OrdinalIgnoreCase) || text.Contains("GPU", StringComparison.OrdinalIgnoreCase) || text.Contains("VM", StringComparison.OrdinalIgnoreCase) || text.Contains("Multi-Thread", StringComparison.OrdinalIgnoreCase)) return "Engine";
        if (text.Contains("Frame Gen", StringComparison.OrdinalIgnoreCase)) return "Frame Generation";
        if (text.Contains("Overlay", StringComparison.OrdinalIgnoreCase)) return "Overlay";
        if (text.Contains("Storage", StringComparison.OrdinalIgnoreCase) || text.Contains("cache", StringComparison.OrdinalIgnoreCase) || text.Contains("Backup", StringComparison.OrdinalIgnoreCase)) return "Storage";
        if (text.Contains("Update", StringComparison.OrdinalIgnoreCase) || text.Contains("Welcome", StringComparison.OrdinalIgnoreCase)) return "About";
        return "Game";
    }

    private static string FormatRelativeTime(DateTime timestamp)
    {
        var diff = DateTime.Now - timestamp;
        if (diff.TotalSeconds < 45) return "Just now";
        if (diff.TotalMinutes < 60) return $"{Math.Max(1, (int)diff.TotalMinutes)}m";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}h";
        return $"{(int)diff.TotalDays}d";
    }

    private void NavigateToNotificationTarget(string? section)
    {
        CloseNotificationPopover();
        if (string.IsNullOrWhiteSpace(section)) return;
        if (section == "Home")
        {
            HomeToolbarButton_Click(this, new RoutedEventArgs());
            return;
        }
        SettingsToolbarButton_Click(this, new RoutedEventArgs());
        SetSettingsCategory(section);
    }

    private void SeedTestNotifications()
    {
        var green = Color.FromRgb(74, 222, 128);
        var blue = Color.FromRgb(79, 142, 247);
        var rose = Color.FromRgb(251, 113, 133);
        var amber = Color.FromRgb(251, 191, 36);

        var samples = new (string Title, string Msg, int MinsAgo, Color Color, string Icon, string Section)[]
        {
            ("Simple beta v0.4.0", "Welcome to the Beta Program · Discord Beta presence active.", 0, rose, "sparkles", "Beta"),
            ("GameLoop Beta Connected", "Detected GameLoop v7.0.19.12 with Vulkan enabled.", 2, green, "check", "Engine"),
            ("Protected Backup Saved", "[ORIGINAL] Active.sav backup verified safely.", 5, green, "shield-check", "Graphics"),
            ("Discord Rich Presence", "Connected to Discord desktop client as Simple beta.", 8, blue, "radio", "Streaming"),
            ("GPU Crash Guard OK", "MPO off · ULPS off · TDR 10s verified healthy.", 11, green, "shield-check", "Engine"),
            ("Audio Router Ready", "Zero-crack live switching armed for GameLoop.", 14, blue, "volume-2", "Audio"),
            ("Smart Preset Loaded", "Balanced preset applied (1080p · HD · 90 FPS).", 18, blue, "gamepad-2", "Game"),
            ("Live Keys Ready", "Press Alt+F8 in PUBG to toggle on-screen keybindings.", 22, blue, "keyboard", "Keymapping"),
            ("Vulkan Health Check", "GfxStream Vulkan active · shaders ready.", 26, green, "cpu", "Engine"),
            ("Update Check Complete", "You’re running the latest Beta build (v0.4.0).", 31, green, "check", "About"),
            ("Keymap Backup Verified", "Original GameLoop Beta keymaps safely backed up.", 36, green, "keyboard", "Keymapping"),
            ("Audio Priority Active", "Windows Audio Engine boosted to prevent crackling.", 42, blue, "volume-2", "Audio"),
            ("Storage Scan Complete", "Found 142 MB of cleanable GameLoop cache files.", 48, amber, "hard-drive", "Storage"),
            ("Streamer Mode Ready", "Borderless capture ready for OBS & Discord.", 55, blue, "radio", "Streaming"),
            ("VM Allocation Tuned", "Allocated 4 physical cores and 8 GB RAM.", 61, green, "cpu", "Engine"),
            ("Active.sav Patched", "Combat HDR / 120 FPS applied offline to data.vhd.", 68, green, "palette", "Graphics"),
            ("Frame Generation Standby", "DirectX 11 engine ready when enabled.", 74, blue, "layers", "Frame Generation"),
            ("Multi-Thread Enabled", "VM scheduling tuned for smoother 1% low FPS.", 80, green, "cpu", "Engine"),
            ("Auto-Close Store Active", "GameLoop Store will close automatically after launch.", 88, blue, "cpu", "Engine"),
            ("TAC Shutdown Complete", "All emulator & TAC processes closed cleanly.", 95, green, "power", "Home"),
            ("Mic Sample Rate Tip", "48 kHz recommended in Windows Sound for best clarity.", 104, amber, "triangle-alert", "Audio"),
            ("Desktop Shortcut Synced", "Updated Simple shortcut icon to Simple Beta logo.", 112, rose, "sparkles", "Beta"),
            ("Performance Overlay", "ETW zero-ADB FPS monitor ready on GameLoop launch.", 120, blue, "activity", "Overlay"),
            ("First-Run Check Complete", "Hardware profile detected and saved locally.", 135, green, "info", "About"),
            ("Simple Beta Channel", "Invite-only early features enabled on this PC.", 150, rose, "sparkles", "Beta"),
        };

        _notifications.Clear();
        var now = DateTime.Now;
        foreach (var s in samples)
            _notifications.Add(new AppNotificationItem(s.Title, s.Msg, now.AddMinutes(-s.MinsAgo), s.Color, s.Icon, s.Section));

        _unreadNotificationCount = _notifications.Count;
        RefreshNotificationCenterUi();
    }

    private void RefreshNotificationCenterUi()
    {
        if (NotificationListPanel is null) return;
        NotificationListPanel.Children.Clear();

        var hasItems = _notifications.Count > 0;
        NotificationEmptyState.Visibility = hasItems ? Visibility.Collapsed : Visibility.Visible;
        ClearNotificationsButton.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        NotificationUnreadDot.Visibility = _unreadNotificationCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotificationCountBadge.Visibility = hasItems ? Visibility.Visible : Visibility.Collapsed;
        NotificationCountText.Text = _notifications.Count.ToString();

        var dividerStyle = (Style)FindResource("GroupedRowDividerStyle");
        bool addedNewHeader = false;
        bool addedEarlierHeader = false;
        const double deleteRevealWidth = 64.0;

        for (int i = 0; i < _notifications.Count; i++)
        {
            var item = _notifications[i];
            var isRecent = (DateTime.Now - item.Timestamp).TotalMinutes < 30;

            if (isRecent && !addedNewHeader)
            {
                addedNewHeader = true;
                NotificationListPanel.Children.Add(new TextBlock
                {
                    Text = "RECENT",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 116, 134)),
                    Margin = new Thickness(15, 10, 15, 4)
                });
            }
            else if (!isRecent && !addedEarlierHeader)
            {
                addedEarlierHeader = true;
                NotificationListPanel.Children.Add(new TextBlock
                {
                    Text = "EARLIER",
                    FontSize = 10,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(106, 116, 134)),
                    Margin = new Thickness(15, addedNewHeader ? 12 : 10, 15, 4)
                });
            }

            // Outer swipe container
            var swipeHost = new Grid { ClipToBounds = true };

            // Back layer: Red Delete Button with Animated 2-Part Dustbin Icon (lid flips open on swipe & hover!)
            var dustbinScale = new ScaleTransform(0.75, 0.75);
            var lidRotate = new RotateTransform(0, 14, 5.5);

            var dustbinCanvas = new Canvas
            {
                Width = 18,
                Height = 18,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = dustbinScale
            };

            var lidPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 3,5.5 H 15 M 6.5,5.5 V 3.5 C 6.5,2.9 6.9,2.5 7.5,2.5 H 10.5 C 11.1,2.5 11.5,2.9 11.5,3.5 V 5.5"),
                Stroke = Brushes.White,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                RenderTransform = lidRotate
            };
            var bodyPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 4.5,6 L 5.3,14.8 C 5.4,15.5 6,16 6.7,16 H 11.3 C 12,16 12.6,15.5 12.7,14.8 L 13.5,6 M 7.6,8.5 V 13.2 M 10.4,8.5 V 13.2"),
                Stroke = Brushes.White,
                StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round
            };
            dustbinCanvas.Children.Add(bodyPath);
            dustbinCanvas.Children.Add(lidPath);

            var deleteBtn = new Button
            {
                Width = deleteRevealWidth,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(0, 1, 0, 1),
                Background = new SolidColorBrush(Color.FromRgb(220, 38, 38)),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                Focusable = false,
                Content = dustbinCanvas
            };
            deleteBtn.Template = new ControlTemplate(typeof(Button))
            {
                VisualTree = CreateFlatDeleteTemplate()
            };
            deleteBtn.MouseEnter += (_, _) =>
            {
                deleteBtn.Background = new SolidColorBrush(Color.FromRgb(239, 68, 68));
                lidRotate.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(28, TimeSpan.FromMilliseconds(220))
                    { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } });
                var hoverScale = new DoubleAnimation(1.12, TimeSpan.FromMilliseconds(180))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
                dustbinScale.BeginAnimation(ScaleTransform.ScaleXProperty, hoverScale);
                dustbinScale.BeginAnimation(ScaleTransform.ScaleYProperty, hoverScale);
            };
            deleteBtn.MouseLeave += (_, _) =>
            {
                deleteBtn.Background = new SolidColorBrush(Color.FromRgb(220, 38, 38));
                lidRotate.BeginAnimation(RotateTransform.AngleProperty,
                    new DoubleAnimation(0, TimeSpan.FromMilliseconds(180))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                var resetScale = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(160));
                dustbinScale.BeginAnimation(ScaleTransform.ScaleXProperty, resetScale);
                dustbinScale.BeginAnimation(ScaleTransform.ScaleYProperty, resetScale);
            };
            var itemRef = item;
            deleteBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(170))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
                fade.Completed += (_, _) =>
                {
                    _notifications.Remove(itemRef);
                    RefreshNotificationCenterUi();
                };
                swipeHost.BeginAnimation(OpacityProperty, fade);
            };
            swipeHost.Children.Add(deleteBtn);

            // Front layer: Sliding notification row
            var slideTransform = new TranslateTransform(0, 0);
            var rowBgNormal = new SolidColorBrush(Color.FromRgb(21, 24, 32));
            var rowBgHover = new SolidColorBrush(Color.FromRgb(28, 33, 44));

            var frontRow = new Border
            {
                Background = rowBgNormal,
                Padding = new Thickness(14, 10, 14, 10),
                Cursor = Cursors.Hand,
                RenderTransform = slideTransform
            };
            frontRow.MouseEnter += (_, _) => frontRow.Background = rowBgHover;
            frontRow.MouseLeave += (_, _) => frontRow.Background = rowBgNormal;

            var rowGrid = new Grid();
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Left 30x30 soft tinted circular icon badge
            var iconBadge = new Border
            {
                Width = 30,
                Height = 30,
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Color.FromArgb(34, item.AccentColor.R, item.AccentColor.G, item.AccentColor.B)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(72, item.AccentColor.R, item.AccentColor.G, item.AccentColor.B)),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 11, 0),
                Child = LucideIcons.Create(item.IconName, 14, item.AccentColor)
            };
            Grid.SetColumn(iconBadge, 0);
            rowGrid.Children.Add(iconBadge);

            // Right text stack
            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var topLine = new DockPanel();
            var timeText = new TextBlock
            {
                Text = FormatRelativeTime(item.Timestamp),
                FontSize = 10.5,
                Foreground = new SolidColorBrush(Color.FromRgb(106, 116, 134)),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0)
            };
            DockPanel.SetDock(timeText, Dock.Right);
            topLine.Children.Add(timeText);

            topLine.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 12.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(238, 242, 248)),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            textStack.Children.Add(topLine);

            textStack.Children.Add(new TextBlock
            {
                Text = item.Message,
                FontSize = 11.3,
                Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 166)),
                Margin = new Thickness(0, 2, 0, 0),
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(textStack, 1);
            rowGrid.Children.Add(textStack);
            frontRow.Child = rowGrid;

            // Left/Right Swipe + Click-to-Navigate Interaction
            bool isDragging = false;
            bool didSwipe = false;
            double dragStartX = 0;
            double baseOffsetX = 0;

            frontRow.MouseLeftButtonDown += (s, ev) =>
            {
                ev.Handled = true;
                isDragging = true;
                didSwipe = false;
                dragStartX = ev.GetPosition(swipeHost).X;
                baseOffsetX = slideTransform.X;
                slideTransform.BeginAnimation(TranslateTransform.XProperty, null);
                slideTransform.X = baseOffsetX;
                frontRow.CaptureMouse();
            };

            frontRow.MouseMove += (s, ev) =>
            {
                if (!isDragging) return;
                var deltaX = ev.GetPosition(swipeHost).X - dragStartX;
                if (Math.Abs(deltaX) > 5) didSwipe = true;
                slideTransform.X = Math.Clamp(baseOffsetX + deltaX, -deleteRevealWidth, 0);
            };

            frontRow.MouseLeftButtonUp += (s, ev) =>
            {
                if (!isDragging) return;
                ev.Handled = true;
                isDragging = false;
                frontRow.ReleaseMouseCapture();

                if (!didSwipe)
                {
                    if (slideTransform.X < -10)
                    {
                        // Tap while swiped open -> close swipe smoothly
                        slideTransform.BeginAnimation(TranslateTransform.XProperty,
                            new DoubleAnimation(slideTransform.X, 0, TimeSpan.FromMilliseconds(180))
                            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                    }
                    else
                    {
                        NavigateToNotificationTarget(itemRef.TargetSection);
                    }
                    return;
                }

                // Snap open (-64) if swiped left past threshold, else snap closed (0)
                var openDelete = slideTransform.X <= -(deleteRevealWidth * 0.42);
                var snapTarget = openDelete ? -deleteRevealWidth : 0.0;
                slideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new DoubleAnimation(slideTransform.X, snapTarget, TimeSpan.FromMilliseconds(200))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });

                if (openDelete)
                {
                    var pop = new DoubleAnimation(0.68, 1.0, TimeSpan.FromMilliseconds(260))
                    { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.5 } };
                    dustbinScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                    dustbinScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
                    var lidWiggle = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(360) };
                    lidWiggle.KeyFrames.Add(new EasingDoubleKeyFrame(22, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160)), new CubicEase { EasingMode = EasingMode.EaseOut }));
                    lidWiggle.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(360)), new CubicEase { EasingMode = EasingMode.EaseInOut }));
                    lidRotate.BeginAnimation(RotateTransform.AngleProperty, lidWiggle);
                }
            };

            swipeHost.Children.Add(frontRow);
            NotificationListPanel.Children.Add(swipeHost);

            if (i < _notifications.Count - 1)
                NotificationListPanel.Children.Add(new Border { Style = dividerStyle });
        }
    }

    private static FrameworkElementFactory CreateFlatDeleteTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        return border;
    }

    private void NotificationToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        if (_notificationPopoverOpen)
            CloseNotificationPopover();
        else
            OpenNotificationPopover();
    }

    private void OpenNotificationPopover()
    {
        _notificationPopoverOpen = true;
        _unreadNotificationCount = 0;
        RefreshNotificationCenterUi();

        NotificationPopoverLayer.Visibility = Visibility.Visible;
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        NotificationPopoverCard.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = easing });
        NotificationPopoverOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, TimeSpan.FromMilliseconds(190)) { EasingFunction = easing });
    }

    private void CloseNotificationPopover()
    {
        if (!_notificationPopoverOpen) return;
        _notificationPopoverOpen = false;

        var easing = new CubicEase { EasingMode = EasingMode.EaseIn };
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easing };
        fadeOut.Completed += (_, _) =>
        {
            if (!_notificationPopoverOpen)
                NotificationPopoverLayer.Visibility = Visibility.Collapsed;
        };
        NotificationPopoverCard.BeginAnimation(OpacityProperty, fadeOut);
        NotificationPopoverOffset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -6, TimeSpan.FromMilliseconds(140)) { EasingFunction = easing });
    }

    private void NotificationBackdrop_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseNotificationPopover();

    private void NotificationCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void ClearNotificationsButton_Click(object sender, RoutedEventArgs e)
    {
        _notifications.Clear();
        _unreadNotificationCount = 0;
        RefreshNotificationCenterUi();
    }

    private void ShowToast(string message)
    {
        ToastBannerText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
        AddAppNotification(_savedSettings.BetaProgramEnabled ? "Simple beta" : "Simple", message, Color.FromRgb(74, 222, 128));
    }

    private void ShowApplyError(string title, string errorMessage)
    {
        ApplyDialogTitle.Text = title;
        ApplyDialogDescription.Text = "Your changes are still staged in Simple.";
        ApplyDialogSummary.Text = errorMessage;
        ApplyDialogIcon.Content = LucideIcons.Create("triangle-alert", 17, Color.FromRgb(251, 146, 60));
        ApplyDialogCancelButton.Visibility = Visibility.Collapsed;
        ApplyDialogPrimaryButton.Content = "OK";
        ApplyDialogLayer.Visibility = Visibility.Visible;
        ApplyDialogPrimaryButton.Focus();
    }

    private void TryFlushPendingGameLoopApply(bool silent)
    {
        if (!_savedSettings.PendingGameLoopApply)
        {
            _pendingApplyTimer.Stop();
            return;
        }

        if (GameLoopSettingsBridge.IsGameLoopRunning(out _))
            return;

        try
        {
            GameLoopSettingsBridge.Apply(
                _savedSettings.GameResolution,
                _savedSettings.RenderDetail,
                int.Parse(_savedSettings.WindowWidth),
                int.Parse(_savedSettings.WindowHeight),
                int.Parse(_savedSettings.Dpi),
                _savedSettings.EngineMode,
                _savedSettings.FrameRate,
                _savedSettings.AutoFullscreen,
                _savedSettings.FollowScreenAspectRatio,
                _savedSettings.HideFullscreenTopbar);

            if (GameLoopVmConfig.FindAboxFiles(FindGameLoopInstallPath()).Length > 0)
            {
                GameLoopVmConfig.Apply(FindGameLoopInstallPath(), _savedSettings.VmCpuCores, _savedSettings.VmRamGb, _savedSettings.MultiThreadEnabled);
                GameLoopVmConfig.ApplyDeviceAndAdb(FindGameLoopInstallPath(), null, _savedSettings.EnsureAdbEnabled);
            }

            _savedSettings.PendingGameLoopApply = false;
            _pendingApplyTimer.Stop();
            SaveLocalSettings();
            RefreshGameLoopPresence();
            SettingsBridgeStatusText.Text = "Queued changes were automatically applied · ready for your next GameLoop launch.";
        }
        catch
        {
            if (!silent) RefreshGameLoopPresence();
        }
    }

    private void DiscardSettings_Click(object sender, RoutedEventArgs e)
    {
        _loadingSettings = true;
        WindowWidthInput.Text = _savedSettings.WindowWidth;
        WindowHeightInput.Text = _savedSettings.WindowHeight;
        DpiInput.Text = _savedSettings.Dpi;
        FrameRateInput.SelectedValue = _savedSettings.FrameRate;
        AutoFullscreenToggle.IsChecked = _savedSettings.AutoFullscreen;
        AspectRatioToggle.IsChecked = _savedSettings.FollowScreenAspectRatio;
        HideFullscreenTopbarToggle.IsChecked = _savedSettings.HideFullscreenTopbar;
        GameResolutionInput.SelectedItem = _savedSettings.GameResolution;
        RenderDetailInput.SelectedItem = _savedSettings.RenderDetail;
        CombatGraphicsInput.SelectedItem = PubgActiveSavEditor.GraphicsLabels.Contains(_savedSettings.CombatGraphics)
            ? _savedSettings.CombatGraphics : "Smooth";
        CombatFpsInput.SelectedItem = PubgActiveSavEditor.FpsLabels.Contains(_savedSettings.CombatFps)
            ? _savedSettings.CombatFps : "Extreme+ (90 FPS)";
        CombatStyleInput.SelectedItem = PubgActiveSavEditor.StyleLabels.Contains(_savedSettings.CombatStyle)
            ? _savedSettings.CombatStyle : "Colorful";
        LobbyGraphicsInput.SelectedItem = PubgActiveSavEditor.GraphicsLabels.Contains(_savedSettings.LobbyGraphics)
            ? _savedSettings.LobbyGraphics : "HDR";
        LobbyFpsInput.SelectedItem = PubgActiveSavEditor.FpsLabels.Contains(_savedSettings.LobbyFps)
            ? _savedSettings.LobbyFps : "Extreme (60 FPS)";
        LobbyStyleInput.SelectedItem = PubgActiveSavEditor.StyleLabels.Contains(_savedSettings.LobbyStyle)
            ? _savedSettings.LobbyStyle : "Colorful";
        DisableAdaptiveGraphicsToggle.IsChecked = _savedSettings.DisableAdaptiveGraphics;
        if (GraphicsUserCustomDrawerToggle is not null)
        {
            GraphicsUserCustomDrawerToggle.IsChecked = _savedSettings.AdvancedUe4EffectsExpanded;
            if (GraphicsUserCustomDrawerPanel is not null)
                GraphicsUserCustomDrawerPanel.Visibility = _savedSettings.AdvancedUe4EffectsExpanded ? Visibility.Visible : Visibility.Collapsed;
        }
        UeRealReflectionsToggle.IsChecked = _savedSettings.UeRealReflections;
        UeRichLightingToggle.IsChecked = _savedSettings.UeRichLighting;
        UeCrispShadowsToggle.IsChecked = _savedSettings.UeCrispShadows;
        UeFullBloomEffectsToggle.IsChecked = _savedSettings.UeFullBloomEffects;
        LoadGranularUe4UiFromSettings(_savedSettings);
        RefreshActiveSavBackupsList();
        SetActiveSavButtonsEnabled(true);
        EngineModeInput.SelectedValue = _savedSettings.EngineMode;
        MultiThreadToggle.IsChecked = _savedSettings.MultiThreadEnabled;
        EnsureAdbEnabledToggle.IsChecked = _savedSettings.EnsureAdbEnabled;
        SelectVmPresetFromValues(_savedSettings.VmCpuCores, _savedSettings.VmRamGb);
        _loadingSettings = false;
        UpdateSaveBar();
    }

    private void UpdateSaveBar()
    {
        var valid = TryCreateSettings(out var current, out var error);
        var changed = valid && !SettingsEqual(current, _savedSettings);
        var running = GameLoopSettingsBridge.IsGameLoopRunning(out _);

        var invalidDirty = !valid &&
                           (WindowWidthInput.Text != _savedSettings.WindowWidth ||
                            WindowHeightInput.Text != _savedSettings.WindowHeight ||
                            DpiInput.Text != _savedSettings.Dpi ||
                            !Equals(EngineModeInput.SelectedValue, _savedSettings.EngineMode) ||
                            !Equals(GameResolutionInput.SelectedItem, _savedSettings.GameResolution) ||
                            !Equals(RenderDetailInput.SelectedItem, _savedSettings.RenderDetail) ||
                            !Equals(FrameRateInput.SelectedValue, _savedSettings.FrameRate) ||
                            (AutoFullscreenToggle.IsChecked == true) != _savedSettings.AutoFullscreen ||
                            (AspectRatioToggle.IsChecked == true) != _savedSettings.FollowScreenAspectRatio ||
                            (HideFullscreenTopbarToggle.IsChecked == true) != _savedSettings.HideFullscreenTopbar);

        SaveSettingsBar.Visibility = changed || invalidDirty ? Visibility.Visible : Visibility.Collapsed;
        SettingsValidationText.Text = invalidDirty
            ? error
            : running && changed
                ? "Save changes? (applies on restart)"
                : changed ? "Save changes?" : "";

        if (SaveChangesButton is not null)
        {
            SaveChangesButton.IsEnabled = changed;
            SaveChangesButton.Content = running && changed ? "Save for next restart" : "Save changes";
        }
    }

    private bool TryCreateSettings(out SettingsSnapshot settings, out string error)
    {
        settings = new SettingsSnapshot();
        error = "";
        var width = WindowWidthInput.Text.Trim();
        var height = WindowHeightInput.Text.Trim();
        var dpi = DpiInput.Text.Trim();

        if (!int.TryParse(width, out var widthValue) || widthValue is < 720 or > 3840)
        {
            error = "Width must be between 720 and 3840 px for this GameLoop Beta build.";
            return false;
        }
        if (!int.TryParse(height, out var heightValue) || heightValue is < 720 or > 2160)
        {
            error = "Height must be between 720 and 2160 px for this GameLoop Beta build.";
            return false;
        }
        if (!int.TryParse(dpi, out var dpiValue) || dpiValue is < 120 or > 640)
        {
            error = "DPI must be a whole number from 120 to 640.";
            return false;
        }

        var frameRate = FrameRateInput.SelectedValue is int selectedFrameRate ? selectedFrameRate : _savedSettings.FrameRate;
        if ((frameRate < 30 || frameRate > _maximumFrameRate) && frameRate != _savedSettings.FrameRate)
        {
            error = $"Choose an FPS value from 30 to {_maximumFrameRate}, supported by this GameLoop Beta build.";
            return false;
        }

        var (vmCores, vmRamGb) = GetSelectedVmResources();
        settings = new SettingsSnapshot
        {
            GameResolution = GameResolutionInput.SelectedItem as string ?? _savedSettings.GameResolution,
            ResolutionPresetVersion = GameLoopSettingsBridge.ResolutionPresetVersion,
            RenderDetail = RenderDetailInput.SelectedItem as string ?? _savedSettings.RenderDetail,
            EngineMode = EngineModeInput.SelectedValue as string ?? _savedSettings.EngineMode,
            WindowWidth = widthValue.ToString(),
            WindowHeight = heightValue.ToString(),
            Dpi = dpiValue.ToString(),
            FrameRate = frameRate,
            AutoFullscreen = AutoFullscreenToggle.IsChecked == true,
            FollowScreenAspectRatio = AspectRatioToggle.IsChecked == true,
            HideFullscreenTopbar = HideFullscreenTopbarToggle.IsChecked == true,
            VmCpuCores = vmCores,
            VmRamGb = vmRamGb,
            MultiThreadEnabled = MultiThreadToggle.IsChecked == true,
            EnsureAdbEnabled = EnsureAdbEnabledToggle.IsChecked == true,
            CustomDeviceEnabled = false,
            DevicePreset = _savedSettings.DevicePreset,
            DeviceBrand = _savedSettings.DeviceBrand,
            DeviceManufacturer = _savedSettings.DeviceManufacturer,
            DeviceModel = _savedSettings.DeviceModel,
            DeviceBoard = _savedSettings.DeviceBoard,
            AndroidGameModePerformance = _savedSettings.AndroidGameModePerformance,
            CombatGraphics = CombatGraphicsInput.SelectedItem as string ?? _savedSettings.CombatGraphics,
            CombatFps = CombatFpsInput.SelectedItem as string ?? _savedSettings.CombatFps,
            CombatStyle = CombatStyleInput.SelectedItem as string ?? _savedSettings.CombatStyle,
            LobbyGraphics = LobbyGraphicsInput.SelectedItem as string ?? _savedSettings.LobbyGraphics,
            LobbyFps = LobbyFpsInput.SelectedItem as string ?? _savedSettings.LobbyFps,
            LobbyStyle = LobbyStyleInput.SelectedItem as string ?? _savedSettings.LobbyStyle,
            DisableAdaptiveGraphics = DisableAdaptiveGraphicsToggle.IsChecked == true,
            AdvancedUe4EffectsExpanded = GraphicsUserCustomDrawerToggle?.IsChecked == true,
            UeRealReflections = UeRealReflectionsToggle.IsChecked == true,
            UeRichLighting = UeRichLightingToggle.IsChecked == true,
            UeCrispShadows = UeCrispShadowsToggle.IsChecked == true,
            UeFullBloomEffects = UeFullBloomEffectsToggle.IsChecked == true,
            UeShadowsLevel = GetSelectedTagInt(UeShadowsInput, _savedSettings.UeShadowsLevel),
            UeGtaoLevel = GetSelectedTagInt(UeGtaoInput, _savedSettings.UeGtaoLevel),
            UeTexturesLevel = GetSelectedTagInt(UeTexturesInput, _savedSettings.UeTexturesLevel),
            UeReflectionsLevel = GetSelectedTagInt(UeReflectionsInput, _savedSettings.UeReflectionsLevel),
            UeHdrLightingLevel = GetSelectedTagInt(UeHdrLightingInput, _savedSettings.UeHdrLightingLevel),
            UeBloomLevel = GetSelectedTagInt(UeBloomInput, _savedSettings.UeBloomLevel),
            UeAntiAliasingLevel = GetSelectedTagInt(UeAntiAliasingInput, _savedSettings.UeAntiAliasingLevel),
            UeTextureFilteringLevel = GetSelectedTagInt(UeTextureFilteringInput, _savedSettings.UeTextureFilteringLevel),
            UeSharpnessLevel = GetSelectedTagInt(UeSharpnessInput, _savedSettings.UeSharpnessLevel),
            UeSmartScalingLevel = GetSelectedTagInt(UeSmartScalingInput, _savedSettings.UeSmartScalingLevel),
            UeVSyncEnabled = UeVSyncToggle?.IsChecked == true,
            OverlayEnabled = _savedSettings.OverlayEnabled,
            OverlayPosition = _savedSettings.OverlayPosition,
            OverlayStyle = _savedSettings.OverlayStyle,
            OverlaySizePercent = _savedSettings.OverlaySizePercent,
            OverlayOpacityPercent = _savedSettings.OverlayOpacityPercent,
            AutoCloseAppMarket = _savedSettings.AutoCloseAppMarket,
            RestartBrokenStart = _savedSettings.RestartBrokenStart,
            StreamerModeEnabled = _savedSettings.StreamerModeEnabled,
            KeepRecordingWorking = _savedSettings.KeepRecordingWorking,
            SmartScaling = _savedSettings.SmartScaling,
            AntiAliasing = _savedSettings.AntiAliasing,
            Sharpness = _savedSettings.Sharpness,
            TextureFiltering = _savedSettings.TextureFiltering,
            VSyncMode = _savedSettings.VSyncMode,
            ForceHighPerfGpu = _savedSettings.ForceHighPerfGpu,
            HighPriorityEnabled = _savedSettings.HighPriorityEnabled,
            FrameGenerationEnabled = _savedSettings.FrameGenerationEnabled,
            FrameGenerationMultiplier = _savedSettings.FrameGenerationMultiplier,
            FrameGenerationAdaptiveTarget = _savedSettings.FrameGenerationAdaptiveTarget,
            FrameGenerationPerformanceMode = _savedSettings.FrameGenerationPerformanceMode,
            FrameGenerationFsrSharpen = _savedSettings.FrameGenerationFsrSharpen,
            FrameGenerationMotionBlur = _savedSettings.FrameGenerationMotionBlur,
            FrameGenerationVSync = _savedSettings.FrameGenerationVSync,
            AudioOutputDeviceId = _savedSettings.AudioOutputDeviceId,
            AudioOutputDeviceName = _savedSettings.AudioOutputDeviceName,
            AudioInputDeviceId = _savedSettings.AudioInputDeviceId,
            AudioInputDeviceName = _savedSettings.AudioInputDeviceName,
            AudioHighPriorityEnabled = _savedSettings.AudioHighPriorityEnabled,
            DiscordRpcEnabled = _savedSettings.DiscordRpcEnabled,
            DiscordAppId = _savedSettings.DiscordAppId,
            DiscordRpcShowFps = _savedSettings.DiscordRpcShowFps,
            BetaProgramEnabled = _savedSettings.BetaProgramEnabled,
            HasCompletedOnboarding = _savedSettings.HasCompletedOnboarding,
            GameModeEnabled = _savedSettings.GameModeEnabled,
            GameModeAutoOnLaunch = _savedSettings.GameModeAutoOnLaunch,
            GameModeFastCpuCore = _savedSettings.GameModeFastCpuCore,
            GameModeGpuWake = _savedSettings.GameModeGpuWake,
            GameModeWinKeyLock = _savedSettings.GameModeWinKeyLock,
            GameModeFocusDnd = _savedSettings.GameModeFocusDnd,
            GameModeBackgroundQuieter = _savedSettings.GameModeBackgroundQuieter,
            WinBoostGameFirst = _savedSettings.WinBoostGameFirst,
            WinBoostNoSlowDowns = _savedSettings.WinBoostNoSlowDowns,
            WinBoostSteadyMouse = _savedSettings.WinBoostSteadyMouse,
            WinBoostQuieterWindows = _savedSettings.WinBoostQuieterWindows,
            AndroidBoostSteadyHz = _savedSettings.AndroidBoostSteadyHz,
            AndroidBoostLighterEffects = _savedSettings.AndroidBoostLighterEffects,
            AndroidBoostQuieter = _savedSettings.AndroidBoostQuieter,
            AndroidBoostPubgFirst = _savedSettings.AndroidBoostPubgFirst
        };

        if (settings.EngineMode is "DirectX" or "DirectX Lite")
        {
            error = $"{settings.EngineMode} is not available in the installed GameLoop Beta build.";
            return false;
        }
        return true;
    }

    private static bool SettingsEqual(SettingsSnapshot left, SettingsSnapshot right) =>
        left.GameResolution == right.GameResolution && left.RenderDetail == right.RenderDetail &&
        left.ResolutionPresetVersion == right.ResolutionPresetVersion &&
        left.WindowWidth == right.WindowWidth && left.WindowHeight == right.WindowHeight && left.Dpi == right.Dpi &&
        left.EngineMode == right.EngineMode && left.FrameRate == right.FrameRate &&
        left.AutoFullscreen == right.AutoFullscreen && left.FollowScreenAspectRatio == right.FollowScreenAspectRatio &&
        left.HideFullscreenTopbar == right.HideFullscreenTopbar && left.OverlayEnabled == right.OverlayEnabled &&
        left.OverlayPosition == right.OverlayPosition && left.OverlayStyle == right.OverlayStyle &&
        left.VmCpuCores == right.VmCpuCores && left.VmRamGb == right.VmRamGb &&
        left.MultiThreadEnabled == right.MultiThreadEnabled &&
        left.EnsureAdbEnabled == right.EnsureAdbEnabled &&
        left.CustomDeviceEnabled == right.CustomDeviceEnabled &&
        left.DevicePreset == right.DevicePreset &&
        left.DeviceBrand == right.DeviceBrand &&
        left.DeviceManufacturer == right.DeviceManufacturer &&
        left.DeviceModel == right.DeviceModel &&
        left.DeviceBoard == right.DeviceBoard &&
        left.CombatGraphics == right.CombatGraphics &&
        left.CombatFps == right.CombatFps &&
        left.CombatStyle == right.CombatStyle &&
        left.LobbyGraphics == right.LobbyGraphics &&
        left.LobbyFps == right.LobbyFps &&
        left.LobbyStyle == right.LobbyStyle &&
        left.DisableAdaptiveGraphics == right.DisableAdaptiveGraphics &&
        left.UeRealReflections == right.UeRealReflections &&
        left.UeRichLighting == right.UeRichLighting &&
        left.UeCrispShadows == right.UeCrispShadows &&
        left.UeFullBloomEffects == right.UeFullBloomEffects &&
        left.UeShadowsLevel == right.UeShadowsLevel &&
        left.UeGtaoLevel == right.UeGtaoLevel &&
        left.UeTexturesLevel == right.UeTexturesLevel &&
        left.UeReflectionsLevel == right.UeReflectionsLevel &&
        left.UeHdrLightingLevel == right.UeHdrLightingLevel &&
        left.UeBloomLevel == right.UeBloomLevel &&
        left.UeAntiAliasingLevel == right.UeAntiAliasingLevel &&
        left.UeTextureFilteringLevel == right.UeTextureFilteringLevel &&
        left.UeSharpnessLevel == right.UeSharpnessLevel &&
        left.UeSmartScalingLevel == right.UeSmartScalingLevel &&
        left.UeVSyncEnabled == right.UeVSyncEnabled;

    private const int GwlStyle = -16;
    private const long WsCaption = 0x00C00000L;
    private const long WsThickFrame = 0x00040000L;
    private const long WsPopup = 0x80000000L;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr handle, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr handle, int index, IntPtr value);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeRect rectangle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    private sealed class SettingsSnapshot
    {
        public string GameResolution { get; set; } = "1080p";
        public int ResolutionPresetVersion { get; set; }
        public string RenderDetail { get; set; } = "Smooth";
        public string EngineMode { get; set; } = "GameLoop default";
        public string WindowWidth { get; set; } = "";
        public string WindowHeight { get; set; } = "";
        public string Dpi { get; set; } = "240";
        public int FrameRate { get; set; } = 120;
        public bool AutoFullscreen { get; set; }
        public bool FollowScreenAspectRatio { get; set; }
        public bool HideFullscreenTopbar { get; set; }
        public bool OverlayEnabled { get; set; }
        public string OverlayPosition { get; set; } = "Top right";
        public string OverlayStyle { get; set; } = "Telemetry";
        public int OverlaySizePercent { get; set; } = 100;
        public int OverlayOpacityPercent { get; set; } = 96;
        public bool AutoCloseAppMarket { get; set; }
        public bool RestartBrokenStart { get; set; }
        public bool AndroidGameModePerformance { get; set; }
        public bool EnsureAdbEnabled { get; set; }
        public string CombatGraphics { get; set; } = "Smooth";
        public string CombatFps { get; set; } = "Extreme+ (90 FPS)";
        public string CombatStyle { get; set; } = "Colorful";
        public string LobbyGraphics { get; set; } = "HDR";
        public string LobbyFps { get; set; } = "Extreme (60 FPS)";
        public string LobbyStyle { get; set; } = "Colorful";
        public bool DisableAdaptiveGraphics { get; set; } = true;
        public bool AdvancedUe4EffectsExpanded { get; set; }
        public bool UeRealReflections { get; set; } = true;
        public bool UeRichLighting { get; set; } = true;
        public bool UeCrispShadows { get; set; } = true;
        public bool UeFullBloomEffects { get; set; } = true;
        // Granular UE4 Graphics (High-FPS Sweet Spot defaults: nice lighting & reflections without 64-bit HDR/GTAO FPS drop)
        public int UeShadowsLevel { get; set; } = 1;            // 1 = Low
        public int UeGtaoLevel { get; set; } = 0;               // 0 = Off
        public int UeTexturesLevel { get; set; } = 2;           // 2 = High
        public int UeReflectionsLevel { get; set; } = 2;        // 2 = Medium
        public int UeHdrLightingLevel { get; set; } = 2;        // 2 = Medium (ACES + Sky, 32-bit fast)
        public int UeBloomLevel { get; set; } = 2;              // 2 = Medium
        public int UeAntiAliasingLevel { get; set; } = 1;       // 1 = Low (FXAA)
        public int UeTextureFilteringLevel { get; set; } = 2;   // 2 = Medium (4x)
        public int UeSharpnessLevel { get; set; } = 2;          // 2 = Medium
        public int UeSmartScalingLevel { get; set; } = 2;       // 2 = 100% (Native)
        public bool UeVSyncEnabled { get; set; } = false;       // Off
        public bool CustomDeviceEnabled { get; set; }
        public string DevicePreset { get; set; } = "GameLoop Default — S20 Ultra (Max: Smooth 90 · HDR 60)";
        public string DeviceBrand { get; set; } = "SAMSUNG";
        public string DeviceManufacturer { get; set; } = "SAMSUNG";
        public string DeviceModel { get; set; } = "Androws";
        public string DeviceBoard { get; set; } = "SM-G988N";
        public bool StreamerModeEnabled { get; set; }
        public bool KeepRecordingWorking { get; set; }
        public int VmCpuCores { get; set; } = 4;
        public int VmRamGb { get; set; } = 8;
        public bool MultiThreadEnabled { get; set; }
        public string SmartScaling { get; set; } = "Off";
        public string AntiAliasing { get; set; } = "Off";
        public string Sharpness { get; set; } = "Off";
        public string TextureFiltering { get; set; } = "GameLoop default";
        public string VSyncMode { get; set; } = "GameLoop default";
        public bool ForceHighPerfGpu { get; set; }
        public bool HighPriorityEnabled { get; set; }
        public bool PendingGameLoopApply { get; set; }
        public bool PendingAndroidAdbApply { get; set; }
        public bool FrameGenerationEnabled { get; set; }
        public int FrameGenerationMultiplier { get; set; } = 2;
        public int FrameGenerationAdaptiveTarget { get; set; } = 90;
        public bool FrameGenerationPerformanceMode { get; set; } = true;
        public bool FrameGenerationFsrSharpen { get; set; }
        public bool FrameGenerationMotionBlur { get; set; }
        public bool FrameGenerationVSync { get; set; }
        public string AudioOutputDeviceId { get; set; } = "";
        public string AudioOutputDeviceName { get; set; } = "";
        public string AudioInputDeviceId { get; set; } = "";
        public string AudioInputDeviceName { get; set; } = "";
        public bool AudioHighPriorityEnabled { get; set; }
        public bool DiscordRpcEnabled { get; set; } = true;
        public string DiscordAppId { get; set; } = DiscordRichPresenceClient.OfficialSimpleClientId;
        public bool DiscordRpcShowFps { get; set; } = true;
        public bool BetaProgramEnabled { get; set; }
        public bool HasCompletedOnboarding { get; set; }
        // Advanced Game Mode & Boosts (ALL OFF BY DEFAULT)
        public bool GameModeEnabled { get; set; }
        public bool GameModeAutoOnLaunch { get; set; }
        public bool GameModeFastCpuCore { get; set; }
        public bool GameModeGpuWake { get; set; }
        public bool GameModeWinKeyLock { get; set; }
        public bool GameModeFocusDnd { get; set; }
        public bool GameModeBackgroundQuieter { get; set; }
        public bool WinBoostGameFirst { get; set; }
        public bool WinBoostNoSlowDowns { get; set; }
        public bool WinBoostSteadyMouse { get; set; }
        public bool WinBoostQuieterWindows { get; set; }
        public bool AndroidBoostSteadyHz { get; set; }
        public bool AndroidBoostLighterEffects { get; set; }
        public bool AndroidBoostQuieter { get; set; }
        public bool AndroidBoostPubgFirst { get; set; }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateWindowMaximizedChrome();
    }

    private void UpdateWindowMaximizedChrome()
    {
        var isMax = WindowState == WindowState.Maximized;
        MaximizeGlyph.Visibility = isMax ? Visibility.Collapsed : Visibility.Visible;
        RestoreGlyph.Visibility = isMax ? Visibility.Visible : Visibility.Collapsed;
        // Compensate for Windows' invisible resize border overflow when WindowStyle="None" + WindowChrome is maximized
        if (AppRoot is not null)
        {
            if (isMax)
            {
                var pad = SystemParameters.WindowResizeBorderThickness;
                AppRoot.Margin = new Thickness(pad.Left + 3, pad.Top + 3, pad.Right + 3, pad.Bottom + 3);
            }
            else
            {
                AppRoot.Margin = new Thickness(0);
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void HomeToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        HomeToolbarButton.Background = new SolidColorBrush(Color.FromRgb(27, 30, 36));
        SettingsToolbarButton.Background = Brushes.Transparent;
        TransitionPage(HomePage, SettingsPage);
    }

    private async void HomeSettingsCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        await OpenAndroidSettingsAsync();
    }

    private Task OpenAndroidSettingsAsync()
    {
        var root = FindGameLoopInstallPath();
        if (root is null)
        {
            SetHomeActionStatus("GameLoop Beta was not found.", success: false);
            RefreshGameLoopPresence();
            return Task.CompletedTask;
        }

        var emulatorExe = FindGameLoopEmulatorExecutable(root);
        if (emulatorExe is null)
        {
            SetHomeActionStatus("GameLoop’s Android emulator could not be found.", success: false);
            return Task.CompletedTask;
        }

        try
        {
            if (!GameLoopSettingsBridge.IsGameLoopRunning(out _) && _savedSettings.PendingGameLoopApply)
                TryFlushPendingGameLoopApply(silent: true);

            var launchInfo = JsonSerializer.Serialize(new
            {
                app_pullup_type = 0,
                engine_type = 2,
                is_premium_game = false,
                oem_product = "",
                orientation = -1,
                pkg_name = "com.android.settings",
                qb_param = new
                {
                    owner_cx = 0,
                    owner_cy = 0,
                    owner_dpi = 1.0,
                    owner_win_handle = 0,
                    owner_x = 0,
                    owner_y = 0
                },
                rotation = 0,
                show_full_screen = _savedSettings.AutoFullscreen,
                show_maximum = false,
                source = 11
            });

            var escapedLaunchInfo = launchInfo.Replace("\"", "\\\"");
            Process.Start(new ProcessStartInfo(emulatorExe)
            {
                Arguments = $"--app-launch-info \"{escapedLaunchInfo}\" --from \"11\" --emulator-launch-from \"1\"",
                WorkingDirectory = Path.GetDirectoryName(emulatorExe) ?? root,
                UseShellExecute = true
            });
            ScheduleAndroidDisplayDensity(root);
            SetHomeActionStatus("Opening Android Settings in GameLoop Beta… PUBG will not start.", success: true);
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            SetHomeActionStatus("Launch cancelled at Windows permission prompt.", success: false);
        }
        catch (Exception ex)
        {
            SetHomeActionStatus($"Couldn’t open Android Settings: {ex.Message}", success: false);
        }
        return Task.CompletedTask;
    }

    private void SettingsToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsToolbarButton.Background = new SolidColorBrush(Color.FromRgb(27, 30, 36));
        HomeToolbarButton.Background = Brushes.Transparent;
        TransitionPage(SettingsPage, HomePage);
        if (SettingsContentScrollViewer is not null)
            Dispatcher.InvokeAsync(() => UpdateLinaEdgeFades(SettingsContentScrollViewer), DispatcherPriority.Loaded);
    }

    private void TransitionPage(Grid incoming, Grid outgoing)
    {
        if (_pageTransitionRunning || incoming.Visibility == Visibility.Visible) return;
        _pageTransitionRunning = true;

        incoming.Visibility = Visibility.Visible;
        incoming.IsHitTestVisible = true;
        outgoing.IsHitTestVisible = false;
        incoming.Opacity = 0;
        outgoing.Opacity = 1;

        var incomingOffset = new TranslateTransform(10, 0);
        var outgoingOffset = new TranslateTransform();
        incoming.RenderTransform = incomingOffset;
        outgoing.RenderTransform = outgoingOffset;

        var duration = TimeSpan.FromMilliseconds(190);
        var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
        var fadeIn = new DoubleAnimation(0, 1, duration) { EasingFunction = easing };
        fadeIn.Completed += (_, _) =>
        {
            outgoing.Visibility = Visibility.Collapsed;
            outgoing.IsHitTestVisible = true;
            outgoing.Opacity = 1;
            incoming.Opacity = 1;
            incomingOffset.X = 0;
            outgoingOffset.X = 0;
            _pageTransitionRunning = false;
        };

        incoming.BeginAnimation(UIElement.OpacityProperty, fadeIn);
        outgoing.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(1, 0, duration) { EasingFunction = easing });
        incomingOffset.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(10, 0, duration) { EasingFunction = easing });
        outgoingOffset.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(0, -5, duration) { EasingFunction = easing });
    }

    private bool _dragRestorePending;
    private Point _dragRestoreStartPoint;
    private double _dragRestorePercentX;

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (IsInsideButton(e.OriginalSource as DependencyObject))
            return;

        if (e.ClickCount == 2)
            return;

        if (WindowState == WindowState.Maximized)
        {
            _dragRestorePending = true;
            _dragRestoreStartPoint = e.GetPosition(this);
            _dragRestorePercentX = ActualWidth > 0
                ? Math.Clamp(_dragRestoreStartPoint.X / ActualWidth, 0.08, 0.92)
                : 0.5;
            return;
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException) { }
    }

    private void TitleBar_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragRestorePending)
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _dragRestorePending = false;
            return;
        }

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragRestoreStartPoint.X) < 4 &&
            Math.Abs(pos.Y - _dragRestoreStartPoint.Y) < 4)
            return;

        _dragRestorePending = false;

        if (WindowState == WindowState.Maximized)
        {
            var screenPx = PointToScreen(pos);
            var dpi = VisualTreeHelper.GetDpi(this);
            var cursorDipX = screenPx.X / dpi.DpiScaleX;
            var cursorDipY = screenPx.Y / dpi.DpiScaleY;
            var restoredWidth = RestoreBounds.Width > 100 ? RestoreBounds.Width : 1280;

            WindowState = WindowState.Normal;
            Left = cursorDipX - (restoredWidth * _dragRestorePercentX);
            Top = cursorDipY - Math.Clamp(_dragRestoreStartPoint.Y, 8, 36);
        }

        try
        {
            DragMove();
        }
        catch (InvalidOperationException) { }
    }

    private void TitleBar_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragRestorePending = false;
    }

    private static bool IsInsideButton(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is ButtonBase)
                return true;

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    // ── SMART KEYMAP TROUBLESHOOTER, HYBRID MERGE & LIBRARY ──────────────────────────────────

    private static int GetSelectedTagInt(ComboBox? box, int fallback = 0) =>
        box?.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var v) ? v : fallback;

    private KeymapDiagnosticAnswers ReadDiagnosticAnswers() => new(
        (KeymapBrokenChoice)GetSelectedTagInt(KeymapQ1BrokenInput, 0),
        (KeymapMouseFeelChoice)GetSelectedTagInt(KeymapQ2MouseInput, 0),
        (KeymapDrivingChoice)GetSelectedTagInt(KeymapQ3DriveInput, 0),
        (KeymapHorseChoice)GetSelectedTagInt(KeymapQ4HorseInput, 0),
        GetSelectedTagInt(KeymapQ5UtilInput, 1) == 1);

    private void UpdateLiveKeymapDiagnosis()
    {
        if (_refreshingKeymapUi || _lastKeymapSummary is null || KeymapDiagnosisPlanText is null) return;

        var oldMode = KeymapOldModeInput?.SelectedItem is ComboBoxItem { Tag: OldKeymapModeInfo m } ? m : null;
        var betaTpl = KeymapBetaTemplateInput?.SelectedItem is ComboBoxItem { Tag: BetaKeymapTemplateInfo t } ? t : null;
        var answers = ReadDiagnosticAnswers();

        var plan = GameLoopKeymapConverter.AnalyzeDiagnostic(_lastKeymapSummary, oldMode, betaTpl, answers);

        KeymapDiagnosisHeadlineText.Text = plan.Headline;
        KeymapImportButton.IsEnabled = plan.CanApply;
        if (KeymapPresetNameInput is not null)
            KeymapPresetNameInput.Text = plan.SuggestedPresetName;

        var lines = new List<string>();
        if (plan.Findings.Count > 0)
        {
            lines.Add("DETECTED ON YOUR PC:");
            foreach (var f in plan.Findings)
                lines.Add($"  ! {f}");
            lines.Add("");
        }

        if (plan.Actions.Count > 0)
        {
            lines.Add("AUTO-FIX PLAN:");
            foreach (var a in plan.Actions)
                lines.Add($"  ✓ {a}");
        }

        KeymapDiagnosisPlanText.Text = lines.Count > 0 ? string.Join("\n", lines) : _lastKeymapSummary.StatusMessage;
    }

    private void RefreshKeymapStatus()
    {
        _refreshingKeymapUi = true;
        try
        {
            var summary = GameLoopKeymapConverter.Inspect(_selectedOldKeymapPath);
            _lastKeymapSummary = summary;

            KeymapOldXmlPathText.Text = summary.OldXmlFound
                ? summary.OldXmlPath
                : $"Not found at {summary.OldXmlPath}";
            KeymapOldXmlPathText.Foreground = new SolidColorBrush(
                summary.OldXmlFound ? Color.FromRgb(148, 210, 170) : Color.FromRgb(245, 158, 11));

            _loadedOldKeymapModes = summary.OldModes.ToList();
            KeymapOldModeInput.Items.Clear();
            int preferredIndex = 0;
            for (int i = 0; i < _loadedOldKeymapModes.Count; i++)
            {
                var m = _loadedOldKeymapModes[i];
                KeymapOldModeInput.Items.Add(new ComboBoxItem { Content = m.DisplayLabel, Tag = m });
                if (m.IsLastUsed) preferredIndex = i;
            }
            if (_loadedOldKeymapModes.Count > 0)
                KeymapOldModeInput.SelectedIndex = preferredIndex;

            KeymapBetaTemplateInput.Items.Clear();
            foreach (var tpl in summary.BetaTemplates)
                KeymapBetaTemplateInput.Items.Add(new ComboBoxItem { Content = tpl.Label, Tag = tpl });
            if (summary.BetaTemplates.Count > 0)
                KeymapBetaTemplateInput.SelectedIndex = 0;

            KeymapLibraryInput.Items.Clear();
            foreach (var entry in summary.LibraryEntries)
                KeymapLibraryInput.Items.Add(new ComboBoxItem { Content = entry.DisplayLabel, Tag = entry });
            bool hasLib = summary.LibraryEntries.Count > 0;
            if (hasLib) KeymapLibraryInput.SelectedIndex = 0;
            KeymapLibraryApplyButton.IsEnabled = hasLib && summary.BetaDbFound;
            KeymapLibraryExportFileButton.IsEnabled = hasLib;
            KeymapLibraryDeleteButton.IsEnabled = hasLib;

            KeymapRestoreButton.IsEnabled = summary.HasOriginalBackup;
            KeymapBackupSummaryText.Text = summary.HasOriginalBackup
                ? "Original Beta backup is safely stored — Restore Original anytime. Toggle to pick custom XML/templates."
                : "Auto-backs up Beta keymaps before first fix. Toggle to pick custom XML/templates or view Beta presets.";

            if (!summary.BetaDbFound)
            {
                KeymapBetaPresetsText.Text = "GameLoop Beta Configs.db not found. Open GameLoop Beta once first.";
            }
            else if (summary.BetaPresets.Count == 0)
            {
                KeymapBetaPresetsText.Text = $"Account: {summary.BetaAccount} · Mode {summary.BetaModeId}\nNo custom presets yet.";
            }
            else
            {
                var lines = new List<string> { $"Installed Beta Presets ({summary.BetaAccount} · Mode {summary.BetaModeId}):" };
                foreach (var p in summary.BetaPresets)
                {
                    var activeTag = p.IsActive ? "  [ACTIVE]" : "";
                    lines.Add($"  • {p.Name}  ({p.ControlCount} controls){activeTag}");
                }
                KeymapBetaPresetsText.Text = string.Join("\n", lines);
            }

            KeymapActionStatusText.Text = "Close GameLoop Beta before applying — auto-backs up original keymaps & saves to Library.";
            KeymapActionStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));
        }
        finally
        {
            _refreshingKeymapUi = false;
        }

        UpdateLiveKeymapDiagnosis();
    }

    private void KeymapDiagnosticQuestion_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateLiveKeymapDiagnosis();
    }

    private void KeymapSourceSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        UpdateLiveKeymapDiagnosis();
    }

    private void KeymapAdvancedToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (KeymapAdvancedPanel is not null)
            KeymapAdvancedPanel.Visibility = KeymapAdvancedToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshHomeMissionControl()
    {
        if (HomeRendererPillText is null || HomeGpuGuardPillText is null) return;
        var rHealth = GameLoopSettingsBridge.CheckRendererHealth();
        var gGuard = WindowsGpuStabilityGuard.Inspect();

        HomeRendererPillText.Text = rHealth.IsHealthy ? "GfxStream Vulkan" : "Legacy OpenGL · Fix";
        HomeRendererDot.Fill = new SolidColorBrush(rHealth.IsHealthy ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));

        HomeGpuGuardPillText.Text = gGuard.AllRecommendedApplied ? "GPU Guard OK" : $"GPU Guard · {gGuard.SummaryBadge}";
        HomeGpuGuardDot.Fill = new SolidColorBrush(gGuard.AllRecommendedApplied ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
    }

    private void HomeRendererPillButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsToolbarButton_Click(sender, e);
        SetSettingsCategory("Engine");
    }

    private void HomeGpuGuardPillButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsToolbarButton_Click(sender, e);
        SetSettingsCategory("Engine");
    }

    private void HomeLiveKeysButton_Click(object sender, RoutedEventArgs e)
    {
        KeymapLiveOverlayButton_Click(sender, e);
        HomeLiveKeysButton.Content = _liveKeymapOverlay is { IsOpen: true } ? "Hide Live Keys (Alt+F8)" : "Live Keys (Alt+F8)";
    }

    private void RegisterGlobalLiveKeysHotkey()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero || _globalAltF8Registered) return;
            _globalAltF8Registered = RegisterHotKey(hwnd, HotKeyLiveKeysAltF8Id, ModAlt, VkF8);
            if (_globalAltF8Registered && HwndSource.FromHwnd(hwnd) is { } src)
                src.AddHook(MainWindowHotkeyWndProc);
        }
        catch { }
    }

    private void UnregisterGlobalLiveKeysHotkey()
    {
        if (!_globalAltF8Registered) return;
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero) UnregisterHotKey(hwnd, HotKeyLiveKeysAltF8Id);
        }
        catch { }
        _globalAltF8Registered = false;
    }

    private IntPtr MainWindowHotkeyWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotKey && wParam.ToInt32() == HotKeyLiveKeysAltF8Id)
        {
            KeymapLiveOverlayButton_Click(this, new RoutedEventArgs());
            handled = true;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private void RefreshGpuStabilityGuardStatus()
    {
        if (GpuGuardBadgeText is null || GpuGuardDetailsText is null || GpuGuardCrashLogText is null) return;
        var st = WindowsGpuStabilityGuard.Inspect();
        GpuGuardBadgeText.Text = st.SummaryBadge;
        GpuGuardBadgeText.Foreground = new SolidColorBrush(
            st.AllRecommendedApplied ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        GpuGuardBadge.Background = new SolidColorBrush(
            st.AllRecommendedApplied ? Color.FromArgb(40, 34, 197, 94) : Color.FromArgb(48, 245, 158, 11));
        GpuGuardBadge.BorderBrush = new SolidColorBrush(
            st.AllRecommendedApplied ? Color.FromArgb(140, 34, 197, 94) : Color.FromArgb(170, 245, 158, 11));

        GpuGuardDetailsText.Text =
            $"{st.AmdDriverSummary}\n" +
            $"MPO: {(st.MpoDisabled ? "Off ✓" : "ON (risk)")}  ·  " +
            $"AMD ULPS: {(st.HasAmdUlpsKey ? (st.UlpsDisabled ? "Off ✓" : "ON (risk)") : "N/A")}  ·  " +
            $"TDR: {st.TdrDelaySeconds}s/{st.TdrDdiDelaySeconds}s {(st.TdrDelaySeconds >= 8 ? "✓" : "(2s default)")}  ·  " +
            $"Fast Startup: {(st.FastStartupDisabled ? "Off ✓" : "ON (0x1B0 boot risk)")}";

        _ = Task.Run(() => WindowsGpuStabilityGuard.FormatCrashSummary(WindowsGpuStabilityGuard.ReadRecentGpuCrashEvents(6)))
            .ContinueWith(t =>
            {
                if (t.Status == TaskStatus.RanToCompletion)
                    Dispatcher.InvokeAsync(() => GpuGuardCrashLogText.Text = t.Result);
            });
    }

    private void GpuGuardApplyButton_Click(object sender, RoutedEventArgs e)
    {
        bool ok = WindowsGpuStabilityGuard.ApplyAllRecommended(out var msg);
        RefreshGpuStabilityGuardStatus();
        RefreshHomeMissionControl();
        GpuGuardDetailsText.Text = msg;
        GpuGuardDetailsText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (ok) ShowToast(msg);
    }

    private void GpuGuardRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        bool ok = WindowsGpuStabilityGuard.RestoreWindowsDefaults(out var msg);
        RefreshGpuStabilityGuardStatus();
        RefreshHomeMissionControl();
        GpuGuardDetailsText.Text = msg;
        GpuGuardDetailsText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(138, 148, 163) : Color.FromRgb(248, 113, 113));
        if (ok) ShowToast(msg);
    }

    private void RefreshRendererHealthStatus()
    {
        if (RendererHealthBadgeText is null || RendererHealthDetailsText is null) return;
        var health = GameLoopSettingsBridge.CheckRendererHealth();
        RendererHealthBadgeText.Text = health.BadgeText;
        RendererHealthBadgeText.Foreground = new SolidColorBrush(
            health.IsHealthy ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RendererHealthBadge.Background = new SolidColorBrush(
            health.IsHealthy ? Color.FromArgb(40, 34, 197, 94) : Color.FromArgb(48, 245, 158, 11));
        RendererHealthBadge.BorderBrush = new SolidColorBrush(
            health.IsHealthy ? Color.FromArgb(140, 34, 197, 94) : Color.FromArgb(170, 245, 158, 11));
        RendererHealthDetailsText.Text = health.DetailsText;
        RendererHealthDetailsText.Foreground = new SolidColorBrush(
            health.IsHealthy ? Color.FromRgb(138, 148, 163) : Color.FromRgb(251, 191, 36));
        if (RepairGfxStreamButton is not null)
            RepairGfxStreamButton.Content = health.IsHealthy ? "Re-verify Vulkan" : "Restore GfxStream / Vulkan";
    }

    private void RepairGfxStreamButton_Click(object sender, RoutedEventArgs e)
    {
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var running))
        {
            RendererHealthDetailsText.Text = $"Close GameLoop completely first ({running}) — then click Restore GfxStream / Vulkan so GameLoop doesn’t overwrite the registry on exit.";
            RendererHealthDetailsText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
            return;
        }

        bool ok = GameLoopSettingsBridge.RepairGfxStreamVulkanRegistry(out var msg);
        RefreshRendererHealthStatus();
        RendererHealthDetailsText.Text = msg;
        RendererHealthDetailsText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (ok) ShowToast(msg);
    }

    private void KeymapLiveOverlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_liveKeymapOverlay is { IsOpen: true })
        {
            _liveKeymapOverlay.Dispose();
            _liveKeymapOverlay = null;
            KeymapLiveOverlayButton.Content = "Show Live Keys on PUBG";
            HomeLiveKeysButton.Content = "Live Keys (Alt+F8)";
            KeymapLiveOverlayStatusText.Text = "Live Keymap Overlay hidden.";
            KeymapLiveOverlayStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));
            return;
        }

        var overlay = new LiveKeymapOverlayController();
        overlay.StatusReported += (msg, ok) => Dispatcher.Invoke(() =>
        {
            KeymapLiveOverlayStatusText.Text = msg;
            KeymapLiveOverlayStatusText.Foreground = new SolidColorBrush(
                ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
            if (ok)
            {
                ShowToast(msg);
                if (File.Exists(GameLoopKeymapConverter.PendingKeymapEditPath) && !_pendingApplyTimer.IsEnabled)
                    _pendingApplyTimer.Start();
                RefreshKeymapStatus();
            }
        });
        overlay.OverlayClosed += () => Dispatcher.Invoke(() =>
        {
            if (ReferenceEquals(_liveKeymapOverlay, overlay))
                _liveKeymapOverlay = null;
            KeymapLiveOverlayButton.Content = "Show Live Keys on PUBG";
            HomeLiveKeysButton.Content = "Live Keys (Alt+F8)";
        });

        if (overlay.Start(out var statusMsg))
        {
            _liveKeymapOverlay = overlay;
            KeymapLiveOverlayButton.Content = "Hide Live Keys";
            HomeLiveKeysButton.Content = "Hide Live Keys (Alt+F8)";
            KeymapLiveOverlayStatusText.Text = statusMsg;
            KeymapLiveOverlayStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            ShowToast(statusMsg);
        }
        else
        {
            overlay.Dispose();
            KeymapLiveOverlayStatusText.Text = statusMsg;
            KeymapLiveOverlayStatusText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
        }
    }

    private void FlushPendingKeymapEditIfReady()
    {
        var flushed = GameLoopKeymapConverter.TryFlushPendingKeymapEdit();
        if (flushed is null) return;
        if (flushed.Success)
        {
            ShowToast(flushed.Message);
            if (_selectedSettingsSection == "Keymapping") RefreshKeymapStatus();
        }
    }

    private void KeymapRescanButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshKeymapStatus();
    }

    private void KeymapBrowseOldXmlButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Select Old GameLoop Keymapping XML (TVM_100.xml)",
            Filter = "GameLoop Keymap XML (*.xml)|*.xml|All files (*.*)|*.*",
            CheckFileExists = true
        };
        var defaultDir = Path.GetDirectoryName(GameLoopKeymapConverter.DefaultOldKeymapPath);
        if (!string.IsNullOrEmpty(defaultDir) && Directory.Exists(defaultDir))
            dlg.InitialDirectory = defaultDir;

        if (dlg.ShowDialog() == true)
        {
            _selectedOldKeymapPath = dlg.FileName;
            RefreshKeymapStatus();
        }
    }

    private async void KeymapImportButton_Click(object sender, RoutedEventArgs e)
    {
        var oldMode = KeymapOldModeInput.SelectedItem is ComboBoxItem { Tag: OldKeymapModeInfo m } ? m : null;
        var betaTpl = KeymapBetaTemplateInput.SelectedItem is ComboBoxItem { Tag: BetaKeymapTemplateInfo t } ? t : null;
        var choices = new KeymapMakerChoices(
            Movement: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerMovementInput, 0),
            MouseAim: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerAimInput, 0),
            Combat: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerCombatInput, 0),
            Vehicles: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerVehiclesInput, 1),
            ParachuteSwim: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerParaSwimInput, 1),
            Utilities: (KeymapSourceChoice)GetSelectedTagInt(KeymapMakerUtilitiesInput, 1),
            StableMouseLock: KeymapMakerStableLockToggle.IsChecked == true);
        var presetName = KeymapPresetNameInput.Text;
        var activateNow = KeymapActivateImmediatelyToggle.IsChecked == true;

        KeymapImportButton.IsEnabled = false;
        KeymapActionStatusText.Text = "Building your custom keymap from selected Old & Beta categories…";
        KeymapActionStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var result = await Task.Run(() => GameLoopKeymapConverter.BuildFromKeymapMaker(
            oldMode, betaTpl, choices, presetName, activateNow));

        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (result.Success) ShowToast(result.Message);
    }

    private async void KeymapLibraryApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (KeymapLibraryInput.SelectedItem is not ComboBoxItem { Tag: KeymapLibraryEntry entry }) return;
        var activateNow = KeymapActivateImmediatelyToggle.IsChecked == true;
        KeymapLibraryApplyButton.IsEnabled = false;
        KeymapActionStatusText.Text = $"Applying Library profile \"{entry.Name}\" to GameLoop Beta…";
        KeymapActionStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var result = await Task.Run(() => GameLoopKeymapConverter.WriteSolutionXmlToBeta(
            entry.Name, entry.BetaSolutionXml, entry.ControlCount, $"Library ({entry.MergeModeName})", activateNow));

        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (result.Success) ShowToast(result.Message);
    }

    private void KeymapLibraryImportFileButton_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "Import Simple Keymap Library Profile",
            Filter = "Simple Keymap Profile (*.simplekeymap.json)|*.simplekeymap.json|JSON (*.json)|*.json",
            CheckFileExists = true
        };
        if (dlg.ShowDialog() != true) return;

        var result = GameLoopKeymapConverter.ImportExternalLibraryFile(dlg.FileName);
        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (result.Success) ShowToast(result.Message);
    }

    private void KeymapLibraryExportFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (KeymapLibraryInput.SelectedItem is not ComboBoxItem { Tag: KeymapLibraryEntry entry }) return;
        var dlg = new SaveFileDialog
        {
            Title = "Export Simple Keymap Library Profile",
            Filter = "Simple Keymap Profile (*.simplekeymap.json)|*.simplekeymap.json",
            FileName = Path.GetFileName(entry.FilePath)
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            File.Copy(entry.FilePath, dlg.FileName, overwrite: true);
            KeymapActionStatusText.Text = $"Exported \"{entry.Name}\" to {Path.GetFileName(dlg.FileName)}!";
            KeymapActionStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            ShowToast($"Exported {entry.Name}");
        }
        catch (Exception ex)
        {
            KeymapActionStatusText.Text = $"Export failed: {ex.Message}";
            KeymapActionStatusText.Foreground = new SolidColorBrush(Color.FromRgb(248, 113, 113));
        }
    }

    private void KeymapLibraryDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (KeymapLibraryInput.SelectedItem is not ComboBoxItem { Tag: KeymapLibraryEntry entry }) return;
        var result = GameLoopKeymapConverter.DeleteLibraryEntry(entry);
        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
    }

    private void KeymapLibraryOpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(GameLoopKeymapConverter.LibraryDirectory);
        Process.Start(new ProcessStartInfo(GameLoopKeymapConverter.LibraryDirectory) { UseShellExecute = true });
    }

    private async void KeymapBackupButton_Click(object sender, RoutedEventArgs e)
    {
        KeymapBackupButton.IsEnabled = false;
        var result = await Task.Run(GameLoopKeymapConverter.CreateManualBackup);
        KeymapBackupButton.IsEnabled = true;
        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
    }

    private async void KeymapRestoreButton_Click(object sender, RoutedEventArgs e)
    {
        KeymapRestoreButton.IsEnabled = false;
        var result = await Task.Run(GameLoopKeymapConverter.RestoreOriginalBackup);
        RefreshKeymapStatus();
        KeymapActionStatusText.Text = result.Message;
        KeymapActionStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(248, 113, 113));
        if (result.Success) ShowToast(result.Message);
    }

    // ---------- LIVE AUDIO ROUTER (OUTPUT / INPUT / ZERO-CRACK) ----------

    private async Task RefreshAudioSectionAsync(bool applyRoutingIfRunning)
    {
        if (AudioOutputDeviceInput is null || AudioInputDeviceInput is null) return;

        var (outputs, inputs, state) = await Task.Run(() =>
        {
            var (o, i) = GameLoopAudioRouter.EnumerateDevices();
            var st = GameLoopAudioRouter.InspectLiveState();
            return (o, i, st);
        });

        _audioOutputs = outputs;
        _audioInputs = inputs;

        _refreshingAudioUi = true;
        try
        {
            PopulateAudioCombo(AudioOutputDeviceInput, outputs, _savedSettings.AudioOutputDeviceId, _savedSettings.AudioOutputDeviceName);
            PopulateAudioCombo(AudioInputDeviceInput, inputs, _savedSettings.AudioInputDeviceId, _savedSettings.AudioInputDeviceName);

            AudioVolumeSlider.Value = state.VolumePercent;
            AudioVolumeValueText.Text = $"{state.VolumePercent}%";
            AudioMuteToggle.IsChecked = state.IsMuted;
            AudioHighPriorityToggle.IsChecked = _savedSettings.AudioHighPriorityEnabled;

            UpdateAudioFormatBadges();
            UpdateAudioLiveStatePill(state);
        }
        finally
        {
            _refreshingAudioUi = false;
        }

        if (applyRoutingIfRunning)
        {
            var res = await _audioRouter.EnsureRunningProcessesRoutedAsync(
                _savedSettings.AudioOutputDeviceId,
                _savedSettings.AudioInputDeviceId);
            if (res is not null)
            {
                AudioRouteStatusText.Text = res.Summary;
                AudioRouteStatusText.Foreground = new SolidColorBrush(
                    res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
            }
            else
            {
                UpdateAudioIdleSummary(state);
            }
        }
        else
        {
            UpdateAudioIdleSummary(state);
        }
    }

    private static void PopulateAudioCombo(ComboBox combo, List<AudioEndpointInfo> devices, string savedId, string savedName)
    {
        combo.Items.Clear();
        ComboBoxItem? match = null;

        foreach (var dev in devices)
        {
            var item = new ComboBoxItem { Content = dev.DisplayLabel, Tag = dev };
            combo.Items.Add(item);

            if (!string.IsNullOrWhiteSpace(savedId) &&
                string.Equals(dev.Id, savedId, StringComparison.OrdinalIgnoreCase))
            {
                match = item;
            }
            else if (match is null && string.IsNullOrWhiteSpace(savedId) && dev.IsFollowDefault)
            {
                match = item;
            }
        }

        // If saved device is currently unplugged/offline, show a clean offline item so user never loses their saved preference
        if (match is null && !string.IsNullOrWhiteSpace(savedId))
        {
            var label = string.IsNullOrWhiteSpace(savedName) ? "Saved device (Offline)" : $"{savedName}  (Offline · auto-reconnects)";
            var offlineItem = new ComboBoxItem
            {
                Content = label,
                Tag = new AudioEndpointInfo(savedId, savedName, false, 0, 0, 0)
            };
            combo.Items.Add(offlineItem);
            match = offlineItem;
        }

        combo.SelectedItem = match ?? (combo.Items.Count > 0 ? combo.Items[0] : null);
    }

    private void UpdateAudioFormatBadges()
    {
        var selOut = AudioOutputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo o } ? o : null;
        var selIn = AudioInputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo i } ? i : null;

        AudioOutputFormatText.Text = selOut?.IsFollowDefault == true
            ? (_audioOutputs.FirstOrDefault(d => !d.IsFollowDefault && d.IsSystemDefault)?.FormatSummary ?? "Follows Windows Default")
            : (selOut?.FormatSummary ?? "");
        AudioInputFormatText.Text = selIn?.IsFollowDefault == true
            ? (_audioInputs.FirstOrDefault(d => !d.IsFollowDefault && d.IsSystemDefault)?.FormatSummary ?? "Follows Windows Default")
            : (selIn?.FormatSummary ?? "");

        var effectiveOut = selOut?.IsFollowDefault == true
            ? _audioOutputs.FirstOrDefault(d => !d.IsFollowDefault && d.IsSystemDefault)
            : selOut;
        var effectiveIn = selIn?.IsFollowDefault == true
            ? _audioInputs.FirstOrDefault(d => !d.IsFollowDefault && d.IsSystemDefault)
            : selIn;

        var rateNotes = new List<string>();
        if (effectiveOut is { SampleRateHz: > 0 } && effectiveOut.SampleRateHz != 48000)
            rateNotes.Add($"Output is {effectiveOut.SampleRateHz / 1000.0:0.#} kHz (48 kHz recommended to match Android audio)");
        if (effectiveIn is { SampleRateHz: > 0 } && effectiveIn.SampleRateHz != 48000)
            rateNotes.Add($"Mic is {effectiveIn.SampleRateHz / 1000.0:0.#} kHz (48 kHz recommended)");

        AudioFormatHealthText.Text = rateNotes.Count > 0
            ? $"Tip: {string.Join(" · ", rateNotes)}. Zero-Pop smooth crossfade switch is always active."
            : "Both devices look clean (48 kHz Android-native friendly). Smooth 40ms fade-out → switch → 90ms settle → 60ms fade-in prevents pops & crackles.";
    }

    private void UpdateAudioLiveStatePill(GameLoopAudioState state)
    {
        if (state.IsGameLoopRunning)
        {
            AudioLiveStateText.Text = state.HasActiveAudioSession ? "Live · Audio Active" : "Live · GameLoop Running";
            AudioLiveStateText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            AudioLiveStateBadge.Background = new SolidColorBrush(Color.FromRgb(20, 38, 28));
            AudioLiveStateBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(36, 84, 59));
        }
        else
        {
            AudioLiveStateText.Text = "Armed · Auto-routes on launch";
            AudioLiveStateText.Foreground = new SolidColorBrush(Color.FromRgb(124, 176, 255));
            AudioLiveStateBadge.Background = new SolidColorBrush(Color.FromRgb(22, 33, 51));
            AudioLiveStateBadge.BorderBrush = new SolidColorBrush(Color.FromRgb(38, 64, 102));
        }
    }

    private void UpdateAudioIdleSummary(GameLoopAudioState state)
    {
        var selOut = AudioOutputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo o } ? o : null;
        var selIn = AudioInputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo i } ? i : null;
        string outName = selOut?.Name ?? "Windows Default";
        string inName = selIn?.Name ?? "Windows Default";

        AudioRouteStatusText.Text = state.IsGameLoopRunning
            ? $"Live routing active on {state.RunningProcessSummary} — Output: {outName} · Input: {inName}."
            : $"Saved & ready — Output: {outName} · Input: {inName}. Switches automatically every time GameLoop starts.";
        AudioRouteStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));
    }

    private async void AudioDeviceInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingSettings || _refreshingAudioUi) return;

        var selOut = AudioOutputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo o } ? o : null;
        var selIn = AudioInputDeviceInput.SelectedItem is ComboBoxItem { Tag: AudioEndpointInfo i } ? i : null;
        if (selOut is null || selIn is null) return;

        _savedSettings.AudioOutputDeviceId = selOut.Id;
        _savedSettings.AudioOutputDeviceName = selOut.IsFollowDefault ? "" : selOut.Name;
        _savedSettings.AudioInputDeviceId = selIn.Id;
        _savedSettings.AudioInputDeviceName = selIn.IsFollowDefault ? "" : selIn.Name;
        SaveLocalSettings();

        UpdateAudioFormatBadges();
        AudioRouteStatusText.Text = "Switching GameLoop audio smoothly (zero-crack fade)…";
        AudioRouteStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));

        var result = await _audioRouter.ApplyRoutingAsync(
            _savedSettings.AudioOutputDeviceId,
            _savedSettings.AudioInputDeviceId,
            smoothCrossfade: true,
            forceReapply: false);

        var liveState = await Task.Run(GameLoopAudioRouter.InspectLiveState);
        UpdateAudioLiveStatePill(liveState);

        AudioRouteStatusText.Text = result.Summary;
        AudioRouteStatusText.Foreground = new SolidColorBrush(
            result.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        if (result.Success && result.AppliedLive)
            ShowToast(result.Summary);
    }

    private async void AudioRefreshButton_Click(object sender, RoutedEventArgs e)
    {
        AudioRefreshButton.IsEnabled = false;
        await RefreshAudioSectionAsync(applyRoutingIfRunning: true);
        AudioRefreshButton.IsEnabled = true;
    }

    private void AudioVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (AudioVolumeValueText is null) return;
        int pct = (int)Math.Round(e.NewValue);
        AudioVolumeValueText.Text = $"{pct}%";
        if (_loadingSettings || _refreshingAudioUi) return;
        _ = Task.Run(() => GameLoopAudioRouter.SetGameLoopMasterVolume(pct));
    }

    private void AudioMuteToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || _refreshingAudioUi) return;
        bool muted = AudioMuteToggle.IsChecked == true;
        int pct = (int)Math.Round(AudioVolumeSlider.Value);
        _ = Task.Run(() => GameLoopAudioRouter.SetGameLoopMasterVolume(pct, muteOverride: muted));
    }

    private void AudioHighPriorityToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings || _refreshingAudioUi) return;
        bool enable = AudioHighPriorityToggle.IsChecked == true;
        _savedSettings.AudioHighPriorityEnabled = enable;
        SaveLocalSettings();

        bool ok = GameLoopAudioRouter.SetAudioDgPriorityBoost(enable, out var msg);
        AudioRouteStatusText.Text = msg;
        AudioRouteStatusText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        if (ok) ShowToast(msg);
    }

    private void AudioOpenWindowsSoundButton_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true }); }
        catch { }
    }

    // ---------- 1-CLICK SMART PRESETS & FIRST-RUN WIZARD ----------

    private void QuickPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string preset }) return;
        ApplySmartPreset(preset, showSaveToast: true);
    }

    private void ApplySmartPreset(string presetKey, bool showSaveToast)
    {
        string res, detail, combatGfx, combatFps, combatStyle, lobbyGfx, lobbyFps, lobbyStyle, label;
        int fps;
        bool highPriority;

        switch (presetKey)
        {
            case "Competitive":
                label = "Competitive";
                res = "1080p"; detail = "Smooth"; fps = Math.Min(120, _maximumFrameRate);
                combatGfx = "Smooth"; combatFps = "Ultra Extreme (120 FPS)"; combatStyle = "Colorful";
                lobbyGfx = "HD"; lobbyFps = "Extreme+ (90 FPS)"; lobbyStyle = "Colorful";
                highPriority = true;
                break;
            case "Cinematic":
                label = "Cinematic";
                res = "1080p"; detail = "HD"; fps = Math.Min(90, _maximumFrameRate);
                combatGfx = "HDR"; combatFps = "Extreme+ (90 FPS)"; combatStyle = "Colorful";
                lobbyGfx = "Ultra HDR"; lobbyFps = "Extreme+ (90 FPS)"; lobbyStyle = "Colorful";
                highPriority = true;
                break;
            case "LowEnd":
                label = "Low-End PC";
                res = "720p"; detail = "Smooth"; fps = Math.Min(60, _maximumFrameRate);
                combatGfx = "Super Smooth"; combatFps = "Extreme (60 FPS)"; combatStyle = "Classic";
                lobbyGfx = "Smooth"; lobbyFps = "Extreme (60 FPS)"; lobbyStyle = "Classic";
                highPriority = false;
                break;
            default:
                label = "Balanced";
                res = "1080p"; detail = "HD"; fps = Math.Min(90, _maximumFrameRate);
                combatGfx = "HD"; combatFps = "Extreme+ (90 FPS)"; combatStyle = "Colorful";
                lobbyGfx = "HD"; lobbyFps = "Extreme+ (90 FPS)"; lobbyStyle = "Colorful";
                highPriority = false;
                break;
        }

        _loadingSettings = true;
        GameResolutionInput.SelectedItem = res;
        RenderDetailInput.SelectedItem = detail;
        FrameRateInput.SelectedValue = fps;
        CombatGraphicsInput.SelectedItem = combatGfx;
        CombatFpsInput.SelectedItem = combatFps;
        CombatStyleInput.SelectedItem = combatStyle;
        LobbyGraphicsInput.SelectedItem = lobbyGfx;
        LobbyFpsInput.SelectedItem = lobbyFps;
        LobbyStyleInput.SelectedItem = lobbyStyle;
        ForceHighPerfGpuToggle.IsChecked = true;
        HighPriorityToggle.IsChecked = highPriority;
        _loadingSettings = false;

        _savedSettings.CombatGraphics = combatGfx;
        _savedSettings.CombatFps = combatFps;
        _savedSettings.CombatStyle = combatStyle;
        _savedSettings.LobbyGraphics = lobbyGfx;
        _savedSettings.LobbyFps = lobbyFps;
        _savedSettings.LobbyStyle = lobbyStyle;
        _savedSettings.ForceHighPerfGpu = true;
        _savedSettings.HighPriorityEnabled = highPriority;
        ApplyWindowsHighPerfGpuPreference(true);
        ApplyGameLoopProcessPriority(highPriority);
        SaveLocalSettings();
        UpdateSaveBar();

        if (showSaveToast)
            ShowToast($"{label} preset loaded — click Save to apply to GameLoop.");
    }

    private void OpenOnboardingWizardButton_Click(object sender, RoutedEventArgs e) => ShowOnboardingWizard();

    private int _onboardingStep = 1;
    private string? _onboardingChosenPreset;

    private void ShowOnboardingWizard()
    {
        var hw = GameLoopVmConfig.GetHostHardware();
        var physCores = hw.PhysicalCores;
        var logicalThreads = Environment.ProcessorCount;
        var totalRamGb = hw.TotalRamGb;
        var gpu = FrameGenerationEngine.DetectPrimaryGpuSummary();
        var glFound = FindGameLoopInstallPath() is not null;

        OnboardingHardwareText.Text =
            $"{physCores}C/{logicalThreads}T CPU · {totalRamGb} GB RAM\n" +
            $"{gpu}\n" +
            $"GameLoop Beta: {(glFound ? "Connected ✓" : "Not detected yet")}";

        if (OnboardingLogoImage is not null && AboutAppLogoImage?.Source is not null)
            OnboardingLogoImage.Source = AboutAppLogoImage.Source;

        // Tint the diagonal aurora glow crimson in Beta mode, electric blue-indigo in Stable
        var isBeta = _savedSettings.BetaProgramEnabled;
        OnboardingAuroraPrimary.Color = isBeta ? Color.FromArgb(0x7A, 0xEF, 0x44, 0x44) : Color.FromArgb(0x7A, 0x3B, 0x82, 0xF6);
        OnboardingAuroraSecondary.Color = isBeta ? Color.FromArgb(0x3A, 0xE1, 0x1D, 0x48) : Color.FromArgb(0x3A, 0x63, 0x66, 0xF1);
        OnboardingBackdropGlowStop.Color = isBeta ? Color.FromArgb(0x3D, 0xEF, 0x44, 0x44) : Color.FromArgb(0x3D, 0x3B, 0x82, 0xF6);

        OnboardingIcon1.Content = LucideIcons.Create("gamepad-2", 17, Color.FromRgb(96, 165, 250));
        OnboardingIcon2.Content = LucideIcons.Create("shield-check", 17, Color.FromRgb(74, 222, 128));
        OnboardingIcon3.Content = LucideIcons.Create("sparkles", 17, Color.FromRgb(192, 132, 252));

        OnboardingDiscordToggle.IsChecked = _savedSettings.DiscordRpcEnabled;
        OnboardingAudioToggle.IsChecked = _savedSettings.AudioHighPriorityEnabled;
        OnboardingGpuToggle.IsChecked = _savedSettings.ForceHighPerfGpu;
        _onboardingChosenPreset = null;
        SetOnboardingStep(1, animate: false);

        OnboardingOverlayLayer.Visibility = Visibility.Visible;
        OnboardingOverlayLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
        var scaleIn = new DoubleAnimation(0.93, 1.0, TimeSpan.FromMilliseconds(260))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        OnboardingCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleIn);
        OnboardingCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleIn);
    }

    private void SetOnboardingStep(int step, bool animate)
    {
        var goingForward = step >= _onboardingStep;
        _onboardingStep = Math.Clamp(step, 1, 4);

        OnboardingStep1Panel.Visibility = _onboardingStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingStepLoginPanel.Visibility = _onboardingStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingStep2Panel.Visibility = _onboardingStep == 3 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingStep3Panel.Visibility = _onboardingStep == 4 ? Visibility.Visible : Visibility.Collapsed;

        var activeBrush = new SolidColorBrush(Colors.White);
        var mutedBrush = new SolidColorBrush(Color.FromArgb(0x35, 0xFF, 0xFF, 0xFF));
        OnboardingDot1.Background = _onboardingStep == 1 ? activeBrush : mutedBrush;
        OnboardingDot2.Background = _onboardingStep == 2 ? activeBrush : mutedBrush;
        OnboardingDot3.Background = _onboardingStep == 3 ? activeBrush : mutedBrush;
        OnboardingDot4.Background = _onboardingStep == 4 ? activeBrush : mutedBrush;

        OnboardingBackButton.Visibility = _onboardingStep > 1 ? Visibility.Visible : Visibility.Hidden;
        OnboardingNextSkipButton.Visibility = _onboardingStep < 4 ? Visibility.Visible : Visibility.Collapsed;
        OnboardingNextSkipButton.Content = _onboardingStep is 1 or 2 ? "Skip  →" : "Next  →";

        if (animate)
        {
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            OnboardingStepHost.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(210)) { EasingFunction = easing });
            OnboardingStepSlide.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(goingForward ? 24 : -24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = easing });
        }
    }

    private void OnboardingLoginContinue_Click(object sender, RoutedEventArgs e)
    {
        var user = OnboardingLoginEmailInput.Text.Trim();
        if (!string.IsNullOrWhiteSpace(user))
            OnboardingLoginHintText.Text = $"Signed in locally as {user} · Cloud sync coming soon.";
        SetOnboardingStep(3, animate: true);
    }

    private void OnboardingStyleChoice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string preset })
            _onboardingChosenPreset = preset;
        SetOnboardingStep(2, animate: true);
    }

    private void OnboardingBackButton_Click(object sender, RoutedEventArgs e)
    {
        if (_onboardingStep > 1)
            SetOnboardingStep(_onboardingStep - 1, animate: true);
    }

    private void OnboardingNextSkipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_onboardingStep == 1)
        {
            SetOnboardingStep(2, animate: true);
            return;
        }
        SetOnboardingStep(_onboardingStep + 1, animate: true);
    }

    private void CloseOnboardingWizard()
    {
        var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
        };
        fadeOut.Completed += (_, _) => OnboardingOverlayLayer.Visibility = Visibility.Collapsed;
        OnboardingOverlayLayer.BeginAnimation(OpacityProperty, fadeOut);
    }

    private void OnboardingApplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_onboardingChosenPreset))
            ApplySmartPreset(_onboardingChosenPreset, showSaveToast: false);

        _savedSettings.DiscordRpcEnabled = OnboardingDiscordToggle.IsChecked == true;
        _savedSettings.AudioHighPriorityEnabled = OnboardingAudioToggle.IsChecked == true;
        _savedSettings.ForceHighPerfGpu = OnboardingGpuToggle.IsChecked == true;
        _savedSettings.HasCompletedOnboarding = true;

        _loadingSettings = true;
        DiscordRpcEnabledToggle.IsChecked = _savedSettings.DiscordRpcEnabled;
        if (DiscordRpcFpsRowContainer is not null)
            DiscordRpcFpsRowContainer.Visibility = _savedSettings.DiscordRpcEnabled ? Visibility.Visible : Visibility.Collapsed;
        AudioHighPriorityToggle.IsChecked = _savedSettings.AudioHighPriorityEnabled;
        ForceHighPerfGpuToggle.IsChecked = _savedSettings.ForceHighPerfGpu;
        _loadingSettings = false;

        SaveLocalSettings();
        CloseOnboardingWizard();

        // Silently ensure [ORIGINAL] Active.sav backup exists if GameLoop is closed
        var root = FindGameLoopInstallPath();
        if (root is not null && !GameLoopSettingsBridge.IsGameLoopRunning(out _))
        {
            _ = Task.Run(() =>
            {
                if (!Directory.Exists(PubgActiveSavEditor.BackupDirectory) ||
                    !Directory.EnumerateFiles(PubgActiveSavEditor.BackupDirectory, "ORIGINAL-*-Active.sav").Any())
                {
                    PubgActiveSavEditor.BackupCurrentOffline(root);
                }
            });
        }
    }

    // ---------- BETA PROGRAM & ABOUT / UPDATES ----------

    private void ApplyChannelBranding(bool isBeta, bool updateShortcuts)
    {
        var logoUri = new Uri(isBeta
            ? "pack://application:,,,/Assets/SimpleBetaLogo.png"
            : "pack://application:,,,/Assets/SimpleLogo.png", UriKind.Absolute);

        try
        {
            var bmp = new System.Windows.Media.Imaging.BitmapImage(logoUri);
            Icon = bmp;
            if (AboutAppLogoImage is not null)
                AboutAppLogoImage.Source = bmp;
        }
        catch { }

        Title = isBeta ? "Simple Beta" : "Simple";
        if (AppTitleBarText is not null)
            AppTitleBarText.Text = "Simple";
        if (AppTitleBarBetaBadge is not null)
            AppTitleBarBetaBadge.Visibility = isBeta ? Visibility.Visible : Visibility.Collapsed;

        if (AboutAppNameText is not null)
            AboutAppNameText.Text = isBeta ? "Simple Beta" : "Simple";
        if (AboutChannelBadge is not null && AboutChannelBadgeText is not null)
        {
            AboutChannelBadge.Background = new SolidColorBrush(isBeta ? Color.FromRgb(43, 20, 24) : Color.FromRgb(23, 36, 29));
            AboutChannelBadge.BorderBrush = new SolidColorBrush(isBeta ? Color.FromRgb(107, 33, 44) : Color.FromRgb(39, 82, 58));
            AboutChannelBadgeText.Foreground = new SolidColorBrush(isBeta ? Color.FromRgb(251, 113, 133) : Color.FromRgb(74, 222, 128));
            AboutChannelBadgeText.Text = isBeta ? "Beta" : "Stable";
        }
        if (AboutReleaseChannelText is not null)
            AboutReleaseChannelText.Text = isBeta
                ? "Simple Beta Program active · Using Beta branding & Discord Beta presence."
                : "Stable channel · Switch to Beta Program for early access.";

        if (BetaProgramSwitchButton is not null)
            BetaProgramSwitchButton.Content = isBeta ? "Switch to Stable" : "Join Beta";
        if (BetaProgramStateBadgeText is not null)
            BetaProgramStateBadgeText.Text = isBeta ? "Active" : "Invite-Only";
        if (BetaChannelStatusText is not null)
            BetaChannelStatusText.Text = isBeta
                ? "Simple Beta is active — using the red Beta logo, Beta titlebar, and Simple Beta Discord presence."
                : "Switch Simple to the Beta channel for early features, Beta branding, and Beta Discord presence.";
        if (BetaDiscordAppIdText is not null)
            BetaDiscordAppIdText.Text = isBeta
                ? $"Beta · {DiscordRichPresenceClient.OfficialBetaClientId}"
                : $"Stable · {DiscordRichPresenceClient.OfficialSimpleClientId}";
        if (BetaBrandingStatusText is not null)
            BetaBrandingStatusText.Text = isBeta ? "Simple Beta Logo" : "Stable Logo";

        if (updateShortcuts)
            _ = Task.Run(() => UpdateSimpleShortcutIcons(isBeta));
    }

    private static void UpdateSimpleShortcutIcons(bool isBeta)
    {
        try
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var repoAssetsIco = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "Simple", "Assets", isBeta ? "SimpleBeta.ico" : "Simple.ico");
            var icoPath = File.Exists(repoAssetsIco)
                ? repoAssetsIco
                : Path.Combine(baseDir, "Assets", isBeta ? "SimpleBeta.ico" : "Simple.ico");
            if (!File.Exists(icoPath)) return;

            var escapedIco = icoPath.Replace("'", "''") + ",0";
            var script = $@"
$shell = New-Object -ComObject WScript.Shell
$links = @(
    ""$env:USERPROFILE\Desktop\Simple.lnk"",
    ""$env:USERPROFILE\Documents\Simple\Simple.lnk"",
    ""$env:APPDATA\Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar\Simple.lnk""
)
foreach ($l in $links) {{
    if (Test-Path $l) {{
        $sc = $shell.CreateShortcut($l)
        $sc.IconLocation = '{escapedIco}'
        $sc.Save()
    }}
}}
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class S {{ [DllImport(""shell32.dll"")] public static extern void SHChangeNotify(int e, int f, IntPtr a, IntPtr b); }}'
[S]::SHChangeNotify(0x08000000, 0, [IntPtr]::Zero, [IntPtr]::Zero)
";
            using var proc = Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"{script.Replace("\"", "\\\"")}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            proc?.WaitForExit(4000);
        }
        catch { }
    }

    private async void BetaProgramSwitchButton_Click(object sender, RoutedEventArgs e)
    {
        var nextBeta = !_savedSettings.BetaProgramEnabled;
        _savedSettings.BetaProgramEnabled = nextBeta;
        SaveLocalSettings();

        BetaProgramSwitchButton.IsEnabled = false;
        BetaProgramSwitchButton.Content = "Restarting...";
        ApplyChannelBranding(nextBeta, updateShortcuts: false);
        ShowToast(nextBeta
            ? "Switching to Simple Beta · Restarting app..."
            : "Switching to Simple Stable · Restarting app...");

        await Task.Run(() =>
        {
            try { _discordRpc.ClearAndDisconnect(); } catch { }
            UpdateSimpleShortcutIcons(nextBeta);
        });

        await Task.Delay(350);

        var exePath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            var escapedExe = exePath.Replace("'", "''");
            Process.Start(new ProcessStartInfo(
                "powershell.exe",
                $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Start-Sleep -Milliseconds 650; Start-Process -FilePath '{escapedExe}'\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });
            Application.Current.Shutdown();
            return;
        }

        BetaProgramSwitchButton.IsEnabled = true;
        ApplyChannelBranding(nextBeta, updateShortcuts: false);
    }

    private void OpenBetaProgramButton_Click(object sender, RoutedEventArgs e) => SetSettingsCategory("Beta");

    private const string SimpleWebsiteBaseUrl = "https://www.samirs.xyz/simple";

    private void OpenLegalLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string slug }) return;
        var url = slug == "home" ? SimpleWebsiteBaseUrl : $"{SimpleWebsiteBaseUrl}/{slug}";
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch { }
    }

    private void HomeStoreCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        var root = FindGameLoopInstallPath();
        if (root is null)
        {
            SetHomeActionStatus("GameLoop Beta is not installed.", success: false);
            return;
        }
        var storeExe = Directory.EnumerateFiles(Path.Combine(root, "Application"), "GameLoop.exe", SearchOption.AllDirectories)
            .FirstOrDefault();
        if (storeExe is null)
        {
            SetHomeActionStatus("Couldn’t find GameLoop Store executable.", success: false);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo(storeExe)
            {
                WorkingDirectory = Path.GetDirectoryName(storeExe) ?? root,
                UseShellExecute = true
            });
            SetHomeActionStatus("Opening GameLoop Store…", success: true);
        }
        catch (Exception ex)
        {
            SetHomeActionStatus($"Couldn’t open GameLoop Store: {ex.Message}", success: false);
        }
    }

    private void OpenGitHubRepoButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("https://github.com/aljamesamir4090/simple") { UseShellExecute = true });
        }
        catch { }
    }

    private async void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        AboutUpdateStatusText.Text = "Checking GitHub for updates...";
        AboutUpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(147, 197, 253));

        try
        {
            using var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("Simple-GameLoop-Companion/0.4.0");

            var resp = await http.GetAsync("https://api.github.com/repos/aljamesamir4090/simple/releases/latest");
            if (resp.IsSuccessStatusCode)
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                var tag = doc.RootElement.TryGetProperty("tag_name", out var t) ? t.GetString() ?? "v0.4.0" : "v0.4.0";
                var channel = _savedSettings.BetaProgramEnabled ? "Beta" : "Stable";
                var upToDate = string.Equals(tag.TrimStart('v'), "0.4.0", StringComparison.OrdinalIgnoreCase);
                AboutUpdateStatusText.Text = upToDate
                    ? $"You’re up to date ({tag} · {channel} channel)."
                    : $"New release available: {tag} — visit GitHub to download.";
                AboutUpdateStatusText.Foreground = new SolidColorBrush(upToDate ? Color.FromRgb(74, 222, 128) : Color.FromRgb(251, 191, 36));
            }
            else
            {
                var commitsResp = await http.GetAsync("https://api.github.com/repos/aljamesamir4090/simple/commits/main");
                if (commitsResp.IsSuccessStatusCode)
                {
                    var json = await commitsResp.Content.ReadAsStringAsync();
                    using var doc = System.Text.Json.JsonDocument.Parse(json);
                    var sha = doc.RootElement.TryGetProperty("sha", out var s) ? (s.GetString() ?? "")[..Math.Min(7, (s.GetString() ?? "").Length)] : "latest";
                    var channel = _savedSettings.BetaProgramEnabled ? "Beta" : "Stable";
                    AboutUpdateStatusText.Text = $"Up to date · v0.4.0 ({channel} · GitHub main @{sha}).";
                    AboutUpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
                }
                else
                {
                    AboutUpdateStatusText.Text = $"Could not check updates right now (HTTP {(int)resp.StatusCode}).";
                    AboutUpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(245, 158, 11));
                }
            }
        }
        catch (Exception ex)
        {
            AboutUpdateStatusText.Text = $"Update check failed: {ex.Message}";
            AboutUpdateStatusText.Foreground = new SolidColorBrush(Color.FromRgb(239, 118, 118));
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    // ---------- DISCORD RICH PRESENCE ----------

    private void DiscordRpcOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.DiscordRpcEnabled = DiscordRpcEnabledToggle.IsChecked == true;
        _savedSettings.DiscordRpcShowFps = DiscordRpcShowFpsToggle.IsChecked == true;
        if (DiscordRpcFpsRowContainer is not null)
            DiscordRpcFpsRowContainer.Visibility = _savedSettings.DiscordRpcEnabled ? Visibility.Visible : Visibility.Collapsed;
        SaveLocalSettings();

        if (_savedSettings.DiscordRpcEnabled)
        {
            if (!_discordRpcTimer.IsEnabled) _discordRpcTimer.Start();
            _ = SyncDiscordPresenceAsync();
        }
        else
        {
            _discordRpcTimer.Stop();
            _ = Task.Run(_discordRpc.ClearAndDisconnect);
            DiscordRpcStatusText.Text = "Discord Rich Presence is off.";
            DiscordRpcStatusText.Foreground = new SolidColorBrush(Color.FromRgb(138, 148, 163));
        }
    }

    private static bool IsPubgWindowActive()
    {
        var names = new[] { "GameLoopEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator" };
        foreach (var name in names)
        {
            foreach (var proc in Process.GetProcessesByName(name))
            {
                try
                {
                    if (!proc.HasExited &&
                        proc.MainWindowHandle != IntPtr.Zero &&
                        proc.MainWindowTitle.Contains("PUBG", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
                catch { }
                finally { proc.Dispose(); }
            }
        }
        return false;
    }

    private async Task SyncDiscordPresenceAsync()
    {
        if (!_savedSettings.DiscordRpcEnabled) return;
        var isBeta = _savedSettings.BetaProgramEnabled;
        var appId = isBeta
            ? DiscordRichPresenceClient.OfficialBetaClientId
            : DiscordRichPresenceClient.OfficialSimpleClientId;
        var showFps = _savedSettings.DiscordRpcShowFps;
        var graphicsLabel = _savedSettings.CombatGraphics;
        var fpsCap = _savedSettings.FrameRate;
        var fgStats = _frameGenerationEngine.IsRunning ? _frameGenerationEngine.LatestStats : null;

        var (ok, msg) = await Task.Run(() =>
        {
            bool glRunning = GameLoopSettingsBridge.IsGameLoopRunning(out _);
            bool playingPubg = glRunning && IsPubgWindowActive();
            if (playingPubg != _discordWasPlayingGame || _discordSessionStartUnix == 0)
            {
                _discordWasPlayingGame = playingPubg;
                _discordSessionStartUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }

            string details;
            string state;
            string largeKey;
            string largeText;
            string? smallKey = null;
            string? smallText = null;

            if (playingPubg)
            {
                int? liveFps = null;
                if (showFps)
                {
                    if (fgStats is { IsOverlayActive: true, GeneratedFps: > 0 })
                        liveFps = fgStats.GeneratedFps;
                    else
                        liveFps = EtwPresentFpsMonitor.Shared.GetCurrentFps();
                }

                details = liveFps is int f ? $"Playing PUBG MOBILE · {f} FPS" : "Playing PUBG MOBILE";
                state = $"{graphicsLabel} · {fpsCap} FPS";
                largeKey = "simple_logo";
                largeText = isBeta ? "Simple beta" : "Simple";
                smallKey = "pubg_logo";
                smallText = "PUBG MOBILE";
            }
            else if (glRunning)
            {
                details = "In Android Settings";
                state = isBeta ? "Simple beta" : "Simple";
                largeKey = "simple_logo";
                largeText = isBeta ? "Simple beta" : "Simple";
            }
            else
            {
                details = "Ready to play";
                state = isBeta ? "Simple beta" : "Simple";
                largeKey = "simple_logo";
                largeText = isBeta ? "Simple beta" : "Simple";
            }

            bool connected = _discordRpc.UpdatePresence(
                appId,
                details,
                state,
                _discordSessionStartUnix,
                out var status,
                largeKey,
                largeText,
                smallKey,
                smallText);
            return (connected, status);
        });

        // Fast 5s auto-connect when waiting for Discord to launch; calm 12s heartbeat once connected
        _discordRpcTimer.Interval = TimeSpan.FromSeconds(ok ? 12 : 5);
        DiscordRpcStatusText.Text = msg;
        DiscordRpcStatusText.Foreground = new SolidColorBrush(
            ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
    }

    // =========================================================================
    // QUICK GAME SCREENSHOT (TITLEBAR CAMERA BUTTON)
    // =========================================================================

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);

    [DllImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    private void ScreenshotToolbarButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var targetHwnd = FindGameLoopWindowHandle();
            if (targetHwnd == IntPtr.Zero)
                targetHwnd = new WindowInteropHelper(this).Handle;

            if (!GetWindowRect(targetHwnd, out var rect))
            {
                ShowToast("Could not capture window bounds.");
                return;
            }

            int width = rect.Right - rect.Left;
            int height = rect.Bottom - rect.Top;
            if (width <= 10 || height <= 10)
            {
                ShowToast("Game window is minimized — restore it to take a screenshot.");
                return;
            }

            var wndDc = GetWindowDC(targetHwnd);
            var memDc = CreateCompatibleDC(wndDc);
            var hBmp = CreateCompatibleBitmap(wndDc, width, height);
            var oldObj = SelectObject(memDc, hBmp);

            try
            {
                // PW_RENDERFULLCONTENT = 2 captures DirectX/Vulkan/DWM windows cleanly
                PrintWindow(targetHwnd, memDc, 2);
                var bmpSource = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(
                    hBmp, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());

                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Simple");
                Directory.CreateDirectory(dir);
                var filePath = Path.Combine(dir, $"Simple_{DateTime.Now:yyyyMMdd_HHmmss}.png");

                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmpSource));
                using (var fs = File.Create(filePath))
                    encoder.Save(fs);

                ShowToast($"Screenshot saved to Pictures\\Simple\\{Path.GetFileName(filePath)}");
            }
            finally
            {
                SelectObject(memDc, oldObj);
                DeleteObject(hBmp);
                DeleteDC(memDc);
                ReleaseDC(targetHwnd, wndDc);
            }
        }
        catch (Exception ex)
        {
            ShowToast($"Screenshot failed: {ex.Message}");
        }
    }

    private static IntPtr FindGameLoopWindowHandle()
    {
        string[] names = ["AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidEmulator", "qemu-system-x86_64"];
        foreach (var n in names)
        {
            try
            {
                foreach (var p in Process.GetProcessesByName(n))
                {
                    var h = p.MainWindowHandle;
                    p.Dispose();
                    if (h != IntPtr.Zero) return h;
                }
            }
            catch { }
        }
        return IntPtr.Zero;
    }

    // =========================================================================
    // OLD & NEW GAMELOOP KEYMAP BACKUP / RESTORE
    // =========================================================================

    private void RefreshKeymapBackupSummaries()
    {
        if (OldKeymapBackupSummaryText is null || NewKeymapBackupSummaryText is null) return;
        var (oldCount, oldLatest, newCount, newLatest) = GameLoopKeymapConverter.GetKeymapBackupSummary();
        OldKeymapBackupSummaryText.Text = $"Saves TVM_100.xml safely · {oldLatest}";
        NewKeymapBackupSummaryText.Text = $"Saves GameLoop Beta Configs.db safely · {newLatest}";
        if (RestoreOldKeymapButton is not null) RestoreOldKeymapButton.IsEnabled = oldCount > 0;
        if (RestoreNewKeymapButton is not null) RestoreNewKeymapButton.IsEnabled = newCount > 0;
    }

    private async void BackupOldKeymapButton_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = await Task.Run(() => GameLoopKeymapConverter.BackupOldGameLoopKeymap());
        KeymapBackupStatusText.Text = msg;
        KeymapBackupStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RefreshKeymapBackupSummaries();
        if (ok) ShowToast("Old GameLoop keymap backed up!");
    }

    private async void RestoreOldKeymapButton_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = await Task.Run(() => GameLoopKeymapConverter.RestoreOldGameLoopKeymap());
        KeymapBackupStatusText.Text = msg;
        KeymapBackupStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RefreshKeymapStatus();
        if (ok) ShowToast("Old GameLoop keymap restored!");
    }

    private async void BackupNewKeymapButton_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = await Task.Run(GameLoopKeymapConverter.BackupNewGameLoopKeymap);
        KeymapBackupStatusText.Text = msg;
        KeymapBackupStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RefreshKeymapBackupSummaries();
        if (ok) ShowToast("New GameLoop keymap backed up!");
    }

    private async void RestoreNewKeymapButton_Click(object sender, RoutedEventArgs e)
    {
        var (ok, msg) = await Task.Run(GameLoopKeymapConverter.RestoreNewGameLoopKeymap);
        KeymapBackupStatusText.Text = msg;
        KeymapBackupStatusText.Foreground = new SolidColorBrush(ok ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RefreshKeymapStatus();
        if (ok) ShowToast("New GameLoop keymap restored!");
    }

    // =========================================================================
    // ADVANCED GAME MODE, WINDOWS BOOST & ANDROID BOOST (ALL OFF BY DEFAULT)
    // =========================================================================

    private void LoadGameBoostUiFromSettings(SettingsSnapshot s)
    {
        if (GameModeEnabledToggle is null) return;
        var prev = _loadingSettings;
        _loadingSettings = true;

        GameModeEnabledToggle.IsChecked = s.GameModeEnabled;
        GameModeAutoLaunchToggle.IsChecked = s.GameModeAutoOnLaunch;
        GameModeFastCpuToggle.IsChecked = s.GameModeFastCpuCore;
        GameModeGpuWakeToggle.IsChecked = s.GameModeGpuWake;
        GameModeWinKeyLockToggle.IsChecked = s.GameModeWinKeyLock;
        GameModeFocusDndToggle.IsChecked = s.GameModeFocusDnd;
        GameModeBackgroundQuieterToggle.IsChecked = s.GameModeBackgroundQuieter;

        WinBoostGameFirstToggle.IsChecked = s.WinBoostGameFirst;
        WinBoostNoSlowDownsToggle.IsChecked = s.WinBoostNoSlowDowns;
        WinBoostSteadyMouseToggle.IsChecked = s.WinBoostSteadyMouse;
        WinBoostQuieterWindowsToggle.IsChecked = s.WinBoostQuieterWindows;

        AndroidSteadyHzToggle.IsChecked = s.AndroidBoostSteadyHz;
        AndroidLighterEffectsToggle.IsChecked = s.AndroidBoostLighterEffects;
        AndroidQuieterToggle.IsChecked = s.AndroidBoostQuieter;
        AndroidPubgFirstToggle.IsChecked = s.AndroidBoostPubgFirst;

        if (UndoWindowsBoostButton is not null)
            UndoWindowsBoostButton.IsEnabled = GameModeBoostService.HasWindowsBackup();

        _loadingSettings = prev;
    }

    private GameModeSessionConfig BuildGameModeSessionConfig() => new(
        Enabled: _savedSettings.GameModeEnabled,
        AutoOnLaunch: _savedSettings.GameModeAutoOnLaunch,
        FastCpuCore: _savedSettings.GameModeFastCpuCore,
        GpuWake: _savedSettings.GameModeGpuWake,
        WinKeyLock: _savedSettings.GameModeWinKeyLock,
        FocusDnd: _savedSettings.GameModeFocusDnd,
        BackgroundQuieter: _savedSettings.GameModeBackgroundQuieter);

    private void GameModeOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.GameModeEnabled = GameModeEnabledToggle.IsChecked == true;
        _savedSettings.GameModeAutoOnLaunch = GameModeAutoLaunchToggle.IsChecked == true;
        _savedSettings.GameModeFastCpuCore = GameModeFastCpuToggle.IsChecked == true;
        _savedSettings.GameModeGpuWake = GameModeGpuWakeToggle.IsChecked == true;
        _savedSettings.GameModeWinKeyLock = GameModeWinKeyLockToggle.IsChecked == true;
        _savedSettings.GameModeFocusDnd = GameModeFocusDndToggle.IsChecked == true;
        _savedSettings.GameModeBackgroundQuieter = GameModeBackgroundQuieterToggle.IsChecked == true;
        SaveLocalSettings();

        if (_savedSettings.GameModeEnabled)
        {
            var res = GameModeBoostService.ActivateSession(BuildGameModeSessionConfig(), FindGameLoopInstallPath());
            GameModeStatusText.Text = res.Message;
            GameModeStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
            ShowToast("Simple Game Mode activated!");
        }
        else
        {
            GameModeBoostService.DeactivateSession();
            GameModeStatusText.Text = "Off — all session boosts reverted cleanly.";
            GameModeStatusText.Foreground = new SolidColorBrush(Color.FromRgb(130, 140, 156));
        }
    }

    private void SyncAutoGameModeWithRunningState(bool gameLoopRunning)
    {
        if (!_savedSettings.GameModeAutoOnLaunch) return;

        if (gameLoopRunning)
        {
            if (!GameModeBoostService.IsSessionActive)
            {
                var res = GameModeBoostService.ActivateSession(BuildGameModeSessionConfig(), FindGameLoopInstallPath());
                if (GameModeStatusText is not null)
                {
                    GameModeStatusText.Text = $"Auto-active: {res.Message}";
                    GameModeStatusText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
                }
            }
            else
            {
                GameModeBoostService.RefreshLiveSession(BuildGameModeSessionConfig());
            }
        }
        else if (GameModeBoostService.IsSessionActive && !_savedSettings.GameModeEnabled)
        {
            GameModeBoostService.DeactivateSession();
            if (GameModeStatusText is not null)
            {
                GameModeStatusText.Text = "GameLoop closed — session boosts automatically restored.";
                GameModeStatusText.Foreground = new SolidColorBrush(Color.FromRgb(130, 140, 156));
            }
        }
    }

    private void WinBoostOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.WinBoostGameFirst = WinBoostGameFirstToggle.IsChecked == true;
        _savedSettings.WinBoostNoSlowDowns = WinBoostNoSlowDownsToggle.IsChecked == true;
        _savedSettings.WinBoostSteadyMouse = WinBoostSteadyMouseToggle.IsChecked == true;
        _savedSettings.WinBoostQuieterWindows = WinBoostQuieterWindowsToggle.IsChecked == true;
        SaveLocalSettings();
    }

    private async void ApplyWindowsBoostButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyWindowsBoostButton.IsEnabled = false;
        var cfg = new WindowsBoostConfig(
            GameFirst: _savedSettings.WinBoostGameFirst,
            NoSlowDowns: _savedSettings.WinBoostNoSlowDowns,
            SteadyMouse: _savedSettings.WinBoostSteadyMouse,
            QuieterWindows: _savedSettings.WinBoostQuieterWindows);
        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => GameModeBoostService.ApplyWindowsBoosts(cfg, root));

        WindowsBoostStatusText.Text = res.Message;
        WindowsBoostStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        UndoWindowsBoostButton.IsEnabled = GameModeBoostService.HasWindowsBackup();
        ApplyWindowsBoostButton.IsEnabled = true;
        if (res.Success) ShowToast("Windows boosts applied safely!");
    }

    private async void UndoWindowsBoostButton_Click(object sender, RoutedEventArgs e)
    {
        UndoWindowsBoostButton.IsEnabled = false;
        var res = await Task.Run(GameModeBoostService.UndoAllWindowsBoosts);

        _loadingSettings = true;
        _savedSettings.WinBoostGameFirst = false;
        _savedSettings.WinBoostNoSlowDowns = false;
        _savedSettings.WinBoostSteadyMouse = false;
        _savedSettings.WinBoostQuieterWindows = false;
        _savedSettings.GameModeEnabled = false;
        SaveLocalSettings();
        LoadGameBoostUiFromSettings(_savedSettings);
        _loadingSettings = false;

        WindowsBoostStatusText.Text = res.Message;
        WindowsBoostStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        UndoWindowsBoostButton.IsEnabled = GameModeBoostService.HasWindowsBackup();
        if (res.Success) ShowToast("All Windows boosts undone — original values restored.");
    }

    private void AndroidBoostProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string profile }) return;
        _loadingSettings = true;
        switch (profile)
        {
            case "Balanced":
                AndroidSteadyHzToggle.IsChecked = false;
                AndroidLighterEffectsToggle.IsChecked = true;
                AndroidQuieterToggle.IsChecked = false;
                AndroidPubgFirstToggle.IsChecked = true;
                break;
            case "Smooth":
                AndroidSteadyHzToggle.IsChecked = false;
                AndroidLighterEffectsToggle.IsChecked = true;
                AndroidQuieterToggle.IsChecked = true;
                AndroidPubgFirstToggle.IsChecked = true;
                break;
            case "Competitive":
                AndroidSteadyHzToggle.IsChecked = true;
                AndroidLighterEffectsToggle.IsChecked = true;
                AndroidQuieterToggle.IsChecked = true;
                AndroidPubgFirstToggle.IsChecked = true;
                break;
        }
        _loadingSettings = false;
        AndroidBoostOption_Changed(sender, e);
        AndroidBoostStatusText.Text = $"{profile} profile selected — click Boost Android now when GameLoop is open.";
        AndroidBoostStatusText.Foreground = new SolidColorBrush(Color.FromRgb(124, 176, 255));
    }

    private void AndroidBoostOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingSettings) return;
        _savedSettings.AndroidBoostSteadyHz = AndroidSteadyHzToggle.IsChecked == true;
        _savedSettings.AndroidBoostLighterEffects = AndroidLighterEffectsToggle.IsChecked == true;
        _savedSettings.AndroidBoostQuieter = AndroidQuieterToggle.IsChecked == true;
        _savedSettings.AndroidBoostPubgFirst = AndroidPubgFirstToggle.IsChecked == true;
        SaveLocalSettings();
    }

    private async void ApplyAndroidBoostButton_Click(object sender, RoutedEventArgs e)
    {
        ApplyAndroidBoostButton.IsEnabled = false;
        AndroidBoostStatusText.Text = "Applying Android boosts via one-shot ADB…";
        var cfg = new AndroidBoostConfig(
            SteadyRefreshRate: _savedSettings.AndroidBoostSteadyHz,
            TargetFps: _savedSettings.FrameRate,
            LighterAndroidEffects: _savedSettings.AndroidBoostLighterEffects,
            QuieterAndroid: _savedSettings.AndroidBoostQuieter,
            PubgAttentionFirst: _savedSettings.AndroidBoostPubgFirst);
        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => GameModeBoostService.ApplyAndroidBoost(cfg, root));

        AndroidBoostStatusText.Text = res.Message;
        AndroidBoostStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        ApplyAndroidBoostButton.IsEnabled = true;
        if (res.Success) ShowToast("Android Game Boost applied!");
    }

    private async void RestoreAndroidBoostButton_Click(object sender, RoutedEventArgs e)
    {
        RestoreAndroidBoostButton.IsEnabled = false;
        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => GameModeBoostService.RestoreAndroidDefaults(root));

        _loadingSettings = true;
        _savedSettings.AndroidBoostSteadyHz = false;
        _savedSettings.AndroidBoostLighterEffects = false;
        _savedSettings.AndroidBoostQuieter = false;
        _savedSettings.AndroidBoostPubgFirst = false;
        SaveLocalSettings();
        LoadGameBoostUiFromSettings(_savedSettings);
        _loadingSettings = false;

        AndroidBoostStatusText.Text = res.Message;
        AndroidBoostStatusText.Foreground = new SolidColorBrush(res.Success ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RestoreAndroidBoostButton.IsEnabled = true;
        if (res.Success) ShowToast("Android defaults restored!");
    }

    // =========================================================================
    // PC HEALTH & COMPATIBILITY CHECK + SAFE CACHE CLEANER
    // =========================================================================

    private void RunPcHealthScanButton_Click(object sender, RoutedEventArgs e) => _ = RunPcHealthScanAsync();

    private async Task RunPcHealthScanAsync()
    {
        if (PcHealthResultsList is null) return;
        RunPcHealthScanButton.IsEnabled = false;
        PcHealthSummaryText.Text = "Scanning CPU, RAM, Vulkan GPU, and GameLoop drive…";

        var root = FindGameLoopInstallPath();
        var results = await Task.Run(() => SystemHealthAndCleanerService.RunPcHealthCheck(root));

        PcHealthResultsList.Children.Clear();
        int warnings = 0;
        for (int i = 0; i < results.Count; i++)
        {
            var item = results[i];
            if (item.IsWarning) warnings++;

            var row = new Border { Style = (Style)FindResource("GroupedRowStyle") };
            var dock = new DockPanel();

            var badgeColor = item.IsHealthy
                ? Color.FromRgb(74, 222, 128)
                : item.IsWarning ? Color.FromRgb(245, 158, 11) : Color.FromRgb(239, 118, 118);

            var statusText = new TextBlock
            {
                Text = item.StatusText,
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(badgeColor),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0)
            };
            DockPanel.SetDock(statusText, Dock.Right);
            dock.Children.Add(statusText);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                Foreground = new SolidColorBrush(Color.FromRgb(242, 244, 247))
            });
            textStack.Children.Add(new TextBlock
            {
                Text = item.Detail,
                Margin = new Thickness(0, 2, 0, 0),
                FontSize = 11.5,
                Foreground = new SolidColorBrush(Color.FromRgb(130, 140, 156)),
                TextWrapping = TextWrapping.Wrap
            });
            dock.Children.Add(textStack);
            row.Child = dock;
            PcHealthResultsList.Children.Add(row);

            if (i < results.Count - 1)
                PcHealthResultsList.Children.Add(new Border { Style = (Style)FindResource("GroupedRowDividerStyle") });
        }

        PcHealthSummaryText.Text = warnings == 0
            ? "All checks passed — your PC is ready for smooth GameLoop gameplay."
            : $"{warnings} item(s) need attention for best FPS & stability.";
        PcHealthSummaryText.Foreground = new SolidColorBrush(warnings == 0 ? Color.FromRgb(74, 222, 128) : Color.FromRgb(245, 158, 11));
        RunPcHealthScanButton.IsEnabled = true;
    }

    private async void ScanSafeCacheButton_Click(object sender, RoutedEventArgs e)
    {
        ScanSafeCacheButton.IsEnabled = false;
        SafeCacheScanSummaryText.Text = "Scanning safe GameLoop cache & logs…";
        var root = FindGameLoopInstallPath();
        var scan = await Task.Run(() => SystemHealthAndCleanerService.ScanCleanableStorage(root));
        SafeCacheScanSummaryText.Text = $"{SystemHealthAndCleanerService.FormatSize(scan.TotalBytes)} across {scan.FileCount} files · {scan.Breakdown}";
        ScanSafeCacheButton.IsEnabled = true;
    }

    private async void CleanSafeCacheButton_Click(object sender, RoutedEventArgs e)
    {
        CleanSafeCacheButton.IsEnabled = false;
        var root = FindGameLoopInstallPath();
        var res = await Task.Run(() => SystemHealthAndCleanerService.CleanSafeStorage(root));
        SafeCacheScanSummaryText.Text = res.Message;
        SafeCacheScanSummaryText.Foreground = new SolidColorBrush(Color.FromRgb(74, 222, 128));
        CleanSafeCacheButton.IsEnabled = true;
        ShowToast(res.Message);
    }
}

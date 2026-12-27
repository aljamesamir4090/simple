// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using Microsoft.Data.Sqlite;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Simple;

internal sealed record GameLoopSettingsValues(
    int? GameWidth = null,
    int? GameHeight = null,
    bool? UseAutomaticResolution = null,
    int? FrameRate = null,
    int? MaximumFrameRate = null,
    string? RenderDetail = null,
    int? WindowWidth = null,
    int? WindowHeight = null,
    int? Dpi = null,
    string? EngineMode = null,
    bool? AutoFullscreen = null,
    bool? FollowScreenAspectRatio = null,
    bool? HideFullscreenTopbar = null);

internal sealed record NativeFrameGenCheckResult(
    bool EnginePresent,
    bool WhitelistPresent,
    bool IsGpuWhitelisted,
    string GpuName,
    string VendorIdHex,
    string DeviceIdHex,
    string Summary);

internal sealed record RendererHealthStatus(
    bool IsHealthy,
    bool VulkanSupportedReg,
    bool IsGfxStreamReg,
    bool HasPoisonedGdiGeneric,
    string GpuSummary,
    string BadgeText,
    string DetailsText);

internal static class GameLoopSettingsBridge
{
    public const int ResolutionPresetVersion = 4;

    private static readonly (string Name, int Width, int Height)[] GameResolutionPresets =
    [
        ("Auto", 0, 0),
        ("720p", 1280, 720),
        ("1080p", 1920, 1080),
        ("2K", 2560, 1440),
        ("4K", 3840, 2160)
    ];

    private const string GameHostKey = "androws.com.tencent.ig.host_config";
    private const string GameUserKey = "androws.com.tencent.ig.local_user_config";
    private const string LauncherHostKey = "androws.com.tencent.launcher.host_config";

    private static readonly string[] DatabaseCandidates =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tencent", "GameLoop", "db", "Configs.db")
    };

    private static readonly string[] ActiveProcessNames =
    {
        "GameLoop", "GameLoopLauncher", "GameLoopEmulator", "GameLoopVm",
        "AndroidEmulator", "AndroidEmulatorEn", "AndroidEmulatorEx", "AndroidRenderer",
        "aow_exe", "AppMarket", "Tenstore", "GLABoxHeadless", "GLABoxSVC", "AndrowsFG"
    };

    public static string? FindDatabasePath()
    {
        foreach (var path in DatabaseCandidates)
        {
            if (!File.Exists(path)) continue;

            try
            {
                using var connection = Open(path, SqliteOpenMode.ReadOnly);
                using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM configs WHERE key IN ($game, $launcher)";
                command.Parameters.AddWithValue("$game", GameUserKey);
                command.Parameters.AddWithValue("$launcher", LauncherHostKey);
                if (Convert.ToInt32(command.ExecuteScalar()) == 2)
                    return path;
            }
            catch
            {
                // A missing, incompatible, or temporarily unavailable database is not a connection.
            }
        }

        return null;
    }

    public static GameLoopSettingsValues? ReadCurrentSettings()
    {
        var path = FindDatabasePath();
        if (path is null) return null;

        try
        {
            using var connection = Open(path, SqliteOpenMode.ReadOnly);
            var game = ReadJson(connection, GameUserKey);
            var gameHost = ReadJson(connection, GameHostKey);
            var launcherHost = ReadJson(connection, LauncherHostKey);
            var resolution = ReadIntPair(game?["resolution"]);
            var useAutomaticResolution = ReadBoolean(gameHost?["is_use_automatic_resolution"]);
            var windowSize = ReadIntPair(game?["landscape_render_wnd_size"]);
            var engineMode = ReadBoolean(gameHost?["vulkan_perfer"]) is bool prefersVulkan
                ? prefersVulkan ? "Vulkan" : "OpenGL"
                : null;

            return new GameLoopSettingsValues(
                GameWidth: resolution?.Width,
                GameHeight: resolution?.Height,
                UseAutomaticResolution: useAutomaticResolution,
                FrameRate: ReadInt(game?["frame_rate"]),
                MaximumFrameRate: ReadInt(gameHost?["maximum_frame_rate"]),
                RenderDetail: ReadInt(game?["clarity"]) switch
                {
                    1 => "Smooth",
                    2 => "Balanced",
                    3 => "HD",
                    _ => null
                },
                WindowWidth: windowSize?.Width,
                WindowHeight: windowSize?.Height,
                Dpi: ReadInt(launcherHost?["dpi"]),
                EngineMode: engineMode,
                AutoFullscreen: ReadBoolean(gameHost?["auto_fullscreen"]) ?? ReadBoolean(launcherHost?["auto_fullscreen"]),
                FollowScreenAspectRatio: ReadBoolean(gameHost?["follow_screen_aspect_ratio"]) ?? ReadBoolean(launcherHost?["follow_screen_aspect_ratio"]),
                HideFullscreenTopbar: ReadBoolean(game?["hide_full_screen_topbar"]));
        }
        catch
        {
            return null;
        }
    }

    public static string Apply(
        string gameResolution,
        string renderDetail,
        int windowWidth,
        int windowHeight,
        int dpi,
        string engineMode,
        int frameRate,
        bool autoFullscreen,
        bool followScreenAspectRatio,
        bool hideFullscreenTopbar)
    {
        if (windowWidth is < 720 or > 3840)
            throw new ArgumentOutOfRangeException(nameof(windowWidth), "GameLoop Beta accepts window widths from 720 to 3840 px.");
        if (windowHeight is < 720 or > 2160)
            throw new ArgumentOutOfRangeException(nameof(windowHeight), "GameLoop Beta accepts window heights from 720 to 2160 px.");
        if (dpi is < 120 or > 640)
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI must be from 120 to 640.");

        if (IsGameLoopRunning(out var processName))
            throw new InvalidOperationException($"Close GameLoop Beta completely before applying. {processName} is still running.");

        var databasePath = FindDatabasePath();
        if (databasePath is null)
            throw new InvalidOperationException("GameLoop Beta settings were not found. Open GameLoop once, then try again.");

        var backupPath = CreateBackup(databasePath);
        if (IsGameLoopRunning(out processName))
            throw new InvalidOperationException($"Close GameLoop Beta completely before applying. {processName} started while the backup was being made. Your backup is at {backupPath}.");

        using var connection = Open(databasePath, SqliteOpenMode.ReadWrite);
        using var transaction = connection.BeginTransaction();
        try
        {
            var game = ReadJson(connection, GameUserKey, transaction)
                       ?? throw new InvalidDataException("PUBG settings are missing from GameLoop Beta. Open PUBG in GameLoop once, then try again.");
            var gameHost = ReadJson(connection, GameHostKey, transaction)
                           ?? throw new InvalidDataException("PUBG host settings are missing from GameLoop Beta. Open PUBG in GameLoop once, then try again.");
            var launcherHost = ReadJson(connection, LauncherHostKey, transaction)
                               ?? throw new InvalidDataException("GameLoop display settings are missing from its database.");

            var maximumFrameRate = ReadInt(gameHost["maximum_frame_rate"]) ?? 120;
            var existingFrameRate = ReadInt(game["frame_rate"]);
            if ((frameRate < 30 || frameRate > maximumFrameRate) && frameRate != existingFrameRate)
                throw new ArgumentOutOfRangeException(nameof(frameRate), $"This GameLoop Beta build allows FPS values from 30 to {maximumFrameRate}.");

            var gameSize = ResolutionFor(gameResolution);
            if (gameResolution == "Auto")
            {
                game["resolution"] = Pair(0, 0);
                game["landscape_size"] = Pair(-1, -1);
                gameHost["is_use_automatic_resolution"] = 1;
            }
            else
            {
                game["resolution"] = Pair(gameSize.Width, gameSize.Height);
                game["landscape_size"] = Pair(gameSize.Width, gameSize.Height);
                gameHost["is_use_automatic_resolution"] = 0;
            }
            game["clarity"] = renderDetail switch
            {
                "Smooth" => 1,
                "Balanced" => 2,
                "HD" => 3,
                _ => throw new ArgumentOutOfRangeException(nameof(renderDetail), "Choose Smooth, Balanced, or HD.")
            };
            game["user_select_clarity"] = true;
            game["landscape_render_wnd_size"] = Pair(windowWidth, windowHeight);
            game["frame_rate"] = frameRate;
            game["hide_full_screen_topbar"] = hideFullscreenTopbar;

            launcherHost["dpi"] = dpi;
            gameHost["dpi"] = dpi;
            gameHost["auto_fullscreen"] = autoFullscreen;
            launcherHost["auto_fullscreen"] = autoFullscreen;
            gameHost["follow_screen_aspect_ratio"] = followScreenAspectRatio;
            launcherHost["follow_screen_aspect_ratio"] = followScreenAspectRatio;

            if (engineMode is "Vulkan" or "OpenGL")
                gameHost["vulkan_perfer"] = engineMode == "Vulkan";
            else if (engineMode != "GameLoop default")
                throw new ArgumentOutOfRangeException(nameof(engineMode), "This renderer is not available in the current GameLoop Beta build.");

            // If user picked Auto or Vulkan, also repair any poisoned Vulkan/GfxStream fallback flags in Registry
            if (engineMode != "OpenGL")
            {
                var health = CheckRendererHealth();
                if (!health.IsHealthy)
                    RepairGfxStreamVulkanRegistry(out _);
            }

            WriteJson(connection, transaction, GameUserKey, game);
            WriteJson(connection, transaction, GameHostKey, gameHost);
            WriteJson(connection, transaction, LauncherHostKey, launcherHost);
            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }

        PruneBackups();
        return backupPath;
    }

    public static bool IsGameLoopRunning(out string processName)
    {
        foreach (var name in ActiveProcessNames)
        {
            try
            {
                var process = Process.GetProcessesByName(name).FirstOrDefault();
                if (process is null) continue;
                processName = name;
                return true;
            }
            catch
            {
                // Continue checking the other known process names.
            }
        }

        processName = "";
        return false;
    }

    private static string CreateBackup(string databasePath)
    {
        var backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple", "GameLoopBackups");
        Directory.CreateDirectory(backupDirectory);
        var backupPath = Path.Combine(backupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmssfff}-Configs.db");

        using var source = Open(databasePath, SqliteOpenMode.ReadWrite);
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        destination.Open();
        source.BackupDatabase(destination);
        return backupPath;
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Cache = SqliteCacheMode.Shared,
            Pooling = false,
            DefaultTimeout = 3
        }.ToString());
        connection.Open();
        return connection;
    }

    private static JsonObject? ReadJson(SqliteConnection connection, string key, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT value, encrypt FROM configs WHERE key = $key";
        command.Parameters.AddWithValue("$key", key);
        using var reader = command.ExecuteReader();
        if (!reader.Read()) return null;
        if (reader.GetInt32(1) != 0)
            throw new InvalidDataException($"GameLoop stores {key} in an unsupported encrypted format. Nothing was changed.");
        return JsonNode.Parse(reader.GetString(0)) as JsonObject;
    }

    private static void WriteJson(SqliteConnection connection, SqliteTransaction transaction, string key, JsonObject value)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "UPDATE configs SET value = $value WHERE key = $key AND encrypt = 0";
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value.ToJsonString(new JsonSerializerOptions { WriteIndented = false }));
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidDataException($"GameLoop did not update {key}. The transaction has been rolled back.");
    }

    private static (int Width, int Height)? ReadIntPair(JsonNode? node)
    {
        if (node is not JsonArray { Count: 2 } array) return null;
        return int.TryParse(array[0]?.ToString(), out var width) && int.TryParse(array[1]?.ToString(), out var height)
            ? (width, height)
            : null;
    }

    private static int? ReadInt(JsonNode? node) => int.TryParse(node?.ToString(), out var value) ? value : null;

    private static bool? ReadBoolean(JsonNode? node)
    {
        if (node is null) return null;
        if (bool.TryParse(node.ToString(), out var boolean)) return boolean;
        if (int.TryParse(node.ToString(), out var numeric) && numeric is 0 or 1) return numeric == 1;
        return null;
    }

    private static JsonArray Pair(int width, int height) => new(JsonValue.Create(width), JsonValue.Create(height));

    public static IReadOnlyList<string> GameResolutionNames =>
        GameResolutionPresets.Select(preset => preset.Name).ToArray();

    public static (int Width, int Height) ResolutionFor(string resolution)
    {
        foreach (var preset in GameResolutionPresets)
        {
            if (preset.Name == resolution) return (preset.Width, preset.Height);
        }

        throw new ArgumentOutOfRangeException(nameof(resolution), "Choose a supported game resolution.");
    }

    public static string? ResolutionNameFor(int? width, int? height, bool? useAutomatic = null)
    {
        if (useAutomatic == true || (width == 0 && height == 0))
            return "Auto";

        if (width is null || height is null) return null;

        var exactMatch = GameResolutionPresets.FirstOrDefault(preset => preset.Width == width && preset.Height == height);
        if (exactMatch.Name is not null) return exactMatch.Name;

        // Recognize earlier Simple presets and map them to standard 16:9 values.
        return (width, height) switch
        {
            (856, 720) => "720p",
            (1280, 1080) => "1080p",
            (1712, 1440) => "2K",
            (2352, 1984) => "2K",
            (1280, 720) => "720p",
            (1920, 1080) => "1080p",
            (2560, 1440) => "2K",
            (3840, 2160) => "4K",
            _ => null
        };
    }

    public static (string? ClientVersion, string? EngineVersion) ReadInstalledVersions(string? gameLoopRoot)
    {
        string? clientVersion = null;
        try
        {
            using var hklm = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tencent\GameLoop");
            clientVersion = hklm?.GetValue("Version") as string;
            if (string.IsNullOrWhiteSpace(clientVersion))
            {
                using var hkcu = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Tencent\GameLoop");
                clientVersion = hkcu?.GetValue("Version") as string;
            }
        }
        catch { }

        string? engineVersion = null;
        if (!string.IsNullOrWhiteSpace(gameLoopRoot))
        {
            var appDir = Path.Combine(gameLoopRoot, "Application");
            try
            {
                if (Directory.Exists(appDir))
                {
                    engineVersion = Directory.EnumerateDirectories(appDir)
                        .Select(Path.GetFileName)
                        .Where(name => !string.IsNullOrWhiteSpace(name) && char.IsDigit(name![0]))
                        .OrderByDescending(name => name, StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                }
            }
            catch { }
        }

        return (clientVersion, engineVersion);
    }

    public static NativeFrameGenCheckResult CheckNativeFrameGenSupport(string? gameLoopRoot)
    {
        var gpuInfo = FrameGenerationEngine.DetectPrimaryGpuInfo();
        var vendorHex = gpuInfo.VendorId > 0 ? gpuInfo.VendorId.ToString("x4") : "";
        var deviceHex = gpuInfo.DeviceId > 0 ? gpuInfo.DeviceId.ToString("x4") : "";

        if (string.IsNullOrWhiteSpace(gameLoopRoot))
        {
            return new NativeFrameGenCheckResult(false, false, false, gpuInfo.GpuName, vendorHex, deviceHex,
                "GameLoop Beta install not found.");
        }

        string? rendererDir = null;
        var appDir = Path.Combine(gameLoopRoot, "Application");
        try
        {
            if (Directory.Exists(appDir))
            {
                rendererDir = Directory.EnumerateDirectories(appDir)
                    .OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
                    .Select(path => Path.Combine(path, "renderer"))
                    .FirstOrDefault(Directory.Exists);
            }
        }
        catch { }

        if (rendererDir is null)
            rendererDir = Path.Combine(appDir, "renderer");

        var fgExe = Path.Combine(rendererDir, "AndrowsFG.exe");
        var whitelistPath = Path.Combine(rendererDir, "fg_gpu_whitelist.json");
        var enginePresent = File.Exists(fgExe);
        var whitelistPresent = File.Exists(whitelistPath);

        if (!enginePresent)
        {
            return new NativeFrameGenCheckResult(false, whitelistPresent, false, gpuInfo.GpuName, vendorHex, deviceHex,
                "This GameLoop build does not include AndrowsFG.exe.");
        }

        if (!whitelistPresent || string.IsNullOrEmpty(deviceHex))
        {
            return new NativeFrameGenCheckResult(true, whitelistPresent, false, gpuInfo.GpuName, vendorHex, deviceHex,
                $"AndrowsFG.exe is installed, but GPU whitelist status could not be verified for {gpuInfo.GpuName}.");
        }

        try
        {
            var root = JsonNode.Parse(File.ReadAllText(whitelistPath)) as JsonObject;
            var supported = root?["supported_gpus"] as JsonObject;
            var vendorKey = vendorHex switch
            {
                "10de" => "nvidia",
                "1002" => "amd",
                "8086" => "intel",
                _ => null
            };

            var isWhitelisted = false;
            if (vendorKey is not null && supported?[vendorKey] is JsonArray ids)
            {
                isWhitelisted = ids.Any(node =>
                    string.Equals(node?.ToString(), deviceHex, StringComparison.OrdinalIgnoreCase));
            }

            var summary = isWhitelisted
                ? $"Supported on your {gpuInfo.GpuName} (device {deviceHex}) — GameLoop Beta exposes native Frame Gen."
                : $"Not available for {gpuInfo.GpuName} (device {deviceHex}) — not in GameLoop Beta’s official fg_gpu_whitelist.json. Use Simple’s DX11 Frame Generation below instead.";

            return new NativeFrameGenCheckResult(true, true, isWhitelisted, gpuInfo.GpuName, vendorHex, deviceHex, summary);
        }
        catch
        {
            return new NativeFrameGenCheckResult(true, true, false, gpuInfo.GpuName, vendorHex, deviceHex,
                $"AndrowsFG.exe found, could not parse fg_gpu_whitelist.json.");
        }
    }

    public static RendererHealthStatus CheckRendererHealth()
    {
        bool vulkanSupportOk = true;
        bool isGfxStreamOk = true;
        bool poisonedGdi = false;
        string gpuSummary = "Unknown GPU";

        try
        {
            using var hkcuEnv = Registry.CurrentUser.OpenSubKey(@"Software\Tencent\GameLoop\Env");
            if (hkcuEnv is not null)
            {
                if (hkcuEnv.GetValue("vulkan_support") is object vkObj)
                    vulkanSupportOk = Convert.ToInt64(vkObj) != 0;

                if (hkcuEnv.GetValue("vulkan_info") is string vkInfo && !string.IsNullOrWhiteSpace(vkInfo))
                {
                    try
                    {
                        var node = JsonNode.Parse(vkInfo);
                        var name = node?["name"]?.GetValue<string>();
                        var ver = node?["driverVersion"]?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(name))
                            gpuSummary = string.IsNullOrWhiteSpace(ver) ? name : $"{name} (driver {ver})";
                    }
                    catch { }
                }
            }

            using var hkcuGfx = Registry.CurrentUser.OpenSubKey(@"Software\Tencent\GameLoop\Env\GraphicInfo\GameLoopAssistant.exe");
            if (hkcuGfx?.GetValue("OpenglRenderer") is string rdr &&
                rdr.Contains("GDI Generic", StringComparison.OrdinalIgnoreCase))
            {
                poisonedGdi = true;
            }
        }
        catch { }

        try
        {
            using var hklmGl = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tencent\GameLoop");
            if (hklmGl?.GetValue("IsGfxStream") is object gfxObj)
            {
                var s = gfxObj.ToString()?.Trim();
                isGfxStreamOk = !string.Equals(s, "0", StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(s, "false", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch { }

        bool healthy = vulkanSupportOk && isGfxStreamOk && !poisonedGdi;
        if (healthy)
        {
            return new RendererHealthStatus(
                true,
                vulkanSupportOk,
                isGfxStreamOk,
                poisonedGdi,
                gpuSummary,
                "GfxStream Vulkan Active",
                $"Healthy ({gpuSummary}) — vulkan_support=1 · IsGfxStream=1 · Full sRGB, HDR water reflections & HD/HDR character shaders enabled.");
        }

        var issues = new List<string>();
        if (!vulkanSupportOk) issues.Add("vulkan_support=0 (forced Legacy Host OpenGL)");
        if (!isGfxStreamOk) issues.Add("IsGfxStream=0 (GfxStream Vulkan disabled)");
        if (poisonedGdi) issues.Add("Cached 'GDI Generic 1.1.0' GPU probe");

        return new RendererHealthStatus(
            false,
            vulkanSupportOk,
            isGfxStreamOk,
            poisonedGdi,
            gpuSummary,
            "Stuck on Legacy OpenGL!",
            $"Detected: {string.Join(" · ", issues)}. Legacy OpenGL disables sRGB and causes HD/HDR invisible character bodies, blocky cyan HDR water, and matte flat water on AMD GPUs. Close GameLoop and click Restore GfxStream / Vulkan.");
    }

    public static bool RepairGfxStreamVulkanRegistry(out string message)
    {
        var fixedItems = new List<string>();
        var errors = new List<string>();

        try
        {
            using var hkcuEnv = Registry.CurrentUser.CreateSubKey(@"Software\Tencent\GameLoop\Env", writable: true);
            hkcuEnv.SetValue("vulkan_support", 1L, RegistryValueKind.QWord);
            fixedItems.Add("HKCU vulkan_support=1");
        }
        catch (Exception ex) { errors.Add($"HKCU vulkan_support: {ex.Message}"); }

        try
        {
            using var hkcuDur = Registry.CurrentUser.CreateSubKey(@"Software\Tencent\GameLoop\Duration", writable: true);
            hkcuDur.SetValue("UpdateVulkanSupport", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), RegistryValueKind.QWord);
        }
        catch { }

        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Tencent\GameLoop\Env\GraphicInfo\GameLoopAssistant.exe", throwOnMissingSubKey: false);
            fixedItems.Add("cleared GDI Generic cache");
        }
        catch { }

        try
        {
            using var hklmGl = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Tencent\GameLoop", writable: true);
            if (hklmGl is not null)
            {
                hklmGl.SetValue("IsGfxStream", "1", RegistryValueKind.String);
                fixedItems.Add("HKLM IsGfxStream=1");
            }
        }
        catch (Exception ex) { errors.Add($"HKLM IsGfxStream (needs Admin): {ex.Message}"); }

        try
        {
            Registry.LocalMachine.DeleteSubKeyTree(@"SOFTWARE\Tencent\GameLoop\Env\GraphicInfo\GameLoopAssistant.exe", throwOnMissingSubKey: false);
        }
        catch { }

        // Also update androws.com.tencent.ig.host_config vulkan_perfer = true if GameLoop is closed
        if (!IsGameLoopRunning(out _))
        {
            try
            {
                var dbPath = FindDatabasePath();
                if (dbPath is not null)
                {
                    using var conn = Open(dbPath, SqliteOpenMode.ReadWrite);
                    using var tx = conn.BeginTransaction();
                    var gameHost = ReadJson(conn, GameHostKey, tx);
                    if (gameHost is not null)
                    {
                        gameHost["vulkan_perfer"] = true;
                        WriteJson(conn, tx, GameHostKey, gameHost);
                        tx.Commit();
                        fixedItems.Add("Configs.db vulkan_perfer=true");
                    }
                }
            }
            catch { }
        }

        if (fixedItems.Count > 0 && errors.Count == 0)
        {
            message = $"Restored GfxStream Vulkan ({string.Join(", ", fixedItems)})! Restart GameLoop Beta to fix HD/HDR character & glassy water shaders.";
            return true;
        }

        message = fixedItems.Count > 0
            ? $"Partially repaired ({string.Join(", ", fixedItems)}), warnings: {string.Join("; ", errors)}"
            : $"Repair failed: {string.Join("; ", errors)}";
        return fixedItems.Count > 0;
    }

    private static void PruneBackups()
    {
        var backupDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Simple", "GameLoopBackups");
        if (!Directory.Exists(backupDirectory)) return;

        foreach (var oldBackup in Directory.GetFiles(backupDirectory, "*-Configs.db")
                     .OrderByDescending(File.GetCreationTimeUtc).Skip(10))
        {
            try { File.Delete(oldBackup); }
            catch { /* A backup that cannot be removed is kept. */ }
        }

        // Also prune accumulated .abox backup files (keep newest 15) so GameLoopBackups never bloats
        foreach (var oldAbox in Directory.GetFiles(backupDirectory, "*.abox")
                     .OrderByDescending(File.GetCreationTimeUtc).Skip(15))
        {
            try { File.Delete(oldAbox); }
            catch { }
        }
    }
}

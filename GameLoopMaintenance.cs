// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;

namespace Simple;

internal sealed record CleanerCategoryResult(string Key, long Bytes, string[] Paths);

internal sealed record CleanerScanSummary(
    CleanerCategoryResult Logs,
    CleanerCategoryResult WebCache,
    CleanerCategoryResult TempFiles,
    int BackupCount,
    long BackupBytes,
    string? LatestBackupPath,
    DateTime? LatestBackupTime);

internal static class GameLoopMaintenance
{
    public static string BackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "GameLoopBackups");

    public static CleanerScanSummary Scan(string? gameLoopInstallRoot)
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tencent", "GameLoop");
        var localAppData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tencent", "GameLoop");

        var versionedAppDirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameLoopInstallRoot))
        {
            var appDir = Path.Combine(gameLoopInstallRoot, "Application");
            try
            {
                if (Directory.Exists(appDir))
                    versionedAppDirs.AddRange(Directory.EnumerateDirectories(appDir));
            }
            catch { }
        }

        var logCandidates = new List<string?>
        {
            Path.Combine(appData, "log"),
            Path.Combine(appData, "logs"),
            Path.Combine(appData, "ams_cache", "log"),
            Path.Combine(appData, "crash"),
            Path.Combine(appData, "crashpad"),
            Path.Combine(localAppData, "log"),
            Path.Combine(localAppData, "logs"),
            Path.Combine(localAppData, "crash"),
            gameLoopInstallRoot is null ? null : Path.Combine(gameLoopInstallRoot, "logs"),
            gameLoopInstallRoot is null ? null : Path.Combine(gameLoopInstallRoot, "log"),
            gameLoopInstallRoot is null ? null : Path.Combine(gameLoopInstallRoot, "crash")
        };
        foreach (var verDir in versionedAppDirs)
            logCandidates.Add(Path.Combine(verDir, "logs"));

        var logPaths = ExistingDirectories(logCandidates.ToArray());

        var webCachePaths = ExistingDirectories(
            Path.Combine(appData, "Cache"),
            Path.Combine(appData, "Code Cache"),
            Path.Combine(appData, "GPUCache"),
            Path.Combine(appData, "WebCache"),
            Path.Combine(appData, "Service Worker", "CacheStorage"),
            Path.Combine(appData, "cef", "CEF_GameLoop", "Cache"),
            Path.Combine(appData, "cef", "CEF_GameLoop", "Code Cache"),
            Path.Combine(appData, "cef", "CEF_GameLoop", "GPUCache"),
            Path.Combine(appData, "cef", "CEF_GameLoop", "GrShaderCache"),
            Path.Combine(appData, "cef", "CEF_GameLoop", "ShaderCache"),
            Path.Combine(appData, "cef", "CEF_GameLoopEmulator", "Cache"),
            Path.Combine(appData, "cef", "CEF_GameLoopEmulator", "Code Cache"),
            Path.Combine(appData, "cef", "CEF_GameLoopEmulator", "GPUCache"),
            Path.Combine(localAppData, "Cache"),
            Path.Combine(localAppData, "Code Cache"),
            Path.Combine(localAppData, "GPUCache"),
            Path.Combine(localAppData, "WebCache"));

        var tempCandidates = new List<string?>
        {
            Path.Combine(appData, "temp"),
            Path.Combine(appData, "tmp"),
            Path.Combine(localAppData, "temp"),
            Path.Combine(localAppData, "tmp"),
            gameLoopInstallRoot is null ? null : Path.Combine(gameLoopInstallRoot, "temp")
        };
        foreach (var verDir in versionedAppDirs)
            tempCandidates.Add(Path.Combine(verDir, "ano_tmp"));

        var tempPaths = ExistingDirectories(tempCandidates.ToArray());

        var logsBytes = logPaths.Sum(ComputeDirectoryBytes);
        var cacheBytes = webCachePaths.Sum(ComputeDirectoryBytes);
        var tempBytes = tempPaths.Sum(ComputeDirectoryBytes);

        var backups = Directory.Exists(BackupDirectory)
            ? Directory.GetFiles(BackupDirectory, "*-Configs.db")
                .Select(path => new FileInfo(path))
                .OrderByDescending(info => info.CreationTimeUtc)
                .ToArray()
            : [];

        var latest = backups.FirstOrDefault();
        return new CleanerScanSummary(
            Logs: new CleanerCategoryResult("logs", logsBytes, logPaths),
            WebCache: new CleanerCategoryResult("cache", cacheBytes, webCachePaths),
            TempFiles: new CleanerCategoryResult("temp", tempBytes, tempPaths),
            BackupCount: backups.Length,
            BackupBytes: backups.Sum(b => b.Length),
            LatestBackupPath: latest?.FullName,
            LatestBackupTime: latest?.CreationTime);
    }

    public static long CleanDirectories(IEnumerable<string> directories)
    {
        long freed = 0;
        foreach (var dir in directories.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(dir)) continue;
            freed += ClearDirectoryContents(dir);
        }
        return freed;
    }

    public static string CreateManualBackup()
    {
        var dbPath = GameLoopSettingsBridge.FindDatabasePath()
                     ?? throw new InvalidOperationException("GameLoop Beta Configs.db was not found.");
        Directory.CreateDirectory(BackupDirectory);
        var backupPath = Path.Combine(BackupDirectory, $"{DateTime.Now:yyyyMMdd-HHmmssfff}-Configs.db");

        // Use SQLite's online BackupDatabase API so all WAL (-wal) transactions (keymaps, settings) are included!
        using var source = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        using var destination = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = backupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
        return backupPath;
    }

    public static string RestoreLatestBackup()
    {
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var processName))
            throw new InvalidOperationException($"Close GameLoop Beta ({processName}) before restoring a backup.");

        var dbPath = GameLoopSettingsBridge.FindDatabasePath()
                     ?? throw new InvalidOperationException("GameLoop Beta Configs.db was not found.");

        if (!Directory.Exists(BackupDirectory))
            throw new InvalidOperationException("No backups found yet.");

        var latest = Directory.GetFiles(BackupDirectory, "*-Configs.db")
            .OrderByDescending(File.GetCreationTimeUtc)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("No backups found yet.");

        SqliteConnection.ClearAllPools();
        File.Copy(latest, dbPath, overwrite: true);

        // Remove stale WAL/SHM sidecar files so SQLite never replays old WAL frames over the restored DB!
        try { if (File.Exists(dbPath + "-wal")) File.Delete(dbPath + "-wal"); } catch { }
        try { if (File.Exists(dbPath + "-shm")) File.Delete(dbPath + "-shm"); } catch { }
        return latest;
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
        if (bytes < 1024L * 1024L * 1024L) return $"{bytes / (1024d * 1024d):0.#} MB";
        return $"{bytes / (1024d * 1024d * 1024d):0.##} GB";
    }

    private static string[] ExistingDirectories(params string?[] candidates) =>
        candidates
            .Where(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            .Select(path => Path.GetFullPath(path!))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static long ComputeDirectoryBytes(string path)
    {
        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                try { total += new FileInfo(file).Length; } catch { }
            }
        }
        catch { }
        return total;
    }

    private static long ClearDirectoryContents(string root)
    {
        long freed = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var len = new FileInfo(file).Length;
                    File.Delete(file);
                    freed += len;
                }
                catch { }
            }
            foreach (var dir in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(p => p.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir, false);
                }
                catch { }
            }
        }
        catch { }
        return freed;
    }
}

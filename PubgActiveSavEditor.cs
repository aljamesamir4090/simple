// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using System.Text;

namespace Simple;

internal sealed record ActiveSavGraphicsProfile(
    string CombatGraphics,
    string CombatFps,
    string CombatStyle,
    string LobbyGraphics,
    string LobbyFps,
    string LobbyStyle,
    bool DisableAdaptiveGraphics);

internal sealed record ActiveSavBackupEntry(
    string FilePath,
    string DisplayLabel,
    DateTime CreatedAt)
{
    public override string ToString() => DisplayLabel;
}

internal sealed record ActiveSavOperationResult(
    bool Success,
    bool BlockedByPubg,
    string Message,
    string? PackageName = null,
    string? BackupPath = null,
    ActiveSavGraphicsProfile? ReadBackProfile = null);

/// <summary>
/// Offline PUBG MOBILE Active.sav (UE4 GVAS) backup, reader & in-place patcher via data.vhd (ext4).
/// Verified against live PUBG Mobile v4.7 Active.sav schema:
///   BattleRenderQuality / LobbyRenderQuality / MainCityRenderQuality / ManorRenderQuality:
///     1=Super Smooth, 2=Smooth, 3=Balanced, 4=HD, 5=HDR, 6=Ultra HDR, 7=Extreme HDR
///   BattleFPS / LobbyFPS / FPSLevel / MainCityFPS:
///     2=Power Saving (20), 3=Medium (25), 4=High (30), 5=Ultra (40), 6=Extreme (60), 7=Extreme+ (90), 8=Ultra Extreme (120)
///   BattleRenderStyle / LobbyRenderStyle:
///     1=Classic, 2=Colorful, 3=Realistic, 4=Soft, 5=Movie
///   DeviceAutoAdaptEX (BoolProperty): 0=Disabled (stops PUBG from downgrading shadows/lighting/reflections)
/// </summary>
internal static class PubgActiveSavEditor
{
    public static readonly string BackupDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "ActiveSavBackups");

    public static readonly (string Label, int Value)[] GraphicsOptions =
    [
        ("Super Smooth", 1),
        ("Smooth", 2),
        ("Balanced", 3),
        ("HD", 4),
        ("HDR", 5),
        ("Ultra HDR", 6),
        ("Extreme HDR", 7)
    ];

    public static readonly (string Label, int Value)[] FpsOptions =
    [
        ("Power Saving (20 FPS)", 2),
        ("Medium (25 FPS)", 3),
        ("High (30 FPS)", 4),
        ("Ultra (40 FPS)", 5),
        ("Extreme (60 FPS)", 6),
        ("Extreme+ (90 FPS)", 7),
        ("Ultra Extreme (120 FPS)", 8)
    ];

    public static readonly (string Label, int Value)[] StyleOptions =
    [
        ("Classic", 1),
        ("Colorful", 2),
        ("Realistic", 3),
        ("Soft", 4),
        ("Movie", 5)
    ];

    public static IReadOnlyList<string> GraphicsLabels => GraphicsOptions.Select(o => o.Label).ToArray();
    public static IReadOnlyList<string> FpsLabels => FpsOptions.Select(o => o.Label).ToArray();
    public static IReadOnlyList<string> StyleLabels => StyleOptions.Select(o => o.Label).ToArray();

    private static readonly byte[] IntPropertyMarker = Encoding.ASCII.GetBytes("IntProperty\0");
    private static readonly byte[] BoolPropertyMarker = Encoding.ASCII.GetBytes("BoolProperty\0");

    public static int GraphicsLabelToValue(string label)
    {
        var found = GraphicsOptions.FirstOrDefault(o => string.Equals(o.Label, label, StringComparison.OrdinalIgnoreCase));
        return found.Label is not null ? found.Value : 2;
    }

    public static string GraphicsValueToLabel(int value)
    {
        var found = GraphicsOptions.FirstOrDefault(o => o.Value == value);
        return found.Label ?? $"Custom ({value})";
    }

    public static int FpsLabelToValue(string label)
    {
        var found = FpsOptions.FirstOrDefault(o => string.Equals(o.Label, label, StringComparison.OrdinalIgnoreCase));
        return found.Label is not null ? found.Value : 7;
    }

    public static string FpsValueToLabel(int value)
    {
        var found = FpsOptions.FirstOrDefault(o => o.Value == value);
        return found.Label ?? $"Custom ({value})";
    }

    public static int StyleLabelToValue(string label)
    {
        var found = StyleOptions.FirstOrDefault(o => string.Equals(o.Label, label, StringComparison.OrdinalIgnoreCase));
        return found.Label is not null ? found.Value : 2;
    }

    public static string StyleValueToLabel(int value)
    {
        var found = StyleOptions.FirstOrDefault(o => o.Value == value);
        return found.Label ?? "Colorful";
    }

    public static bool HasBackup() => ListBackups().Count > 0;

    public static IReadOnlyList<ActiveSavBackupEntry> ListBackups()
    {
        if (!Directory.Exists(BackupDirectory)) return [];

        var list = new List<ActiveSavBackupEntry>();
        foreach (var file in Directory.EnumerateFiles(BackupDirectory, "*-Active.sav")
                     .OrderByDescending(f => Path.GetFileName(f).StartsWith("ORIGINAL-", StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(File.GetCreationTimeUtc))
        {
            try
            {
                var name = Path.GetFileName(file);
                var isOriginal = name.StartsWith("ORIGINAL-", StringComparison.OrdinalIgnoreCase);
                var created = File.GetLastWriteTime(file);
                var bytes = File.ReadAllBytes(file);
                var prof = ReadProfileFromBytes(bytes);
                var tag = isOriginal ? "[ORIGINAL] " : "";
                var detail = prof is not null
                    ? $" · Combat {prof.CombatGraphics}/{prof.CombatFps.Split(' ')[0]} · Lobby {prof.LobbyGraphics}/{prof.LobbyFps.Split(' ')[0]}"
                    : $" · {bytes.Length / 1024.0:0.#} KB";
                list.Add(new ActiveSavBackupEntry(file, $"{tag}{created:dd MMM HH:mm}{detail}", created));
            }
            catch { }
        }
        return list;
    }

    public static ActiveSavOperationResult BackupCurrentOffline(string? gameLoopRoot)
    {
        if (!GameLoopVhdExt4Bridge.TryReadActiveSav(gameLoopRoot, out var loc, out var err) || loc is null)
            return new ActiveSavOperationResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        var backupPath = SaveProtectedBackup(loc.FileBytes, loc.PackageName);
        var profile = ReadProfileFromBytes(loc.FileBytes);
        return new ActiveSavOperationResult(
            true,
            false,
            $"Backed up Active.sav offline from data.vhd ({Path.GetFileName(backupPath)}, {loc.FileSize / 1024.0:0.#} KB) — zero ADB used.",
            loc.PackageName,
            backupPath,
            profile);
    }

    public static ActiveSavOperationResult ReadCurrentOffline(string? gameLoopRoot)
    {
        if (!GameLoopVhdExt4Bridge.TryReadActiveSav(gameLoopRoot, out var loc, out var err) || loc is null)
            return new ActiveSavOperationResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        var profile = ReadProfileFromBytes(loc.FileBytes);
        if (profile is null)
        {
            return new ActiveSavOperationResult(false, false,
                $"Read Active.sav ({loc.FileSize} bytes) from data.vhd, but could not parse GVAS graphics fields.",
                loc.PackageName);
        }

        return new ActiveSavOperationResult(
            true,
            false,
            $"Active.sav ({loc.PackageName}): Combat {profile.CombatGraphics} · {profile.CombatFps} · {profile.CombatStyle}  |  Lobby {profile.LobbyGraphics} · {profile.LobbyFps} · {profile.LobbyStyle}",
            loc.PackageName,
            ReadBackProfile: profile);
    }

    public static ActiveSavOperationResult ApplyOffline(string? gameLoopRoot, ActiveSavGraphicsProfile desired)
    {
        if (!GameLoopVhdExt4Bridge.TryReadActiveSav(gameLoopRoot, out var loc, out var err) || loc is null)
            return new ActiveSavOperationResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        // Only auto-create the protected [ORIGINAL] backup once — never spam duplicate backups on every Apply.
        Directory.CreateDirectory(BackupDirectory);
        var existingOriginal = Directory.EnumerateFiles(BackupDirectory, "ORIGINAL-*-Active.sav").FirstOrDefault();
        var backupPath = existingOriginal ?? SaveProtectedBackup(loc.FileBytes, loc.PackageName);

        var patched = (byte[])loc.FileBytes.Clone();
        var combatGfx = GraphicsLabelToValue(desired.CombatGraphics);
        var combatFps = FpsLabelToValue(desired.CombatFps);
        var combatStyle = StyleLabelToValue(desired.CombatStyle);
        var lobbyGfx = GraphicsLabelToValue(desired.LobbyGraphics);
        var lobbyFps = FpsLabelToValue(desired.LobbyFps);
        var lobbyStyle = StyleLabelToValue(desired.LobbyStyle);

        int updated = 0;
        // Combat + Hub/WOW/Home Graphics Quality
        updated += PatchIntProperty(patched, "BattleRenderQuality", combatGfx) ? 1 : 0;
        updated += PatchIntProperty(patched, "GFBestQBattle", combatGfx) ? 1 : 0;
        updated += PatchIntProperty(patched, "MainCityRenderQuality", combatGfx) ? 1 : 0;
        updated += PatchIntProperty(patched, "ManorRenderQuality", lobbyGfx) ? 1 : 0;

        // Lobby Graphics Quality
        updated += PatchIntProperty(patched, "LobbyRenderQuality", lobbyGfx) ? 1 : 0;
        updated += PatchIntProperty(patched, "GFBestQLobby", lobbyGfx) ? 1 : 0;

        // FPS across Combat, Lobby, Global FPSLevel, and Hub/WOW MainCityFPS
        updated += PatchIntProperty(patched, "BattleFPS", combatFps) ? 1 : 0;
        updated += PatchIntProperty(patched, "FPSLevel", combatFps) ? 1 : 0;
        updated += PatchIntProperty(patched, "MainCityFPS", combatFps) ? 1 : 0;
        updated += PatchIntProperty(patched, "LobbyFPS", lobbyFps) ? 1 : 0;

        // Visual Style (Classic / Colorful / Realistic / Soft / Movie)
        updated += PatchIntProperty(patched, "BattleRenderStyle", combatStyle) ? 1 : 0;
        updated += PatchIntProperty(patched, "LobbyRenderStyle", lobbyStyle) ? 1 : 0;

        // Disable Adaptive Graphics so PUBG stops dynamically downgrading shadows/lighting/reflections
        updated += PatchBoolProperty(patched, "DeviceAutoAdaptEX", !desired.DisableAdaptiveGraphics) ? 1 : 0;

        if (updated == 0)
        {
            return new ActiveSavOperationResult(false, false,
                "Could not locate Combat/Lobby GVAS properties inside Active.sav — file left untouched.",
                loc.PackageName, backupPath);
        }

        if (!GameLoopVhdExt4Bridge.TryWriteActiveSavInPlace(gameLoopRoot, loc.PackageName, patched, out var writeErr))
        {
            return new ActiveSavOperationResult(false, writeErr.Contains("running", StringComparison.OrdinalIgnoreCase),
                writeErr, loc.PackageName, backupPath);
        }

        var readBack = ReadProfileFromBytes(patched);
        return new ActiveSavOperationResult(
            true,
            false,
            $"Applied offline to data.vhd ({updated} fields: Combat {desired.CombatGraphics}/{desired.CombatFps}/{desired.CombatStyle} · Lobby {desired.LobbyGraphics}/{desired.LobbyFps}/{desired.LobbyStyle} · AutoAdapt={(desired.DisableAdaptiveGraphics ? "Off" : "On")}) · backup saved.",
            loc.PackageName,
            backupPath,
            readBack);
    }

    public static ActiveSavOperationResult RestoreBackupOffline(string? gameLoopRoot, string? backupFilePath = null)
    {
        var targetBackup = !string.IsNullOrWhiteSpace(backupFilePath) && File.Exists(backupFilePath)
            ? backupFilePath
            : ListBackups().FirstOrDefault()?.FilePath;
        if (targetBackup is null || !File.Exists(targetBackup))
            return new ActiveSavOperationResult(false, false, "No Active.sav backup found yet.");

        if (!GameLoopVhdExt4Bridge.TryReadActiveSav(gameLoopRoot, out var loc, out var err) || loc is null)
            return new ActiveSavOperationResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        var backupBytes = File.ReadAllBytes(targetBackup);
        if (backupBytes.Length == loc.FileSize)
        {
            if (!GameLoopVhdExt4Bridge.TryWriteActiveSavInPlace(gameLoopRoot, loc.PackageName, backupBytes, out var writeErr))
                return new ActiveSavOperationResult(false, writeErr.Contains("running", StringComparison.OrdinalIgnoreCase), writeErr);

            var readBack = ReadProfileFromBytes(backupBytes);
            return new ActiveSavOperationResult(
                true,
                false,
                $"Restored {Path.GetFileName(targetBackup)} exact binary offline into data.vhd ({loc.PackageName}) · zero ADB used.",
                loc.PackageName,
                targetBackup,
                readBack);
        }

        // Size-safe fallback: PUBG updates can grow/shrink Active.sav by a few bytes between sessions.
        // Extract all saved Graphics / FPS / Style / AutoAdapt settings from the backup and patch them in-place!
        var savedProfile = ReadProfileFromBytes(backupBytes);
        if (savedProfile is null)
        {
            return new ActiveSavOperationResult(false, false,
                $"Backup size ({backupBytes.Length} B) differs from current Active.sav ({loc.FileSize} B) and profile fields could not be parsed.");
        }

        var patchResult = ApplyOffline(gameLoopRoot, savedProfile);
        if (!patchResult.Success) return patchResult;

        return new ActiveSavOperationResult(
            true,
            false,
            $"Active.sav size changed ({backupBytes.Length} → {loc.FileSize} B) — safely restored all Combat/Lobby Graphics, FPS & Style values from {Path.GetFileName(targetBackup)}!",
            patchResult.PackageName,
            targetBackup,
            patchResult.ReadBackProfile);
    }

    private static string SaveProtectedBackup(byte[] bytes, string packageName)
    {
        Directory.CreateDirectory(BackupDirectory);
        var hasOriginal = Directory.EnumerateFiles(BackupDirectory, "ORIGINAL-*-Active.sav").Any();
        var prefix = hasOriginal ? "" : "ORIGINAL-";
        var backupPath = Path.Combine(BackupDirectory, $"{prefix}{DateTime.Now:yyyyMMdd-HHmmssfff}-{packageName}-Active.sav");
        File.WriteAllBytes(backupPath, bytes);
        PruneBackups();
        return backupPath;
    }

    internal static ActiveSavGraphicsProfile? ReadProfileFromBytes(byte[] data)
    {
        var combatGfx = TryReadIntProperty(data, "BattleRenderQuality");
        var lobbyGfx = TryReadIntProperty(data, "LobbyRenderQuality") ?? combatGfx;
        var combatFps = TryReadIntProperty(data, "BattleFPS");
        var lobbyFps = TryReadIntProperty(data, "LobbyFPS") ?? combatFps;
        var combatStyle = TryReadIntProperty(data, "BattleRenderStyle");
        var lobbyStyle = TryReadIntProperty(data, "LobbyRenderStyle") ?? combatStyle;
        var autoAdapt = TryReadBoolProperty(data, "DeviceAutoAdaptEX");

        if (combatGfx is null && lobbyGfx is null && combatFps is null && lobbyFps is null)
            return null;

        return new ActiveSavGraphicsProfile(
            CombatGraphics: combatGfx.HasValue ? GraphicsValueToLabel(combatGfx.Value) : "—",
            CombatFps: combatFps.HasValue ? FpsValueToLabel(combatFps.Value) : "—",
            CombatStyle: combatStyle.HasValue ? StyleValueToLabel(combatStyle.Value) : "Colorful",
            LobbyGraphics: lobbyGfx.HasValue ? GraphicsValueToLabel(lobbyGfx.Value) : "—",
            LobbyFps: lobbyFps.HasValue ? FpsValueToLabel(lobbyFps.Value) : "—",
            LobbyStyle: lobbyStyle.HasValue ? StyleValueToLabel(lobbyStyle.Value) : "Colorful",
            DisableAdaptiveGraphics: autoAdapt == false);
    }

    internal static int? TryReadIntProperty(byte[] data, string propertyName)
    {
        var offset = FindIntPropertyValueOffset(data, propertyName);
        if (offset < 0 || offset + 4 > data.Length) return null;
        return BitConverter.ToInt32(data, offset);
    }

    internal static bool PatchIntProperty(byte[] data, string propertyName, int newValue)
    {
        var offset = FindIntPropertyValueOffset(data, propertyName);
        if (offset < 0 || offset + 4 > data.Length) return false;
        var bytes = BitConverter.GetBytes(newValue);
        Buffer.BlockCopy(bytes, 0, data, offset, 4);
        return true;
    }

    internal static bool? TryReadBoolProperty(byte[] data, string propertyName)
    {
        var offset = FindBoolPropertyValueOffset(data, propertyName);
        if (offset < 0 || offset >= data.Length) return null;
        return data[offset] != 0;
    }

    internal static bool PatchBoolProperty(byte[] data, string propertyName, bool value)
    {
        var offset = FindBoolPropertyValueOffset(data, propertyName);
        if (offset < 0 || offset >= data.Length) return false;
        data[offset] = value ? (byte)1 : (byte)0;
        return true;
    }

    private static int FindBoolPropertyValueOffset(byte[] data, string propertyName)
    {
        // UE4 GVAS BoolProperty layout:
        // [int32 nameLen][ASCII name + \0][int32 13]["BoolProperty\0"][int32 0 (size)][int32 0 (index)][byte boolVal][byte hasGuid (0x00)]
        var nameBytes = Encoding.ASCII.GetBytes(propertyName + "\0");
        var searchStart = 0;

        while (searchStart < data.Length - nameBytes.Length - 26)
        {
            var idx = IndexOfBytes(data, nameBytes, searchStart);
            if (idx < 0) return -1;
            searchStart = idx + 1;

            if (idx < 4 || BitConverter.ToInt32(data, idx - 4) != nameBytes.Length) continue;

            var typeLenPos = idx + nameBytes.Length;
            if (typeLenPos + 4 + BoolPropertyMarker.Length + 10 > data.Length) continue;
            if (BitConverter.ToInt32(data, typeLenPos) != BoolPropertyMarker.Length) continue;
            if (!MatchesAt(data, typeLenPos + 4, BoolPropertyMarker)) continue;

            var metaPos = typeLenPos + 4 + BoolPropertyMarker.Length;
            if (BitConverter.ToInt32(data, metaPos) != 0 || BitConverter.ToInt32(data, metaPos + 4) != 0) continue;

            var boolPos = metaPos + 8;
            if (data[boolPos] is 0 or 1 && boolPos + 2 < data.Length && data[boolPos + 1] == 0x00 && LooksLikeNextGvasProperty(data, boolPos + 2))
                return boolPos;
        }
        return -1;
    }

    private static int FindIntPropertyValueOffset(byte[] data, string propertyName)
    {
        var nameBytes = Encoding.ASCII.GetBytes(propertyName + "\0");
        var expectedNameLen = nameBytes.Length;
        var searchStart = 0;

        while (searchStart < data.Length - nameBytes.Length - 28)
        {
            var idx = IndexOfBytes(data, nameBytes, searchStart);
            if (idx < 0) return -1;
            searchStart = idx + 1;

            if (idx < 4) continue;
            if (BitConverter.ToInt32(data, idx - 4) != expectedNameLen) continue;

            var typeLenPos = idx + nameBytes.Length;
            if (typeLenPos + 4 + IntPropertyMarker.Length + 13 > data.Length) continue;

            if (BitConverter.ToInt32(data, typeLenPos) != IntPropertyMarker.Length) continue;
            if (!MatchesAt(data, typeLenPos + 4, IntPropertyMarker)) continue;

            var metaPos = typeLenPos + 4 + IntPropertyMarker.Length;
            var propSize = BitConverter.ToInt32(data, metaPos);
            var arrayIndex = BitConverter.ToInt32(data, metaPos + 4);
            if (propSize != 4 || arrayIndex != 0) continue;

            var afterMeta = metaPos + 8;
            if (afterMeta + 5 <= data.Length && data[afterMeta] == 0x00 && LooksLikeNextGvasProperty(data, afterMeta + 5))
                return afterMeta + 1;

            if (afterMeta + 21 <= data.Length && data[afterMeta] == 0x01 && LooksLikeNextGvasProperty(data, afterMeta + 21))
                return afterMeta + 17;

            if (afterMeta + 4 <= data.Length && LooksLikeNextGvasProperty(data, afterMeta + 4))
                return afterMeta;

            if (afterMeta + 5 <= data.Length && data[afterMeta] == 0x00)
                return afterMeta + 1;
        }

        return -1;
    }

    private static bool LooksLikeNextGvasProperty(byte[] data, int pos)
    {
        if (pos + 6 > data.Length) return false;
        var nextLen = BitConverter.ToInt32(data, pos);
        if (nextLen < 2 || nextLen > 96 || pos + 4 + nextLen > data.Length) return false;
        if (data[pos + 4 + nextLen - 1] != 0x00) return false;
        for (int i = 0; i < nextLen - 1; i++)
        {
            var b = data[pos + 4 + i];
            if (b < 0x20 || b > 0x7E) return false;
        }
        return true;
    }

    private static int IndexOfBytes(byte[] haystack, byte[] needle, int start)
    {
        var limit = haystack.Length - needle.Length;
        for (int i = start; i <= limit; i++)
        {
            if (haystack[i] != needle[0]) continue;
            if (MatchesAt(haystack, i, needle)) return i;
        }
        return -1;
    }

    private static bool MatchesAt(byte[] haystack, int offset, byte[] needle)
    {
        for (int j = 0; j < needle.Length; j++)
        {
            if (haystack[offset + j] != needle[j]) return false;
        }
        return true;
    }

    private static void PruneBackups()
    {
        if (!Directory.Exists(BackupDirectory)) return;
        foreach (var old in Directory.GetFiles(BackupDirectory, "*-Active.sav")
                     .Where(f => !Path.GetFileName(f).StartsWith("ORIGINAL-", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(File.GetCreationTimeUtc)
                     .Skip(15))
        {
            try { File.Delete(old); } catch { }
        }
    }
}

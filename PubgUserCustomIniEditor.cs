// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using System.Text;

namespace Simple;

internal sealed record VisualEffectsProfile(
    bool RealReflections,
    bool RichLightingAndColor,
    bool CrispShadowsAndAo,
    bool FullBloomAndEffects,
    bool EnableVulkanInGame);

internal sealed record VisualEffectsResult(
    bool Success,
    bool BlockedByRunning,
    string Message,
    int UpdatedCount = 0);

/// <summary>
/// Offline in-place patcher for PUBG MOBILE's XOR-0x79 encoded UserCustom.ini inside GameLoop Beta's data.vhd.
/// - Every patched CVar keeps the EXACT same character & byte length so UserCustom.ini stays byte-identical in size
///   (zero ext4 metadata changes, zero block allocation, zero ADB/root needed).
/// - Automatically saves a permanent [ORIGINAL] backup in LocalAppData\Simple\ActiveSavBackups\ before first edit.
/// </summary>
internal static class PubgUserCustomIniEditor
{
    private const byte XorKey = 0x79;

    public static bool HasBackup()
    {
        if (!Directory.Exists(PubgActiveSavEditor.BackupDirectory)) return false;
        return Directory.EnumerateFiles(PubgActiveSavEditor.BackupDirectory, "*-UserCustom.ini").Any();
    }

    public static VisualEffectsResult ApplyVisualEffectsOffline(string? gameLoopRoot, VisualEffectsProfile profile)
    {
        if (!GameLoopVhdExt4Bridge.TryReadUserCustomIni(gameLoopRoot, out var loc, out var err) || loc is null)
            return new VisualEffectsResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        SaveProtectedBackup(loc.FileBytes, loc.PackageName);

        var text = Encoding.ASCII.GetString(loc.FileBytes);
        var lineEnding = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.Split(["\r\n", "\n"], StringSplitOptions.None);

        var desiredMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (profile.RealReflections)
        {
            // Keep Mobile PPR (Pixel Projected Reflections) OFF: its R32UI atomic compute pass causes cyan tile/grid lines on water under AMD GfxStream/Vulkan.
            desiredMap["r.Mobile.EnablePPR"] = "0.0";
            desiredMap["r.MaterialQualitySuperHigh"] = "1.0";
            desiredMap["r.MaterialQualityLevel"] = "2";
            desiredMap["r.RefractionQuality"] = "2";
            desiredMap["r.MaxAnisotropy"] = "8";
        }
        else
        {
            desiredMap["r.Mobile.EnablePPR"] = "0.0";
            desiredMap["r.MaterialQualitySuperHigh"] = "0.0";
            desiredMap["r.MaterialQualityLevel"] = "1";
            desiredMap["r.RefractionQuality"] = "0";
            desiredMap["r.MaxAnisotropy"] = "4";
        }

        if (profile.RichLightingAndColor)
        {
            desiredMap["r.SkyAtmosphere"] = "1.0";
            desiredMap["r.LightShaftQuality"] = "1.0";
            desiredMap["r.ACESStyle"] = "1.0";
            desiredMap["r.MobileNumDynamicPointLights"] = "4";
            desiredMap["r.UserQualitySetting"] = "4";
            desiredMap["r.UserHDRSetting"] = "3";              // Ultra HDR metallic specular & skin/car shine
            desiredMap["r.Mobile.SceneColorFormat"] = "3.0";   // 64-bit FloatRGBA HDR (richer glow, zero banding)
        }
        else
        {
            desiredMap["r.SkyAtmosphere"] = "0.0";
            desiredMap["r.LightShaftQuality"] = "0.0";
            desiredMap["r.ACESStyle"] = "0.0";
            desiredMap["r.MobileNumDynamicPointLights"] = "1";
            desiredMap["r.UserQualitySetting"] = "2";
            desiredMap["r.UserHDRSetting"] = "2";
            desiredMap["r.Mobile.SceneColorFormat"] = "2.0";
        }

        if (profile.CrispShadowsAndAo)
        {
            desiredMap["r.ShadowQuality"] = "3";
            desiredMap["r.Shadow.MaxCSMResolution"] = "2048";
            desiredMap["r.Shadow.DistanceScale"] = "1.0";
            desiredMap["r.GTAO.Quality"] = "1";
            desiredMap["r.UserShadowSwitch"] = "1";
        }
        else
        {
            desiredMap["r.ShadowQuality"] = "1";
            desiredMap["r.Shadow.MaxCSMResolution"] = "1024";
            desiredMap["r.Shadow.DistanceScale"] = "0.5";
            desiredMap["r.GTAO.Quality"] = "0";
        }

        if (profile.FullBloomAndEffects)
        {
            desiredMap["r.BloomQuality"] = "5.0";              // Max UE4 bloom for luminous gun skins, outfits & effects
            desiredMap["r.ParticleLODBias"] = "0";
            desiredMap["r.IndividualParticleLODBias"] = "0";
            desiredMap["r.UserMSAASetting"] = "1";
            desiredMap["r.DefaultFeature.AntiAliasing"] = "2.0";
            desiredMap["r.Streaming.PoolSize"] = "800";
        }
        else
        {
            desiredMap["r.BloomQuality"] = "1.0";
            desiredMap["r.ParticleLODBias"] = "2";
            desiredMap["r.IndividualParticleLODBias"] = "1";
            desiredMap["r.UserMSAASetting"] = "0";
            desiredMap["r.DefaultFeature.AntiAliasing"] = "0.0";
            desiredMap["r.Streaming.PoolSize"] = "300";
        }

        desiredMap["r.UserVulkanSetting"] = profile.EnableVulkanInGame ? "1" : "0";

        int updated = 0;
        bool inUserCustomSection = false;
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                inUserCustomSection = line.StartsWith("[UserCustom", StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (!inUserCustomSection || !line.StartsWith("+CVars=", StringComparison.Ordinal))
                continue;

            var hex = line["+CVars=".Length..];
            if (hex.Length < 8 || hex.Length % 2 != 0) continue;

            var decoded = DecodeXorHex(hex);
            if (decoded is null) continue;

            var eq = decoded.IndexOf('=');
            if (eq <= 0) continue;
            var key = decoded[..eq];
            var oldVal = decoded[(eq + 1)..];

            if (!desiredMap.TryGetValue(key, out var newVal)) continue;

            // Enforce exact same character length so UserCustom.ini stays byte-identical in size
            if (newVal.Length != oldVal.Length) continue;
            if (string.Equals(oldVal, newVal, StringComparison.Ordinal)) continue;

            var rebuilt = $"{key}={newVal}";
            var reencoded = EncodeXorHex(rebuilt);
            if (reencoded.Length == hex.Length)
            {
                lines[i] = "+CVars=" + reencoded;
                updated++;
            }
        }

        var outputBytes = Encoding.ASCII.GetBytes(string.Join(lineEnding, lines));
        if (outputBytes.Length != loc.FileBytes.Length)
        {
            return new VisualEffectsResult(false, false,
                $"Safety check aborted: UserCustom.ini size changed ({loc.FileBytes.Length} → {outputBytes.Length}). File untouched.");
        }

        if (!GameLoopVhdExt4Bridge.TryWriteUserCustomIniInPlace(gameLoopRoot, loc.PackageName, outputBytes, out var writeErr))
        {
            return new VisualEffectsResult(false, writeErr.Contains("running", StringComparison.OrdinalIgnoreCase), writeErr);
        }

        return new VisualEffectsResult(
            true,
            false,
            $"Applied {updated} real UE4 CVar(s) to UserCustom.ini offline (Reflections, Lighting, ACES, Shadows/AO, Bloom/Effects) · backup saved.",
            updated);
    }

    public static VisualEffectsResult RestoreOriginalOffline(string? gameLoopRoot)
    {
        if (!Directory.Exists(PubgActiveSavEditor.BackupDirectory))
            return new VisualEffectsResult(false, false, "No UserCustom.ini backup found yet.");

        var target = Directory.EnumerateFiles(PubgActiveSavEditor.BackupDirectory, "*-UserCustom.ini")
            .OrderByDescending(f => Path.GetFileName(f).StartsWith("ORIGINAL-", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(File.GetCreationTimeUtc)
            .FirstOrDefault();
        if (target is null)
            return new VisualEffectsResult(false, false, "No UserCustom.ini backup found yet.");

        if (!GameLoopVhdExt4Bridge.TryReadUserCustomIni(gameLoopRoot, out var loc, out var err) || loc is null)
            return new VisualEffectsResult(false, err.Contains("running", StringComparison.OrdinalIgnoreCase), err);

        var backupBytes = File.ReadAllBytes(target);
        if (!GameLoopVhdExt4Bridge.TryWriteUserCustomIniInPlace(gameLoopRoot, loc.PackageName, backupBytes, out var writeErr))
            return new VisualEffectsResult(false, writeErr.Contains("running", StringComparison.OrdinalIgnoreCase), writeErr);

        return new VisualEffectsResult(true, false,
            $"Restored {Path.GetFileName(target)} offline into data.vhd ({loc.PackageName}).");
    }

    private static void SaveProtectedBackup(byte[] bytes, string packageName)
    {
        Directory.CreateDirectory(PubgActiveSavEditor.BackupDirectory);
        var existing = Directory.EnumerateFiles(PubgActiveSavEditor.BackupDirectory, "*-UserCustom.ini")
            .OrderByDescending(File.GetCreationTimeUtc)
            .ToList();
        var hasOriginal = existing.Any(f => Path.GetFileName(f).StartsWith("ORIGINAL-", StringComparison.OrdinalIgnoreCase));
        if (hasOriginal && existing.Count > 0)
        {
            try
            {
                if (File.ReadAllBytes(existing[0]).SequenceEqual(bytes))
                    return;
            }
            catch { }
        }
        var prefix = hasOriginal ? "" : "ORIGINAL-";
        var path = Path.Combine(PubgActiveSavEditor.BackupDirectory, $"{prefix}{DateTime.Now:yyyyMMdd-HHmmssfff}-{packageName}-UserCustom.ini");
        File.WriteAllBytes(path, bytes);
    }

    private static string? DecodeXorHex(string hex)
    {
        try
        {
            var chars = new char[hex.Length / 2];
            for (int i = 0; i < chars.Length; i++)
            {
                var b = Convert.ToByte(hex.Substring(i * 2, 2), 16);
                chars[i] = (char)(b ^ XorKey);
            }
            return new string(chars);
        }
        catch
        {
            return null;
        }
    }

    private static string EncodeXorHex(string plain)
    {
        var sb = new StringBuilder(plain.Length * 2);
        foreach (var ch in plain)
        {
            sb.Append(((byte)ch ^ XorKey).ToString("X2"));
        }
        return sb.ToString();
    }
}

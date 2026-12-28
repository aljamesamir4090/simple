// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.IO;
using System.Linq;
using System.Text;

namespace Simple;

internal sealed record VisualEffectsProfile(
    int ShadowsLevel,           // 0=Off, 1=Low, 2=Medium, 3=High, 4=Very High
    int GtaoLevel,              // 0=Off, 1=Low, 2=Medium, 3=High
    int TexturesLevel,          // 0=Low, 1=Medium, 2=High, 3=Very High
    int ReflectionsLevel,       // 0=Off, 1=Low, 2=Medium, 3=High, 4=Very High
    int HdrLightingLevel,       // 0=Off, 1=Low, 2=Medium, 3=High, 4=Very High
    int BloomLevel,             // 0=Off, 1=Low, 2=Medium, 3=High, 4=Very High
    int AntiAliasingLevel,      // 0=Off, 1=Low, 2=Medium, 3=High
    int TextureFilteringLevel,  // 0=1x, 1=2x, 2=4x, 3=8x, 4=16x
    int SharpnessLevel,         // 0=Off, 1=Low, 2=Medium, 3=High, 4=Very High
    int SmartScalingLevel,      // 0=75%, 1=85%, 2=100%, 3=115%
    bool VSyncEnabled,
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

        // 1. Shadows (Off / Low / Medium / High / Very High)
        desiredMap["r.UserShadowSwitch"] = profile.ShadowsLevel > 0 ? "1" : "0";
        desiredMap["r.ShadowQuality"] = Math.Clamp(profile.ShadowsLevel, 0, 4).ToString();
        desiredMap["r.Shadow.MaxCSMResolution"] = profile.ShadowsLevel switch
        {
            0 => "256",
            1 => "512",
            2 => "1024",
            3 => "1536",
            _ => "2048"
        };
        desiredMap["r.Shadow.DistanceScale"] = profile.ShadowsLevel switch
        {
            0 => "0.0",
            1 => "0.4",
            2 => "0.7",
            3 => "0.9",
            _ => "1.0"
        };

        // 2. Ambient Occlusion / GTAO (Off / Low / Medium / High)
        desiredMap["r.GTAO.Quality"] = Math.Clamp(profile.GtaoLevel, 0, 3).ToString();
        desiredMap["r.AmbientOcclusionLevels"] = Math.Clamp(profile.GtaoLevel, 0, 3).ToString();

        // 3. Textures & Materials (Low / Medium / High / Very High)
        desiredMap["r.MaterialQualityLevel"] = profile.TexturesLevel switch
        {
            0 => "0",
            1 => "1",
            2 => "1",
            _ => "2"
        };
        desiredMap["r.MaterialQualitySuperHigh"] = profile.TexturesLevel >= 3 ? "1.0" : "0.0";
        desiredMap["r.Streaming.PoolSize"] = profile.TexturesLevel switch
        {
            0 => "300",
            1 => "500",
            2 => "700",
            _ => "900"
        };

        // 4. Water & Reflections (Off / Low / Medium / High / Very High)
        // Always keep Mobile PPR OFF to prevent cyan tile/grid artifacts on Vulkan water!
        desiredMap["r.Mobile.EnablePPR"] = "0.0";
        desiredMap["r.RefractionQuality"] = profile.ReflectionsLevel switch
        {
            0 => "0",
            1 => "1",
            2 => "1",
            _ => "2"
        };
        desiredMap["r.ReflectionCaptureResolution"] = profile.ReflectionsLevel switch
        {
            0 => "64",
            1 => "128",
            2 => "256",
            3 => "384",
            _ => "512"
        };

        // 5. HDR Color & Lighting (Off / Low / Medium / High / Very High)
        desiredMap["r.ACESStyle"] = profile.HdrLightingLevel >= 1 ? "1.0" : "0.0";
        desiredMap["r.SkyAtmosphere"] = profile.HdrLightingLevel >= 2 ? "1.0" : "0.0";
        desiredMap["r.LightShaftQuality"] = profile.HdrLightingLevel >= 2 ? "1.0" : "0.0";
        desiredMap["r.MobileNumDynamicPointLights"] = profile.HdrLightingLevel switch
        {
            0 => "0",
            1 => "1",
            2 => "2",
            3 => "3",
            _ => "4"
        };
        desiredMap["r.UserQualitySetting"] = Math.Clamp(profile.HdrLightingLevel, 0, 4).ToString();
        desiredMap["r.UserHDRSetting"] = profile.HdrLightingLevel switch
        {
            0 => "0",
            1 => "1",
            2 => "2",
            3 => "2",
            _ => "3"
        };
        // Only enable heavy 64-bit FloatRGBA buffer on Very High (4) — keeps Low/Medium/High super fast!
        desiredMap["r.Mobile.SceneColorFormat"] = profile.HdrLightingLevel >= 4 ? "3.0" : "2.0";

        // 6. Bloom & Gun Glow (Off / Low / Medium / High / Very High)
        desiredMap["r.BloomQuality"] = profile.BloomLevel switch
        {
            0 => "0.0",
            1 => "1.0",
            2 => "2.0",
            3 => "3.0",
            _ => "5.0"
        };
        desiredMap["r.ParticleLODBias"] = profile.BloomLevel >= 3 ? "0" : profile.BloomLevel >= 1 ? "1" : "2";
        desiredMap["r.IndividualParticleLODBias"] = profile.BloomLevel >= 2 ? "0" : "1";

        // 7. Anti-Aliasing (Off / Low / Medium / High)
        desiredMap["r.UserMSAASetting"] = profile.AntiAliasingLevel >= 2 ? "1" : "0";
        desiredMap["r.DefaultFeature.AntiAliasing"] = profile.AntiAliasingLevel switch
        {
            0 => "0.0",
            1 => "1.0",
            _ => "2.0"
        };
        desiredMap["r.PostProcessAAQuality"] = profile.AntiAliasingLevel switch
        {
            0 => "0",
            1 => "2",
            2 => "3",
            _ => "4"
        };

        // 8. Texture Filtering / Anisotropic (1x / 2x / 4x / 8x / 16x)
        desiredMap["r.MaxAnisotropy"] = profile.TextureFilteringLevel switch
        {
            0 => "1",
            1 => "2",
            2 => "4",
            3 => "8",
            _ => "16"
        };

        // 9. Sharpness (UE4 Tonemapper Sharpen — auto-boosted to 0.6 CAS edge sharpen when FSR 1.0 scaling is active)
        var effectiveSharpness = profile.SharpnessLevel;
        if (profile.SmartScalingLevel <= 1 && effectiveSharpness == 0)
            effectiveSharpness = 2; // Auto CAS sharpening for FSR 1.0 Performance / Quality

        desiredMap["r.Tonemapper.Sharpen"] = effectiveSharpness switch
        {
            0 => "0.0",
            1 => "0.3",
            2 => "0.6",
            3 => "1.0",
            _ => "1.4"
        };

        // 10. Smart Scaling (FSR 1.0 Performance 75% / FSR 1.0 Quality 85% / Native 100% / Supersample 115%)
        desiredMap["r.MobileContentScaleFactor"] = profile.SmartScalingLevel switch
        {
            0 => "0.75",
            1 => "0.85",
            2 => "1.00",
            _ => "1.15"
        };
        desiredMap["r.Upscale.Quality"] = profile.SmartScalingLevel <= 1 ? "3" : "2";

        // 11. VSync
        desiredMap["r.VSync"] = profile.VSyncEnabled ? "1" : "0";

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

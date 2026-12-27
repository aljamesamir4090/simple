// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace Simple;

public sealed record OldKeymapModeInfo(
    string ModeId,
    string Name,
    int SimpleKeyCount,
    int ExtendedKeyCount,
    bool IsLastUsed,
    string RawInnerXml)
{
    public string DisplayLabel => IsLastUsed
        ? $"{Name}  (Mode {ModeId} · {SimpleKeyCount + ExtendedKeyCount} keys · Last used)"
        : $"{Name}  (Mode {ModeId} · {SimpleKeyCount + ExtendedKeyCount} keys)";
}

public sealed record BetaKeymapPresetInfo(
    string SolutionId,
    string Name,
    bool IsActive,
    int ControlCount);

public sealed record KeymapStatusSummary(
    bool OldXmlFound,
    string OldXmlPath,
    IReadOnlyList<OldKeymapModeInfo> OldModes,
    bool BetaDbFound,
    string BetaAccount,
    string BetaModeId,
    IReadOnlyList<BetaKeymapPresetInfo> BetaPresets,
    bool HasOriginalBackup,
    string StatusMessage);

public sealed record KeymapOperationResult(bool Success, string Message, string? SolutionId = null);

/// <summary>
/// Converts Old GameLoop (AndroidTbox / TVM_100.xml) keymapping profiles into native
/// GameLoop Beta v7.0 KeyMapSolution entries inside Configs.db (key_map_configs_cache_official).
/// 100% offline Windows-side database bridge — zero ADB, zero Android file modification.
/// </summary>
public static class GameLoopKeymapConverter
{
    public const string DefaultPackageName = "com.tencent.ig";

    public static string DefaultOldKeymapPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AndroidTbox",
        "TVM_100.xml");

    public static string BetaConfigsDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Tencent",
        "GameLoop",
        "db",
        "Configs.db");

    public static string BackupDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "KeymapBackups");

    public static string OriginalBackupPath => Path.Combine(BackupDirectory, "ORIGINAL_keymap_backup.json");

    public static KeymapStatusSummary Inspect(string? customOldXmlPath = null)
    {
        var oldPath = string.IsNullOrWhiteSpace(customOldXmlPath) ? DefaultOldKeymapPath : customOldXmlPath;
        var oldModes = new List<OldKeymapModeInfo>();
        bool oldFound = File.Exists(oldPath);
        string? oldErr = null;

        if (oldFound)
        {
            try
            {
                oldModes.AddRange(ParseOldGameLoopModes(oldPath, DefaultPackageName));
            }
            catch (Exception ex)
            {
                oldErr = $"Could not parse {Path.GetFileName(oldPath)}: {ex.Message}";
            }
        }

        bool betaFound = File.Exists(BetaConfigsDbPath);
        string betaAccount = "unlogin";
        string betaModeId = "44484";
        var betaPresets = new List<BetaKeymapPresetInfo>();
        string? betaErr = null;

        if (betaFound)
        {
            try
            {
                ReadBetaPresets(DefaultPackageName, out betaAccount, out betaModeId, betaPresets);
            }
            catch (Exception ex)
            {
                betaErr = $"Could not read Beta Configs.db: {ex.Message}";
            }
        }

        string status;
        if (!string.IsNullOrEmpty(oldErr)) status = oldErr;
        else if (!string.IsNullOrEmpty(betaErr)) status = betaErr;
        else if (!oldFound) status = "Old GameLoop TVM_100.xml not found automatically — click Browse to pick any TVM_*.xml file.";
        else if (oldModes.Count == 0) status = $"Found {Path.GetFileName(oldPath)}, but no PUBG MOBILE (com.tencent.ig) keymap modes were inside.";
        else if (!betaFound) status = "GameLoop Beta Configs.db not found. Launch GameLoop Beta once first.";
        else status = $"Detected {oldModes.Count} Old GameLoop PUBG mode(s) and {betaPresets.Count} Beta preset(s) (Mode {betaModeId}).";

        return new KeymapStatusSummary(
            oldFound,
            oldPath,
            oldModes,
            betaFound,
            betaAccount,
            betaModeId,
            betaPresets,
            File.Exists(OriginalBackupPath),
            status);
    }

    public static List<OldKeymapModeInfo> ParseOldGameLoopModes(string xmlPath, string packageName = DefaultPackageName)
    {
        var raw = File.ReadAllText(xmlPath, Encoding.UTF8);
        // TVM_100.xml contains multiple root-level <Item> elements without a single root wrapper.
        var wrapped = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        XDocument doc;
        if (wrapped.StartsWith("<Item", StringComparison.OrdinalIgnoreCase))
        {
            doc = XDocument.Parse("<Root>\n" + wrapped + "\n</Root>", LoadOptions.PreserveWhitespace);
        }
        else
        {
            doc = XDocument.Parse(wrapped, LoadOptions.PreserveWhitespace);
        }

        var item = doc.Descendants("Item")
            .FirstOrDefault(e => string.Equals((string?)e.Attribute("ApkName"), packageName, StringComparison.OrdinalIgnoreCase));

        var results = new List<OldKeymapModeInfo>();
        if (item is null) return results;

        var lastModeId = (string?)item.Element("LastMode")?.Attribute("ModeID") ?? string.Empty;

        foreach (var modeEl in item.Elements("KeyMapMode"))
        {
            var modeId = (string?)modeEl.Attribute("ModeID") ?? string.Empty;
            var modeName = (string?)modeEl.Attribute("Name") ?? $"Mode {modeId}";
            var simpleCount = modeEl.Elements("KeyMapping").Count();
            var extCount = modeEl.Elements("KeyMappingEx").Count();
            if (simpleCount + extCount == 0) continue;

            results.Add(new OldKeymapModeInfo(
                modeId,
                modeName,
                simpleCount,
                extCount,
                string.Equals(modeId, lastModeId, StringComparison.Ordinal),
                modeEl.ToString(SaveOptions.DisableFormatting)));
        }

        return results;
    }

    /// <summary>
    /// Converts an Old GameLoop &lt;KeyMapMode&gt; XML snippet into GameLoop Beta v7.0's
    /// &lt;KeyMapSolution&gt; XML format, preserving every button coordinate, hotkey, sensitivity,
    /// and smart SwitchOperation while normalizing Beta-required metadata attributes.
    /// </summary>
    public static string ConvertModeToBetaSolutionXml(
        OldKeymapModeInfo oldMode,
        string solutionId,
        string solutionName,
        out int convertedControlCount)
    {
        var modeElement = XElement.Parse(oldMode.RawInnerXml);
        var solutionIdJson = $"{{\"id\":\"{EscapeJson(solutionId)}\",\"type\":0}}";

        var solutionEl = new XElement("KeyMapSolution",
            new XAttribute("SolutionID", solutionIdJson),
            new XAttribute("SolutionName", solutionName),
            new XAttribute("InputType", "1"),
            new XAttribute("SilentUpdate", "0"));

        int previewId = 71000001;
        int count = 0;

        foreach (var child in modeElement.Elements())
        {
            var tag = child.Name.LocalName;
            if (!tag.Equals("KeyMapping", StringComparison.Ordinal) &&
                !tag.Equals("KeyMappingEx", StringComparison.Ordinal))
            {
                continue;
            }

            var clone = new XElement(child);
            NormalizeBetaControlElement(clone, previewId++);
            solutionEl.Add(clone);
            count++;
        }

        convertedControlCount = count;

        // Format cleanly line-by-line just like GameLoop Beta's native keymap_data rows.
        var sb = new StringBuilder();
        sb.Append(new XElement("KeyMapSolution",
            solutionEl.Attributes()).ToString(SaveOptions.DisableFormatting).Replace(" />", ">").Replace("/>", ">"));
        sb.Append("\r\n");
        foreach (var node in solutionEl.Elements())
        {
            sb.Append(node.ToString(SaveOptions.DisableFormatting));
            sb.Append("\r\n");
        }
        sb.Append("</KeyMapSolution>");
        return sb.ToString();
    }

    private static void NormalizeBetaControlElement(XElement el, int previewId)
    {
        // Normalize mouse button labels to Beta v7.0 conventions
        var itemName = (string?)el.Attribute("ItemName");
        if (string.Equals(itemName, "Right Click", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Right Mouse Button");
        else if (string.Equals(itemName, "Left Click", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Left Mouse Button");

        // Ensure Beta UI editor metadata attributes exist on every control
        EnsureAttribute(el, "Remark", "");
        EnsureAttribute(el, "PreviewId", previewId.ToString(CultureInfo.InvariantCulture));
        EnsureAttribute(el, "MiniVisiable", "false");
        EnsureAttribute(el, "MiniDisable", "false");
        EnsureAttribute(el, "LocationType", "0");
        EnsureAttribute(el, "ColorType", "0");
        EnsureAttribute(el, "WidthRatio", "0.000000");
        EnsureAttribute(el, "HeightRatio", "0.000000");

        if (!el.Name.LocalName.Equals("KeyMappingEx", StringComparison.Ordinal))
            return;

        var type = (string?)el.Attribute("Type") ?? string.Empty;

        if (type.Equals("CrossKey", StringComparison.OrdinalIgnoreCase))
        {
            // Old uses lowercase speed="0"; Beta expects Speed="0.000000", MoveRange, ShiftOffset
            var oldSpeed = el.Attribute("speed");
            if (oldSpeed is not null)
            {
                if (double.TryParse(oldSpeed.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var spd))
                    el.SetAttributeValue("Speed", spd.ToString("F6", CultureInfo.InvariantCulture));
                else
                    el.SetAttributeValue("Speed", "0.000000");
                oldSpeed.Remove();
            }
            else
            {
                EnsureAttribute(el, "Speed", "0.000000");
            }

            double offset = 0.070258;
            if (double.TryParse((string?)el.Attribute("Offset"), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedOffset) && parsedOffset > 0.005 && parsedOffset < 0.5)
                offset = parsedOffset;
            EnsureAttribute(el, "MoveRange", (offset * 960.0).ToString("F6", CultureInfo.InvariantCulture));
            EnsureAttribute(el, "ShiftOffset", "0.100000");
        }
        else if (type.Equals("RClick", StringComparison.OrdinalIgnoreCase))
        {
            EnsureAttribute(el, "MouseResetTime", "1000");
            EnsureAttribute(el, "Raw", "1");
            EnsureAttribute(el, "Sensi_X", "1.000000");
            EnsureAttribute(el, "Sensi_Y", "1.000000");
            EnsureAttribute(el, "Offset", "0.450000");
        }
        else if (type.Equals("KeyMove", StringComparison.OrdinalIgnoreCase))
        {
            // Old Normal 720P sometimes stored pixel offsets like 230 instead of normalized 0.45
            if (double.TryParse((string?)el.Attribute("Offset"), NumberStyles.Float, CultureInfo.InvariantCulture, out var kmOff) && kmOff > 2.0)
                el.SetAttributeValue("Offset", "0.450000");

            EnsureAttribute(el, "Version", "2.0");
            EnsureAttribute(el, "RadiusOffset", "0.000000");
            EnsureAttribute(el, "RadiusRatio", "0.000000");
            EnsureAttribute(el, "SkillRangeA", "0.000000");
            EnsureAttribute(el, "SkillRangeB", "0.000000");
            EnsureAttribute(el, "ReleaseMode", "-1");
            EnsureAttribute(el, "KeyMoveMode", "-1");
            EnsureAttribute(el, "Speed", "0.000000");
            EnsureAttribute(el, "Sensi_X", "1.000000");
            EnsureAttribute(el, "Sensi_Y", "1.000000");
            EnsureAttribute(el, "IsObserve", "1");
            EnsureAttribute(el, "UseDefaultCancelKey", "0");
            EnsureAttribute(el, "SkillDirection", "0");
        }
    }

    public static KeymapOperationResult ImportOldModeToBeta(
        OldKeymapModeInfo oldMode,
        string presetName,
        bool activateImmediately)
    {
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var running))
        {
            return new KeymapOperationResult(
                false,
                $"Close GameLoop completely first ({running}) — Configs.db cannot be safely patched while GameLoop is running.");
        }

        if (!File.Exists(BetaConfigsDbPath))
            return new KeymapOperationResult(false, "GameLoop Beta Configs.db was not found.");

        var cleanName = string.IsNullOrWhiteSpace(presetName)
            ? $"Old GameLoop ({oldMode.Name})"
            : presetName.Trim();

        try
        {
            EnsureKeymapBackup(DefaultPackageName, forceNewSnapshot: false);

            using var conn = OpenBetaDb(readOnly: false);
            using var tx = conn.BeginTransaction();

            FindActiveModeRow(conn, tx, DefaultPackageName, out var account, out var modeId, out var modeKey, out var value0, out var value2);

            var modeObj = !string.IsNullOrWhiteSpace(value0)
                ? JsonNode.Parse(value0)?.AsObject() ?? new JsonObject()
                : new JsonObject();

            var solutionsObj = modeObj["solutions"] as JsonObject;
            if (solutionsObj is null)
            {
                solutionsObj = new JsonObject();
                modeObj["solutions"] = solutionsObj;
            }

            // Reuse existing solutionId if a preset with the exact same name was already imported
            string? existingId = null;
            foreach (var kv in solutionsObj)
            {
                var sName = kv.Value?["solutionName"]?.GetValue<string>();
                if (string.Equals(sName, cleanName, StringComparison.OrdinalIgnoreCase))
                {
                    existingId = kv.Key;
                    break;
                }
            }

            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var solutionId = existingId ?? nowMs.ToString(CultureInfo.InvariantCulture);

            var convertedXml = ConvertModeToBetaSolutionXml(oldMode, solutionId, cleanName, out var controlCount);
            if (controlCount == 0)
                return new KeymapOperationResult(false, "Selected Old GameLoop mode had 0 convertible controls.");

            // 1. Write keymap_data.<account>.com.tencent.ig.<modeId>.<solutionId>
            var dataKey = $"keymap_data.{account}.{DefaultPackageName}.{modeId}.{solutionId}";
            UpsertOfficialCacheRow(conn, tx, dataKey, convertedXml, null, null, null, null);

            // 2. Register solution inside keymap_mode.<account>.com.tencent.ig.<modeId>
            solutionsObj[solutionId] = new JsonObject
            {
                ["inputType"] = 1,
                ["level"] = 0,
                ["solutionId"] = solutionId,
                ["solutionName"] = cleanName
            };

            modeObj["modeId"] = int.TryParse(modeId, out var modeInt) ? modeInt : 44484;
            if (activateImmediately || modeObj["lastSolutionId"] is null)
            {
                modeObj["lastSolutionId"] = solutionId;
                modeObj["lastSolutionIdType"] = new JsonObject
                {
                    ["id"] = solutionId,
                    ["type"] = 0
                };
            }

            var extraObj = !string.IsNullOrWhiteSpace(value2)
                ? JsonNode.Parse(value2)?.AsObject() ?? new JsonObject()
                : new JsonObject();
            var extraMap = extraObj["kb_user_solution_extra"] as JsonObject ?? new JsonObject();
            extraMap[solutionId] = new JsonObject { ["keymap_update_time"] = nowSec };
            extraObj["kb_user_solution_extra"] = extraMap;

            var updatedModeJson = modeObj.ToJsonString();
            var updatedExtraJson = extraObj.ToJsonString();

            using (var updateCmd = conn.CreateCommand())
            {
                updateCmd.Transaction = tx;
                updateCmd.CommandText =
                    "UPDATE key_map_configs_cache_official SET value0 = $v0, value2 = $v2 WHERE key = $k";
                updateCmd.Parameters.AddWithValue("$v0", updatedModeJson);
                updateCmd.Parameters.AddWithValue("$v2", updatedExtraJson);
                updateCmd.Parameters.AddWithValue("$k", modeKey);
                int rows = updateCmd.ExecuteNonQuery();
                if (rows == 0)
                {
                    UpsertOfficialCacheRow(conn, tx, modeKey, updatedModeJson, null, updatedExtraJson, null, null);
                }
            }

            // 3. Touch lastmodeid & recentlyused_mode so GameLoop Beta loads this mode cleanly
            UpsertOfficialCacheRow(conn, tx, $"lastmodeid.{account}.{DefaultPackageName}", modeId, null, null, null, null);
            UpsertOfficialCacheRow(conn, tx, $"recentlyused_mode.{DefaultPackageName}",
                $"{{\"{modeId}\":{nowSec}}}", null, null, null, null);

            tx.Commit();

            var actionWord = existingId is not null ? "Updated" : "Added";
            var activeWord = activateImmediately ? " and set as active keymap" : "";
            return new KeymapOperationResult(
                true,
                $"{actionWord} \"{cleanName}\" ({controlCount} controls from {oldMode.Name}){activeWord}! Launch GameLoop Beta to use it.",
                solutionId);
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Keymap import failed: {ex.Message}");
        }
    }

    public static KeymapOperationResult CreateManualBackup()
    {
        if (!File.Exists(BetaConfigsDbPath))
            return new KeymapOperationResult(false, "GameLoop Beta Configs.db not found.");

        try
        {
            var path = EnsureKeymapBackup(DefaultPackageName, forceNewSnapshot: true);
            return new KeymapOperationResult(true, $"Saved Beta keymap backup to {Path.GetFileName(path)}.");
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Backup failed: {ex.Message}");
        }
    }

    public static KeymapOperationResult RestoreOriginalBackup()
    {
        if (GameLoopSettingsBridge.IsGameLoopRunning(out var running))
        {
            return new KeymapOperationResult(
                false,
                $"Close GameLoop completely first ({running}) before restoring keymaps.");
        }

        if (!File.Exists(OriginalBackupPath))
            return new KeymapOperationResult(false, "No original keymap backup found yet.");

        try
        {
            var json = File.ReadAllText(OriginalBackupPath, Encoding.UTF8);
            var root = JsonNode.Parse(json)?.AsObject();
            var rows = root?["rows"]?.AsArray();
            if (rows is null || rows.Count == 0)
                return new KeymapOperationResult(false, "Original backup file is empty or unreadable.");

            using var conn = OpenBetaDb(readOnly: false);
            using var tx = conn.BeginTransaction();

            // Remove user keymap rows for com.tencent.ig and re-insert original snapshot
            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText =
                    "DELETE FROM key_map_configs_cache_official WHERE key LIKE 'keymap_mode.%com.tencent.ig%' OR key LIKE 'keymap_data.%com.tencent.ig%' OR key LIKE 'lastmodeid.%com.tencent.ig' OR key = 'recentlyused_mode.com.tencent.ig'";
                del.ExecuteNonQuery();
            }

            foreach (var item in rows)
            {
                var obj = item?.AsObject();
                if (obj is null) continue;
                var key = obj["key"]?.GetValue<string>();
                if (string.IsNullOrEmpty(key)) continue;

                UpsertOfficialCacheRow(
                    conn,
                    tx,
                    key,
                    obj["value0"]?.GetValue<string>(),
                    obj["value1"]?.GetValue<string>(),
                    obj["value2"]?.GetValue<string>(),
                    obj["value3"]?.GetValue<string>(),
                    obj["value4"]?.GetValue<string>());
            }

            tx.Commit();
            return new KeymapOperationResult(true, $"Restored {rows.Count} original GameLoop Beta keymap row(s)!");
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Restore failed: {ex.Message}");
        }
    }

    private static string EnsureKeymapBackup(string packageName, bool forceNewSnapshot)
    {
        Directory.CreateDirectory(BackupDirectory);

        if (!forceNewSnapshot && File.Exists(OriginalBackupPath))
            return OriginalBackupPath;

        var rowsArray = new JsonArray();
        using (var conn = OpenBetaDb(readOnly: true))
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT key, value0, value1, value2, value3, value4 FROM key_map_configs_cache_official " +
                "WHERE key LIKE $p1 OR key LIKE $p2 OR key LIKE $p3 OR key = $p4";
            cmd.Parameters.AddWithValue("$p1", $"keymap_mode.%.{packageName}.%");
            cmd.Parameters.AddWithValue("$p2", $"keymap_data.%.{packageName}.%");
            cmd.Parameters.AddWithValue("$p3", $"lastmodeid.%.{packageName}");
            cmd.Parameters.AddWithValue("$p4", $"recentlyused_mode.{packageName}");

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                rowsArray.Add(new JsonObject
                {
                    ["key"] = reader.IsDBNull(0) ? null : reader.GetString(0),
                    ["value0"] = reader.IsDBNull(1) ? null : reader.GetString(1),
                    ["value1"] = reader.IsDBNull(2) ? null : reader.GetString(2),
                    ["value2"] = reader.IsDBNull(3) ? null : reader.GetString(3),
                    ["value3"] = reader.IsDBNull(4) ? null : reader.GetString(4),
                    ["value4"] = reader.IsDBNull(5) ? null : reader.GetString(5)
                });
            }
        }

        var doc = new JsonObject
        {
            ["createdUtc"] = DateTime.UtcNow.ToString("O"),
            ["packageName"] = packageName,
            ["rows"] = rowsArray
        };

        var payload = doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        if (!File.Exists(OriginalBackupPath))
            File.WriteAllText(OriginalBackupPath, payload, Encoding.UTF8);

        if (!forceNewSnapshot) return OriginalBackupPath;

        var snapPath = Path.Combine(BackupDirectory, $"keymap_backup_{DateTime.Now:yyyyMMdd_HHmmss}.json");
        File.WriteAllText(snapPath, payload, Encoding.UTF8);
        return snapPath;
    }

    private static void ReadBetaPresets(
        string packageName,
        out string account,
        out string modeId,
        List<BetaKeymapPresetInfo> presets)
    {
        using var conn = OpenBetaDb(readOnly: true);
        FindActiveModeRow(conn, null, packageName, out account, out modeId, out _, out var value0, out _);
        if (string.IsNullOrWhiteSpace(value0)) return;

        var modeObj = JsonNode.Parse(value0)?.AsObject();
        var lastSolId = modeObj?["lastSolutionId"]?.GetValue<string>() ?? string.Empty;
        var solutions = modeObj?["solutions"]?.AsObject();
        if (solutions is null) return;

        foreach (var kv in solutions)
        {
            var solId = kv.Key;
            var solName = kv.Value?["solutionName"]?.GetValue<string>() ?? solId;
            int ctrlCount = 0;

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT value0 FROM key_map_configs_cache_official WHERE key = $k LIMIT 1";
                cmd.Parameters.AddWithValue("$k", $"keymap_data.{account}.{packageName}.{modeId}.{solId}");
                if (cmd.ExecuteScalar() is string xml && !string.IsNullOrWhiteSpace(xml))
                {
                    try
                    {
                        var x = XElement.Parse(xml);
                        ctrlCount = x.Elements("KeyMapping").Count() + x.Elements("KeyMappingEx").Count();
                    }
                    catch { }
                }
            }

            presets.Add(new BetaKeymapPresetInfo(
                solId,
                solName,
                string.Equals(solId, lastSolId, StringComparison.Ordinal),
                ctrlCount));
        }
    }

    private static void FindActiveModeRow(
        SqliteConnection conn,
        SqliteTransaction? tx,
        string packageName,
        out string account,
        out string modeId,
        out string modeKey,
        out string? value0,
        out string? value2)
    {
        account = "unlogin";
        modeId = "44484";
        modeKey = $"keymap_mode.{account}.{packageName}.{modeId}";
        value0 = null;
        value2 = null;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT key, value0, value2 FROM key_map_configs_cache_official " +
            "WHERE key LIKE $pattern ORDER BY id DESC LIMIT 1";
        cmd.Parameters.AddWithValue("$pattern", $"keymap_mode.%.{packageName}.%");

        using var reader = cmd.ExecuteReader();
        if (reader.Read())
        {
            modeKey = reader.GetString(0);
            value0 = reader.IsDBNull(1) ? null : reader.GetString(1);
            value2 = reader.IsDBNull(2) ? null : reader.GetString(2);

            // Parse keymap_mode.<account>.<pkg>.<modeId>
            var prefix = "keymap_mode.";
            var marker = "." + packageName + ".";
            int idx = modeKey.IndexOf(marker, StringComparison.Ordinal);
            if (modeKey.StartsWith(prefix, StringComparison.Ordinal) && idx > prefix.Length)
            {
                account = modeKey.Substring(prefix.Length, idx - prefix.Length);
                modeId = modeKey.Substring(idx + marker.Length);
            }
        }
    }

    private static void UpsertOfficialCacheRow(
        SqliteConnection conn,
        SqliteTransaction tx,
        string key,
        string? v0,
        string? v1,
        string? v2,
        string? v3,
        string? v4)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT INTO key_map_configs_cache_official (key, value0, value1, value2, value3, value4) " +
            "VALUES ($k, $v0, $v1, $v2, $v3, $v4) " +
            "ON CONFLICT(key) DO UPDATE SET value0=excluded.value0, value1=COALESCE(excluded.value1, value1), " +
            "value2=COALESCE(excluded.value2, value2), value3=COALESCE(excluded.value3, value3), value4=COALESCE(excluded.value4, value4)";
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v0", (object?)v0 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v1", (object?)v1 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v2", (object?)v2 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v3", (object?)v3 ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$v4", (object?)v4 ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static SqliteConnection OpenBetaDb(bool readOnly)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = BetaConfigsDbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWrite,
            DefaultTimeout = 5
        }.ToString();
        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }

    private static void EnsureAttribute(XElement el, string name, string defaultValue)
    {
        if (el.Attribute(name) is null)
            el.SetAttributeValue(name, defaultValue);
    }

    private static string EscapeJson(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}

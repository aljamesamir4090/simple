// Copyright (c) 2026 AL JAME SAMIR. All rights reserved.
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace Simple;

public enum KeymapMergeMode
{
    HybridOldCombatBetaVehicles = 0,
    PureOldExact = 1,
    BetaBaseOldOverride = 2
}

public enum KeymapSourceChoice
{
    OldGameLoop = 0,
    GameLoopBeta = 1
}

public sealed record KeymapMakerChoices(
    KeymapSourceChoice Movement,
    KeymapSourceChoice MouseAim,
    KeymapSourceChoice Combat,
    KeymapSourceChoice Vehicles,
    KeymapSourceChoice ParachuteSwim,
    KeymapSourceChoice Utilities,
    bool StableMouseLock = true);

public enum KeymapBrokenChoice
{
    BetaFeelsOffUseHybrid = 0,
    BetaBrokenUsePureOld = 1,
    OldMissingNewUseBetaBase = 2,
    RepairBetaOnly = 3
}

public enum KeymapMouseFeelChoice
{
    HeavySlowFix = 0,
    SlightlyHeavyBoost = 1,
    MouseLockStuck = 2,
    MouseFine = 3
}

public enum KeymapDrivingChoice
{
    BothBrokenFixBothWasd = 0,
    OnlyButtonsWorkFixJoystickWasd = 1,
    OnlyJoystickWorksFixButtonsWasd = 2,
    BothWorkKeepCurrent = 3
}

public enum KeymapHorseChoice
{
    HorseBrokenCalibrateJoystick = 0,
    HorseFineKeepCustomWasd = 1
}

public sealed record KeymapDiagnosticAnswers(
    KeymapBrokenChoice BrokenChoice,
    KeymapMouseFeelChoice MouseChoice,
    KeymapDrivingChoice DrivingChoice,
    KeymapHorseChoice HorseChoice,
    bool AddMissingBetaUtilities);

public sealed record KeymapDiagnosticPlan(
    bool CanApply,
    string Headline,
    IReadOnlyList<string> Findings,
    IReadOnlyList<string> Actions,
    KeymapMergeMode EffectiveMergeMode,
    string SuggestedPresetName);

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

public sealed record BetaKeymapTemplateInfo(
    string DbKey,
    string Label,
    bool IsOfficialTemplate,
    int ControlCount,
    string RawXml);

public sealed record BetaKeymapPresetInfo(
    string SolutionId,
    string Name,
    bool IsActive,
    int ControlCount);

public sealed record KeymapLibraryEntry(
    string Id,
    string Name,
    string MergeModeName,
    string SourceSummary,
    int ControlCount,
    string CreatedUtc,
    string BetaSolutionXml,
    string FilePath)
{
    public string DisplayLabel => $"{Name}  ({ControlCount} controls · {MergeModeName})";
}

public sealed record KeymapStatusSummary(
    bool OldXmlFound,
    string OldXmlPath,
    IReadOnlyList<OldKeymapModeInfo> OldModes,
    bool BetaDbFound,
    string BetaAccount,
    string BetaModeId,
    IReadOnlyList<BetaKeymapPresetInfo> BetaPresets,
    IReadOnlyList<BetaKeymapTemplateInfo> BetaTemplates,
    IReadOnlyList<KeymapLibraryEntry> LibraryEntries,
    bool HasOriginalBackup,
    string StatusMessage);

public sealed record KeymapOperationResult(bool Success, string Message, string? SolutionId = null);

public enum KeymapPinCategory
{
    Combat = 0,
    Vehicle = 1,
    Utility = 2
}

public enum KeymapPinTargetKind
{
    ControlSelf = 0,
    DriveKey = 1,
    SwitchOperations = 2
}

public sealed class KeymapVisualPin
{
    public required string Id { get; init; }
    public required string KeyBadge { get; set; }
    public required string ActionName { get; set; }
    public required KeymapPinCategory Category { get; init; }
    public required bool IsHiddenInGameLoop { get; init; }
    public required KeymapPinTargetKind TargetKind { get; init; }
    public required int ControlIndex { get; init; }
    public required int[] SubIndices { get; init; }
    public double X { get; set; }
    public double Y { get; set; }
    public double RadiusNormalized { get; init; }
    public bool IsModified { get; set; }
    public int? ReboundAsciiCode { get; set; }
    public bool IsNew { get; init; }
    public bool IsDeleted { get; set; }
}

/// <summary>
/// Hybrid Old GameLoop (TVM_100.xml) + GameLoop Beta v7.0 (Configs.db) Keymapping Engine &amp; Profile Library.
/// Supports context-aware Smart Switch merging:
///   - On-foot Combat, Movement (WASD), Aim (RClick), Fire (LClick), &amp; custom hotkeys from Old GameLoop
///   - Fixed Vehicle Driving (Drive), Nitro/Boost (Shift), Brake (Space), Seat Switch (C),
///     Moto/Bike tilt (Q/E), Horn (LClick), &amp; Smart WASD handoff (DisableSwitch="DriveMode1|DriveMode1Press") from Beta v7.0
///   - Portable .simplekeymap.json Profile Library so any user can save, switch, export, or share custom hybrid setups.
/// 100% offline Windows-side Configs.db bridge — zero ADB, zero PUBG file modification.
/// </summary>
public static class GameLoopKeymapConverter
{
    public const string DefaultPackageName = "com.tencent.ig";

    private static readonly string[] VehicleSwitchTokens =
    [
        "DriveMode1", "DriveMode1Press", "DriveSpeed", "DriveSpeedPress",
        "Whistle", "Whistle1", "Moto", "Moto2", "Bicycle", "Bicycle1",
        "GetOutCar", "OutCarShoot", "OutCarShoot2", "Fly1",
        "SwimUp", "SwimmingUp", "SwimDown", "SwimmingDown"
    ];

    // Keys where on-foot combat and vehicle controls share the same physical key
    private static readonly HashSet<string> SharedVehicleAsciiCodes = ["16", "32", "67", "69", "81", "-2"];

    private const string VehicleActiveDisableSwitch =
        "XBtn|MapOpenFlag|InSetUp|DriveMode1|DriveMode1Press|Whistle|Whistle1|Moto|Moto2|Bicycle|Bicycle1|GetOutCar|SwimUp|SwimmingUp|SwimDown|SwimmingDown";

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

    public static string LibraryDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "KeymapLibrary");

    public static string OriginalBackupPath => Path.Combine(BackupDirectory, "ORIGINAL_keymap_backup.json");

    public static string PendingKeymapEditPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Simple",
        "pending_keymap_edit.json");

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
        var betaTemplates = new List<BetaKeymapTemplateInfo>();
        string? betaErr = null;

        if (betaFound)
        {
            try
            {
                ReadBetaPresetsAndTemplates(DefaultPackageName, out betaAccount, out betaModeId, betaPresets, betaTemplates);
            }
            catch (Exception ex)
            {
                betaErr = $"Could not read Beta Configs.db: {ex.Message}";
            }
        }

        var libraryEntries = ListLibraryEntries();

        string status;
        if (!string.IsNullOrEmpty(oldErr)) status = oldErr;
        else if (!string.IsNullOrEmpty(betaErr)) status = betaErr;
        else if (!oldFound) status = "Old GameLoop TVM_100.xml not found automatically — click Browse XML to pick any TVM_*.xml file.";
        else if (oldModes.Count == 0) status = $"Found {Path.GetFileName(oldPath)}, but no PUBG MOBILE (com.tencent.ig) keymap modes were inside.";
        else if (!betaFound) status = "GameLoop Beta Configs.db not found. Launch GameLoop Beta once first.";
        else status = $"Ready: {oldModes.Count} Old mode(s), {betaTemplates.Count} Beta vehicle template(s), {libraryEntries.Count} saved Library profile(s).";

        return new KeymapStatusSummary(
            oldFound,
            oldPath,
            oldModes,
            betaFound,
            betaAccount,
            betaModeId,
            betaPresets,
            betaTemplates,
            libraryEntries,
            File.Exists(OriginalBackupPath),
            status);
    }

    public static List<OldKeymapModeInfo> ParseOldGameLoopModes(string xmlPath, string packageName = DefaultPackageName)
    {
        var raw = File.ReadAllText(xmlPath, Encoding.UTF8);
        var wrapped = raw.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        XDocument doc = wrapped.StartsWith("<Item", StringComparison.OrdinalIgnoreCase)
            ? XDocument.Parse("<Root>\n" + wrapped + "\n</Root>", LoadOptions.PreserveWhitespace)
            : XDocument.Parse(wrapped, LoadOptions.PreserveWhitespace);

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
    /// Builds a GameLoop Beta v7.0 &lt;KeyMapSolution&gt; XML using the chosen Merge Mode:
    ///   - HybridOldCombatBetaVehicles: Keeps Old GameLoop combat/movement/aim/custom keys, injects Beta's fixed
    ///     Drive + Vehicle SwitchOperations + WASD DriveMode1 handoff so BOTH Old Combat &amp; Beta Vehicles work seamlessly.
    ///   - PureOldExact: 1:1 Old GameLoop conversion only.
    ///   - BetaBaseOldOverride: Starts from Beta's full template and overrides only keys present in Old GameLoop.
    /// </summary>
    public static string BuildMergedBetaSolutionXml(
        OldKeymapModeInfo oldMode,
        BetaKeymapTemplateInfo? betaTemplate,
        KeymapMergeMode mergeMode,
        bool includeBetaUtilities,
        string solutionId,
        string solutionName,
        out int totalControlCount,
        out string mergeReport)
    {
        var oldControls = ParseControlElements(oldMode.RawInnerXml);
        var betaControls = betaTemplate is not null ? ParseControlElements(betaTemplate.RawXml) : [];

        List<XElement> finalControls;

        if (mergeMode == KeymapMergeMode.PureOldExact || betaControls.Count == 0)
        {
            finalControls = oldControls.Select(e => new XElement(e)).ToList();
            mergeReport = $"Pure Old 1:1 ({finalControls.Count} controls)";
        }
        else if (mergeMode == KeymapMergeMode.BetaBaseOldOverride)
        {
            finalControls = MergeBetaBaseWithOldOverride(oldControls, betaControls, out var overridden);
            mergeReport = $"Beta Base + {overridden} Old combat override(s) ({finalControls.Count} total)";
        }
        else
        {
            finalControls = MergeHybridOldCombatPlusBetaVehicles(
                oldControls,
                betaControls,
                includeBetaUtilities,
                out var vehInjected,
                out var utilAdded);
            mergeReport = $"Hybrid: {oldControls.Count} Old combat + {vehInjected} Beta vehicle link(s) + {utilAdded} utility key(s)";
        }

        var solutionIdJson = $"{{\"id\":\"{EscapeJson(solutionId)}\",\"type\":0}}";
        var solutionEl = new XElement("KeyMapSolution",
            new XAttribute("SolutionID", solutionIdJson),
            new XAttribute("SolutionName", solutionName),
            new XAttribute("InputType", "1"),
            new XAttribute("SilentUpdate", "0"));

        int previewId = 71000001;
        foreach (var ctrl in finalControls)
        {
            NormalizeBetaControlElement(ctrl, previewId++);
            solutionEl.Add(ctrl);
        }

        totalControlCount = finalControls.Count;
        return FormatSolutionXml(solutionEl);
    }

    private static List<XElement> MergeHybridOldCombatPlusBetaVehicles(
        List<XElement> oldControls,
        List<XElement> betaControls,
        bool includeBetaUtilities,
        out int vehicleLinksInjected,
        out int utilitiesAdded)
    {
        vehicleLinksInjected = 0;
        utilitiesAdded = 0;

        var result = new List<XElement>();
        var usedAscii = new HashSet<string>(StringComparer.Ordinal);
        var usedExTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Index Beta controls by AsciiCode (for KeyMapping) and Type (for KeyMappingEx)
        var betaByAscii = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var betaByType = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var bc in betaControls)
        {
            if (bc.Name.LocalName == "KeyMapping")
            {
                var ascii = (string?)bc.Attribute("AsciiCode");
                if (!string.IsNullOrEmpty(ascii) && !betaByAscii.ContainsKey(ascii))
                    betaByAscii[ascii] = bc;
            }
            else if (bc.Name.LocalName == "KeyMappingEx")
            {
                var type = (string?)bc.Attribute("Type");
                if (!string.IsNullOrEmpty(type) && !betaByType.ContainsKey(type))
                    betaByType[type] = bc;
            }
        }

        bool addedDrive = false;

        foreach (var oc in oldControls)
        {
            var clone = new XElement(oc);
            var tag = clone.Name.LocalName;

            if (tag == "KeyMappingEx")
            {
                var type = (string?)clone.Attribute("Type") ?? string.Empty;
                usedExTypes.Add(type);

                if (type.Equals("Drive", StringComparison.OrdinalIgnoreCase))
                {
                    // Replace Old Drive block completely with Beta's fixed Drive block!
                    if (betaByType.TryGetValue("Drive", out var betaDrive))
                    {
                        result.Add(new XElement(betaDrive));
                        addedDrive = true;
                        vehicleLinksInjected++;
                        continue;
                    }
                    addedDrive = true;
                }
                else if (type.Equals("CrossKey", StringComparison.OrdinalIgnoreCase))
                {
                    // CRITICAL FIX: Keep Old WASD position/size, but add Beta's DriveMode1 handoff
                    // so WASD yields cleanly to Beta's Drive buttons in cars while still steering joystick vehicles & walking!
                    bool hasDriveDisable = clone.Elements("SwitchOperation")
                        .Any(s => ((string?)s.Attribute("DisableSwitch") ?? "").Contains("DriveMode1", StringComparison.OrdinalIgnoreCase));
                    if (!hasDriveDisable)
                    {
                        clone.Add(new XElement("SwitchOperation",
                            new XAttribute("Description", "移动"),
                            new XAttribute("EnableSwitch", "SetUp"),
                            new XAttribute("DisableSwitch", "DriveMode1|DriveMode1Press")));
                        vehicleLinksInjected++;
                    }
                }
                else if (type.Equals("LClick", StringComparison.OrdinalIgnoreCase))
                {
                    // Inject Beta's vehicle horn / bicycle SwitchOperations on Left Click while keeping Old's exact fire coordinates!
                    if (betaByType.TryGetValue("LClick", out var betaLClick))
                    {
                        if (InjectBetaVehicleSwitches(clone, betaLClick))
                            vehicleLinksInjected++;
                    }
                }

                result.Add(clone);
            }
            else if (tag == "KeyMapping")
            {
                var ascii = (string?)clone.Attribute("AsciiCode") ?? string.Empty;
                if (!string.IsNullOrEmpty(ascii)) usedAscii.Add(ascii);

                // For shared combat+vehicle keys (Space, C, Q, E, Shift, Right Click):
                // Keep Old GameLoop's EXACT on-foot Point_X/Point_Y, and layer Beta's vehicle SwitchOperations on top!
                if (SharedVehicleAsciiCodes.Contains(ascii) && betaByAscii.TryGetValue(ascii, out var betaKey))
                {
                    if (InjectBetaVehicleSwitches(clone, betaKey))
                        vehicleLinksInjected++;
                }

                result.Add(clone);
            }
        }

        // If Old GameLoop had no Drive block at all, append Beta's fixed Drive block!
        if (!addedDrive && betaByType.TryGetValue("Drive", out var fallbackDrive))
        {
            result.Add(new XElement(fallbackDrive));
            vehicleLinksInjected++;
        }

        // If Old GameLoop didn't bind Shift (Ascii 16 = Vehicle Nitro / Boost / Bike sprint), add Beta's Shift!
        if (!usedAscii.Contains("16") && betaByAscii.TryGetValue("16", out var betaShift))
        {
            result.Add(new XElement(betaShift));
            usedAscii.Add("16");
            vehicleLinksInjected++;
        }

        // Optional: Merge missing Beta utility controls (Scroll loot, Map zoom, 8x scope zoom, M map, Esc settings)
        // NEVER overwrites any key already used by the user's Old GameLoop layout!
        if (includeBetaUtilities)
        {
            string[] utilityExTypes = ["WheelSlip", "WheelClick", "WheelZoom", "WheelPointZoom"];
            foreach (var uType in utilityExTypes)
            {
                if (!usedExTypes.Contains(uType) && betaByType.TryGetValue(uType, out var betaUtil))
                {
                    result.Add(new XElement(betaUtil));
                    usedExTypes.Add(uType);
                    utilitiesAdded++;
                }
            }

            // Utility single keys: M (77 = Map), Esc (27 = Settings/Close), = (187 = Auto-run)
            string[] utilityAscii = ["77", "27", "187"];
            foreach (var uAscii in utilityAscii)
            {
                if (!usedAscii.Contains(uAscii) && betaByAscii.TryGetValue(uAscii, out var betaUtilKey))
                {
                    result.Add(new XElement(betaUtilKey));
                    usedAscii.Add(uAscii);
                    utilitiesAdded++;
                }
            }
        }

        return result;
    }

    private static List<XElement> MergeBetaBaseWithOldOverride(
        List<XElement> oldControls,
        List<XElement> betaControls,
        out int overriddenCount)
    {
        overriddenCount = 0;

        // Build lookup of Old combat controls (excluding Drive which stays Beta!)
        var oldByAscii = new Dictionary<string, XElement>(StringComparer.Ordinal);
        var oldByType = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);

        foreach (var oc in oldControls)
        {
            if (oc.Name.LocalName == "KeyMapping")
            {
                var ascii = (string?)oc.Attribute("AsciiCode");
                if (!string.IsNullOrEmpty(ascii) && !oldByAscii.ContainsKey(ascii))
                    oldByAscii[ascii] = oc;
            }
            else if (oc.Name.LocalName == "KeyMappingEx")
            {
                var type = (string?)oc.Attribute("Type");
                if (!string.IsNullOrEmpty(type) && !type.Equals("Drive", StringComparison.OrdinalIgnoreCase) && !oldByType.ContainsKey(type))
                    oldByType[type] = oc;
            }
        }

        var result = new List<XElement>();
        var handledOldAscii = new HashSet<string>(StringComparer.Ordinal);
        var handledOldType = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var bc in betaControls)
        {
            var clone = new XElement(bc);
            if (clone.Name.LocalName == "KeyMapping")
            {
                var ascii = (string?)clone.Attribute("AsciiCode") ?? string.Empty;
                if (oldByAscii.TryGetValue(ascii, out var oc))
                {
                    handledOldAscii.Add(ascii);
                    overriddenCount++;

                    // Keep Old's coordinates & non-vehicle behavior, inject Beta's vehicle switches if shared key
                    var oldClone = new XElement(oc);
                    if (SharedVehicleAsciiCodes.Contains(ascii))
                        InjectBetaVehicleSwitches(oldClone, clone);
                    result.Add(oldClone);
                    continue;
                }
            }
            else if (clone.Name.LocalName == "KeyMappingEx")
            {
                var type = (string?)clone.Attribute("Type") ?? string.Empty;
                if (oldByType.TryGetValue(type, out var oc))
                {
                    handledOldType.Add(type);
                    overriddenCount++;
                    var oldClone = new XElement(oc);
                    if (type.Equals("CrossKey", StringComparison.OrdinalIgnoreCase))
                    {
                        bool hasDriveDisable = oldClone.Elements("SwitchOperation")
                            .Any(s => ((string?)s.Attribute("DisableSwitch") ?? "").Contains("DriveMode1", StringComparison.OrdinalIgnoreCase));
                        if (!hasDriveDisable)
                        {
                            oldClone.Add(new XElement("SwitchOperation",
                                new XAttribute("Description", "移动"),
                                new XAttribute("EnableSwitch", "SetUp"),
                                new XAttribute("DisableSwitch", "DriveMode1|DriveMode1Press")));
                        }
                    }
                    else if (type.Equals("LClick", StringComparison.OrdinalIgnoreCase))
                    {
                        InjectBetaVehicleSwitches(oldClone, clone);
                    }
                    result.Add(oldClone);
                    continue;
                }
            }

            result.Add(clone);
        }

        // Append any custom Old keys not present in Beta at all (e.g., Mouse Side Buttons 4/5)
        foreach (var kv in oldByAscii)
        {
            if (!handledOldAscii.Contains(kv.Key))
            {
                result.Add(new XElement(kv.Value));
                overriddenCount++;
            }
        }

        return result;
    }

    /// <summary>
    /// Injects Beta's Vehicle SwitchOperations (Brake, Nitro, Seat Switch, Bike tilt, Horn, Swim, Fly)
    /// into an Old GameLoop control while guaranteeing the Old control's exact Point_X/Point_Y always fires on foot!
    /// </summary>
    private static bool InjectBetaVehicleSwitches(XElement oldEl, XElement betaEl)
    {
        var betaVehicleOps = betaEl.Elements("SwitchOperation")
            .Where(IsVehicleSwitchOperation)
            .Select(op => new XElement(op))
            .ToList();

        if (betaVehicleOps.Count == 0) return false;

        var oldX = (string?)oldEl.Attribute("Point_X") ?? "0.500000";
        var oldY = (string?)oldEl.Attribute("Point_Y") ?? "0.500000";

        var existingOps = oldEl.Elements("SwitchOperation").ToList();
        var existingNonVehicleOps = existingOps.Where(op => !IsVehicleSwitchOperation(op)).Select(op => new XElement(op)).ToList();

        // Remove old switches so we write them in clean priority order:
        // 1. Beta's Vehicle SwitchOperations (highest priority whenever inside a vehicle!)
        // 2. Old's existing non-vehicle SwitchOperations (if any, preserving custom Aim/Throw/etc.)
        // 3. Guaranteed On-Foot fallback using Old's exact Point_X/Point_Y whenever NOT in a vehicle!
        oldEl.Elements("SwitchOperation").Remove();

        foreach (var vOp in betaVehicleOps)
            oldEl.Add(vOp);

        if (existingNonVehicleOps.Count > 0)
        {
            foreach (var oOp in existingNonVehicleOps)
                oldEl.Add(oOp);
        }
        else
        {
            // Old key had SwCount == 0 (always clicked Old Point_X/Point_Y).
            // Since we added Vehicle SwitchOperations, we MUST add an On-Foot SetUp switch with
            // Old's exact Point_X/Point_Y and Vehicle DisableSwitch so on-foot combat NEVER stops working!
            oldEl.Add(new XElement("SwitchOperation",
                new XAttribute("Description", "Old On-Foot Combat"),
                new XAttribute("EnableSwitch", "SetUp"),
                new XAttribute("DisableSwitch", VehicleActiveDisableSwitch),
                new XAttribute("Point_X", oldX),
                new XAttribute("Point_Y", oldY),
                new XAttribute("HideTips", "1")));
        }

        return true;
    }

    private static bool IsVehicleSwitchOperation(XElement swOp)
    {
        var enable = (string?)swOp.Attribute("EnableSwitch") ?? string.Empty;
        if (string.IsNullOrEmpty(enable)) return false;

        foreach (var token in VehicleSwitchTokens)
        {
            if (ContainsSwitchToken(enable, token))
                return true;
        }
        return false;
    }

    private static bool ContainsSwitchToken(string switchList, string token)
    {
        foreach (var part in switchList.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.Equals(token, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static List<XElement> ParseControlElements(string rawXml)
    {
        if (string.IsNullOrWhiteSpace(rawXml)) return [];
        var trimmed = rawXml.Trim();
        XElement root;
        if (trimmed.StartsWith("<KeyMapMode", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("<KeyMapSolution", StringComparison.OrdinalIgnoreCase))
        {
            root = XElement.Parse(trimmed);
        }
        else
        {
            root = XElement.Parse("<Root>\n" + trimmed + "\n</Root>");
        }

        return root.Elements()
            .Where(e => e.Name.LocalName is "KeyMapping" or "KeyMappingEx")
            .ToList();
    }

    private static string FormatSolutionXml(XElement solutionEl)
    {
        var sb = new StringBuilder();
        sb.Append(new XElement("KeyMapSolution", solutionEl.Attributes())
            .ToString(SaveOptions.DisableFormatting)
            .Replace(" />", ">")
            .Replace("/>", ">"));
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
        var itemName = (string?)el.Attribute("ItemName");
        if (string.Equals(itemName, "Right Click", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Right Mouse Button");
        else if (string.Equals(itemName, "Left Click", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Left Mouse Button");
        else if (string.Equals(itemName, "Mouse side button 1", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Mouse Button 4");
        else if (string.Equals(itemName, "Mouse side button 2", StringComparison.OrdinalIgnoreCase))
            el.SetAttributeValue("ItemName", "Mouse Button 5");

        EnsureAttribute(el, "Remark", "");
        el.SetAttributeValue("PreviewId", previewId.ToString(CultureInfo.InvariantCulture));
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
            EnsureAttribute(el, "MouseResetTime", "150");
            EnsureAttribute(el, "Raw", "1");
            EnsureAttribute(el, "Sensi_X", "1.000000");
            EnsureAttribute(el, "Sensi_Y", "1.000000");
            EnsureAttribute(el, "Offset", "0.450000");
        }
        else if (type.Equals("KeyMove", StringComparison.OrdinalIgnoreCase))
        {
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

    public static KeymapOperationResult ImportMergedToBeta(
        OldKeymapModeInfo oldMode,
        BetaKeymapTemplateInfo? betaTemplate,
        KeymapMergeMode mergeMode,
        bool includeBetaUtilities,
        string presetName,
        bool activateImmediately,
        bool alsoSaveToLibrary = true)
    {
        var cleanName = string.IsNullOrWhiteSpace(presetName)
            ? $"Hybrid ({oldMode.Name})"
            : presetName.Trim();

        var placeholderId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var xml = BuildMergedBetaSolutionXml(
            oldMode,
            betaTemplate,
            mergeMode,
            includeBetaUtilities,
            placeholderId,
            cleanName,
            out var controlCount,
            out var mergeReport);

        if (controlCount == 0)
            return new KeymapOperationResult(false, "Selected profile produced 0 convertible controls.");

        if (alsoSaveToLibrary)
        {
            SaveProfileToLibrary(
                cleanName,
                GetMergeModeLabel(mergeMode),
                $"{oldMode.Name} + {betaTemplate?.Label ?? "None"}",
                controlCount,
                xml);
        }

        return WriteSolutionXmlToBeta(cleanName, xml, controlCount, mergeReport, activateImmediately);
    }

    // ── SMART DIAGNOSTIC ANALYZER & PRECISION AUTO-FIXER ─────────────────────────────────────

    public static KeymapDiagnosticPlan AnalyzeDiagnostic(
        KeymapStatusSummary summary,
        OldKeymapModeInfo? oldMode,
        BetaKeymapTemplateInfo? betaTemplate,
        KeymapDiagnosticAnswers answers)
    {
        var findings = new List<string>();
        var actions = new List<string>();

        bool needsOld = answers.BrokenChoice != KeymapBrokenChoice.RepairBetaOnly;
        bool hasOld = oldMode is not null;
        bool hasBeta = betaTemplate is not null;

        if (!summary.BetaDbFound)
        {
            return new KeymapDiagnosticPlan(
                false,
                "GameLoop Beta Configs.db not found",
                ["Launch GameLoop Beta once so its keymap database is initialized."],
                [],
                KeymapMergeMode.HybridOldCombatBetaVehicles,
                "Simple Smart Fix");
        }

        if (needsOld && !hasOld)
        {
            findings.Add("Old GameLoop TVM_100.xml was not found — use Advanced Sources → Browse XML, or switch Question 1 to \"Repair my current Beta keymap\".");
        }

        // Inspect actual XML issues in Old & Beta right now!
        if (hasOld)
        {
            var oldCtrls = ParseControlElements(oldMode!.RawInnerXml);
            var oldWasd = oldCtrls.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" && string.Equals((string?)e.Attribute("Type"), "CrossKey", StringComparison.OrdinalIgnoreCase));
            var hasWasdDriveDisable = oldWasd?.Elements("SwitchOperation")
                .Any(s => ((string?)s.Attribute("DisableSwitch") ?? "").Contains("DriveMode1", StringComparison.OrdinalIgnoreCase)) == true;
            var hasShift = oldCtrls.Any(e => e.Name.LocalName == "KeyMapping" && (string?)e.Attribute("AsciiCode") == "16");

            if (!hasWasdDriveDisable)
                findings.Add($"Old {oldMode.Name} WASD is missing DriveMode1 handoff → causes car steering conflict.");
            if (!hasShift)
                findings.Add($"Old {oldMode.Name} is missing Shift (Vehicle Nitro / Horse Sprint).");
        }

        if (hasBeta)
        {
            var betaCtrls = ParseControlElements(betaTemplate!.RawXml);
            var betaRClick = betaCtrls.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" && string.Equals((string?)e.Attribute("Type"), "RClick", StringComparison.OrdinalIgnoreCase));
            if (betaRClick is not null)
            {
                var off = (string?)betaRClick.Attribute("Offset") ?? "";
                var rst = (string?)betaRClick.Attribute("MouseResetTime") ?? "";
                if (off.StartsWith("0.45", StringComparison.Ordinal) || rst == "1000")
                    findings.Add($"Beta RClick uses wide Offset ({off}) + slow MouseResetTime ({rst}ms) → makes mouse feel heavy/sticky.");
            }
        }

        // Determine effective merge strategy
        KeymapMergeMode mergeMode;
        string suggestedName;

        if (answers.BrokenChoice == KeymapBrokenChoice.RepairBetaOnly || !hasOld)
        {
            mergeMode = KeymapMergeMode.BetaBaseOldOverride;
            suggestedName = "Beta Smart Fixed";
            actions.Add("Base layout: GameLoop Beta official/current controls preserved.");
        }
        else if (answers.BrokenChoice == KeymapBrokenChoice.BetaBrokenUsePureOld && answers.DrivingChoice == KeymapDrivingChoice.BothWorkKeepCurrent)
        {
            mergeMode = KeymapMergeMode.PureOldExact;
            suggestedName = $"Old GameLoop ({oldMode!.Name})";
            actions.Add($"Base layout: 1:1 Old GameLoop ({oldMode.Name}) combat & controls.");
        }
        else if (answers.BrokenChoice == KeymapBrokenChoice.OldMissingNewUseBetaBase)
        {
            mergeMode = KeymapMergeMode.BetaBaseOldOverride;
            suggestedName = $"Beta + Old ({oldMode!.Name})";
            actions.Add($"Base layout: Full Beta template ({betaTemplate?.ControlCount ?? 0} keys) + Old {oldMode.Name} overrides.");
        }
        else
        {
            mergeMode = KeymapMergeMode.HybridOldCombatBetaVehicles;
            suggestedName = $"Smart Hybrid ({oldMode!.Name})";
            actions.Add($"On-foot combat: Keeps all {oldMode.SimpleKeyCount + oldMode.ExtendedKeyCount} Old {oldMode.Name} keys, positions & custom mouse buttons.");
        }

        // Mouse heavy / lock fix actions
        switch (answers.MouseChoice)
        {
            case KeymapMouseFeelChoice.HeavySlowFix:
                actions.Add("Mouse Heavy Fix: Sets Raw=1, tightens RClick Offset → 0.25, speeds up MouseResetTime 1000ms → 220ms, centers camera anchor away from top HUD.");
                break;
            case KeymapMouseFeelChoice.SlightlyHeavyBoost:
                actions.Add("Snappy Aim Boost: Raw=1, MouseResetTime → 220ms, Offset → 0.25, boosts Sensi_X/Y by +15% (1.15×).");
                break;
            case KeymapMouseFeelChoice.MouseLockStuck:
                actions.Add("Mouse Lock Fix: Syncs RClick & LClick lock key + AutoActive=1 + clean Map/Bag/Settings auto-unlock SwitchOperation.");
                break;
            case KeymapMouseFeelChoice.MouseFine:
                actions.Add("Mouse Aim: Keeps your exact existing RClick anchor & sensitivity untouched.");
                break;
        }

        // Driving fix actions (Dual-Mode WASD: BOTH Joystick vehicles AND Up/Down Button vehicles!)
        switch (answers.DrivingChoice)
        {
            case KeymapDrivingChoice.BothBrokenFixBothWasd:
                actions.Add("Dual-Mode Vehicle WASD Fix: Enables WASD on BOTH Up/Down Buttons (Beta Drive) AND Joystick vehicles (GetOutCar/DriveSpeed/Whistle joystick handoff) + Shift Nitro, Space Brake, C Seat Switch & Q/E Bike Tilt.");
                break;
            case KeymapDrivingChoice.OnlyButtonsWorkFixJoystickWasd:
                actions.Add("Joystick Vehicle WASD Fix: Keeps working Up/Down Drive buttons, and adds Vehicle-Joystick WASD targeting (0.161, 0.757 · Offset 0.082) on GetOutCar/DriveSpeed/Whistle so joystick vehicles steer with WASD (zero mouse steering).");
                break;
            case KeymapDrivingChoice.OnlyJoystickWorksFixButtonsWasd:
                actions.Add("Up/Down Button Vehicle WASD Fix: Keeps working Joystick WASD, adds DriveMode1 handoff so WASD stops clashing, and injects Beta’s fixed Up/Down/Left/Right Drive block + Shift Boost & Space Brake.");
                break;
            case KeymapDrivingChoice.BothWorkKeepCurrent:
                actions.Add("Vehicle Controls: Keeps your current working Joystick & Up/Down vehicle setup.");
                break;
        }

        // Horse / joystick vehicle fix actions
        if (answers.HorseChoice == KeymapHorseChoice.HorseBrokenCalibrateJoystick)
        {
            actions.Add("Horse & Joystick Vehicle Fix: Calibrates WASD joystick to universal Horse+Foot zone (0.161, 0.757 · Offset 0.082 · ShiftOffset 0.115) + adds Shift gallop/sprint & Space jump.");
        }
        else
        {
            actions.Add("WASD Joystick: Keeps your exact custom WASD screen position.");
        }

        if (answers.AddMissingBetaUtilities && hasBeta)
            actions.Add("Utilities: Adds missing Beta Scroll Loot, Map Zoom, 8× Scope Zoom, Map (M) & Esc without overwriting any combat key.");

        bool canApply = hasBeta && (hasOld || answers.BrokenChoice == KeymapBrokenChoice.RepairBetaOnly);
        string headline = canApply
            ? $"Diagnosis ready — {actions.Count} targeted fix(es) queued"
            : "Waiting for Old XML file (or switch Question 1 to Beta Repair)";

        return new KeymapDiagnosticPlan(canApply, headline, findings, actions, mergeMode, suggestedName);
    }

    public static KeymapOperationResult ApplyDiagnosticFix(
        OldKeymapModeInfo? oldMode,
        BetaKeymapTemplateInfo? betaTemplate,
        KeymapDiagnosticAnswers answers,
        string presetName,
        bool activateImmediately)
    {
        if (betaTemplate is null && oldMode is null)
            return new KeymapOperationResult(false, "No Old XML or Beta template available to build a fix.");

        var cleanName = string.IsNullOrWhiteSpace(presetName) ? "Simple Smart Fix" : presetName.Trim();
        var placeholderId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

        List<XElement> controls;
        string summaryNote;

        bool useBetaVehicles = answers.DrivingChoice != KeymapDrivingChoice.BothWorkKeepCurrent && betaTemplate is not null;

        if (answers.BrokenChoice == KeymapBrokenChoice.RepairBetaOnly || oldMode is null)
        {
            controls = ParseControlElements(betaTemplate!.RawXml).Select(e => new XElement(e)).ToList();
            summaryNote = "Beta Smart Repair";
        }
        else if (!useBetaVehicles && answers.BrokenChoice == KeymapBrokenChoice.BetaBrokenUsePureOld)
        {
            controls = ParseControlElements(oldMode.RawInnerXml).Select(e => new XElement(e)).ToList();
            summaryNote = $"Old {oldMode.Name} 1:1";
        }
        else if (answers.BrokenChoice == KeymapBrokenChoice.OldMissingNewUseBetaBase && betaTemplate is not null)
        {
            controls = MergeBetaBaseWithOldOverride(
                ParseControlElements(oldMode.RawInnerXml),
                ParseControlElements(betaTemplate.RawXml),
                out var ov);
            summaryNote = $"Beta Base + {ov} Old overrides";
        }
        else
        {
            var oldCtrls = ParseControlElements(oldMode.RawInnerXml);
            var betaCtrls = useBetaVehicles ? ParseControlElements(betaTemplate!.RawXml) : [];
            controls = betaCtrls.Count > 0
                ? MergeHybridOldCombatPlusBetaVehicles(oldCtrls, betaCtrls, answers.AddMissingBetaUtilities, out var vCount, out var uCount)
                : oldCtrls.Select(e => new XElement(e)).ToList();
            summaryNote = betaCtrls.Count > 0
                ? $"Dual-WASD Hybrid ({oldCtrls.Count} Old + Beta Vehicles)"
                : $"Old {oldMode.Name}";
        }

        // Apply precision diagnostic patches (Mouse Heavy, Mouse Lock, Horse/Joystick)
        ApplyDiagnosticControlPatches(controls, answers);

        var solutionEl = new XElement("KeyMapSolution",
            new XAttribute("SolutionID", $"{{\"id\":\"{EscapeJson(placeholderId)}\",\"type\":0}}"),
            new XAttribute("SolutionName", cleanName),
            new XAttribute("InputType", "1"),
            new XAttribute("SilentUpdate", "0"));

        int previewId = 71000001;
        foreach (var ctrl in controls)
        {
            NormalizeBetaControlElement(ctrl, previewId++);
            solutionEl.Add(ctrl);
        }

        var xml = FormatSolutionXml(solutionEl);
        SaveProfileToLibrary(
            cleanName,
            summaryNote,
            $"Mouse={answers.MouseChoice} · Drive={answers.DrivingChoice} · Horse={answers.HorseChoice}",
            controls.Count,
            xml);

        return WriteSolutionXmlToBeta(cleanName, xml, controls.Count, summaryNote, activateImmediately);
    }

    private static void ApplyDiagnosticControlPatches(List<XElement> controls, KeymapDiagnosticAnswers answers)
    {
        var rClick = controls.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" &&
            string.Equals((string?)e.Attribute("Type"), "RClick", StringComparison.OrdinalIgnoreCase));
        var lClick = controls.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" &&
            string.Equals((string?)e.Attribute("Type"), "LClick", StringComparison.OrdinalIgnoreCase));
        var crossKey = controls.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" &&
            string.Equals((string?)e.Attribute("Type"), "CrossKey", StringComparison.OrdinalIgnoreCase));

        // 1. Stable Mouse Aim & Lock Fix on RClick (native 1000ms reset + AutoActive=0 prevents lock-jump drift!)
        if (rClick is not null && answers.MouseChoice != KeymapMouseFeelChoice.MouseFine)
        {
            rClick.SetAttributeValue("Raw", "1");
            rClick.SetAttributeValue("AutoActive", "0");
            rClick.SetAttributeValue("Offset", "0.420000");
            rClick.SetAttributeValue("MouseResetTime", "1000");

            if (answers.MouseChoice == KeymapMouseFeelChoice.SlightlyHeavyBoost)
            {
                double sx = double.TryParse((string?)rClick.Attribute("Sensi_X"), NumberStyles.Float, CultureInfo.InvariantCulture, out var curX) ? curX : 1.0;
                double sy = double.TryParse((string?)rClick.Attribute("Sensi_Y"), NumberStyles.Float, CultureInfo.InvariantCulture, out var curY) ? curY : 1.0;
                rClick.SetAttributeValue("Sensi_X", Math.Min(2.5, sx * 1.15).ToString("F6", CultureInfo.InvariantCulture));
                rClick.SetAttributeValue("Sensi_Y", Math.Min(2.5, sy * 1.15).ToString("F6", CultureInfo.InvariantCulture));
            }

            var lockAscii = (string?)rClick.Attribute("AsciiCode") ?? (string?)rClick.Attribute("LOCK_AsciiCode") ?? "17";
            rClick.SetAttributeValue("AsciiCode", lockAscii);
            rClick.SetAttributeValue("LOCK_AsciiCode", lockAscii);
            if (lClick is not null && answers.MouseChoice == KeymapMouseFeelChoice.MouseLockStuck)
            {
                lClick.SetAttributeValue("LOCK_AsciiCode", lockAscii);
                lClick.SetAttributeValue("AsciiCode", lockAscii);
            }

            // Empty EnableSwitch so mouse lock works in ALL states (standing, crouching, proning, AND knocked down!)
            // Only unlock for Map/Settings — NEVER XBtn/Shop1 which flicker mid-match and cause lock-drift!
            rClick.Elements("SwitchOperation").Remove();
            rClick.Add(new XElement("SwitchOperation",
                new XAttribute("Description", "视角"),
                new XAttribute("EnableSwitch", ""),
                new XAttribute("DisableSwitch", "MapOpenFlag|InSetUp")));
        }

        // 2. Rock-Solid WASD Movement + Clean Vehicle DriveMode1 Handoff (NO overlapping multi-switches!)
        if (crossKey is not null)
        {
            crossKey.Elements("SwitchOperation").Remove();
            crossKey.Add(new XElement("SwitchOperation",
                new XAttribute("Description", "移动"),
                new XAttribute("EnableSwitch", "SetUp"),
                new XAttribute("DisableSwitch", "DriveMode1|DriveMode1Press")));
        }
    }

    private static readonly HashSet<string> MovementAsciiCodes = new(StringComparer.Ordinal)
    {
        "16", // Shift (Sprint)
        "32", // Space (Jump)
        "67", // C (Crouch)
        "90", // Z (Prone)
        "81", // Q (Peek Left)
        "69"  // E (Peek Right)
    };

    private static readonly HashSet<string> UtilityAsciiCodes = new(StringComparer.Ordinal)
    {
        "9",   // Tab (Bag)
        "77",  // M (Map)
        "27",  // Esc (Close)
        "84",  // T (Voice)
        "89",  // Y (Speaker)
        "192", // ~ (Free Look)
        "18",  // Alt (Free Look)
        "187", // = (Auto Run)
        "72"   // H (Interact/Emote)
    };

    public static KeymapOperationResult BuildFromKeymapMaker(
        OldKeymapModeInfo? oldMode,
        BetaKeymapTemplateInfo? betaTemplate,
        KeymapMakerChoices choices,
        string presetName,
        bool activateImmediately)
    {
        var oldCtrls = oldMode is not null ? ParseControlElements(oldMode.RawInnerXml) : new List<XElement>();
        var betaCtrls = betaTemplate is not null ? ParseControlElements(betaTemplate.RawXml) : new List<XElement>();

        if (oldCtrls.Count == 0 && betaCtrls.Count == 0)
            return new KeymapOperationResult(false, "No source keymap found — open GameLoop Beta once first.");

        List<XElement> PickPool(KeymapSourceChoice choice) =>
            choice == KeymapSourceChoice.OldGameLoop && oldCtrls.Count > 0
                ? oldCtrls
                : betaCtrls.Count > 0 ? betaCtrls : oldCtrls;

        var result = new List<XElement>();
        var addedAscii = new HashSet<string>(StringComparer.Ordinal);
        var addedExTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAddControl(XElement el)
        {
            if (el.Name.LocalName == "KeyMappingEx")
            {
                var t = (string?)el.Attribute("Type") ?? "";
                var a = (string?)el.Attribute("AsciiCode") ?? "";
                // Include AsciiCode for multi-instance Ex types like FoldClick2 (4/5/6/7/8/9/0/X meds & throwables)!
                var key = string.IsNullOrEmpty(a) ? t : $"{t}:{a}";
                if (!string.IsNullOrEmpty(key) && !addedExTypes.Add(key)) return;
            }
            else if (el.Name.LocalName == "KeyMapping")
            {
                var a = (string?)el.Attribute("AsciiCode") ?? "";
                if (!string.IsNullOrEmpty(a) && !addedAscii.Add(a)) return;
            }
            result.Add(new XElement(el));
        }

        // 1. Movement (CrossKey WASD + Shift/Space/C/Z/Q/E)
        var movePool = PickPool(choices.Movement);
        foreach (var el in movePool)
        {
            if (el.Name.LocalName == "KeyMappingEx" &&
                string.Equals((string?)el.Attribute("Type"), "CrossKey", StringComparison.OrdinalIgnoreCase))
            {
                TryAddControl(el);
            }
            else if (el.Name.LocalName == "KeyMapping" &&
                     MovementAsciiCodes.Contains((string?)el.Attribute("AsciiCode") ?? ""))
            {
                TryAddControl(el);
            }
        }

        // 2. Mouse Aim & Fire (RClick + LClick)
        var aimPool = PickPool(choices.MouseAim);
        foreach (var el in aimPool)
        {
            if (el.Name.LocalName == "KeyMappingEx")
            {
                var t = (string?)el.Attribute("Type") ?? "";
                if (t.Equals("RClick", StringComparison.OrdinalIgnoreCase) ||
                    t.Equals("LClick", StringComparison.OrdinalIgnoreCase))
                {
                    TryAddControl(el);
                }
            }
        }

        // 3. Vehicles & Driving (Type="Drive" + Vehicle SwitchOperations on shared keys)
        var vehiclePool = PickPool(choices.Vehicles);
        foreach (var el in vehiclePool)
        {
            if (el.Name.LocalName == "KeyMappingEx" &&
                string.Equals((string?)el.Attribute("Type"), "Drive", StringComparison.OrdinalIgnoreCase))
            {
                TryAddControl(el);
            }
        }

        // 4. Parachute & Swim (KeyMove Free Look + Swim/Fly switches)
        var paraPool = PickPool(choices.ParachuteSwim);
        foreach (var el in paraPool)
        {
            if (el.Name.LocalName == "KeyMappingEx" &&
                string.Equals((string?)el.Attribute("Type"), "KeyMove", StringComparison.OrdinalIgnoreCase))
            {
                TryAddControl(el);
            }
        }

        // 5. Combat & Weapons (all remaining combat KeyMappings + FoldClick2 Meds/Throwables)
        var combatPool = PickPool(choices.Combat);
        // For FoldClick2 (Meds 7/8/9/0 & Skinned Throwables 4/5/6), prefer Beta's updated PUBG 4.x texture matchers
        // while keeping Old's custom keys for everything else so skinned nades & meds never break!
        var foldClickSource = betaCtrls.Count > 0 ? betaCtrls : combatPool;
        foreach (var el in foldClickSource)
        {
            if (el.Name.LocalName == "KeyMappingEx" &&
                string.Equals((string?)el.Attribute("Type"), "FoldClick2", StringComparison.OrdinalIgnoreCase))
            {
                var clone = new XElement(el);
                // Clean out flaky XBtn/YouGood blockers on Meds & Throwables while keeping MapOpenFlag|InSetUp
                foreach (var sw in clone.Elements("SwitchOperation"))
                {
                    var dis = (string?)sw.Attribute("DisableSwitch");
                    if (!string.IsNullOrWhiteSpace(dis))
                    {
                        var cleaned = string.Join("|", dis.Split('|', StringSplitOptions.RemoveEmptyEntries)
                            .Where(tok => !tok.Equals("XBtn", StringComparison.OrdinalIgnoreCase) &&
                                          !tok.Equals("YouGood", StringComparison.OrdinalIgnoreCase)));
                        sw.SetAttributeValue("DisableSwitch", string.IsNullOrEmpty(cleaned) ? "MapOpenFlag|InSetUp" : cleaned);
                    }
                }
                TryAddControl(clone);
            }
        }

        foreach (var el in combatPool)
        {
            if (el.Name.LocalName == "KeyMapping")
            {
                var a = (string?)el.Attribute("AsciiCode") ?? "";
                if (!UtilityAsciiCodes.Contains(a) && !MovementAsciiCodes.Contains(a))
                    TryAddControl(el);
            }
            else if (el.Name.LocalName == "KeyMappingEx")
            {
                var t = (string?)el.Attribute("Type") ?? "";
                if (!t.Equals("CrossKey", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("RClick", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("LClick", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Drive", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("KeyMove", StringComparison.OrdinalIgnoreCase) &&
                    !t.Equals("Wheel", StringComparison.OrdinalIgnoreCase))
                {
                    TryAddControl(el);
                }
            }
        }

        // 6. Map, Bag & Utilities (Tab, M, Esc, Scroll Wheel, 8x Zoom, Voice)
        var utilPool = PickPool(choices.Utilities);
        foreach (var el in utilPool)
        {
            if (el.Name.LocalName == "KeyMapping" &&
                UtilityAsciiCodes.Contains((string?)el.Attribute("AsciiCode") ?? ""))
            {
                TryAddControl(el);
            }
            else if (el.Name.LocalName == "KeyMappingEx" &&
                     string.Equals((string?)el.Attribute("Type"), "Wheel", StringComparison.OrdinalIgnoreCase))
            {
                TryAddControl(el);
            }
        }

        // Layer chosen Vehicle SwitchOperations onto shared keys (Shift/Space/C/Q/E/F/LClick) without moving on-foot positions
        var vehicleByAscii = vehiclePool
            .Where(e => e.Name.LocalName == "KeyMapping" && !string.IsNullOrWhiteSpace((string?)e.Attribute("AsciiCode")))
            .GroupBy(e => (string)e.Attribute("AsciiCode")!)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var vehicleLClick = vehiclePool.FirstOrDefault(e => e.Name.LocalName == "KeyMappingEx" &&
            string.Equals((string?)e.Attribute("Type"), "LClick", StringComparison.OrdinalIgnoreCase));

        foreach (var ctrl in result)
        {
            if (ctrl.Name.LocalName == "KeyMapping")
            {
                var a = (string?)ctrl.Attribute("AsciiCode") ?? "";
                if (SharedVehicleAsciiCodes.Contains(a) && vehicleByAscii.TryGetValue(a, out var vSrc))
                    InjectBetaVehicleSwitches(ctrl, vSrc);
            }
            else if (ctrl.Name.LocalName == "KeyMappingEx")
            {
                var t = (string?)ctrl.Attribute("Type") ?? "";
                if (t.Equals("LClick", StringComparison.OrdinalIgnoreCase) && vehicleLClick is not null)
                {
                    InjectBetaVehicleSwitches(ctrl, vehicleLClick);
                }
                else if (t.Equals("CrossKey", StringComparison.OrdinalIgnoreCase))
                {
                    // Single clean SetUp switch — zero mid-match WASD flicker or drift!
                    ctrl.Elements("SwitchOperation").Remove();
                    ctrl.Add(new XElement("SwitchOperation",
                        new XAttribute("Description", "移动"),
                        new XAttribute("EnableSwitch", "SetUp"),
                        new XAttribute("DisableSwitch", "DriveMode1|DriveMode1Press")));
                }
                else if (t.Equals("RClick", StringComparison.OrdinalIgnoreCase) && choices.StableMouseLock)
                {
                    // Native stable 1000ms reset + AutoActive=0 + empty EnableSwitch (works while knocked down too!)
                    ctrl.SetAttributeValue("Raw", "1");
                    ctrl.SetAttributeValue("AutoActive", "0");
                    ctrl.SetAttributeValue("MouseResetTime", "1000");
                    var lockAscii = (string?)ctrl.Attribute("AsciiCode") ?? (string?)ctrl.Attribute("LOCK_AsciiCode") ?? "17";
                    ctrl.SetAttributeValue("AsciiCode", lockAscii);
                    ctrl.SetAttributeValue("LOCK_AsciiCode", lockAscii);
                    ctrl.Elements("SwitchOperation").Remove();
                    ctrl.Add(new XElement("SwitchOperation",
                        new XAttribute("Description", "视角"),
                        new XAttribute("EnableSwitch", ""),
                        new XAttribute("DisableSwitch", "MapOpenFlag|InSetUp")));
                }
            }
        }

        var cleanName = string.IsNullOrWhiteSpace(presetName) ? "Custom Keymap Maker" : presetName.Trim();
        var placeholderId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var solutionEl = new XElement("KeyMapSolution",
            new XAttribute("SolutionID", $"{{\"id\":\"{EscapeJson(placeholderId)}\",\"type\":0}}"),
            new XAttribute("SolutionName", cleanName),
            new XAttribute("InputType", "1"),
            new XAttribute("SilentUpdate", "0"));

        int previewId = 71000001;
        foreach (var ctrl in result)
        {
            NormalizeBetaControlElement(ctrl, previewId++);
            solutionEl.Add(ctrl);
        }

        var xml = FormatSolutionXml(solutionEl);
        var summary = $"Move={choices.Movement} · Aim={choices.MouseAim} · Combat={choices.Combat} · Vehicles={choices.Vehicles}";
        SaveProfileToLibrary(cleanName, "Keymap Maker", summary, result.Count, xml);
        return WriteSolutionXmlToBeta(cleanName, xml, result.Count, summary, activateImmediately);
    }

    public static KeymapOperationResult WriteSolutionXmlToBeta(
        string presetName,
        string solutionXml,
        int controlCount,
        string detailNote,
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

            string? existingId = null;
            foreach (var kv in solutionsObj)
            {
                var sName = kv.Value?["solutionName"]?.GetValue<string>();
                if (string.Equals(sName, presetName, StringComparison.OrdinalIgnoreCase))
                {
                    existingId = kv.Key;
                    break;
                }
            }

            var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var nowSec = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var solutionId = existingId ?? nowMs.ToString(CultureInfo.InvariantCulture);

            // Stamp the exact solutionId & solutionName into the <KeyMapSolution> header
            var parsed = XElement.Parse(solutionXml);
            parsed.SetAttributeValue("SolutionID", $"{{\"id\":\"{EscapeJson(solutionId)}\",\"type\":0}}");
            parsed.SetAttributeValue("SolutionName", presetName);
            var finalXml = FormatSolutionXml(parsed);

            var dataKey = $"keymap_data.{account}.{DefaultPackageName}.{modeId}.{solutionId}";
            UpsertOfficialCacheRow(conn, tx, dataKey, finalXml, null, null, null, null);

            solutionsObj[solutionId] = new JsonObject
            {
                ["inputType"] = 1,
                ["level"] = 0,
                ["solutionId"] = solutionId,
                ["solutionName"] = presetName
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
                if (updateCmd.ExecuteNonQuery() == 0)
                    UpsertOfficialCacheRow(conn, tx, modeKey, updatedModeJson, null, updatedExtraJson, null, null);
            }

            UpsertOfficialCacheRow(conn, tx, $"lastmodeid.{account}.{DefaultPackageName}", modeId, null, null, null, null);
            UpsertOfficialCacheRow(conn, tx, $"recentlyused_mode.{DefaultPackageName}",
                $"{{\"{modeId}\":{nowSec}}}", null, null, null, null);

            tx.Commit();

            var actionWord = existingId is not null ? "Updated" : "Added";
            var activeWord = activateImmediately ? " (Active on next launch)" : "";
            return new KeymapOperationResult(
                true,
                $"{actionWord} \"{presetName}\" — {detailNote}{activeWord}!",
                solutionId);
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Keymap write failed: {ex.Message}");
        }
    }

    // ── PORTABLE KEYMAP PROFILE LIBRARY (.simplekeymap.json) ─────────────────────────────────

    public static List<KeymapLibraryEntry> ListLibraryEntries()
    {
        var list = new List<KeymapLibraryEntry>();
        if (!Directory.Exists(LibraryDirectory)) return list;

        foreach (var file in Directory.EnumerateFiles(LibraryDirectory, "*.simplekeymap.json")
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                var entry = ReadLibraryFile(file);
                if (entry is not null) list.Add(entry);
            }
            catch { }
        }

        return list;
    }

    public static KeymapLibraryEntry? ReadLibraryFile(string path)
    {
        var root = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?.AsObject();
        if (root is null) return null;
        var xml = root["betaSolutionXml"]?.GetValue<string>() ?? "";
        if (string.IsNullOrWhiteSpace(xml)) return null;

        return new KeymapLibraryEntry(
            root["id"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path),
            root["name"]?.GetValue<string>() ?? Path.GetFileNameWithoutExtension(path),
            root["mergeMode"]?.GetValue<string>() ?? "Hybrid",
            root["sourceSummary"]?.GetValue<string>() ?? "",
            root["controlCount"]?.GetValue<int>() ?? 0,
            root["createdUtc"]?.GetValue<string>() ?? "",
            xml,
            path);
    }

    public static KeymapOperationResult SaveProfileToLibrary(
        string name,
        string mergeModeName,
        string sourceSummary,
        int controlCount,
        string betaSolutionXml)
    {
        try
        {
            Directory.CreateDirectory(LibraryDirectory);
            var safeFileName = SanitizeFileName(name);
            var filePath = Path.Combine(LibraryDirectory, safeFileName + ".simplekeymap.json");
            var obj = new JsonObject
            {
                ["schemaVersion"] = 1,
                ["id"] = safeFileName,
                ["name"] = name,
                ["mergeMode"] = mergeModeName,
                ["sourceSummary"] = sourceSummary,
                ["controlCount"] = controlCount,
                ["createdUtc"] = DateTime.UtcNow.ToString("O"),
                ["betaSolutionXml"] = betaSolutionXml
            };
            File.WriteAllText(filePath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
            return new KeymapOperationResult(true, $"Saved \"{name}\" to Simple Keymap Library.");
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Could not save to library: {ex.Message}");
        }
    }

    public static KeymapOperationResult ImportExternalLibraryFile(string sourcePath)
    {
        try
        {
            var entry = ReadLibraryFile(sourcePath);
            if (entry is null)
                return new KeymapOperationResult(false, "Selected file is not a valid .simplekeymap.json library profile.");

            return SaveProfileToLibrary(
                entry.Name,
                entry.MergeModeName,
                entry.SourceSummary,
                entry.ControlCount,
                entry.BetaSolutionXml);
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Import failed: {ex.Message}");
        }
    }

    public static KeymapOperationResult DeleteLibraryEntry(KeymapLibraryEntry entry)
    {
        try
        {
            if (File.Exists(entry.FilePath)) File.Delete(entry.FilePath);
            return new KeymapOperationResult(true, $"Removed \"{entry.Name}\" from Library.");
        }
        catch (Exception ex)
        {
            return new KeymapOperationResult(false, $"Delete failed: {ex.Message}");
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

    public static string GetMergeModeLabel(KeymapMergeMode mode) => mode switch
    {
        KeymapMergeMode.HybridOldCombatBetaVehicles => "Hybrid (Old Combat + Beta Vehicles)",
        KeymapMergeMode.PureOldExact => "Old GameLoop Only (1:1)",
        KeymapMergeMode.BetaBaseOldOverride => "Beta Base + Old Combat Override",
        _ => "Hybrid"
    };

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

    private static void ReadBetaPresetsAndTemplates(
        string packageName,
        out string account,
        out string modeId,
        List<BetaKeymapPresetInfo> presets,
        List<BetaKeymapTemplateInfo> templates)
    {
        using var conn = OpenBetaDb(readOnly: true);
        FindActiveModeRow(conn, null, packageName, out account, out modeId, out _, out var value0, out _);

        // 1. Official Beta templates (offcial_keymap_data2.com.tencent.ig.*) — best clean source for Beta Vehicles!
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT key, value0 FROM key_map_configs_cache_official " +
                "WHERE key LIKE $pattern ORDER BY length(value0) DESC";
            cmd.Parameters.AddWithValue("$pattern", $"offcial_keymap_data2.{packageName}.%");
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var xml = reader.IsDBNull(1) ? "" : reader.GetString(1);
                if (string.IsNullOrWhiteSpace(xml)) continue;

                var ctrls = ParseControlElements(xml);
                if (ctrls.Count == 0) continue;

                // Extract template numeric ID (e.g. 80534 = Smart 1080P, 80533 = Smart 720P)
                var parts = key.Split('.');
                var tid = parts.Length >= 6 ? parts[5] : key;
                var friendly = tid == "80534" ? "Beta Official 1080P (#80534)"
                             : tid == "80533" ? "Beta Official 720P (#80533)"
                             : $"Beta Official (#{tid})";

                templates.Add(new BetaKeymapTemplateInfo(
                    key,
                    $"{friendly} · {ctrls.Count} controls",
                    IsOfficialTemplate: true,
                    ctrls.Count,
                    xml));
            }
        }

        // 2. Installed user Beta presets
        if (string.IsNullOrWhiteSpace(value0)) return;

        var modeObj = JsonNode.Parse(value0)?.AsObject();
        var lastSolId = modeObj?["lastSolutionId"]?.GetValue<string>() ?? string.Empty;
        var solutions = modeObj?["solutions"]?.AsObject();
        if (solutions is null) return;

        foreach (var kv in solutions)
        {
            var solId = kv.Key;
            var solName = kv.Value?["solutionName"]?.GetValue<string>() ?? solId;
            var dataKey = $"keymap_data.{account}.{packageName}.{modeId}.{solId}";
            int ctrlCount = 0;
            string xml = "";

            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT value0 FROM key_map_configs_cache_official WHERE key = $k LIMIT 1";
                cmd.Parameters.AddWithValue("$k", dataKey);
                if (cmd.ExecuteScalar() is string s && !string.IsNullOrWhiteSpace(s))
                {
                    xml = s;
                    try { ctrlCount = ParseControlElements(s).Count; } catch { }
                }
            }

            presets.Add(new BetaKeymapPresetInfo(
                solId,
                solName,
                string.Equals(solId, lastSolId, StringComparison.Ordinal),
                ctrlCount));

            if (!string.IsNullOrWhiteSpace(xml) && ctrlCount > 0)
            {
                templates.Add(new BetaKeymapTemplateInfo(
                    dataKey,
                    $"My Beta Preset: {solName} · {ctrlCount} controls",
                    IsOfficialTemplate: false,
                    ctrlCount,
                    xml));
            }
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

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(invalid.Contains(ch) ? '_' : ch);
        var clean = sb.ToString().Trim();
        return string.IsNullOrEmpty(clean) ? "Hybrid_Keymap" : clean;
    }

    // ── LIVE KEYMAP VISUAL INSPECTOR, PIN EXTRACTOR & SAFE PENDING EDIT QUEUE ────────────────

    public static bool TryReadActiveBetaKeymapXml(out string presetName, out string xml, out string error)
    {
        presetName = "Active Beta Keymap";
        xml = string.Empty;
        error = string.Empty;

        if (!File.Exists(BetaConfigsDbPath))
        {
            error = "GameLoop Beta Configs.db not found.";
            return false;
        }

        try
        {
            // If user already has a pending unsaved edit waiting for GameLoop to close, show that live!
            if (File.Exists(PendingKeymapEditPath))
            {
                try
                {
                    var pObj = JsonNode.Parse(File.ReadAllText(PendingKeymapEditPath, Encoding.UTF8))?.AsObject();
                    var pXml = pObj?["xml"]?.GetValue<string>();
                    var pName = pObj?["presetName"]?.GetValue<string>();
                    if (!string.IsNullOrWhiteSpace(pXml))
                    {
                        presetName = (pName ?? "Pending Keymap") + " (Pending Save)";
                        xml = pXml;
                        return true;
                    }
                }
                catch { }
            }

            using var conn = OpenBetaDb(readOnly: true);
            FindActiveModeRow(conn, null, DefaultPackageName, out var account, out var modeId, out _, out var value0, out _);

            if (!string.IsNullOrWhiteSpace(value0))
            {
                var modeObj = JsonNode.Parse(value0)?.AsObject();
                var lastSolId = modeObj?["lastSolutionId"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(lastSolId))
                {
                    presetName = modeObj?["solutions"]?[lastSolId]?["solutionName"]?.GetValue<string>() ?? "Active Beta Preset";
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT value0 FROM key_map_configs_cache_official WHERE key = $k LIMIT 1";
                    cmd.Parameters.AddWithValue("$k", $"keymap_data.{account}.{DefaultPackageName}.{modeId}.{lastSolId}");
                    if (cmd.ExecuteScalar() is string s && !string.IsNullOrWhiteSpace(s))
                    {
                        xml = s;
                        return true;
                    }
                }
            }

            // Fallback to official 1080P template (#80534)
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText =
                    "SELECT value0 FROM key_map_configs_cache_official " +
                    "WHERE key LIKE 'offcial_keymap_data2.com.tencent.ig.%' ORDER BY length(value0) DESC LIMIT 1";
                if (cmd.ExecuteScalar() is string s && !string.IsNullOrWhiteSpace(s))
                {
                    presetName = "Beta Official 1080P";
                    xml = s;
                    return true;
                }
            }

            error = "No active PUBG keymap found inside GameLoop Beta Configs.db.";
            return false;
        }
        catch (Exception ex)
        {
            error = $"Could not read active keymap: {ex.Message}";
            return false;
        }
    }

    public static List<KeymapVisualPin> ExtractVisualPins(string rawXml)
    {
        var pins = new List<KeymapVisualPin>();
        var controls = ParseControlElements(rawXml);

        for (int ci = 0; ci < controls.Count; ci++)
        {
            var el = controls[ci];
            var tag = el.Name.LocalName;
            var itemName = (string?)el.Attribute("ItemName") ?? "";
            var desc = (string?)el.Attribute("Description") ?? "";
            var ascii = (string?)el.Attribute("AsciiCode") ?? "";
            var type = (string?)el.Attribute("Type") ?? "";
            double sx = 0, sy = 0;
            bool hasSelfXY = TryParseCoord(el, "Point_X", out sx) && TryParseCoord(el, "Point_Y", out sy);

            // 1. Type="Drive" → expose ALL 4 hidden <DriveKey> W/A/S/D buttons!
            if (tag == "KeyMappingEx" && type.Equals("Drive", StringComparison.OrdinalIgnoreCase))
            {
                var driveKeys = el.Elements("DriveKey").ToList();
                for (int di = 0; di < driveKeys.Count; di++)
                {
                    var dk = driveKeys[di];
                    if (!TryParseCoord(dk, "Point_X", out var dx) || !TryParseCoord(dk, "Point_Y", out var dy)) continue;
                    var dkAscii = (string?)dk.Attribute("AsciiCode") ?? "";
                    var (badge, label) = dkAscii switch
                    {
                        "87" => ("W", "Car Gas / Up"),
                        "83" => ("S", "Car Brake / Down"),
                        "65" => ("A", "Car Steer Left"),
                        "68" => ("D", "Car Steer Right"),
                        _ => (FriendlyKeyBadge(dkAscii, "Drive"), "Drive Key")
                    };
                    pins.Add(new KeymapVisualPin
                    {
                        Id = $"drive_{ci}_{di}",
                        KeyBadge = badge,
                        ActionName = label,
                        Category = KeymapPinCategory.Vehicle,
                        IsHiddenInGameLoop = true,
                        TargetKind = KeymapPinTargetKind.DriveKey,
                        ControlIndex = ci,
                        SubIndices = [di],
                        X = dx,
                        Y = dy
                    });
                }
                continue;
            }

            // 2. Type="CrossKey" (WASD) → on-foot joystick circle + hidden Vehicle Joystick switches if present!
            if (tag == "KeyMappingEx" && type.Equals("CrossKey", StringComparison.OrdinalIgnoreCase))
            {
                double radius = double.TryParse((string?)el.Attribute("Offset"), NumberStyles.Float, CultureInfo.InvariantCulture, out var off)
                    ? Math.Clamp(off, 0.04, 0.16)
                    : 0.075;
                if (hasSelfXY)
                {
                    pins.Add(new KeymapVisualPin
                    {
                        Id = $"wasd_{ci}",
                        KeyBadge = "WASD",
                        ActionName = "Move / Horse Joystick",
                        Category = KeymapPinCategory.Combat,
                        IsHiddenInGameLoop = false,
                        TargetKind = KeymapPinTargetKind.ControlSelf,
                        ControlIndex = ci,
                        SubIndices = [],
                        X = sx,
                        Y = sy,
                        RadiusNormalized = radius
                    });
                }

                // Expose hidden Vehicle-Joystick SwitchOperation targets (if separate from on-foot WASD)
                ExtractGroupedSwitchPins(pins, el, ci, "WASD", radius, sx, sy, vehicleOnly: true);
                continue;
            }

            // 3. Other KeyMappingEx controls (LClick, RClick, KeyMove, Wheel*, MultiPoint, FoldClick2)
            if (tag == "KeyMappingEx")
            {
                var (badge, action, cat, hidden) = DescribeExtendedControl(type, itemName, desc, ascii);
                if (hasSelfXY)
                {
                    pins.Add(new KeymapVisualPin
                    {
                        Id = $"ex_{ci}",
                        KeyBadge = badge,
                        ActionName = action,
                        Category = cat,
                        IsHiddenInGameLoop = hidden,
                        TargetKind = KeymapPinTargetKind.ControlSelf,
                        ControlIndex = ci,
                        SubIndices = [],
                        X = sx,
                        Y = sy
                    });
                }

                if (type.Equals("LClick", StringComparison.OrdinalIgnoreCase))
                    ExtractGroupedSwitchPins(pins, el, ci, "LMB", 0, sx, sy, vehicleOnly: true);
                continue;
            }

            // 4. Standard <KeyMapping> controls (Combat key + hidden Vehicle / Swim SwitchOperations!)
            if (tag == "KeyMapping")
            {
                var keyBadge = FriendlyKeyBadge(ascii, itemName);
                var (action, cat) = DescribeSimpleControl(ascii, itemName, desc);

                // Shift (16) is primarily Vehicle Boost/Nitro in Beta
                if (ascii == "16")
                {
                    ExtractGroupedSwitchPins(pins, el, ci, "Shift", 0, -1, -1, vehicleOnly: true);
                    continue;
                }

                if (hasSelfXY)
                {
                    pins.Add(new KeymapVisualPin
                    {
                        Id = $"km_{ci}",
                        KeyBadge = keyBadge,
                        ActionName = action,
                        Category = cat,
                        IsHiddenInGameLoop = false,
                        TargetKind = KeymapPinTargetKind.ControlSelf,
                        ControlIndex = ci,
                        SubIndices = [],
                        X = sx,
                        Y = sy
                    });
                }

                // Expose hidden Vehicle / Swim SwitchOperation coordinates on shared keys (Space, C, Q, E, RMB, F/T)
                ExtractGroupedSwitchPins(pins, el, ci, keyBadge, 0, sx, sy, vehicleOnly: true);
            }
        }

        return pins;
    }

    private static void ExtractGroupedSwitchPins(
        List<KeymapVisualPin> pins,
        XElement controlEl,
        int controlIndex,
        string keyBadge,
        double radius,
        double parentX,
        double parentY,
        bool vehicleOnly)
    {
        var ops = controlEl.Elements("SwitchOperation").ToList();
        var groups = new List<(string Label, KeymapPinCategory Cat, double X, double Y, List<int> Indices)>();

        for (int oi = 0; oi < ops.Count; oi++)
        {
            var op = ops[oi];
            bool isVeh = IsVehicleSwitchOperation(op);
            if (vehicleOnly && !isVeh) continue;
            if (!TryParseCoord(op, "Point_X", out var ox) || !TryParseCoord(op, "Point_Y", out var oy)) continue;

            // Skip if sitting right on top of parent's own button (unless it's a Vehicle Joystick on WASD)
            if (parentX >= 0 && Math.Abs(ox - parentX) < 0.015 && Math.Abs(oy - parentY) < 0.015 && keyBadge != "WASD")
                continue;

            var enable = (string?)op.Attribute("EnableSwitch") ?? "";
            var desc = (string?)op.Attribute("Description") ?? "";
            var (label, cat) = DescribeSwitchOperation(enable, desc, keyBadge);

            // Group duplicate/paired Press switches sharing nearly identical (X, Y)
            int matchIdx = groups.FindIndex(g => Math.Abs(g.X - ox) < 0.018 && Math.Abs(g.Y - oy) < 0.018);
            if (matchIdx >= 0)
            {
                groups[matchIdx].Indices.Add(oi);
            }
            else
            {
                groups.Add((label, cat, ox, oy, [oi]));
            }
        }

        for (int gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            pins.Add(new KeymapVisualPin
            {
                Id = $"sw_{controlIndex}_{gi}",
                KeyBadge = keyBadge,
                ActionName = g.Label,
                Category = g.Cat,
                IsHiddenInGameLoop = true,
                TargetKind = KeymapPinTargetKind.SwitchOperations,
                ControlIndex = controlIndex,
                SubIndices = g.Indices.ToArray(),
                X = g.X,
                Y = g.Y,
                RadiusNormalized = radius
            });
        }
    }

    public static string ApplyVisualPinEditsToXml(string rawXml, IReadOnlyList<KeymapVisualPin> pins)
    {
        var trimmed = rawXml.Trim();
        XElement root = trimmed.StartsWith("<KeyMapSolution", StringComparison.OrdinalIgnoreCase)
            ? XElement.Parse(trimmed)
            : new XElement("KeyMapSolution",
                new XAttribute("SolutionID", "{\"id\":\"0\",\"type\":0}"),
                new XAttribute("SolutionName", "Edited Keymap"),
                new XAttribute("InputType", "1"),
                new XAttribute("SilentUpdate", "0"),
                ParseControlElements(trimmed));

        var controls = root.Elements().Where(e => e.Name.LocalName is "KeyMapping" or "KeyMappingEx").ToList();
        var elementsToRemove = new List<XElement>();

        // 1. Apply moves, key rebinds, and deletions on existing controls
        foreach (var pin in pins.Where(p => !p.IsNew && (p.IsModified || p.IsDeleted || p.ReboundAsciiCode.HasValue)))
        {
            if (pin.ControlIndex < 0 || pin.ControlIndex >= controls.Count) continue;
            var el = controls[pin.ControlIndex];
            var xStr = Math.Clamp(pin.X, 0.005, 0.995).ToString("F6", CultureInfo.InvariantCulture);
            var yStr = Math.Clamp(pin.Y, 0.005, 0.995).ToString("F6", CultureInfo.InvariantCulture);

            if (pin.TargetKind == KeymapPinTargetKind.ControlSelf)
            {
                if (pin.IsDeleted)
                {
                    elementsToRemove.Add(el);
                    continue;
                }
                el.SetAttributeValue("Point_X", xStr);
                el.SetAttributeValue("Point_Y", yStr);
                if (pin.ReboundAsciiCode is int newAscii)
                {
                    el.SetAttributeValue("AsciiCode", newAscii.ToString(CultureInfo.InvariantCulture));
                    el.SetAttributeValue("ItemName", pin.KeyBadge);
                }
                foreach (var sw in el.Elements("SwitchOperation"))
                {
                    var d = (string?)sw.Attribute("Description") ?? "";
                    if (d.Contains("Old On-Foot", StringComparison.OrdinalIgnoreCase) ||
                        (el.Attribute("Type")?.Value == "CrossKey" && (string?)sw.Attribute("EnableSwitch") == "SetUp"))
                    {
                        sw.SetAttributeValue("Point_X", xStr);
                        sw.SetAttributeValue("Point_Y", yStr);
                    }
                }
            }
            else if (pin.TargetKind == KeymapPinTargetKind.DriveKey)
            {
                var dks = el.Elements("DriveKey").ToList();
                foreach (var idx in pin.SubIndices)
                {
                    if (idx >= 0 && idx < dks.Count)
                    {
                        if (pin.IsDeleted)
                        {
                            elementsToRemove.Add(dks[idx]);
                            continue;
                        }
                        dks[idx].SetAttributeValue("Point_X", xStr);
                        dks[idx].SetAttributeValue("Point_Y", yStr);
                        if (pin.ReboundAsciiCode is int newAscii)
                            dks[idx].SetAttributeValue("AsciiCode", newAscii.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            else if (pin.TargetKind == KeymapPinTargetKind.SwitchOperations)
            {
                var sws = el.Elements("SwitchOperation").ToList();
                foreach (var idx in pin.SubIndices)
                {
                    if (idx >= 0 && idx < sws.Count)
                    {
                        if (pin.IsDeleted)
                        {
                            elementsToRemove.Add(sws[idx]);
                            continue;
                        }
                        sws[idx].SetAttributeValue("Point_X", xStr);
                        sws[idx].SetAttributeValue("Point_Y", yStr);
                    }
                }
            }
        }

        foreach (var rem in elementsToRemove)
            rem.Remove();

        // 2. Append any newly added Click Keys or Hidden Vehicle DriveKeys
        int nextPreviewId = 71000001 + controls.Count + 10;
        var driveControl = root.Elements("KeyMappingEx")
            .FirstOrDefault(e => string.Equals((string?)e.Attribute("Type"), "Drive", StringComparison.OrdinalIgnoreCase));

        foreach (var pin in pins.Where(p => p.IsNew && !p.IsDeleted))
        {
            var xStr = Math.Clamp(pin.X, 0.005, 0.995).ToString("F6", CultureInfo.InvariantCulture);
            var yStr = Math.Clamp(pin.Y, 0.005, 0.995).ToString("F6", CultureInfo.InvariantCulture);
            int ascii = pin.ReboundAsciiCode ?? 75; // default 'K'

            if (pin.TargetKind == KeymapPinTargetKind.DriveKey && driveControl is not null)
            {
                driveControl.AddFirst(new XElement("DriveKey",
                    new XAttribute("AsciiCode", ascii.ToString(CultureInfo.InvariantCulture)),
                    new XAttribute("Point_X", xStr),
                    new XAttribute("Point_Y", yStr)));
            }
            else
            {
                var newKey = new XElement("KeyMapping",
                    new XAttribute("ItemName", pin.KeyBadge),
                    new XAttribute("Point_X", xStr),
                    new XAttribute("Point_Y", yStr),
                    new XAttribute("Description", pin.ActionName),
                    new XAttribute("AsciiCode", ascii.ToString(CultureInfo.InvariantCulture)));
                NormalizeBetaControlElement(newKey, nextPreviewId++);
                root.Add(newKey);
            }
        }

        return FormatSolutionXml(root);
    }

    public static KeymapOperationResult SaveOrQueueEditedKeymap(string presetName, string editedXml, int controlCount)
    {
        var cleanName = presetName.Replace(" (Pending Save)", "", StringComparison.OrdinalIgnoreCase).Trim();
        if (string.IsNullOrEmpty(cleanName)) cleanName = "Live Edited Keymap";

        SaveProfileToLibrary(cleanName, "Live Visual Edit", "Dragged on live PUBG overlay", controlCount, editedXml);

        if (GameLoopSettingsBridge.IsGameLoopRunning(out _))
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PendingKeymapEditPath)!);
                var payload = new JsonObject
                {
                    ["presetName"] = cleanName,
                    ["controlCount"] = controlCount,
                    ["xml"] = editedXml,
                    ["savedUtc"] = DateTime.UtcNow.ToString("O")
                };
                File.WriteAllText(PendingKeymapEditPath, payload.ToJsonString(), Encoding.UTF8);
                return new KeymapOperationResult(
                    true,
                    $"Saved \"{cleanName}\" — will auto-apply to Beta Configs.db the instant GameLoop closes!");
            }
            catch (Exception ex)
            {
                return new KeymapOperationResult(false, $"Could not queue keymap edit: {ex.Message}");
            }
        }

        var res = WriteSolutionXmlToBeta(cleanName, editedXml, controlCount, "Live Visual Edit", activateImmediately: true);
        if (res.Success && File.Exists(PendingKeymapEditPath))
            try { File.Delete(PendingKeymapEditPath); } catch { }
        return res;
    }

    public static KeymapOperationResult? TryFlushPendingKeymapEdit()
    {
        if (!File.Exists(PendingKeymapEditPath)) return null;
        if (GameLoopSettingsBridge.IsGameLoopRunning(out _)) return null;

        try
        {
            var obj = JsonNode.Parse(File.ReadAllText(PendingKeymapEditPath, Encoding.UTF8))?.AsObject();
            var name = obj?["presetName"]?.GetValue<string>() ?? "Live Edited Keymap";
            var xml = obj?["xml"]?.GetValue<string>() ?? "";
            var count = obj?["controlCount"]?.GetValue<int>() ?? 0;
            if (string.IsNullOrWhiteSpace(xml))
            {
                File.Delete(PendingKeymapEditPath);
                return null;
            }

            var res = WriteSolutionXmlToBeta(name, xml, count, "Live Visual Edit", activateImmediately: true);
            if (res.Success)
                try { File.Delete(PendingKeymapEditPath); } catch { }
            return res;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseCoord(XElement el, string attr, out double val)
    {
        val = 0;
        var s = (string?)el.Attribute(attr);
        return !string.IsNullOrEmpty(s) &&
               double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out val) &&
               val >= 0.0 && val <= 1.0;
    }

    private static string FriendlyKeyBadge(string ascii, string itemName) => ascii switch
    {
        "-2" => "RMB",
        "5" => "M4",
        "6" => "M5",
        "9" => "Tab",
        "16" => "Shift",
        "17" => "Ctrl",
        "18" => "Alt",
        "27" => "Esc",
        "32" => "Space",
        "192" => "~",
        "187" => "=",
        "189" => "-",
        "113" => "F2",
        "114" => "F3",
        "115" => "F4",
        _ when int.TryParse(ascii, out var c) && ((c >= 48 && c <= 57) || (c >= 65 && c <= 90)) => ((char)c).ToString(),
        _ => string.IsNullOrWhiteSpace(itemName) ? "Key" : (itemName.Length > 6 ? itemName[..6] : itemName)
    };

    private static (string Action, KeymapPinCategory Cat) DescribeSimpleControl(string ascii, string itemName, string desc) => ascii switch
    {
        "-2" => ("Aim / Scope", KeymapPinCategory.Combat),
        "5" => ("Mouse Side 4", KeymapPinCategory.Combat),
        "6" => ("Mouse Side 5", KeymapPinCategory.Combat),
        "9" => ("Backpack", KeymapPinCategory.Combat),
        "27" => ("Settings / Close", KeymapPinCategory.Utility),
        "32" => ("Jump / Climb", KeymapPinCategory.Combat),
        "67" => ("Crouch", KeymapPinCategory.Combat),
        "69" => ("Peek Right", KeymapPinCategory.Combat),
        "81" => ("Peek Left", KeymapPinCategory.Combat),
        "82" => ("Reload", KeymapPinCategory.Combat),
        "90" => ("Prone", KeymapPinCategory.Combat),
        "86" => ("FPP / TPP", KeymapPinCategory.Combat),
        "77" => ("Open Map", KeymapPinCategory.Utility),
        "187" => ("Auto-Run", KeymapPinCategory.Utility),
        "115" => ("Emotes", KeymapPinCategory.Utility),
        "49" => ("Weapon 1", KeymapPinCategory.Combat),
        "50" => ("Weapon 2", KeymapPinCategory.Combat),
        "51" => ("Weapon 3 / Melee", KeymapPinCategory.Combat),
        _ when desc.Contains("Scene:", StringComparison.OrdinalIgnoreCase) => ("Smart Interact (Drive/Loot/Door)", KeymapPinCategory.Combat),
        _ when ascii is "70" or "71" or "72" or "84" or "66" => ($"Custom Key {FriendlyKeyBadge(ascii, itemName)}", KeymapPinCategory.Combat),
        _ => (string.IsNullOrWhiteSpace(itemName) ? "Tap Key" : itemName, KeymapPinCategory.Utility)
    };

    private static (string Badge, string Action, KeymapPinCategory Cat, bool Hidden) DescribeExtendedControl(
        string type, string itemName, string desc, string ascii) => type switch
    {
        "LClick" => ("LMB", "Open Fire", KeymapPinCategory.Combat, false),
        "RClick" => (FriendlyKeyBadge(ascii, "Aim"), "Mouse Camera Anchor", KeymapPinCategory.Combat, true),
        "KeyMove" => ("Alt", "Free Look Eye", KeymapPinCategory.Combat, true),
        "WheelSlip" => ("Wheel", "Scroll Loot List", KeymapPinCategory.Utility, true),
        "WheelClick" => ("MMB", "Scroll Weapon Swap", KeymapPinCategory.Utility, true),
        "WheelZoom" => ("Zoom", "Map Scroll Zoom", KeymapPinCategory.Utility, true),
        "WheelPointZoom" => ("8×", "8× Scope Scroll Zoom", KeymapPinCategory.Utility, true),
        "MultiPoint" => (FriendlyKeyBadge(ascii, itemName), "Quick Action Macro", KeymapPinCategory.Utility, true),
        "FoldClick2" => (FriendlyKeyBadge(ascii, itemName), "Grenade / Heal Slot", KeymapPinCategory.Combat, true),
        _ => (FriendlyKeyBadge(ascii, itemName), type, KeymapPinCategory.Utility, true)
    };

    private static (string Label, KeymapPinCategory Cat) DescribeSwitchOperation(string enable, string desc, string keyBadge)
    {
        if (ContainsSwitchToken(enable, "SwimUp") || ContainsSwitchToken(enable, "SwimmingUp"))
            return ("Swim Up", KeymapPinCategory.Utility);
        if (ContainsSwitchToken(enable, "SwimDown") || ContainsSwitchToken(enable, "SwimmingDown"))
            return ("Dive / Swim Down", KeymapPinCategory.Utility);
        if (ContainsSwitchToken(enable, "DriveSpeed") || ContainsSwitchToken(enable, "DriveSpeedPress"))
            return (keyBadge == "WASD" ? "Vehicle Joystick (WASD)" : "Car Nitro / Boost", KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "Bicycle") || ContainsSwitchToken(enable, "Bicycle1"))
            return (keyBadge switch { "Shift" => "Bike Sprint", "Space" => "Bike Jump/Brake", "Q" => "Bike Tilt L", "E" => "Bike Tilt R", _ => "Bicycle Action" }, KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "Moto") || ContainsSwitchToken(enable, "Moto2"))
            return (keyBadge switch { "Q" => "Moto Tilt Back", "E" => "Moto Tilt Forward", "C" => "Moto Seat Switch", _ => "Moto Control" }, KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "Whistle") || ContainsSwitchToken(enable, "Whistle1"))
            return (keyBadge switch { "Space" => "Car Handbrake", "Shift" => "Car Boost", "LMB" => "Car Horn", "WASD" => "Vehicle Joystick (WASD)", _ => "Vehicle Horn" }, KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "GetOutCar"))
            return (keyBadge switch { "C" => "Switch Car Seat", "WASD" => "Vehicle Joystick (WASD)", _ => "Exit Vehicle" }, KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "Fly1"))
            return ("Glider / Fly", KeymapPinCategory.Vehicle);
        if (ContainsSwitchToken(enable, "OutCarShoot") || ContainsSwitchToken(enable, "OutCarShoot2"))
            return ("Lean Out & Shoot", KeymapPinCategory.Vehicle);
        return (string.IsNullOrWhiteSpace(desc) ? enable : desc, KeymapPinCategory.Vehicle);
    }

    // =========================================================================
    // DEDICATED OLD GAMELOOP & NEW (BETA) GAMELOOP KEYMAP BACKUP / RESTORE
    // =========================================================================

    public static string OldKeymapBackupDir => Path.Combine(BackupDirectory, "OldGameLoop");
    public static string NewKeymapBackupDir => Path.Combine(BackupDirectory, "NewGameLoop");

    public static (bool Success, string Message) BackupOldGameLoopKeymap(string? customOldXmlPath = null)
    {
        try
        {
            var src = string.IsNullOrWhiteSpace(customOldXmlPath) ? DefaultOldKeymapPath : customOldXmlPath;
            if (!File.Exists(src))
                return (false, $"Old GameLoop keymap not found at {src}.");

            Directory.CreateDirectory(OldKeymapBackupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var dest = Path.Combine(OldKeymapBackupDir, $"TVM_100_{stamp}.xml");
            File.Copy(src, dest, overwrite: true);
            File.Copy(src, Path.Combine(OldKeymapBackupDir, "LATEST_TVM_100.xml"), overwrite: true);
            return (true, $"Old GameLoop keymap backed up ({Path.GetFileName(dest)}).");
        }
        catch (Exception ex)
        {
            return (false, $"Old GameLoop keymap backup failed: {ex.Message}");
        }
    }

    public static (bool Success, string Message) RestoreOldGameLoopKeymap(string? customOldXmlPath = null)
    {
        try
        {
            var latest = Path.Combine(OldKeymapBackupDir, "LATEST_TVM_100.xml");
            if (!File.Exists(latest))
                return (false, "No Old GameLoop keymap backup found yet. Click Backup Old Keymap first.");

            var dest = string.IsNullOrWhiteSpace(customOldXmlPath) ? DefaultOldKeymapPath : customOldXmlPath;
            var dir = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(latest, dest, overwrite: true);
            return (true, "Old GameLoop keymap (TVM_100.xml) restored from latest backup.");
        }
        catch (Exception ex)
        {
            return (false, $"Restore failed: {ex.Message}");
        }
    }

    public static (bool Success, string Message) BackupNewGameLoopKeymap()
    {
        try
        {
            if (!File.Exists(BetaConfigsDbPath))
                return (false, $"New (Beta) GameLoop keymap DB not found at {BetaConfigsDbPath}.");

            Directory.CreateDirectory(NewKeymapBackupDir);
            var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
            var dest = Path.Combine(NewKeymapBackupDir, $"Configs_{stamp}.db");

            // Use SQLite online backup API so WAL transactions are flushed cleanly into a single self-contained .db file
            using (var srcConn = new SqliteConnection($"Data Source={BetaConfigsDbPath};Mode=ReadOnly;"))
            using (var dstConn = new SqliteConnection($"Data Source={dest};Mode=ReadWriteCreate;"))
            {
                srcConn.Open();
                dstConn.Open();
                srcConn.BackupDatabase(dstConn);
            }

            File.Copy(dest, Path.Combine(NewKeymapBackupDir, "LATEST_Configs.db"), overwrite: true);
            return (true, $"New (Beta) GameLoop keymap backed up ({Path.GetFileName(dest)}).");
        }
        catch (Exception ex)
        {
            return (false, $"New GameLoop keymap backup failed: {ex.Message}");
        }
    }

    public static (bool Success, string Message) RestoreNewGameLoopKeymap()
    {
        try
        {
            if (GameLoopSettingsBridge.IsGameLoopRunning(out _))
                return (false, "Close GameLoop Beta first before restoring New GameLoop keymap.");

            var latest = Path.Combine(NewKeymapBackupDir, "LATEST_Configs.db");
            if (!File.Exists(latest))
                return (false, "No New (Beta) GameLoop keymap backup found yet. Click Backup New Keymap first.");

            var dir = Path.GetDirectoryName(BetaConfigsDbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // Clear stale WAL/SHM sidecars before replacing Configs.db
            try { File.Delete(BetaConfigsDbPath + "-wal"); } catch { }
            try { File.Delete(BetaConfigsDbPath + "-shm"); } catch { }

            File.Copy(latest, BetaConfigsDbPath, overwrite: true);
            return (true, "New (Beta) GameLoop keymap (Configs.db) restored from latest backup.");
        }
        catch (Exception ex)
        {
            return (false, $"Restore failed: {ex.Message}");
        }
    }

    public static (int OldCount, string OldLatest, int NewCount, string NewLatest) GetKeymapBackupSummary()
    {
        int oldCount = 0;
        string oldLatest = "No backup yet";
        if (Directory.Exists(OldKeymapBackupDir))
        {
            var files = Directory.GetFiles(OldKeymapBackupDir, "TVM_100_*.xml").OrderByDescending(File.GetLastWriteTime).ToArray();
            oldCount = files.Length;
            if (files.Length > 0)
                oldLatest = $"Last: {File.GetLastWriteTime(files[0]):MMM dd, HH:mm} ({oldCount} saved)";
        }

        int newCount = 0;
        string newLatest = "No backup yet";
        if (Directory.Exists(NewKeymapBackupDir))
        {
            var files = Directory.GetFiles(NewKeymapBackupDir, "Configs_*.db").OrderByDescending(File.GetLastWriteTime).ToArray();
            newCount = files.Length;
            if (files.Length > 0)
                newLatest = $"Last: {File.GetLastWriteTime(files[0]):MMM dd, HH:mm} ({newCount} saved)";
        }

        return (oldCount, oldLatest, newCount, newLatest);
    }
}

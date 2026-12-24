using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using PrintSync.Services.Capture;
using PrintSync.Services.Localization;

namespace PrintSync.Services.GreenshotImport;

/// <summary>
/// Minimal clean-room INI reader for Greenshot's user configuration file. Sections and keys are
/// case-insensitive; values keep leading spaces after '=' (e.g. TitleFixMatcher values like " - Google Chrome.*").
/// </summary>
public static class IniReader
{
    public static Dictionary<string, Dictionary<string, string>> Parse(string? text)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return result;
        text = text.TrimStart('﻿');

        string currentSection = "";
        result[currentSection] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (string rawLine in text.Split('\n'))
        {
            string line = rawLine.TrimEnd('\r').Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                if (!result.TryGetValue(currentSection, out Dictionary<string, string>? dict))
                {
                    dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    result[currentSection] = dict;
                }
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;
            string key = line[..eq].Trim();
            // Preserve leading spaces of the value (Greenshot writes key=value verbatim, e.g. matcher=" - Google Chrome.*").
            string value = rawLine.TrimEnd('\r')[(rawLine.TrimEnd('\r').IndexOf('=') + 1)..].TrimEnd();
            result[currentSection][key] = value;
        }
        return result;
    }

    public static bool TryGet(Dictionary<string, Dictionary<string, string>> ini, string section, string key, out string value)
    {
        value = "";
        if (ini.TryGetValue(section, out Dictionary<string, string>? dict) && dict.TryGetValue(key, out string? v))
        {
            value = v;
            return true;
        }
        return false;
    }
}

/// <summary>
/// Opt-in importer preview for Greenshot.ini (reads the user's own settings data only; no code or assets copied).
/// Nothing is applied to AppSettings until the user explicitly confirms in the preview dialog.
/// </summary>
public sealed class GreenshotImportPreview
{
    public string SourcePath { get; init; } = "";

    public string PostCaptureMode { get; set; } = AppSettings.PostModePreview;
    public List<string> AutoPostDestinations { get; set; } = [];
    public string OutputDirectory { get; set; } = "";
    public string FilenameTemplate { get; set; } = global::PrintSync.Services.FilenameTemplate.DefaultTemplate;
    public string OutputFileIfExists { get; set; } = AppSettings.FilePolicyAutoRename;
    public bool CopyPathToClipboardOnSave { get; set; }
    public bool CaptureMousepointer { get; set; }
    public int DelayMilliseconds { get; set; }
    public int DelaySeconds { get; set; }
    public string ScreenCaptureMode { get; set; } = "auto";
    public int FixedMonitorIndex { get; set; }
    public string WindowCaptureMode { get; set; } = "auto";
    public bool WindowTransparentCorners { get; set; }
    public List<string> ClipboardFormats { get; set; } = ["PNG", "DIB"];
    public bool PlayCameraSound { get; set; }
    public string NotificationSoundPath { get; set; } = "";
    public bool ShowToastNotifications { get; set; } = true;
    public string TrayLeftClickAction { get; set; } = "show_main";
    public string TrayDoubleClickAction { get; set; } = "none";
    public int WindowMenuMaxTitleLength { get; set; } = 56;
    public string LastCapturedRegion { get; set; } = "";
    public bool CleanWindowTitles { get; set; } = true;
    public List<TitleFixRule> TitleFixRules { get; set; } = [];
    public string MailTo { get; set; } = "";
    public string MailCc { get; set; } = "";
    public string MailBcc { get; set; } = "";
    public string EmailSubjectPattern { get; set; } = "{title}";

    public string HotkeyRegion { get; set; } = "";
    public string HotkeyFullscreen { get; set; } = "";
    public string HotkeyWindow { get; set; } = "";
    public string HotkeyLastRegion { get; set; } = "";

    public bool HasIgnoredIeHotkey { get; set; }
    public string IgnoredIeHotkeyValue { get; set; } = "";
    public bool GreenshotRunning { get; set; }
    public List<string> ExternalCommandsFound { get; set; } = [];
    public List<string> Notes { get; set; } = [];

    public static string DefaultIniPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Greenshot", "Greenshot.ini");

    public static bool IsGreenshotRunning()
    {
        try
        {
            var procs = Process.GetProcessesByName("Greenshot");
            bool any = procs.Length > 0;
            foreach (var p in procs) p.Dispose();
            return any;
        }
        catch
        {
            return false;
        }
    }

    public static GreenshotImportPreview FromFile(string iniPath, AppSettings current)
    {
        string text = File.ReadAllText(iniPath);
        return Parse(text, current, iniPath);
    }

    public static GreenshotImportPreview Parse(string iniText, AppSettings current, string sourcePath = "")
    {
        var ini = IniReader.Parse(iniText);
        var loc = Localizer.Instance;

        var preview = new GreenshotImportPreview
        {
            SourcePath = sourcePath,
            PostCaptureMode = current.PostCaptureMode,
            AutoPostDestinations = current.AutoPostDestinations.ToList(),
            OutputDirectory = current.OutputDirectory,
            FilenameTemplate = current.FilenameTemplate,
            OutputFileIfExists = current.OutputFileIfExists,
            CopyPathToClipboardOnSave = current.CopyPathToClipboardOnSave,
            CaptureMousepointer = current.CaptureMousepointer,
            DelayMilliseconds = current.DelayMilliseconds,
            DelaySeconds = current.DelaySeconds,
            ScreenCaptureMode = current.ScreenCaptureMode,
            FixedMonitorIndex = current.FixedMonitorIndex,
            WindowCaptureMode = current.WindowCaptureMode,
            WindowTransparentCorners = current.WindowTransparentCorners,
            ClipboardFormats = current.ClipboardFormats.ToList(),
            PlayCameraSound = current.PlayCameraSound,
            NotificationSoundPath = current.NotificationSoundPath,
            ShowToastNotifications = current.ShowToastNotifications,
            TrayLeftClickAction = current.TrayLeftClickAction,
            TrayDoubleClickAction = current.TrayDoubleClickAction,
            WindowMenuMaxTitleLength = current.WindowMenuMaxTitleLength,
            LastCapturedRegion = current.LastCapturedRegion,
            CleanWindowTitles = current.CleanWindowTitles,
            TitleFixRules = current.TitleFixRules.Select(r => new TitleFixRule { Pattern = r.Pattern, Replacement = r.Replacement }).ToList(),
            HotkeyRegion = current.Hotkeys.Region,
            HotkeyFullscreen = current.Hotkeys.Fullscreen,
            HotkeyWindow = current.Hotkeys.Window,
            HotkeyLastRegion = current.Hotkeys.Additional.TryGetValue(HotkeySettings.ActionLastRegion, out string? lr) ? lr : "",
            GreenshotRunning = IsGreenshotRunning(),
            MailTo = current.MailTo,
            MailCc = current.MailCc,
            MailBcc = current.MailBcc,
            EmailSubjectPattern = current.EmailSubjectPattern
        };

        if (IniReader.TryGet(ini, "Core", "MailApiTo", out string mt)) preview.MailTo = mt.Trim();
        if (IniReader.TryGet(ini, "Core", "MailApiCC", out string mc)) preview.MailCc = mc.Trim();
        if (IniReader.TryGet(ini, "Core", "MailApiBCC", out string mb)) preview.MailBcc = mb.Trim();
        if (IniReader.TryGet(ini, "Office", "EmailSubjectPattern", out string esp) && !string.IsNullOrWhiteSpace(esp))
            preview.EmailSubjectPattern = global::PrintSync.Services.FilenameTemplate.ConvertLegacyTemplate(esp.Trim());

        // Destinations -> PostCaptureMode
        if (IniReader.TryGet(ini, "Core", "Destinations", out string destRaw))
        {
            string[] dests = destRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(d => d.ToLowerInvariant()).ToArray();
            if (dests.Contains("picker"))
            {
                preview.PostCaptureMode = AppSettings.PostModePicker;
            }
            else
            {
                var mapped = new List<string>();
                foreach (string d in dests)
                {
                    string? id = d switch
                    {
                        "editor" => "open_editor",
                        "filedefault" => "save_direct",
                        "filewithdialog" => "save_as",
                        "clipboard" => "copy_image",
                        _ => null
                    };
                    if (id is not null && !mapped.Contains(id)) mapped.Add(id);
                }
                preview.PostCaptureMode = mapped.Count > 0 ? AppSettings.PostModeAuto : AppSettings.PostModePreview;
                if (mapped.Count > 0) preview.AutoPostDestinations = mapped;
            }
        }

        if (IniReader.TryGet(ini, "Core", "OutputFilePath", out string outPath) &&
            !string.IsNullOrWhiteSpace(outPath) && outPath.Length < 240)
        {
            preview.OutputDirectory = outPath.Trim();
        }

        if (IniReader.TryGet(ini, "Core", "OutputFileFilenamePattern", out string pattern) &&
            !string.IsNullOrWhiteSpace(pattern))
        {
            preview.FilenameTemplate = global::PrintSync.Services.FilenameTemplate.ConvertLegacyTemplate(pattern.Trim());
        }

        if (IniReader.TryGet(ini, "Core", "OutputFileAllowOverwrite", out string ow))
            preview.OutputFileIfExists = ParseBool(ow, false) ? AppSettings.FilePolicyOverwrite : AppSettings.FilePolicyAsk;

        if (IniReader.TryGet(ini, "Core", "OutputFileCopyPathToClipboard", out string copyPath))
            preview.CopyPathToClipboardOnSave = ParseBool(copyPath, false);

        if (IniReader.TryGet(ini, "Core", "CaptureMousepointer", out string cmp))
            preview.CaptureMousepointer = ParseBool(cmp, false);

        if (IniReader.TryGet(ini, "Core", "CaptureDelay", out string delayStr) &&
            int.TryParse(delayStr.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int delayMs))
        {
            delayMs = Math.Clamp(delayMs, 0, 60000);
            preview.DelayMilliseconds = delayMs;
            preview.DelaySeconds = delayMs / 1000;
        }

        if (IniReader.TryGet(ini, "Core", "ScreenCaptureMode", out string scm))
        {
            preview.ScreenCaptureMode = AppSettings.NormalizeScreenCaptureMode(scm == "Fixed" ? "fixed" : "auto");
            if (preview.ScreenCaptureMode == "fixed" &&
                IniReader.TryGet(ini, "Core", "ScreenToCapture", out string stc) &&
                int.TryParse(stc.Trim(), out int screenNum))
            {
                preview.FixedMonitorIndex = Math.Max(0, screenNum - 1);
            }
        }

        if (IniReader.TryGet(ini, "Core", "WindowCaptureMode", out string wcm))
        {
            preview.WindowCaptureMode = wcm.Trim().ToLowerInvariant() switch
            {
                "screen" => "screen",
                "printwindow" => "printwindow",
                _ => "auto"
            };
        }

        if (IniReader.TryGet(ini, "Core", "WindowCaptureRemoveCorners", out string corners))
            preview.WindowTransparentCorners = ParseBool(corners, false);

        if (IniReader.TryGet(ini, "Core", "ClipboardFormats", out string cbFormats))
            preview.ClipboardFormats = AppSettings.NormalizeClipboardFormats(cbFormats.Split(',', StringSplitOptions.RemoveEmptyEntries));

        if (IniReader.TryGet(ini, "Core", "PlayCameraSound", out string camSound))
            preview.PlayCameraSound = ParseBool(camSound, false);

        if (IniReader.TryGet(ini, "Core", "ShowTrayNotification", out string trayNotif))
            preview.ShowToastNotifications = ParseBool(trayNotif, true);

        if (IniReader.TryGet(ini, "Core", "NotificationSound", out string soundPath))
            preview.NotificationSoundPath = soundPath.Trim() is "" ? "default" : soundPath.Trim();

        if (IniReader.TryGet(ini, "Core", "LeftClickAction", out string lca))
            preview.TrayLeftClickAction = MapTrayAction(lca, "show_main");

        if (IniReader.TryGet(ini, "Core", "DoubleClickAction", out string dca))
            preview.TrayDoubleClickAction = MapTrayAction(dca, "none");

        if (IniReader.TryGet(ini, "Core", "MaxMenuItemLength", out string mml) &&
            int.TryParse(mml.Trim(), out int mmlVal))
            preview.WindowMenuMaxTitleLength = Math.Clamp(mmlVal, 20, 200);

        if (IniReader.TryGet(ini, "Core", "LastCapturedRegion", out string lastReg) &&
            PixelRegionHelper.TryParse(lastReg.Trim(), out var lastRect))
        {
            preview.LastCapturedRegion = PixelRegionHelper.Format(lastRect.X, lastRect.Y, lastRect.Width, lastRect.Height);
        }

        // Title fix rules from ActiveTitleFixes + TitleFixMatcher.<Key> + TitleFixReplacer.<Key>
        if (IniReader.TryGet(ini, "Core", "ActiveTitleFixes", out string activeFixes))
        {
            var importedRules = new List<TitleFixRule>();
            foreach (string keyName in activeFixes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (IniReader.TryGet(ini, "Core", "TitleFixMatcher." + keyName, out string matchPattern) &&
                    !string.IsNullOrWhiteSpace(matchPattern))
                {
                    IniReader.TryGet(ini, "Core", "TitleFixReplacer." + keyName, out string replacement);
                    importedRules.Add(new TitleFixRule { Pattern = matchPattern, Replacement = replacement });
                }
            }
            if (importedRules.Count > 0) preview.TitleFixRules = importedRules;
            preview.CleanWindowTitles = true;
        }

        // Hotkeys (IEHotkey intentionally skipped because Internet Explorer is obsolete).
        string regionRaw = IniReader.TryGet(ini, "Core", "RegionHotkey", out string rh) ? rh : current.Hotkeys.Region;
        string fullRaw = IniReader.TryGet(ini, "Core", "FullscreenHotkey", out string fh) ? fh : current.Hotkeys.Fullscreen;
        string winRaw = IniReader.TryGet(ini, "Core", "WindowHotkey", out string wh) ? wh : current.Hotkeys.Window;
        string lastRaw = IniReader.TryGet(ini, "Core", "LastregionHotkey", out string lrh) ? lrh : preview.HotkeyLastRegion;

        preview.HotkeyRegion = ConvertHotkey(regionRaw) ?? current.Hotkeys.Region;
        preview.HotkeyFullscreen = ConvertHotkey(fullRaw) ?? current.Hotkeys.Fullscreen;
        preview.HotkeyWindow = ConvertHotkey(winRaw) ?? current.Hotkeys.Window;
        preview.HotkeyLastRegion = ConvertHotkey(lastRaw) ?? "";

        if (IniReader.TryGet(ini, "Core", "IEHotkey", out string ieHotkey) && !string.IsNullOrWhiteSpace(ieHotkey))
        {
            preview.HasIgnoredIeHotkey = true;
            preview.IgnoredIeHotkeyValue = ieHotkey.Trim();
            preview.Notes.Add(loc.Get("Import_NoteIeHotkey"));
        }

        if (IniReader.TryGet(ini, "ExternalCommand", "Commands", out string extCmds) && !string.IsNullOrWhiteSpace(extCmds))
        {
            preview.ExternalCommandsFound = extCmds.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            preview.Notes.Add(loc.Get("Import_NoteExternalCommands"));
        }

        preview.Notes.Add(loc.Get("Import_NoteLanguageKept"));
        return preview;
    }

    /// <summary>Builds a preview list of human-readable before -> after lines and a sample filename.</summary>
    public List<string> BuildSummaryLines(AppSettings current)
    {
        var loc = Localizer.Instance;
        var lines = new List<string>
        {
            $"{loc.Get("Settings_PostCaptureMode")}: {PostLabel(current.PostCaptureMode)} → {PostLabel(PostCaptureMode)}",
            $"{loc.Get("Settings_HotkeyRegion")}: {current.Hotkeys.Region} → {HotkeyRegion}",
            $"{loc.Get("Settings_HotkeyWindow")}: {current.Hotkeys.Window} → {HotkeyWindow}",
            $"{loc.Get("Settings_HotkeyFullscreen")}: {current.Hotkeys.Fullscreen} → {HotkeyFullscreen}",
            $"{loc.Get("Settings_HotkeyLastRegion")}: {LastHotkeyText(current)} → {HotkeyLastRegion}",
            $"{loc.Get("Import_OutputFolder")}: {(string.IsNullOrWhiteSpace(current.OutputDirectory) ? current.EffectiveOutputDirectory : current.OutputDirectory)} → {OutputDirectory}",
            $"{loc.Get("Settings_FilenameTemplate")}: {current.FilenameTemplate} → {FilenameTemplate}",
            $"{loc.Get("Import_FilePolicy")}: {current.OutputFileIfExists} → {OutputFileIfExists}",
            $"{loc.Get("Settings_CaptureCursor")}: {current.CaptureMousepointer} → {CaptureMousepointer}",
            $"{loc.Get("Import_CopyPathOnSave")}: {current.CopyPathToClipboardOnSave} → {CopyPathToClipboardOnSave}",
            $"{loc.Get("Import_TrayLeft")}: {current.TrayLeftClickAction} → {TrayLeftClickAction}",
            $"{loc.Get("Import_TrayDouble")}: {current.TrayDoubleClickAction} → {TrayDoubleClickAction}"
        };
        return lines;
    }

    public string BuildSampleFileName()
    {
        var rules = global::PrintSync.Services.TitleFixRules.NormalizeList(TitleFixRules);
        var ctx = new FilenameContext
        {
            Now = DateTime.Now,
            Title = "Documentação API - Google Chrome",
            AppName = "chrome",
            Mode = "region",
            Width = 1280,
            Height = 720,
            Counter = 1
        };
        return global::PrintSync.Services.FilenameTemplate.Expand(FilenameTemplate, ctx, rules, true);
    }

    /// <summary>Applies the imported values to a target settings instance (does not touch upload credentials or language).</summary>
    public void ApplyTo(AppSettings settings)
    {
        settings.PostCaptureMode = AppSettings.NormalizePostCaptureMode(PostCaptureMode);
        settings.AutoPostDestinations = AppSettings.NormalizeAutoPostDestinations(AutoPostDestinations);
        settings.OutputDirectory = OutputDirectory ?? "";
        if (!string.IsNullOrWhiteSpace(FilenameTemplate)) settings.FilenameTemplate = FilenameTemplate;
        settings.OutputFileIfExists = AppSettings.NormalizeFilePolicy(OutputFileIfExists);
        settings.CopyPathToClipboardOnSave = CopyPathToClipboardOnSave;
        settings.CaptureMousepointer = CaptureMousepointer;
        settings.DelayMilliseconds = Math.Clamp(DelayMilliseconds, 0, 60000);
        settings.DelaySeconds = Math.Clamp(DelaySeconds, 0, 60);
        settings.ScreenCaptureMode = AppSettings.NormalizeScreenCaptureMode(ScreenCaptureMode);
        settings.FixedMonitorIndex = Math.Max(0, FixedMonitorIndex);
        settings.WindowCaptureMode = AppSettings.NormalizeWindowCaptureMode(WindowCaptureMode);
        settings.WindowTransparentCorners = WindowTransparentCorners;
        settings.ClipboardFormats = AppSettings.NormalizeClipboardFormats(ClipboardFormats);
        settings.PlayCameraSound = PlayCameraSound;
        settings.NotificationSoundPath = NotificationSoundPath ?? "";
        settings.ShowToastNotifications = ShowToastNotifications;
        settings.TrayLeftClickAction = AppSettings.NormalizeTrayAction(TrayLeftClickAction, "show_main");
        settings.TrayDoubleClickAction = AppSettings.NormalizeTrayAction(TrayDoubleClickAction, "none");
        settings.WindowMenuMaxTitleLength = Math.Clamp(WindowMenuMaxTitleLength, 20, 200);
        if (!string.IsNullOrWhiteSpace(LastCapturedRegion))
        {
            settings.LastCapturedRegion = LastCapturedRegion;
            try { settings.LastCapturedMonitorDevice = Monitors.CurrentDeviceSignature(); } catch { }
        }
        settings.CleanWindowTitles = CleanWindowTitles;
        settings.TitleFixRules = global::PrintSync.Services.TitleFixRules.NormalizeList(TitleFixRules);
        settings.MailTo = MailTo ?? "";
        settings.MailCc = MailCc ?? "";
        settings.MailBcc = MailBcc ?? "";
        if (!string.IsNullOrWhiteSpace(EmailSubjectPattern)) settings.EmailSubjectPattern = EmailSubjectPattern;

        var additional = new Dictionary<string, string>(settings.Hotkeys.Additional ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        additional[HotkeySettings.ActionLastRegion] = HotkeyLastRegion ?? "";
        settings.Hotkeys = new HotkeySettings
        {
            Region = HotkeyRegion,
            Fullscreen = HotkeyFullscreen,
            Window = HotkeyWindow,
            Additional = additional
        }.Normalize();
    }

    private static string LastHotkeyText(AppSettings s) =>
        s.Hotkeys.Additional.TryGetValue(HotkeySettings.ActionLastRegion, out string? v) ? v : "";

    private static string PostLabel(string mode) => mode switch
    {
        AppSettings.PostModePicker => "Picker",
        AppSettings.PostModeAuto => "Auto",
        _ => "Preview"
    };

    private static bool ParseBool(string? raw, bool fallback)
    {
        if (string.IsNullOrWhiteSpace(raw)) return fallback;
        string t = raw.Trim();
        if (bool.TryParse(t, out bool b)) return b;
        if (t == "1") return true;
        if (t == "0") return false;
        return fallback;
    }

    private static string? ConvertHotkey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return HotkeyBinding.TryParse(raw, out HotkeyBinding b) ? b.ToString() : null;
    }

    private static string MapTrayAction(string? raw, string fallback)
    {
        string key = (raw ?? "").Trim().ToUpperInvariant();
        return key switch
        {
            "SHOW_CONTEXT_MENU" or "CONTEXT_MENU" => "context_menu",
            "OPEN_MAIN_WINDOW" or "SHOW_MAIN_WINDOW" or "SHOW_MAIN" => "show_main",
            "CAPTURE_REGION" or "REGION" => "capture_region",
            "CAPTURE_LAST_REGION" or "LAST_REGION" => "capture_last_region",
            "CAPTURE_WINDOW" or "CAPTURE_WINDOW_PICK" => "capture_window_pick",
            "CAPTURE_FULLSCREEN" or "FULLSCREEN" => "capture_fullscreen",
            "CAPTURE_CLIPBOARD" or "OPEN_CLIPBOARD" => "capture_clipboard",
            "OPEN_LAST_IN_EXPLORER" => "open_last_in_explorer",
            "OPEN_LAST_IN_EDITOR" => "open_last_in_editor",
            "OPEN_SETTINGS" => "open_settings",
            "NONE" or "" => fallback == "none" ? "none" : "none",
            _ => "none"
        };
    }
}

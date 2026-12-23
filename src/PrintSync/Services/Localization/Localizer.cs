using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;

namespace PrintSync.Services.Localization;

/// <summary>
/// Lightweight runtime localizer: supports live language switching through the indexer binding
/// used by <see cref="LocExtension"/> and plain <see cref="Get"/> lookups for code-behind strings.
/// Preferences: "system" (follow Windows UI culture), "en" or "pt-PT".
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    public const string SystemPreference = "system";
    public const string English = "en";
    public const string Portuguese = "pt-PT";

    public static readonly string[] LanguagePreferences = [SystemPreference, English, Portuguese];

    private IReadOnlyDictionary<string, string> _strings;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? LanguageChanged;

    public string Preference { get; private set; } = SystemPreference;
    public string CurrentLanguage { get; private set; } = English;

    private Localizer()
    {
        _strings = EnglishStrings;
        ApplyCulture(CurrentLanguage);
    }

    public string this[string key] => Get(key);

    public static string NormalizePreference(string? preference) => preference?.Trim() switch
    {
        English => English,
        Portuguese => Portuguese,
        _ => SystemPreference
    };

    public static string ResolveLanguage(string? preference)
    {
        string normalized = NormalizePreference(preference);
        if (normalized != SystemPreference) return normalized;
        return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("pt", StringComparison.OrdinalIgnoreCase)
            ? Portuguese
            : English;
    }

    public void SetLanguagePreference(string? preference)
    {
        string normalized = NormalizePreference(preference);
        string resolved = ResolveLanguage(normalized);
        Preference = normalized;
        CurrentLanguage = resolved;
        _strings = resolved == Portuguese ? PortugueseStrings : EnglishStrings;
        ApplyCulture(resolved);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    public string Get(string key) => _strings.TryGetValue(key, out string? value) ? value : key;

    public string Format(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, Get(key), args);

    public static IReadOnlyCollection<string> KeysForTests(string language) =>
        (language == Portuguese ? PortugueseStrings : EnglishStrings).Keys.ToArray();

    public static IReadOnlyList<string> ValuesForTests(string language, string key) =>
        [(language == Portuguese ? PortugueseStrings : EnglishStrings)[key]];

    private static void ApplyCulture(string language)
    {
        try
        {
            var culture = new CultureInfo(language);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }
        catch (CultureNotFoundException)
        {
            // Keep the process default culture.
        }
    }

    internal static readonly Dictionary<string, string> EnglishStrings = new(StringComparer.Ordinal)
    {
        ["Tagline"] = "PRECISION CAPTURE",
        ["Nav_Capture"] = "Capture",
        ["Nav_Editor"] = "Editor",
        ["Nav_Ocr"] = "OCR",
        ["Nav_Privacy"] = "Privacy",
        ["Nav_Ready"] = "built in",
        ["Recent_Title"] = "RECENT",
        ["Recent_SearchPlaceholder"] = "Search OCR text…",
        ["Recent_DeleteToolTip"] = "Delete from library",
        ["Title_Capture"] = "Capture",
        ["Tooltip_Settings"] = "Settings",
        ["Tooltip_Minimize"] = "Minimize",
        ["Tooltip_CloseTray"] = "Close to tray",
        ["Hero_Title"] = "Capture with intent.",
        ["Hero_Subtitle"] = "Fast, local-first screenshots with OCR and privacy built in.",
        ["Action_Region"] = "Region capture",
        ["Action_Fullscreen"] = "Full screen",
        ["Action_Window"] = "Window",
        ["Tooltip_Delay"] = "Capture delay",
        ["Delay_Off"] = "Off",
        ["Delay_Value"] = "Delay: {0}",
        ["Delay_Seconds"] = "{0} s",
        ["Delay_SecondsFull"] = "{0} seconds",
        ["Empty_Title"] = "No capture yet",
        ["Empty_Subtitle"] = "Press {0} or pick a capture mode above.",
        ["Action_Upload"] = "Upload",
        ["Tooltip_Upload"] = "Upload the capture using the destination configured in Settings",
        ["Action_CopyText"] = "Copy text",
        ["Tooltip_CopyText"] = "Extract text with local OCR and copy it to the clipboard",
        ["Action_Edit"] = "Edit",
        ["Action_Save"] = "Save",
        ["Action_CopyImage"] = "Copy image",
        ["Status_ReadyLibrary"] = "Ready · captures are saved to your local library",
        ["Status_BarFooter"] = "Local-first · offline OCR",
        ["Status_HotkeysOk"] = "Ready · {0} region · {1} full screen · {2} window",
        ["Status_HotkeysPartial"] = "Ready · some hotkeys are already in use by another app (use the buttons)",
        ["Error_RestorePrintScreen"] = "Could not restore the Windows Print Screen setting. PrintSync will retry on the next start.",
        ["Error_ChangePrintScreen"] = "Could not change the Windows Print Screen setting.",
        ["Error_PrintScreenBusy"] = "The Print Screen key is already in use by another app. Close that app or change its Print Screen shortcut, then try again.",
        ["Status_SettingsSaved"] = "Settings saved",
        ["Status_SaveSettingsError"] = "Could not save settings: {0}",
        ["Menu_PickWindow"] = "Pick a window with the mouse...",
        ["Menu_NoWindows"] = "(no capturable windows)",
        ["Window_Untitled"] = "(untitled)",
        ["Mode_Region"] = "Region",
        ["Mode_FullScreen"] = "Full screen",
        ["Mode_Window"] = "Window",
        ["Mode_Edited"] = "Edited",
        ["Error_CaptureFailed"] = "Capture failed: {0}",
        ["Error_ListWindows"] = "Could not list windows: {0}",
        ["Status_CapturedSaved"] = "{0} captured · auto-saved to library",
        ["Status_CapturedLibraryFailed"] = "{0} captured · library save failed: {1}",
        ["Status_EditedSaved"] = "Edited capture · auto-saved to library",
        ["Status_EditedLibraryFailed"] = "Edited capture · library save failed: {0}",
        ["Error_ReadEdited"] = "Could not read the edited image: {0}",
        ["Status_ImageCopied"] = "Image copied to clipboard",
        ["Status_ClipboardFailed"] = "Clipboard failed: {0}",
        ["Status_OcrReading"] = "Reading text (OCR)…",
        ["Status_OcrNoText"] = "No text found in this capture · {0}",
        ["Status_OcrLibraryWarn"] = " · library not updated: {0}",
        ["Status_OcrCopied"] = "Text copied to clipboard · {0} chars · {1}{2}",
        ["Status_OcrCopyBusy"] = "OCR finished ({0}) but the clipboard is busy; try again.{1}",
        ["Status_OcrFailed"] = "OCR failed: {0}",
        ["Dialog_SaveCapture"] = "Save capture",
        ["Status_Saved"] = "Saved {0} to {1}",
        ["Status_SaveFailed"] = "Save failed: {0}",
        ["Status_Uploading"] = "Uploading…",
        ["Status_UploadedLinkCopied"] = "Uploaded via {0} · link copied to clipboard · {1}",
        ["Status_Uploaded"] = "Uploaded via {0} · {1}",
        ["Status_UploadedNoLink"] = "Uploaded via {0} · the service did not return a link",
        ["Status_UploadFailed"] = "Upload failed: {0}",
        ["Status_LibraryLoadError"] = "Could not load library: {0}",
        ["Status_CaptureOpenError"] = "Could not open capture: {0}",
        ["Status_OpenedLibrary"] = "Opened from library · {0}",
        ["Status_DeleteError"] = "Could not delete capture: {0}",
        ["Status_CaptureDeleted"] = "Capture deleted from library",
        ["Recent_FilteredCount"] = "{0} of {1}",
        ["Tray_HintTitle"] = "PrintSync is still running",
        ["Tray_HintBody"] = "Captures and hotkeys stay available here. Right-click the tray icon to exit.",
        ["Tray_CaptureRegion"] = "Capture region",
        ["Tray_CaptureFull"] = "Capture full screen",
        ["Tray_CaptureWindow"] = "Capture window",
        ["Tray_Delay"] = "Delay",
        ["Tray_Settings"] = "Settings...",
        ["Tray_Show"] = "Show PrintSync",
        ["Tray_Exit"] = "Exit",

        // Settings
        ["Settings_Title"] = "Settings",
        ["Settings_CaptureDelay"] = "CAPTURE DELAY",
        ["Settings_DelayOff"] = "Off",
        ["Settings_DelayHint"] = "A countdown appears before each capture, giving you time to arrange the screen.",
        ["Settings_FilenameTemplate"] = "FILENAME TEMPLATE",
        ["Settings_TemplateTokens"] = "Tokens: {yyyy-MM-dd_HH-mm-ss}, {yyyy-MM-dd}, {HH-mm-ss}, {yyyy}, {counter} (or {counter:000}). Counter increases after each save. Invalid characters become underscore.",
        ["Settings_ExportFormat"] = "EXPORT FORMAT",
        ["Settings_ExportFormatHint"] = "Used as the default format when saving and uploading. PNG is lossless and keeps transparency.",
        ["Settings_Upload"] = "UPLOAD",
        ["Settings_UploadHint"] = "The Upload button sends the current capture to the selected destination, then copies the returned URL to the clipboard if the service provides one (\"url\" field or Location header).",
        ["Settings_PrintScreenKey"] = "PRINT SCREEN KEY",
        ["Settings_UsePrintScreen"] = "Use Print Screen for PrintSync",
        ["Settings_PrintScreenOn"] = "Active: Print Screen will be handled by PrintSync and Windows' Snipping Tool shortcut is paused.",
        ["Settings_PrintScreenOff"] = "Off: Print Screen keeps its normal Windows behaviour.",
        ["Settings_PrintScreenHint"] = "PrintSync turns off Windows' \"Use the Print screen key to open Snipping Tool\" setting and captures Print Screen itself. Turning this option off restores your previous Windows setting.",
        ["Settings_Language"] = "LANGUAGE",
        ["Settings_LanguageSystem"] = "Automatic (Windows language)",
        ["Settings_LanguageHint"] = "Changes the interface language immediately. Automatic follows the Windows display language.",
        ["Settings_Library"] = "LIBRARY & ONBOARDING",
        ["Settings_MaxHistory"] = "Captures kept in local library",
        ["Settings_OpenLibrary"] = "Open library folder",
        ["Settings_ReopenOnboarding"] = "Show welcome guide",
        ["Settings_Startup"] = "STARTUP",
        ["Settings_RunAtStartup"] = "Run PrintSync when I sign in to Windows",
        ["Settings_StartupHint"] = "Starts minimized in the system tray so your capture hotkeys are ready right away.",
        ["Settings_Cancel"] = "Cancel",

        // Onboarding
        ["Onb_Welcome"] = "Welcome to PrintSync",
        ["Onb_Subtitle"] = "Local-first screenshots with editor, offline OCR and private sharing.",
        ["Onb_LanguageLabel"] = "Interface language",
        ["Onb_HotkeysTitle"] = "CAPTURE FROM ANYWHERE",
        ["Onb_RegionHint"] = "Select a region",
        ["Onb_FullHint"] = "Capture full screen",
        ["Onb_WindowHint"] = "Pick a window",
        ["Onb_LocalTitle"] = "YOUR CAPTURES STAY YOURS",
        ["Onb_LocalBody"] = "Every capture is saved to a local library (newest 100) and text recognition runs 100% offline on your device. Close the window to keep PrintSync in the system tray.",
        ["Onb_PrintScreenOptIn"] = "Also use the Print Screen key for PrintSync",
        ["Onb_PrintScreenHint"] = "Optional. Pauses the Windows Snipping Tool shortcut and restores it if you turn this off later.",
        ["Onb_Start"] = "Get started",

        // M6: advanced capture, GIF, recipes, CLI/MCP
        ["Action_Scrolling"] = "Scrolling",
        ["Tooltip_Scrolling"] = "Pick a window, scroll automatically and stitch the result into one tall image",
        ["Action_RecordGif"] = "Record GIF",
        ["Tooltip_RecordGif"] = "Select a screen area and record an animated GIF",
        ["Action_Recipes"] = "Recipes ▾",
        ["Menu_ManageRecipes"] = "Manage recipes…",
        ["Menu_NoRecipes"] = "(no saved recipes — create them in Settings)",
        ["Mode_Scrolling"] = "Scrolling",
        ["Status_ScrollingStart"] = "Capturing and scrolling window…",
        ["Status_GifRecording"] = "Recording GIF… {0}",
        ["Status_GifEncoding"] = "Encoding animated GIF…",
        ["Status_GifSaved"] = "GIF saved to {0}",
        ["Status_RecipeRunning"] = "Running recipe: {0}",
        ["Settings_GifDuration"] = "GIF RECORDING DURATION",
        ["Settings_Recipes"] = "CAPTURE RECIPES (DELAY IS TAKEN FROM CAPTURE DELAY ABOVE)",
        ["Settings_AddRecipe"] = "Add recipe",
        ["Settings_RemoveRecipe"] = "Remove selected",
        ["Post_Preview"] = "Keep preview",
        ["Post_Copy"] = "Copy image",
        ["Post_Edit"] = "Open editor",

        // M7: editor, text prompt and capture overlays
        ["Editor_Title"] = "Editor",
        ["Editor_Cancel"] = "Cancel",
        ["Editor_Apply"] = "Apply",
        ["Editor_UnsavedTitle"] = "Unsaved edits",
        ["Editor_UnsavedPrompt"] = "Do you want to apply your edits before closing? Choose Yes to apply, No to discard, or Cancel to keep editing.",
        ["Dialog_Close"] = "Close",
        ["Error_Title"] = "PrintSync error",
        ["Error_Intro"] = "PrintSync recorded the technical details below in its log file. You can continue using the app.",
        ["Error_OpenLogs"] = "Open logs folder",
        ["Error_CopyDetails"] = "Copy details",
        ["Logs_Title"] = "Application logs",
        ["Logs_FilterHint"] = "Filter log text...",
        ["Logs_AutoRefresh"] = "Auto-refresh",
        ["Logs_Refresh"] = "Refresh",
        ["Logs_OpenFolder"] = "Open folder",
        ["Status_HotkeysPartialDetail"] = "Some hotkeys could not be registered (already used by another app, e.g. Greenshot): {0}",
        ["Hotkeys_ConflictTitle"] = "Some hotkeys are in use by another app",
        ["Hotkeys_ConflictBody"] = "The following hotkeys could not be registered because they are invalid or already owned by another running app (such as Greenshot):\n\n{0}\n\nClose the other app (Exit from its tray icon) or choose different hotkeys, then save again.",
        ["Status_SettingsReloaded"] = "Settings reloaded from settings.json",
        ["Status_NoLastRegion"] = "No previous region available to repeat. Capture a region first.",
        ["Status_NoActiveWindow"] = "Could not identify the foreground window to capture.",
        ["Status_ClipboardNoImage"] = "There is no image on the clipboard right now.",
        ["Mode_Clipboard"] = "Clipboard",
        ["Settings_TabGeneral"] = "General",
        ["Settings_TabCapture"] = "Capture",
        ["Settings_TabHotkeys"] = "Hotkeys",
        ["Settings_TabLibrary"] = "Library",
        ["Settings_TabRecipes"] = "Recipes",
        ["Settings_TabExport"] = "Output & Upload",
        ["Settings_HotkeyLastRegion"] = "Repeat last region (optional)",
        ["Settings_HotkeyActiveWindow"] = "Capture active window (optional)",
        ["Settings_HotkeyClipboardImage"] = "Open image from clipboard (optional)",
        ["Settings_HotkeyPresetGreenshot"] = "Use Greenshot-style defaults",
        ["Settings_HotkeyCaptureHint"] = "Click a box and press the key combination. Backspace/Delete clears optional hotkeys; Esc restores the previous value.",
        ["Settings_HotkeyExtraHint"] = "Extra hotkeys are disabled until you assign a combination.",
        ["Settings_Diagnostics"] = "Diagnostics & logs",
        ["Settings_ViewLogs"] = "View logs",
        ["Settings_CopyDiagnostics"] = "Copy diagnostics report",
        ["Settings_DiagnosticsCopied"] = "Diagnostics report copied to the clipboard (tokens and passwords redacted).",
        ["Settings_DiagnosticsHint"] = "Logs are stored in your local PrintSync folder and never include saved upload secrets.",
        ["Editor_Undo"] = "Undo",
        ["Editor_UndoTooltip"] = "Undo last edit (Ctrl+Z)",
        ["Editor_Redo"] = "Redo",
        ["Editor_RedoTooltip"] = "Redo last undone edit (Ctrl+Y)",
        ["Editor_Tool_Arrow"] = "Arrow",
        ["Editor_Tool_Rectangle"] = "Rectangle",
        ["Editor_Tool_Ellipse"] = "Ellipse",
        ["Editor_Tool_Line"] = "Line",
        ["Editor_Tool_Text"] = "Text",
        ["Editor_Tool_Highlight"] = "Highlight",
        ["Editor_Tool_Blur"] = "Blur",
        ["Editor_Tool_Pixelate"] = "Pixelate",
        ["Editor_Tool_Blackout"] = "Blackout",
        ["Editor_Tool_Crop"] = "Crop",
        ["Editor_Color_Accent"] = "Accent",
        ["Editor_Color_Red"] = "Red",
        ["Editor_Color_Green"] = "Green",
        ["Editor_Color_Blue"] = "Blue",
        ["Editor_Color_White"] = "White",
        ["Editor_Color_Black"] = "Black",
        ["Editor_Hint_Arrow"] = "Arrow: drag from the start to the tip.",
        ["Editor_Hint_Rectangle"] = "Rectangle: drag to draw an outline.",
        ["Editor_Hint_Ellipse"] = "Ellipse: drag to draw an outline.",
        ["Editor_Hint_Line"] = "Line: drag from start to end.",
        ["Editor_Hint_Text"] = "Text: click where the text should start.",
        ["Editor_Hint_Highlight"] = "Highlight: drag over text to highlight it in the chosen colour.",
        ["Editor_Hint_Blur"] = "Blur: drag over sensitive information to blur it.",
        ["Editor_Hint_Pixelate"] = "Pixelate: drag over sensitive information to pixelate it.",
        ["Editor_Hint_Blackout"] = "Blackout: drag to cover sensitive information with solid black.",
        ["Editor_Hint_Crop"] = "Crop: drag a rectangle around the part to keep.",
        ["TextPrompt_Title"] = "Add text",
        ["TextPrompt_Subtitle"] = "The text is placed where you clicked on the image.",
        ["Overlay_RegionHint"] = "Drag to capture  ·  Esc to cancel",
        ["Overlay_WindowHint"] = "Click a window to capture  ·  Esc to cancel",
        ["Overlay_HintIdle"] = "Drag to select  ·  Shift 1:1  ·  Tab ratio  ·  Esc cancel",
        ["Overlay_HintDragging"] = "Release to adjust  ·  Arrows resize  ·  Shift 1:1  ·  Enter confirm",
        ["Overlay_HintAdjusting"] = "Handles/drag  ·  Arrows 1px (Shift 10, Ctrl size)  ·  Enter OK  ·  Esc clear",

        // M11: daily capture v2
        ["Tray_LastRegion"] = "Capture last region",
        ["Tray_ActiveWindow"] = "Capture active window",
        ["Tray_ClipboardImage"] = "Open image from clipboard",
        ["Tray_OpenImageFile"] = "Open image file...",
        ["Screen_AllMonitors"] = "All monitors",
        ["Screen_LeftHalf"] = "Left half",
        ["Screen_RightHalf"] = "Right half",
        ["Screen_TopHalf"] = "Top half",
        ["Screen_BottomHalf"] = "Bottom half",
        ["Menu_ActiveWindow"] = "Capture active window",
        ["Mode_Opened"] = "Opened",
        ["Mode_ScreenPart"] = "Screen region",
        ["Dialog_OpenImageFilter"] = "Image files|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff|All files|*.*",
        ["Settings_CaptureCursor"] = "Capture mouse cursor in screenshots",
        ["Settings_SelectionImmediate"] = "Confirm region on mouse release (classic fast mode)",
        ["Settings_SelectionImmediateHint"] = "Off (default): releasing enters fine adjustment with 8 handles, magnifier and arrow keys; Enter or double-click confirms.",
        ["Settings_FullscreenTarget"] = "DEFAULT FULL SCREEN TARGET",
        ["Settings_ScreenModeAuto"] = "All screens",
        ["Settings_ScreenModeFixed"] = "Fixed monitor:",
        ["Settings_WindowCaptureSection"] = "WINDOW CAPTURE",
        ["WindowMode_Auto"] = "Automatic (PrintWindow with fallback)",
        ["WindowMode_Screen"] = "As displayed (screen crop)",
        ["WindowMode_PrintWindow"] = "PrintWindow only (with fallback)",
        ["Settings_WindowCorners"] = "Round window corners with transparency",
        ["Settings_WindowRadius"] = "Radius (px):",
        ["Settings_WindowCrop"] = "Border crop (L / T / R / B px):",
        ["Settings_ShowThumbnails"] = "Show window preview thumbnails in menus",
        ["Settings_WindowRules"] = "PER-PROCESS WINDOW RULES",
        ["Settings_RuleProcessHint"] = "Process name (e.g. idea64 or chrome, without .exe):",
        ["Rule_Add"] = "Add rule",
        ["Rule_Remove"] = "Remove",
        ["Rule_ModeFollow"] = "Auto",

        // M8: configurable global hotkeys
        ["Settings_Hotkeys"] = "GLOBAL HOTKEYS",
        ["Settings_HotkeyRegion"] = "Capture region",
        ["Settings_HotkeyFullscreen"] = "Full screen",
        ["Settings_HotkeyWindow"] = "Capture window",
        ["Settings_HotkeyHint"] = "Use modifiers Ctrl, Shift, Alt or Win with a letter, digit, F1–F12, Space, Tab, Esc or PrintScreen (e.g. Ctrl+Alt+S). Duplicate or invalid combinations fall back to defaults.",
        ["Settings_HotkeyInvalid"] = "Some hotkeys are invalid or duplicated and will fall back to defaults."
    };

    internal static readonly Dictionary<string, string> PortugueseStrings = new(StringComparer.Ordinal)
    {
        ["Tagline"] = "CAPTURA DE PRECISÃO",
        ["Nav_Capture"] = "Captura",
        ["Nav_Editor"] = "Editor",
        ["Nav_Ocr"] = "OCR",
        ["Nav_Privacy"] = "Privacidade",
        ["Nav_Ready"] = "incluído",
        ["Recent_Title"] = "RECENTES",
        ["Recent_SearchPlaceholder"] = "Pesquisar texto OCR…",
        ["Recent_DeleteToolTip"] = "Eliminar da biblioteca",
        ["Title_Capture"] = "Captura",
        ["Tooltip_Settings"] = "Definições",
        ["Tooltip_Minimize"] = "Minimizar",
        ["Tooltip_CloseTray"] = "Fechar para a bandeja",
        ["Hero_Title"] = "Capture com intenção.",
        ["Hero_Subtitle"] = "Capturas rápidas e locais com OCR e privacidade integrados.",
        ["Action_Region"] = "Capturar região",
        ["Action_Fullscreen"] = "Ecrã inteiro",
        ["Action_Window"] = "Janela",
        ["Tooltip_Delay"] = "Atraso da captura",
        ["Delay_Off"] = "Desativado",
        ["Delay_Value"] = "Atraso: {0}",
        ["Delay_Seconds"] = "{0} s",
        ["Delay_SecondsFull"] = "{0} segundos",
        ["Empty_Title"] = "Ainda sem capturas",
        ["Empty_Subtitle"] = "Prima {0} ou escolha um modo de captura acima.",
        ["Action_Upload"] = "Enviar",
        ["Tooltip_Upload"] = "Enviar a captura para o destino configurado nas Definições",
        ["Action_CopyText"] = "Copiar texto",
        ["Tooltip_CopyText"] = "Extrair texto com OCR local e copiá-lo para a área de transferência",
        ["Action_Edit"] = "Editar",
        ["Action_Save"] = "Guardar",
        ["Action_CopyImage"] = "Copiar imagem",
        ["Status_ReadyLibrary"] = "Pronto · as capturas são guardadas na biblioteca local",
        ["Status_BarFooter"] = "Local-first · OCR offline",
        ["Status_HotkeysOk"] = "Pronto · {0} região · {1} ecrã inteiro · {2} janela",
        ["Status_HotkeysPartial"] = "Pronto · alguns atalhos já estão em uso por outra aplicação (use os botões)",
        ["Error_RestorePrintScreen"] = "Não foi possível repor a definição do Windows para Print Screen. O PrintSync voltará a tentar no próximo arranque.",
        ["Error_ChangePrintScreen"] = "Não foi possível alterar a definição do Windows para Print Screen.",
        ["Error_PrintScreenBusy"] = "A tecla Print Screen já está a ser usada por outra aplicação. Feche essa aplicação ou altere o respetivo atalho e tente novamente.",
        ["Status_SettingsSaved"] = "Definições guardadas",
        ["Status_SaveSettingsError"] = "Não foi possível guardar as definições: {0}",
        ["Menu_PickWindow"] = "Escolher uma janela com o rato...",
        ["Menu_NoWindows"] = "(sem janelas capturáveis)",
        ["Window_Untitled"] = "(sem título)",
        ["Mode_Region"] = "Região",
        ["Mode_FullScreen"] = "Ecrã inteiro",
        ["Mode_Window"] = "Janela",
        ["Mode_Edited"] = "Editada",
        ["Error_CaptureFailed"] = "Falha na captura: {0}",
        ["Error_ListWindows"] = "Não foi possível listar as janelas: {0}",
        ["Status_CapturedSaved"] = "{0} capturado · guardado automaticamente na biblioteca",
        ["Status_CapturedLibraryFailed"] = "{0} capturado · falha ao guardar na biblioteca: {1}",
        ["Status_EditedSaved"] = "Captura editada · guardada automaticamente na biblioteca",
        ["Status_EditedLibraryFailed"] = "Captura editada · falha ao guardar na biblioteca: {0}",
        ["Error_ReadEdited"] = "Não foi possível ler a imagem editada: {0}",
        ["Status_ImageCopied"] = "Imagem copiada para a área de transferência",
        ["Status_ClipboardFailed"] = "Falha na área de transferência: {0}",
        ["Status_OcrReading"] = "A ler texto (OCR)…",
        ["Status_OcrNoText"] = "Não foi encontrado texto nesta captura · {0}",
        ["Status_OcrLibraryWarn"] = " · biblioteca não atualizada: {0}",
        ["Status_OcrCopied"] = "Texto copiado · {0} carateres · {1}{2}",
        ["Status_OcrCopyBusy"] = "OCR concluído ({0}), mas a área de transferência está ocupada; tente novamente.{1}",
        ["Status_OcrFailed"] = "Falha no OCR: {0}",
        ["Dialog_SaveCapture"] = "Guardar captura",
        ["Status_Saved"] = "{0} guardado em {1}",
        ["Status_SaveFailed"] = "Falha ao guardar: {0}",
        ["Status_Uploading"] = "A enviar…",
        ["Status_UploadedLinkCopied"] = "Enviado via {0} · ligação copiada · {1}",
        ["Status_Uploaded"] = "Enviado via {0} · {1}",
        ["Status_UploadedNoLink"] = "Enviado via {0} · o serviço não devolveu uma ligação",
        ["Status_UploadFailed"] = "Falha no envio: {0}",
        ["Status_LibraryLoadError"] = "Não foi possível carregar a biblioteca: {0}",
        ["Status_CaptureOpenError"] = "Não foi possível abrir a captura: {0}",
        ["Status_OpenedLibrary"] = "Aberto da biblioteca · {0}",
        ["Status_DeleteError"] = "Não foi possível eliminar a captura: {0}",
        ["Status_CaptureDeleted"] = "Captura eliminada da biblioteca",
        ["Recent_FilteredCount"] = "{0} de {1}",
        ["Tray_HintTitle"] = "O PrintSync continua em execução",
        ["Tray_HintBody"] = "As capturas e os atalhos continuam disponíveis aqui. Clique com o botão direito no ícone para sair.",
        ["Tray_CaptureRegion"] = "Capturar região",
        ["Tray_CaptureFull"] = "Capturar ecrã inteiro",
        ["Tray_CaptureWindow"] = "Capturar janela",
        ["Tray_Delay"] = "Atraso",
        ["Tray_Settings"] = "Definições...",
        ["Tray_Show"] = "Mostrar PrintSync",
        ["Tray_Exit"] = "Sair",

        // Settings
        ["Settings_Title"] = "Definições",
        ["Settings_CaptureDelay"] = "ATRASO DA CAPTURA",
        ["Settings_DelayOff"] = "Desativado",
        ["Settings_DelayHint"] = "Aparece uma contagem decrescente antes de cada captura para ter tempo de preparar o ecrã.",
        ["Settings_FilenameTemplate"] = "MODELO DE NOME DE FICHEIRO",
        ["Settings_TemplateTokens"] = "Tokens: {yyyy-MM-dd_HH-mm-ss}, {yyyy-MM-dd}, {HH-mm-ss}, {yyyy}, {counter} (ou {counter:000}). O contador aumenta após cada gravação. Carateres inválidos passam a underscore.",
        ["Settings_ExportFormat"] = "FORMATO DE EXPORTAÇÃO",
        ["Settings_ExportFormatHint"] = "Formato predefinido ao guardar e enviar. PNG é sem perdas e mantém a transparência.",
        ["Settings_Upload"] = "ENVIO",
        ["Settings_UploadHint"] = "O botão Enviar envia a captura atual para o destino escolhido e copia o URL devolvido para a área de transferência, caso o serviço forneça um (campo \"url\" ou cabeçalho Location).",
        ["Settings_PrintScreenKey"] = "TECLA PRINT SCREEN",
        ["Settings_UsePrintScreen"] = "Usar Print Screen no PrintSync",
        ["Settings_PrintScreenOn"] = "Ativo: o Print Screen será gerido pelo PrintSync e o atalho da Ferramenta de Recorte do Windows fica em pausa.",
        ["Settings_PrintScreenOff"] = "Desativado: o Print Screen mantém o comportamento normal do Windows.",
        ["Settings_PrintScreenHint"] = "O PrintSync desativa a opção do Windows \"Utilizar a tecla Imprimir Ecrã para abrir a Ferramenta de Recorte\" e captura a tecla. Ao desativar esta opção, repõe a sua definição anterior.",
        ["Settings_Language"] = "IDIOMA",
        ["Settings_LanguageSystem"] = "Automático (idioma do Windows)",
        ["Settings_LanguageHint"] = "Altera imediatamente o idioma da interface. Automático segue o idioma de apresentação do Windows.",
        ["Settings_Library"] = "BIBLIOTECA E INTRODUÇÃO",
        ["Settings_MaxHistory"] = "Capturas guardadas na biblioteca local",
        ["Settings_OpenLibrary"] = "Abrir pasta da biblioteca",
        ["Settings_ReopenOnboarding"] = "Mostrar guia inicial",
        ["Settings_Startup"] = "ARRANQUE",
        ["Settings_RunAtStartup"] = "Iniciar o PrintSync ao entrar no Windows",
        ["Settings_StartupHint"] = "Arranca minimizado na bandeja do sistema para os atalhos de captura estarem prontos de imediato.",
        ["Settings_Cancel"] = "Cancelar",

        // Onboarding
        ["Onb_Welcome"] = "Bem-vindo ao PrintSync",
        ["Onb_Subtitle"] = "Capturas local-first com editor, OCR offline e partilha privada.",
        ["Onb_LanguageLabel"] = "Idioma da interface",
        ["Onb_HotkeysTitle"] = "CAPTURE EM QUALQUER LUGAR",
        ["Onb_RegionHint"] = "Selecionar uma região",
        ["Onb_FullHint"] = "Capturar ecrã inteiro",
        ["Onb_WindowHint"] = "Escolher uma janela",
        ["Onb_LocalTitle"] = "AS SUAS CAPTURAS SÃO SUAS",
        ["Onb_LocalBody"] = "Cada captura é guardada numa biblioteca local e o reconhecimento de texto corre 100% offline no seu dispositivo. Feche a janela para manter o PrintSync na bandeja do sistema.",
        ["Onb_PrintScreenOptIn"] = "Usar também a tecla Print Screen para o PrintSync",
        ["Onb_PrintScreenHint"] = "Opcional. Coloca em pausa o atalho da Ferramenta de Recorte do Windows e repõe-o se desativar esta opção mais tarde.",
        ["Onb_Start"] = "Começar a usar",

        // M6: captura avançada, GIF, receitas, CLI/MCP
        ["Action_Scrolling"] = "Deslocamento",
        ["Tooltip_Scrolling"] = "Escolher uma janela, fazer scroll automático e unir tudo numa imagem alta",
        ["Action_RecordGif"] = "Gravar GIF",
        ["Tooltip_RecordGif"] = "Selecionar uma área do ecrã e gravar um GIF animado",
        ["Action_Recipes"] = "Receitas ▾",
        ["Menu_ManageRecipes"] = "Gerir receitas…",
        ["Menu_NoRecipes"] = "(sem receitas — crie-as nas Definições)",
        ["Mode_Scrolling"] = "Com deslocamento",
        ["Status_ScrollingStart"] = "A capturar e a fazer scroll na janela…",
        ["Status_GifRecording"] = "A gravar GIF… {0}",
        ["Status_GifEncoding"] = "A codificar GIF animado…",
        ["Status_GifSaved"] = "GIF guardado em {0}",
        ["Status_RecipeRunning"] = "A executar receita: {0}",
        ["Settings_GifDuration"] = "DURAÇÃO DA GRAVAÇÃO GIF",
        ["Settings_Recipes"] = "RECEITAS DE CAPTURA (USAM O ATRASO ESCOLHIDO ACIMA)",
        ["Settings_AddRecipe"] = "Adicionar receita",
        ["Settings_RemoveRecipe"] = "Remover selecionada",
        ["Post_Preview"] = "Manter pré-visualização",
        ["Post_Copy"] = "Copiar imagem",
        ["Post_Edit"] = "Abrir no editor",

        // M7: editor, caixa de texto e overlays de captura
        ["Editor_Title"] = "Editor",
        ["Editor_Cancel"] = "Cancelar",
        ["Editor_Apply"] = "Aplicar",
        ["Editor_UnsavedTitle"] = "Edições por guardar",
        ["Editor_UnsavedPrompt"] = "Queres aplicar as edições antes de fechar? Escolhe Sim para aplicar, Não para descartar ou Cancelar para continuar a editar.",
        ["Dialog_Close"] = "Fechar",
        ["Error_Title"] = "Erro no PrintSync",
        ["Error_Intro"] = "O PrintSync gravou os detalhes técnicos abaixo no ficheiro de registo. Podes continuar a usar a aplicação.",
        ["Error_OpenLogs"] = "Abrir pasta de registos",
        ["Error_CopyDetails"] = "Copiar detalhes",
        ["Logs_Title"] = "Registos da aplicação (logs)",
        ["Logs_FilterHint"] = "Filtrar texto nos registos...",
        ["Logs_AutoRefresh"] = "Atualização automática",
        ["Logs_Refresh"] = "Atualizar",
        ["Logs_OpenFolder"] = "Abrir pasta",
        ["Status_HotkeysPartialDetail"] = "Alguns atalhos não puderam ser registados (já usados por outra aplicação, ex.: Greenshot): {0}",
        ["Hotkeys_ConflictTitle"] = "Alguns atalhos estão em uso por outra aplicação",
        ["Hotkeys_ConflictBody"] = "Não foi possível registar os seguintes atalhos porque estão inválidos ou já pertencem a outra aplicação em execução (como o Greenshot):\n\n{0}\n\nFecha a outra aplicação (Exit no ícone da bandeja) ou escolhe outros atalhos e guarda novamente.",
        ["Status_SettingsReloaded"] = "Definições recarregadas a partir de settings.json",
        ["Status_NoLastRegion"] = "Ainda não há uma região anterior para repetir. Captura uma região primeiro.",
        ["Status_NoActiveWindow"] = "Não foi possível identificar a janela em foco para capturar.",
        ["Status_ClipboardNoImage"] = "Não há nenhuma imagem na área de transferência neste momento.",
        ["Mode_Clipboard"] = "Clipboard",
        ["Settings_TabGeneral"] = "Geral",
        ["Settings_TabCapture"] = "Captura",
        ["Settings_TabHotkeys"] = "Atalhos",
        ["Settings_TabLibrary"] = "Biblioteca",
        ["Settings_TabRecipes"] = "Receitas",
        ["Settings_TabExport"] = "Saída e Upload",
        ["Settings_HotkeyLastRegion"] = "Repetir última região (opcional)",
        ["Settings_HotkeyActiveWindow"] = "Capturar janela em foco (opcional)",
        ["Settings_HotkeyClipboardImage"] = "Abrir imagem da área de transferência (opcional)",
        ["Settings_HotkeyPresetGreenshot"] = "Usar predefinições estilo Greenshot",
        ["Settings_HotkeyCaptureHint"] = "Clica numa caixa e prime a combinação de teclas. Backspace/Delete apaga os atalhos opcionais; Esc repõe o valor anterior.",
        ["Settings_HotkeyExtraHint"] = "Os atalhos extra ficam desativados até lhes atribuíres uma combinação.",
        ["Settings_Diagnostics"] = "Diagnóstico e registos",
        ["Settings_ViewLogs"] = "Ver registos",
        ["Settings_CopyDiagnostics"] = "Copiar relatório de diagnóstico",
        ["Settings_DiagnosticsCopied"] = "Relatório de diagnóstico copiado para a área de transferência (tokens e palavras-passe ocultados).",
        ["Settings_DiagnosticsHint"] = "Os registos ficam na pasta local do PrintSync e nunca incluem os segredos de upload guardados.",
        ["Editor_Undo"] = "Anular",
        ["Editor_UndoTooltip"] = "Anular a última edição (Ctrl+Z)",
        ["Editor_Redo"] = "Refazer",
        ["Editor_RedoTooltip"] = "Refazer a última edição anulada (Ctrl+Y)",
        ["Editor_Tool_Arrow"] = "Seta",
        ["Editor_Tool_Rectangle"] = "Retângulo",
        ["Editor_Tool_Ellipse"] = "Elipse",
        ["Editor_Tool_Line"] = "Linha",
        ["Editor_Tool_Text"] = "Texto",
        ["Editor_Tool_Highlight"] = "Realce",
        ["Editor_Tool_Blur"] = "Desfocar",
        ["Editor_Tool_Pixelate"] = "Pixelar",
        ["Editor_Tool_Blackout"] = "Ocultar",
        ["Editor_Tool_Crop"] = "Recortar",
        ["Editor_Color_Accent"] = "Destaque",
        ["Editor_Color_Red"] = "Vermelho",
        ["Editor_Color_Green"] = "Verde",
        ["Editor_Color_Blue"] = "Azul",
        ["Editor_Color_White"] = "Branco",
        ["Editor_Color_Black"] = "Preto",
        ["Editor_Hint_Arrow"] = "Seta: arraste do início até à ponta.",
        ["Editor_Hint_Rectangle"] = "Retângulo: arraste para desenhar um contorno.",
        ["Editor_Hint_Ellipse"] = "Elipse: arraste para desenhar um contorno.",
        ["Editor_Hint_Line"] = "Linha: arraste do início ao fim.",
        ["Editor_Hint_Text"] = "Texto: clique onde o texto deve começar.",
        ["Editor_Hint_Highlight"] = "Realce: arraste sobre texto para o realçar com a cor escolhida.",
        ["Editor_Hint_Blur"] = "Desfocar: arraste sobre informação sensível para a desfocar.",
        ["Editor_Hint_Pixelate"] = "Pixelar: arraste sobre informação sensível para a pixelar.",
        ["Editor_Hint_Blackout"] = "Ocultar: arraste para cobrir informação sensível a preto.",
        ["Editor_Hint_Crop"] = "Recortar: arraste um retângulo em redor da parte a manter.",
        ["TextPrompt_Title"] = "Adicionar texto",
        ["TextPrompt_Subtitle"] = "O texto é colocado onde clicou na imagem.",
        ["Overlay_RegionHint"] = "Arraste para capturar  ·  Esc para cancelar",
        ["Overlay_WindowHint"] = "Clique numa janela para capturar  ·  Esc para cancelar",
        ["Overlay_HintIdle"] = "Arraste para seleccionar  ·  Shift 1:1  ·  Tab proporção  ·  Esc cancelar",
        ["Overlay_HintDragging"] = "Solte para ajustar  ·  Setas redimensionam  ·  Shift 1:1  ·  Enter confirmar",
        ["Overlay_HintAdjusting"] = "Alças/arrastar  ·  Setas 1px (Shift 10, Ctrl tamanho)  ·  Enter OK  ·  Esc limpar",

        // M11: captura diária v2
        ["Tray_LastRegion"] = "Repetir última região",
        ["Tray_ActiveWindow"] = "Capturar janela activa",
        ["Tray_ClipboardImage"] = "Abrir imagem da área de transferência",
        ["Tray_OpenImageFile"] = "Abrir imagem de ficheiro...",
        ["Screen_AllMonitors"] = "Todos os ecrãs",
        ["Screen_LeftHalf"] = "Metade esquerda",
        ["Screen_RightHalf"] = "Metade direita",
        ["Screen_TopHalf"] = "Metade superior",
        ["Screen_BottomHalf"] = "Metade inferior",
        ["Menu_ActiveWindow"] = "Capturar janela activa",
        ["Mode_Opened"] = "Aberto",
        ["Mode_ScreenPart"] = "Área do ecrã",
        ["Dialog_OpenImageFilter"] = "Ficheiros de imagem|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif;*.tif;*.tiff|Todos os ficheiros|*.*",
        ["Settings_CaptureCursor"] = "Capturar cursor do rato nas capturas",
        ["Settings_SelectionImmediate"] = "Confirmar região ao soltar o rato (modo rápido clássico)",
        ["Settings_SelectionImmediateHint"] = "Desligado (predefinição): soltar entra em ajuste fino com 8 alças, lupa e setas; Enter ou duplo clique confirma.",
        ["Settings_FullscreenTarget"] = "ALVO PREDEFINIDO DO ECRÃ INTEIRO",
        ["Settings_ScreenModeAuto"] = "Todos os ecrãs",
        ["Settings_ScreenModeFixed"] = "Monitor fixo:",
        ["Settings_WindowCaptureSection"] = "CAPTURA DE JANELAS",
        ["WindowMode_Auto"] = "Automático (PrintWindow com alternativa)",
        ["WindowMode_Screen"] = "Como visível no ecrã (recorte do ecrã)",
        ["WindowMode_PrintWindow"] = "PrintWindow directo (com alternativa)",
        ["Settings_WindowCorners"] = "Arredondar cantos das janelas com transparência",
        ["Settings_WindowRadius"] = "Raio (px):",
        ["Settings_WindowCrop"] = "Corte de margens (E / S / D / B px):",
        ["Settings_ShowThumbnails"] = "Mostrar miniaturas das janelas nos menus",
        ["Settings_WindowRules"] = "REGRAS POR PROCESSO DE JANELA",
        ["Settings_RuleProcessHint"] = "Nome do processo (ex.: idea64 ou chrome, sem .exe):",
        ["Rule_Add"] = "Adicionar regra",
        ["Rule_Remove"] = "Remover",
        ["Rule_ModeFollow"] = "Automático",

        // M8: atalhos globais configuráveis
        ["Settings_Hotkeys"] = "ATALHOS GLOBAIS",
        ["Settings_HotkeyRegion"] = "Capturar região",
        ["Settings_HotkeyFullscreen"] = "Ecrã inteiro",
        ["Settings_HotkeyWindow"] = "Capturar janela",
        ["Settings_HotkeyHint"] = "Use os modificadores Ctrl, Shift, Alt ou Win com uma letra, dígito, F1–F12, Espaço, Tab, Esc ou PrintScreen (ex.: Ctrl+Alt+S). Combinações inválidas ou duplicadas repõem as predefinições.",
        ["Settings_HotkeyInvalid"] = "Alguns atalhos são inválidos ou duplicados e serão repostos nas predefinições."
    };

    // Declared after the string tables so their static initializers run first.
    public static readonly Localizer Instance = new();
}

/// <summary>XAML markup extension: <c>{local:Loc Key}</c> — updates live when language changes.</summary>
[MarkupExtensionReturnType(typeof(BindingExpression))]
public sealed class LocExtension : MarkupExtension
{
    public string Key { get; }

    public LocExtension(string key) => Key = key;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding("[" + Key + "]")
        {
            Source = Localizer.Instance,
            Mode = BindingMode.OneWay
        };
        return binding.ProvideValue(serviceProvider);
    }
}

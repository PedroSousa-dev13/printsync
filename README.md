<div align="center">
  <img src="src/PrintSync/Assets/PrintSync.png" alt="PrintSync logo" width="112" height="112">
  <h1>PrintSync</h1>
  <p><strong>Fast, local-first screenshot capture, editing, offline OCR and instant clipboard sharing for Windows.</strong></p>
  <p>
    <a href="https://github.com/PedroSousa-dev13/printsync/releases/latest"><img alt="GitHub release" src="https://img.shields.io/github/v/release/PedroSousa-dev13/printsync?label=latest&color=C99B3B"></a>
    <img alt="Platform" src="https://img.shields.io/badge/platform-Windows%2010%2F11-1C2333">
    <img alt=".NET" src="https://img.shields.io/badge/.NET-10-512BD4">
    <img alt="License" src="https://img.shields.io/badge/license-MIT%20OR%20Apache--2.0-2E7D32">
  </p>
  <p>
    <a href="https://github.com/PedroSousa-dev13/printsync/releases/latest"><strong>Download for Windows (GitHub)</strong></a>
    &nbsp;·&nbsp;
    <a href="https://gitlab.com/pedrosousa-dev13/freelance/printsync/-/releases"><strong>GitLab Releases</strong></a>
  </p>
</div>

Built from scratch in C# / WPF on .NET 10. No code, assets or translations are copied from Greenshot; the project is an independent clean-room implementation licensed under MIT OR Apache-2.0.

## Screenshots

Screenshots show the app in European Portuguese with a synthetic demo library and settings — all captures, library entries and paths shown are fictitious and no real user data is displayed.

**Main window** — recent-captures library, selected preview, capture modes, delay menu and preview actions (Copy text, Print, Edit, Save, Copy image):

![PrintSync main window with recent library and capture preview](docs/screenshots/main-window.png)

**Editor** — annotation, crop and privacy/redaction tools, Insert/Image menus and Save to Library / Export actions:

![PrintSync editor with annotation and privacy tools](docs/screenshots/editor.png)

**Quick preferences** — global hotkey switch, post-capture action, export format, delay, output folder and capture toggles:

![PrintSync quick preferences dialog](docs/screenshots/quick-preferences.png)

**Settings — General** — searchable navigation rail, language and theme selection, startup/tray restrictions and performance/profile controls:

![PrintSync Settings General section](docs/screenshots/settings-general.png)

**Settings — Capture** — delay presets, Print Screen takeover, monitor selection, cursor and region-confirmation options:

![PrintSync Settings Capture section](docs/screenshots/settings-capture.png)

**Settings — Library & privacy** — local library size and disk usage, OCR indexing toggles and protected application list:

![PrintSync Settings Library and privacy section](docs/screenshots/settings-library-privacy.png)

## Downloads & installation

- **Installer (`PrintSync-1.17.0-Setup.exe`)** or **Portable ZIP (`PrintSync-1.17.0-win-x64.zip`)** — self-contained single-file builds for `win-x64` (no .NET runtime required; offline OCR models included). Available on [GitHub Releases](https://github.com/PedroSousa-dev13/printsync/releases) and [GitLab Releases](https://gitlab.com/pedrosousa-dev13/freelance/printsync/-/releases).

## Status

All planned milestones are implemented in code — **current release: `v1.17.0`**.

### What's new in v1.17.0

- **Interface overhaul:** a consistent line-icon set across the main window, Editor ribbon, capture buttons and menus; native WPF context menus with icons replace the old WinForms menus in the Editor (Insert image, Image, Zoom, Undo history); new caption buttons and quieter toolbar chips; clearer tooltips and accessible names on Editor tools.
- **Main window quick actions:** **Open image…** and **Paste image** are now available straight from the capture area; a **Quick preferences** shortcut opens the fast delay/format panel; the upload button only appears when an upload destination is configured; when global hotkeys are disabled the empty state explains how to capture instead of showing dead shortcuts.
- **Library & search:** new clear button in the search box, `Ctrl+F` focuses search, `Esc` clears it; the selected capture stays selected while the list is filtered or the language changes; no-match and empty-list states have proper localized text.
- **Editor improvements:** the image now refits when the toolbar wraps or the window resizes, until you zoom or pan manually; crop **Full width** / **Full height** previews and applies the full-span region correctly; selection, crop handles and accents follow the active theme; **Delete selection** removes the selected object; localized tooltips and status flags.
- **OCR text picker:** `Ctrl+click` toggles individual phrase lines, lines can be selected and copied in reading order even when picked out of order, and **Select all** copies every recognised line.
- **Readable accent colours & dialogs:** accent buttons keep at least 4.5:1 text contrast across normal, hover and pressed states for any accent colour (verified by new tests); light-theme accent and dim text were darkened for readability; dialogs are constrained to the monitor work area on scaled displays.
- **Settings & quick preferences:** Settings search now filters whole groups (`Ctrl+F` to search, `Esc` to clear), with toast notification options (enable, timeout, click action and live preview), export-format choices including BMP/TIFF, and refined language selection; delay presets now include 1 s / 2 s / 3 s / 5 s / 10 s / custom.

### What's new in v1.16.1

- **OCR lines grouped by phrase:** word-level OCR blocks are merged into visual lines, so the text overlay highlights and selects the whole phrase (for example `Ainda sem resultados`) instead of one word at a time; copied text is also rebuilt line by line.
- **Pick the characters you want before closing:** after choosing an area with **Copy text** (Editor or preview), the copy stage shows the recognised text in a selectable panel. Click a line to pre-select its phrase, adjust the selection to the exact characters you want, then copy with **Copy**, `Ctrl+C` or right-click; the window stays open until you close it (**Close** or `Esc`).
- **Quick screen text mode unchanged:** the tray/hotkey screen text mode still copies on click and closes immediately, now selecting whole phrases.

### What's new in v1.16.0

- **Copy text stays interactive by default:** after selecting an area with **Copy text** (preview or Editor), the chosen region stays visible with its recognised OCR lines highlighted. Click a line to copy it, drag to select several lines, or right-click for copy options; `Esc` or right-click outside the lines cancels. The preview still indexes the whole selected region's OCR text in the Library.
- **Optional auto-copy:** a new setting in **Settings → Library & privacy → OCR & privacy**, **"Copy all recognised text automatically after OCR"**, is off by default; turn it on to copy the whole selected area immediately as before.
- **Region window niceties:** the cropped OCR result opens in its own bordered window with a hint header, scales small regions up (up to 3×) for easier line picking, and supports English / pt-PT strings.

### What's new in v1.15.0

- **Area-based Copy text:** the preview **Copiar texto** button and the new **Copiar texto** button in the Editor toolbar open a selection overlay over the current capture or rendered editor image. Drag to select only the area to OCR; the recognised text is copied to the clipboard (the preview also stores it for Library search), and `Esc` or right-click cancels without copying.
- **Starts with Windows by default:** PrintSync now enables its HKCU Run startup entry (`--minimized`) on launch and keeps it in sync with the new `RunAtStartup` preference (enabled by default, toggle in **Settings → General → Startup & system**). The installer's startup option is checked by default and writes the same registry entry instead of duplicating a Startup-folder shortcut.
- **Localized error messages and robustness:** user-facing errors across profiles, uploads, recipes, external commands, OCR, editor and library now follow the selected UI language (English / Português); profile export/import runs off the UI thread with duplicate-click protection; upload-history and settings dialog edge cases were hardened.

### What's new in v1.14.2

- **Recent upload links moved out of the sidebar:** the large **Uploads** button on the main window is gone; the same menu (last 20 upload links — copy link / copy direct link, open in browser, delete from Imgur, remove/clear local history) now lives in **Settings → Save & upload → Online upload → "Recent upload links…"**. It was rarely used for the space it took; the recent-captures list keeps that room.
- Confirmation dialogs opened from the upload-links menu now use the Settings window as their owner instead of the main window behind it.

### What's new in v1.14.1

- **Installer language carries over to the app:** the language picked in the setup wizard (English / Português) is stored under `HKCU\Software\PrintSync\InstallerLanguage` and applied on first launch; a fresh profile or the "System" preference now starts in the installer's language, while an explicit choice made inside PrintSync is never overridden by a reinstall.
- **"System" language really follows Windows:** the system preference is resolved from the Windows user UI language (`GetUserDefaultUILanguage`) instead of the app's own (mutated) thread culture, so switching to English and back to "System" on a Portuguese Windows returns to Portuguese.
- **Print Screen takeover works on Windows 11 24H2/26H2:** a low-level keyboard hook (`WH_KEYBOARD_LL`) swallows a plain PrtSc press before Explorer/Snipping Tool can open their overlay; `Ctrl+PrtSc` / `Alt+PrtSc` chords still pass through to Greenshot and other tools, key auto-repeat is ignored, the hook is disposed with the window and `RegisterHotKey` stays as a fallback. `RegisterHotKey` alone could succeed without ever receiving the key on these builds.
- **Editor:** the *Redação automática…* button now uses the same chip style as the other tools on the ribbon (transparent at rest, hover highlight), matching Desfocar/Pixelar/Ocultar.

### What's new in v1.14.0

- **Brand-new app icon:** modern navy-and-gold aperture/capture icon across executable, windows, tray and sidebar.
- **Redesigned Settings:** left navigation rail with icons and live search, card-based sections, consistent toggle rows and inputs, human-friendly English and Portuguese labels (no all-caps developer strings or internal IDs).
- **Cleaner Editor ribbon & window chrome:** all 15 tools on one single-line ribbon grouped by function (Select/Crop · Shapes · Draw & text · Highlight/Magnify · Privacy/Redaction), icon-style curved Undo/Redo arrows with theme-aware history menu, compact property pills, dedicated bottom action bar and full work-area awareness when maximized.
- **Copy instantly from region selection:** press `Ctrl+C` on the selection overlay to copy the region straight to the clipboard and close without opening the main window or running post-capture flows.
- **Refreshed main window:** card-based recent list, equal-height capture mode buttons, clean icon empty state, grouped preview actions and no version/dev footer text. M20.3 advanced custom HTTP uploader was removed from scope. See the [Roadmap](#roadmap) and [IMPLEMENTATION_PLAN.md](IMPLEMENTATION_PLAN.md) for details. Current features:

- Region capture with a full-desktop selection overlay (multi-monitor virtual screen)
- Full-screen capture
- Window capture: click-to-pick overlay (highlights the window under the cursor) and a window list in the Window menu and tray menu
- Configurable capture delay (Off / 2 / 5 / 10 s) with an on-screen countdown
- Preview, copy image to clipboard, save as PNG (configurable filename template)
- Recent-captures library: every capture is auto-saved to `%LocalAppData%\PrintSync\Library` and indexed in SQLite (newest 100 kept, oldest removed first)
- System tray icon: closing the window hides to tray; right-click for capture modes, delay, settings, show and explicit Exit
- Global hotkeys (configurable in Settings): `Ctrl+Shift+S` (region), `Ctrl+Shift+F` (full screen), `Ctrl+Shift+W` (window picker) — supports Ctrl/Shift/Alt/Win with a letter, digit, F1–F12, Space, Tab, Esc or PrintScreen; invalid or duplicate combinations fall back to defaults
- Optional Print Screen takeover (Settings → Print Screen key, off by default): pauses Windows' "Print screen opens Snipping Tool" shortcut and maps Print Screen to Region (default), Full screen or Window capture. Turning the option off restores the previous Windows setting.
- Editor & privacy (Edit button on a capture): non-destructive annotations (arrow, rectangle, ellipse, line, text, translucent highlight with colour swatches), crop, and privacy redaction with blur, pixelate and blackout; undo (Ctrl+Z) and redo (Ctrl+Y); edited captures are auto-saved to the library and all exported PNGs have ancillary metadata chunks stripped (text, EXIF, timestamps, colour profiles).
- OCR (Copy text button on a capture and in the Editor): 100% local text extraction with bundled PP-OCRv5 Latin models via RapidOCR/ONNX (Portuguese and other Latin-script languages), tuned for low latency (capped ONNX threads + parallel line recognition), with the built-in Windows OCR as automatic fallback. The Copy text action opens an area-selection overlay over the displayed image and OCRs only the dragged region (`Esc`/right-click cancels). By default the chosen region stays visible with word-level OCR blocks grouped into phrase lines (click a line, drag to select several, or right-click for copy options) plus a selectable text panel where you can pick the exact characters to copy; the picker stays open after copying until you close it (**Close**/`Esc`). Enable **Copy all recognised text automatically after OCR** in Settings → Library & privacy to copy the whole area immediately. Copied text is saved with the capture so the Recent sidebar can be searched by text (case-insensitive, accent-tolerant).
- Export & sharing: Save as PNG, JPEG or WebP (default format in Settings, filename templates); Upload to a generic HTTP multipart endpoint, a JSON webhook (base64 data URI) or an S3-compatible bucket (AWS Signature V4, path-style). Bearer tokens and S3 secret keys are encrypted at rest with Windows DPAPI (current user); the Upload button copies the returned link to the clipboard.

- Branding & UX (M5): custom multi-resolution app icon (executable, windows, tray and sidebar), refined dark theme (text inputs, tooltips, and dark context menus for both in-app menus and the system tray), first-run welcome/onboarding guide (reopenable from Settings), live UI language switching between **English** and **Português (pt-PT)** (plus automatic Windows language detection) and configurable library history size with a shortcut to open the local library folder.

- Advanced (M6):
  - **Scrolling capture** (Scrolling button): pick a window, scrolls it via window messages and stitches frames by overlap detection into one tall PNG (pure bitmap `LockBits` algorithm).
  - **Animated GIF clips** (Record GIF button): select a screen region, record at 10 fps for a configurable duration (3 / 5 / 8 s in Settings) and encode a looping GIF89a with a built-in C# LZW encoder — no external tools.
  - **Capture recipes:** saved mode + delay + post-action combinations (keep preview, copy image, or open in editor), managed in Settings and run from the **Recipes** menu.
  - **CLI & MCP integration:** headless commands `PrintSync.exe --capture screen|window [--out file.png|.jpg|.webp] [--delay N] [--copy] [--force]` and `PrintSync.exe --ocr <image> [--copy]`, plus an MCP stdio server (`PrintSync.exe --mcp`, newline-delimited JSON-RPC) exposing `capture_screen` and `ocr_image` tools. `--out` encodes the format matching its extension (or the configured default export format when omitted/no extension) and normalises the extension to the encoded format; an existing destination file is **never** overwritten unless `--force` is passed (otherwise the command prints `{"ok":false,"error":"file_exists",...}` and returns exit code `3`).

Example MCP configuration entry:

```json
{
  "mcpServers": {
    "printsync": {
      "command": "C:\\path\\to\\PrintSync.exe",
      "args": ["--mcp"]
    }
  }
}
```

- **Distribution & polish (M7):**
  - **Run at Windows startup** enabled by default (HKCU Run entry, starts minimized in the tray via `--minimized`); can be turned off in **Settings → General**.
  - **Self-contained single-file** publish for `win-x64` (no .NET runtime required on target machines; ONNX models ship alongside the exe).
  - **Installer** (Inno Setup, `installer/PrintSync.iss`) with English / pt-PT wizard, desktop/start-menu shortcuts, startup entry enabled by default, and "Open with PrintSync" association for PNG/JPG/WebP (`PrintSync.exe <image>` opens it in the app).
  - **CI/CD**: GitLab CI (`.gitlab-ci.yml`) and GitHub Actions (`.github/workflows/ci.yml`, `release.yml`) for build, test, portable zip and tagged releases.
  - Editor, text prompt and capture overlays are fully localized in **English** and **Português (pt-PT)**.

- **Foundations (M10 / v1.2.0):**
  - **Single-instance & IPC:** a per-profile named Mutex plus user-restricted Named Pipe server (`PipeOptions.CurrentUserOnly`, length-prefixed JSON frames up to 64 MB) prevents multiple tray instances. Launching `PrintSync.exe` again forwards `show` (or `open_file` for a file path) to the running instance; `--minimized` exits quietly. Control commands: `PrintSync.exe --exit` (gracefully shuts down the running instance — also called by the Inno Setup installer before upgrading) and `PrintSync.exe --reload` (reloads `settings.json`). `--data-dir <path>` isolates settings, library, logs, Mutex and pipe for portable/testing use.
  - **Live settings hot-reload:** editing `settings.json` on disk reloads settings and re-registers hotkeys automatically (debounced, ignored while the Settings dialog is open).
  - **Diagnostics & logs:** daily rolling logs in `%LocalAppData%\PrintSync\logs` (14-day retention, live-readable while open, automatic redaction of Bearer tokens and secret/token/password assignments), global UI/unhandled exception hooks with a details dialog (Copy details / Open logs folder), a built-in Log Viewer with text filter and auto-refresh, and a one-click **Copy diagnostics report** button in Settings.
  - **Hotkeys v2:** press-to-capture hotkey boxes (no typing; handles Alt chords delivered via `Key.System`, Esc to revert, Backspace/Delete to clear, supports Enter, arrows, Home/End, PageUp/PageDown, Insert/Delete, Minus/Equals), three additional optional hotkeys (**Last region**, **Active window**, **Clipboard image**), per-action external-conflict reporting (e.g. Win32 error `1409` when Greenshot holds `Alt+PrintScreen` without blocking other shortcuts), Greenshot settings import is available under Settings → General (Profiles & import). Startup hotkey failures are surfaced in the status line and logs.
  - **Tabbed Settings & Per-Monitor DPI:** Settings organized into nine searchable sections (General, Capture, Hotkeys, Post-capture, Library & privacy, Recipes, Save & upload, External commands, Integrations) with a left navigation rail and a fixed Save/Cancel footer; custom capture delay in milliseconds (`DelayMilliseconds`); explicit `PerMonitorV2` DPI and `longPathAware` manifest; Onboarding opens inline over Settings without closing it or altering `DialogResult`.

- **Daily capture v2 (M11 / v1.3.0):**
  - **Region overlay v2 & pixel loupe:** pure `SelectionSession` state machine (`Idle` → `Dragging` → `Adjusting`) with an independent handles layer (8 resize handles + interior move), clamped to screen bounds, arrow keys (1 px, Shift 10 px, Ctrl to resize), `Shift` 1:1 aspect lock and `Tab` cycle (1:1, 16:9, 4:3), Enter or double-click to confirm, and two-stage Esc (clear selection first, cancel overlay on second Esc). By default mouse-up enters Adjusting mode; `SelectionImmediateOnMouseUp` restores classic instant confirm. A pixel loupe (`19×15` neighbourhood, nearest-neighbour zoom) shows the exact center pixel HEX color, physical X/Y and selection W×H, flipping automatically near screen edges.
  - **Presets, Last Region & cursor capture:** `Last region` remembers both the rectangle and monitor signature (re-validated on topology change); Fullscreen presets menu covers all monitors, primary monitor, individual monitors and left/right/top/bottom halves, plus `auto` / `fixed` monitor mode in Settings. `Capture cursor` option draws the mouse pointer at its hotspot on captures. **Active window** hotkey/menu now reads the foreground window after hiding PrintSync, ignores our own PID and applies no minimum-size filter.
  - **Window capture modes, corners & rules:** `WindowCaptureMode` (`auto`, `screen`, `printwindow`), per-process `WindowCaptureRules` (mode override + optional corner removal), transparent rounded window corners with OS-aware default radius (8 px on Windows 11, 0 on Windows 10) and configurable border crop margins. Window menus show icons immediately and fill in window thumbnails in the background (bounded concurrency, minimized windows skipped, cache disposed cleanly).
  - **Clipboard & file import:** clipboard open prefers the native `PNG` stream (with retry against clipboard locks); **Open image file...** dialog and tray/menus support PNG/JPG/WebP via `LoadBitmapAnyFormat`; overlays use `Topmost=true`.

- **Post-capture pipeline & daily replacement (M12 / v1.4.0 — Checkpoint 1):**
  - **Destination pipeline (`Services/Destinations`):** `ExportContext` + `IDestinationHandler` + sequential `DestinationDispatcher` (deterministic clipboard ordering, per-destination exception isolation logged to `AppLog`, cancellation stops chained steps). Seven built-in destinations: `open_editor` (edited image replaces the context and flows to subsequent destinations), `save_direct` (no dialog), `save_as`, `copy_image`, `copy_ocr` (OCR saved to Library + copied), `copy_path` (saves first if needed, then copies path) and `upload` (link copied + recorded in the SQLite `uploads` table; recent upload links are managed from **Settings → Save & upload → Recent upload links…**).
  - **Post-capture modes:** `preview` (default for upgrades), `picker` (destination popup near cursor with thumbnail drag-and-drop, large buttons, `1`–`9` keyboard shortcuts, `Esc`/`Deactivated` closes without running extra destinations and keeps MainWindow hidden) and `auto` (user-ordered `AutoPostDestinations` list). Every new still capture is also saved to the configured output folder by default, including when the Picker is dismissed; turn off **Automatically save captures to the output folder** in Settings if preferred. Imported image files are not automatically duplicated. `SaveToLibrary` separately controls a local Library copy. Foreground window `Title`/`AppName` are captured **before** `Hide()`.
  - **Smart filenames & collision policy:** `FilenameTemplate` with `{date:FORMAT}`, `{counter}`/`{counter:000}`, `{title}`, `{app}`, `{mode}`, `{width}`, `{height}`, `{machine}`, `{user}`, legacy tokens and automatic conversion of Greenshot `${capturetime:d"..."}`, `${title}`, `${NUM}` patterns. `TitleFixRules` regex cleanup (case-insensitive, **200 ms timeout**, invalid patterns ignored) with editable rule list and live preview in Settings. `SanitizeFileName` strips control/invisible RTL spoofing characters, normalizes Form C, trims trailing dots/spaces, prefixes Windows reserved names (`CON`, `NUL`, `LPT1`…), caps length at 120 chars while keeping PT accents. `OutputFileIfExists` supports `auto_rename` (`name (1).png`), `overwrite` and `ask`. Counter advances only after a successful save. **Output folder** (`OutputDirectory`, default `%USERPROFILE%\Pictures\PrintSync-Captures`, created automatically) is distinct from the capture-history **Library** (`%LocalAppData%\PrintSync\Library`, disk usage shown in Settings).
  - **Automatic capture files:** the saved original uses the configured filename and image format. Automatic saves always choose a free name, even if direct export is configured to overwrite; a later `save_direct` step reuses the original file if the image has not changed. Editor saves update the Library, while exporting an edited version is an explicit action.
  - **Multi-format clipboard:** `ClipboardHelper` writes native `"PNG"` stream (transparency preserved), 32-bpp DIB/Bitmap and byte-exact UTF-8 `CF_HTML` (`ClipboardHtmlBuilder` with fixed-width `D10` header offsets) via an STA `DataObject` with up to 8 anti-lock retries (`SetDataObject(copy: true)`). Clipboard formats configurable (`PNG,DIB`, optional `HTML`).
  - **Non-focus-stealing toast & camera sound:** custom WPF `ToastNotificationWindow` (`ShowActivated=false`, `Focusable=false`) stacks up to 3 notifications bottom-right without WinRT (works on Windows 11 builds where Greenshot's toast fails), pauses timeout on hover (default 6 s), offers **Open** / **Folder** / **Copy link** actions, and supports `NotificationClickAction` (`open_in_editor`, `open_in_explorer`, `none`). Optional non-blocking camera sound (`PlayCameraSound`, default off; system sound or custom `.wav`).
  - **Tray v2 & Fixed Size:** full dark menu with shortcut hints, monitor/half-screen presets, async thumbnail window submenu (`WindowMenuMaxTitleLength`, full `WindowInfo` in `Tag`), Fixed Size presets (`FixedSizes`, `WxH` list up to 9; overlay keys `1`–`9` switch size, cursor-centered rectangle until pinned, Enter confirms), scrolling/GIF/clipboard/open-file, Recipes, post-capture mode radio, cursor checkbox, delay `0/1/2/3/5/10`, Open last location (`LastExportedFilePath` with Library fallback), Quick preferences, Settings and Exit. Configurable `TrayLeftClickAction` (default `show_main`) and `TrayDoubleClickAction` (default `none`) from 11 action IDs, driven by a pure click state machine (`TrayClickStateMachine`).
  - **Opt-in "Importar do Greenshot":** Settings → General button reads a user-chosen or `%APPDATA%\Greenshot\Greenshot.ini` file and shows a before→after preview plus sample filename **before** applying. Imports post-capture destinations (`Picker` → `picker`, others → `auto` list), hotkeys (including Last region), output folder, converted filename pattern, overwrite policy (`OutputFileAllowOverwrite`), cursor capture, copy-path-on-save, `LastCapturedRegion`, TitleFix matchers (preserving leading spaces) and tray click actions (`SHOW_CONTEXT_MENU` → `context_menu`, `OPEN_LAST_IN_EXPLORER` → `open_last_in_explorer`). Explicitly warns that `IEHotkey` is ignored (obsolete Internet Explorer) and skips external commands. If Greenshot is running, offers **"Terminar processo Greenshot agora (apenas nesta sessão)"** with explicit confirmation using graceful `CloseMainWindow()` (never `Kill()`, waits 5 s and advises tray Exit if still running, never touches registry/startup). PrintSync language and upload credentials are preserved. The Greenshot hotkey preset also sets Greenshot-style tray clicks.

- **Object-based editor (M13 / v1.5.0):**
  - **Non-destructive object model:** `EditorDocument` v2 stores shared base bitmaps across snapshots (50-step undo, batched drag transactions, structural dirty tracking) with editable object properties, per-object rotation, arrow head styles, shadows, transparent fills, text background/alignment/wrap/font style, and blur/pixelate strength overrides.
  - **Tools:** Select (`V`/`Esc`) with 8 resize handles, line endpoints, rotation handle and marquee selection; Freehand, SpeechBubble/callout with draggable tail, numbered StepLabel, Image objects, plus existing arrow/rectangle/ellipse/line/text/highlight/blur/pixelate/blackout/crop. Inline text editing (`Enter` to commit, `Shift+Enter` newline, `Esc` to cancel).
  - **Object operations:** Z-order (`Home`/`PageUp`/`PageDown`/`End` and context menu), Duplicate (`Ctrl+D`), internal annotation clipboard (`Ctrl+C/X/V`) with OS image paste fallback, arrow-key nudging with coalesced undo, and delete/undo/redo.
  - **Rich properties & colour picker:** contextual PropertiesBar remembers per-tool styles and 16 recent colours; colour picker with RGB/Alpha sliders, hex input, standard swatches and fullscreen eyedropper pixel loupe.
  - **Zoom/pan & non-closing Save:** Best Fit, cursor-anchored `Ctrl`+wheel zoom, middle/Space pan and Greenshot zoom presets (25–600%); **Save** (`Ctrl+S`) updates the existing Library record in place without closing the editor, and **Exportar/Destinos** runs the M12 destination pipeline on a live snapshot; double-click a Library item to edit it directly.
  - **Editable project recovery:** Library images and editable projects are checked for consistency before opening. If an older or unreadable project does not match the saved image, the image opens and the previous project is preserved in the Library's `Recovered` folder. These recovery files are retained for manual review and deletion. If an editable project cannot be saved, the editor stays open so it can be retried or saved separately.
  - **Image effects:** the Image menu offers configurable borders, shadows and torn edges with a preview and undo. Previews are disabled when the canvas plus embedded images exceed 12 million pixels; the effect can still be applied.
  - **Reusable templates:** right-click selected annotations and choose **Save selection as template**, then right-click the canvas and choose **Insert template** to reuse them. The menu shows **cached visual thumbnails**, click to insert, right-click or press **Delete** to remove a template (with confirmation), and includes **Open templates folder**. Templates include selected image objects, and insertion is one undo step. Older vector-only templates remain readable.
  - **Editor completion (M14):** **Insert image ▾** toolbar menu (*From file…*, *From clipboard*, *From another window…* via the window picker), configurable **Step start** value in the properties bar, **Ctrl+.** / **Ctrl+,** (and context menu) to rotate selected objects by 90°, and an **Undo history dropdown** showing localized action labels for the last 20 steps. Clipboard formats now support **HTMLDATAURL** as its own custom format alongside `CF_HTML`.
  - **Automatic OCR indexing (M17.1/M17.2):** OCR blocks now carry bounding boxes in original image coordinates (RapidOCR `BoxPoints` — verified at 1080p and 4K — and Windows OCR word rectangles scaled back after downscaling). A background indexer OCRs new captures and saved edits into `captures.ocr_text` so Library search finds text automatically, pauses during captures, never truncates long backfills (separate FIFO queue + bounded live channel of 64), and stores the foreground process name. Privacy controls in **Settings → Library**: automatic OCR toggle, sensitive-process exclusion and editable protected-process list (KeePass, KeePassXC, 1Password, Bitwarden, Dashlane, LastPass by default) plus an **Index older captures with OCR** backfill button. All OCR stays local.
  - **Automatic text redaction (M17.3):** **Redact text…** (`Ctrl+Shift+R`) in the Editor finds sensitive text via local OCR and covers it with **Blackout** (solid black), **Pixelate** or **Blur** boxes as one undoable step. Presets for e-mails, Portuguese phones, Portuguese IBANs (validated with ISO 7064 mod-97) and payment cards (Luhn + maximal-digit-run guard), plus custom literal or regex patterns with a 500 ms timeout (invalid/slow regexes report a warning instead of freezing). Results can be individually toggled or hidden from preview; anti-leak tests verify that OCR can no longer read the secret after rendering Blackout, Pixelate or Blur.
  - **Screen text mode (M17.4):** **Screen text** button / tray item (`capture_text_mode` tray-click action) freezes the screen, runs local OCR and shows line boxes with the pixel magnifier. Click a line to copy it, drag a rectangle to copy all lines whose center falls inside (ordered top-to-bottom, left-to-right, rows joined), or right-click for copy line / copy without extra spaces / **open http(s) link**. Copies happen without opening the main window (configurable `TextModePostAction`: stay in background or show PrintSync; toast previews the first 60 characters).
  - **CLI v2 (M18.3):** headless automation with `--capture screen|region|last_region|window|active_window|clipboard`, `--region x,y,w,h`, `--monitor N`, `--title-regex`, `--process`, `--include-cursor`, `--format png|jpg|webp|bmp|tiff`, `--quality 1–100`, `--with-ocr` (+ `--json-blocks`), `--copy`/`--copy-text`, `--out` (also saves OCR text as UTF-8), `--recipe <name|id>`, `--list-recipes`, `--list-windows` (windows + monitors JSON), `--help` and documented exit codes (`0` ok, `1` error, `2` invalid args, `3` file exists, `4` target not found). Invalid arguments are reported as JSON without launching the app, and the process exits immediately after flushing stdout so scripts and AI agents never hang on background OCR threads.
  - **MCP live bridge & AI privacy (M18.1/M18.2):** `--mcp` now routes tool calls to the running PrintSync instance over the per-profile Named Pipe (`ping` handshake + `mcp_call` IPC using the 64 MB length-prefixed framing), falling back to a standalone server only when no desktop instance is running. `clientInfo.name` is captured and shown in a discreet capture toast (`NotifyOnMcpCapture`). Eight static tools: `list_windows` (stable `w1..` ids with 15-minute expiry + monitors), `capture_screen` (monitor/region/cursor, Library save, protected-window blackout via `redact_sensitive_windows` or warning), `capture_window` (`window_id` / `title_regex` / `process_name`, hard privacy block), `capture_last_region`, `capture_clipboard` (STA), `ocr_image` (`include_boxes`, 40 MB base64 guard), `list_recipes` and `run_recipe` (only `McpEnabled` recipes; interactive steps refused unless `McpAllowInteractiveRecipes`). `McpEnabled=false` turns all MCP calls into a clear error; protected processes are shared with automatic OCR exclusion in **Settings → Library**, with a "+ Common password managers" shortcut.
  - **Linear recipes v2 (M17.5):** recipes can chain steps — **Capture** (region/fullscreen/window/last region/clipboard + delay), **Delay**, **Redact** (OCR + presets/patterns, optional fail-if-no-match), **Annotate** (static annotations with relative anchors like `bottom_right` + offsets, e.g. watermarks), **Effect** (Border, DropShadow, Grayscale, Resize), **Ocr** (clipboard or pipeline text result), **Destination** (any registered destination ID, including `external:<id>`), **UserPrompt** (auto-confirm in headless runs) and legacy **Post**. Each step has `OnError`: abort with **emergency Library save** so a capture is never lost, or continue. Recipes gain a stable ID, an optional global **hotkey** (`recipe:<id>`), tray-menu visibility and an **MCP opt-in** flag; legacy recipes migrate automatically. The new **Recipes manager** (tray menu / Settings) edits steps, imports/exports `.psrecipe.json` with a security warning for external commands, and has **Test now**.
  - **Printing (M15.1):** `print` destination in MainWindow, Picker, recipes and Editor (`Ctrl+P`) with printer selection, rotate/scale/center layout, grayscale/monochrome/invert, editable footer and non-modal button preview (`PrintPreviewControl`). `PrintService.PrintToFile` supports dialog-free printing to PDF drivers (smoke-tested on **Microsoft Print to PDF**).
  - **Export formats & compression (M15.5):** PNG, JPEG, WebP, **BMP** and **TIFF** via shared `SaveDialogFormats`; configurable JPEG/WebP quality (1–100) with an optional interactive quality prompt for Save As; lossless IDAT PNG compression (`PngCompression` 0–9 mapped to zlib levels 0/1/6/9); **8-bit palette reduction** via Median-Cut (`ReduceColorsTo256`, lossless-exact `AutoReduceColors` for ≤256 colours — verified `IHDR` colour type `3`); and an optional external `OptimizePngCommand` hook (15 s timeout, validated PNG signature/chunks, automatic fallback to the original PNG).
  - **External commands (M15.4):** reusable local commands (MS Paint preset auto-added once on migration if detected, Paint.NET preset on demand) configured in **Settings → External commands**. Runs executables directly through `ProcessStartInfo.ArgumentList` (no shell injection), blocks `cmd`/`powershell` by default, supports foreground (`ReturnEditedFile`) or background GUI launches, stdout → `http(s)` URL / clipboard, and a one-off **Open in another app…** from the Editor's destination menu. Destinations `external:<id>` work in the Picker, Editor export menu and auto post-capture pipeline.
  - **Windows Share and Email (M15.2 / M15.3):** `win_share` opens the native Windows Share sheet via `DataTransferManager` (`win10extras` module, with fallback to the destination menu on error); `email` (`email` module) composes a message with the capture inline via Outlook's Word editor (attachment in Text mode or automatic MAPI `MAPISendMailW` dialog fallback) and **never auto-sends**. Configure method, format, subject pattern and To/CC/BCC in **Settings → Plugins** (and More → Email / Windows Share). Subject templates preserve punctuation like `:` while stripping control characters and line breaks.
  - **Themes, Quick Preferences, performance and profiles (M19):** **Settings → General** offers `Dark` (exact classic PrintSync pixels), `Light` (sober high-contrast palette) and `Follow Windows` (live `AppsUseLightTheme` + high-contrast handling); every XAML brush uses `{DynamicResource}` so all open windows and tray menus re-theme live. A compact **Quick Preferences** dialog exposes the `HotkeysEnabled` master switch plus daily capture/export settings, and a centralized `ApplySettingsToRuntime()` refreshes theme, hotkeys, Language, Library size and tray state after any settings change. **CaptureWait** samples a downscaled grayscale view of the screen and waits for it to settle before capturing (with timeout so videos never block); **RDP optimization** (`auto`/`on`/`off`), optional **working-set trim** after 10 s hidden and **OCR model prewarm** tune performance. Optional **UI Automation snapping** in the window picker highlights individual controls via a single bounded background query (80 ms timeout, excluded processes). **Profile export/import** produces `PrintSync-profile.json` with all passwords/tokens/secrets stripped, confirms what will be replaced, and writes a timestamped `settings.backup-*.json` before importing; `HideTrayIcon` and `DisableSettings` provide simple kiosk-style restrictions. New installs save original captures in `Pictures\PrintSync-Captures` while the local Library and edits stay in `%LocalAppData%\PrintSync\Library`.
  - **Destination modules, Imgur and Office (M16):** **Settings → Plugins** lists built-in destination modules (no external DLLs) with enable/disable switches and per-destination exclusions (`ExcludedDestinations`), plus **Imgur** and **Office** configuration. Imgur uses your own `Client-ID` or OAuth token (never Greenshot's embedded one), multipart upload, optional page/direct link, and stores the `deletehash` in the local upload-history database so you can delete uploaded images from the **Recent upload links…** menu in Settings. The five Office destinations (Word, Excel, PowerPoint, Outlook, OneNote) use late-bound COM on a dedicated STA thread with an OLE message filter and **no bundled Office PIAs**; Outlook displays the message for review and never sends automatically.
  - **MP4 screen recording with audio (v2.x):** **More → Record MP4…** selects a screen region and streams frames (5–30 fps, default 15) directly into an H.264 MP4 via Windows Media Foundation's software encoder (no GPU/FFmpeg). Optional **system audio (WASAPI loopback)** and/or **microphone** is captured on a dedicated thread and encoded as AAC; missing devices fail gracefully with a warning. A floating HUD shows elapsed time, Pause/Resume, per-source mute toggles and Stop; **Settings → Capture** configures FPS, bitrate, cursor and audio sources.
  - **QR/barcodes and simple collage (M20):** opt-in **Settings → Capture → Scan QR codes on capture** (`QR only` or `All formats`) decodes codes via `ZXing.Net` core (Apache-2.0), rescues coordinates from downscaled captures, stores decoded text in the `qr_text` Library column (searchable), and shows a discreet banner with **Copy** and **Open** (http(s) only, always with explicit confirmation — never auto-opens). The Editor's **Insert image** menu offers **Insert QR…** (UTF-8 encoding, quiet zone, custom colors, live preview) adding an editable/resizable image object. **More → Collage…** opens a simple builder (Grid / Stack vertical / Stack horizontal, auto or fixed columns, cell width, padding/margin/border, background color) preloaded with the 2 newest Library captures and supports adding from Library/file/clipboard, reordering and saving through the normal capture pipeline. (The advanced custom HTTP uploader M20.3 was removed from scope; the basic M12 HTTP/Webhook/S3 upload destination remains.)

## Requirements

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) to build from source (not needed to run the published build)

## Build and run

```powershell
dotnet build PrintSync.slnx
dotnet test PrintSync.slnx
dotnet run --project src/PrintSync/PrintSync.csproj
```

## Release build

Produces a self-contained single-file `PrintSync.exe` (plus `models/v5`), a portable zip and — if Inno Setup 6 is installed — a setup wizard in `artifacts/`:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\build-release.ps1
```

Or publish only:

```powershell
dotnet publish src/PrintSync/PrintSync.csproj -c Release -o publish/win-x64
```

To build the installer manually after publishing: `iscc /DMyAppVersion=1.0.0 installer\PrintSync.iss`.

## Roadmap

> Plano de implementação detalhado para paridade com o Greenshot 1.3.328 e próximos diferenciadores: [`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) (`v1.1.1` hotfix + M10–M20 + v2.x).

- **M1 — Capture core:** done — region / full screen / window capture (click-to-pick + window list), configurable delay, system tray, recent-captures library (auto-save, max 100, SQLite index), configurable filename template
- **M2 — Editor & privacy:** done — arrows, shapes, text, crop, blur/pixelate/blackout, undo, PNG metadata stripping
- **M3 — OCR:** done — pluggable `IOcrProvider`, local RapidOCR/ONNX engine (PP-OCRv5 Latin, bundled models) with Windows OCR fallback, "Copy text", OCR search in history
- **M4 — Export & sharing:** done — PNG/JPG/WebP export, filename templates, generic HTTP / webhook / S3 (SigV4) uploaders, DPAPI-protected tokens
- **M5 — Branding & UX:** done — polished dark theme and dark context menus, custom icon, first-run onboarding guide, live i18n (English / pt-PT / automatic), language & library settings
- **M6 — Advanced:** done — scrolling window capture with overlap stitching, native animated GIF region recording (GIF89a/LZW), capture recipes, CLI (`--capture` / `--ocr`) and MCP stdio server (`--mcp`)
- **M7 — Distribution & polish (v1.0.0):** done — run-at-Windows-startup setting, self-contained single-file `win-x64` publish, Inno Setup installer, GitLab CI + GitHub Actions CI/Release, full EN/pt-PT localization including editor and overlays
- **M8 — Configurable global hotkeys:** done — user-defined capture shortcuts (region / full screen / window) with parsing, conflict detection, live validation, persisted in `settings.json`, reflected across the main window, onboarding and status line
- **M9 — Editor power tools:** done — redo stack (Ctrl+Y) and translucent highlight annotation tool, EN/pt-PT localized
- **v1.1.1 — Hotfix release:** done — real `{counter}` (and `{counter:000}`) filename tokens persisted after actual saves (cancelled dialogs never consume numbers), CLI `--out` respects target format and refuses overwriting without `--force`, history size limit applies immediately on saving Settings, Recent library search matches window title, mode, filename and date as well as OCR text, atomic `settings.json` writes, Editor asks before discarding unsaved edits on Cancel/Esc, modifier-less `PrintScreen` and `F1`–`F12` allowed in hotkeys, release script reads version from `.csproj` and finds Inno Setup installed per-user (`%LOCALAPPDATA%\Programs\Inno Setup 6`), and fixed invalid `RestartApplications` value in `installer/PrintSync.iss` so Inno Setup 6 compiles the installer end-to-end.
- **M10 — Foundations (v1.2.0):** done — daily redacted file logging + Log Viewer + Copy diagnostics + global exception dialog, single-instance Mutex + Named Pipe IPC (`--exit`, `--reload`, `open_file`/`show` forwarding, `--data-dir` isolation), live `settings.json` hot-reload, Inno Setup graceful `--exit` pre-install hook, `PerMonitorV2` manifest, tabbed Settings window, press-to-capture Hotkeys v2 with Last Region / Active Window / Clipboard Image shortcuts, Greenshot preset and external-conflict reporting.
- **M11 — Daily capture v2 (v1.3.0):** done — region overlay v2 with `Adjusting` state, resize/move handles, arrow nudging, Shift/Tab aspect ratios, two-stage Esc and pixel loupe with HEX color; Last Region monitor signature; monitor and half-screen presets + fixed monitor mode; cursor capture; Active Window capture without size filter; window capture modes (`auto`/`screen`/`printwindow`), rounded-corner transparency, crop margins and per-process rules; async window thumbnails in menus; native PNG clipboard import and WebP file open.
- **M12 — Post-capture pipeline, Picker, Tray v2 & Greenshot import (v1.4.0):** done — sequential destination pipeline with 7 built-in destinations and preview/picker/auto modes; `SaveToLibrary` safety net; smart filename tokens, legacy `${...}` conversion, 200 ms timeout TitleFix rules and `auto_rename`/`overwrite`/`ask` policies; PNG+DIB+CF_HTML clipboard; non-focus-stealing WPF toast and camera sound; Fixed Size presets; Tray v2 menu and configurable click actions; upload link history; opt-in Greenshot.ini importer with preview, IE warning and graceful session-only `CloseMainWindow()` close. **Checkpoint 1 (daily Greenshot replacement).**
- **M13 — Object editor, rich styles, color picker & zoom/pan (v1.5.0):** done — object-based `EditorDocument` v2 with shared-base-bitmap snapshots (max 50 undo steps, batched transactions, structural dirty tracking); new object kinds (Freehand, SpeechBubble with draggable tail, StepLabel, Image and Magnify rendering) plus per-object rotation, arrow head styles, shadows, fill colour, text background/alignment/wrap/font style, blur radius and pixel size overrides; Selection tool (`V`/`Esc`) with 8 resize handles, line endpoints, rotate handle and marquee selection; inline text editing (`Enter` commits, `Shift+Enter` newline, `Esc` cancels); Z-order (`Home`/`PageUp`/`PageDown`/`End` + context menu), duplicate (`Ctrl+D`), internal object clipboard (`Ctrl+C/X/V`) with OS image paste fallback, and arrow-key nudging with coalesced undo; contextual PropertiesBar with remembered per-tool styles and 16 recent colours; ColorPickerWindow with RGB/Alpha/Hex sliders, standard swatches and fullscreen eyedropper loupe; `EditorViewport` with Best Fit, cursor-anchored Ctrl+wheel zoom, pan, and Greenshot zoom presets (25–600%); non-closing Save to Library (updates the existing capture in place via `HistoryStore.UpdatePng`, no duplicate rows) and live `Exportar/Destinos` menu; double-click a Library item to edit it directly.
- **M14 — Complete editor (v1.6.0):** done — 15 tools, Highlight 4 modes, Crop confirm/AutoCrop, Resize/Rotate/Flip, Border/Drop-shadow/Torn-edge effects, `.psync` editable sidecars and templates, Insert image, Step start, Ctrl+./Ctrl+, rotate, Undo history dropdown, HTMLDATAURL clipboard.
- **M15 — Print, External commands, formats, Windows Share & Email (v1.7.0):** done — full printing with footer, external commands (MS Paint preset, ArgumentList, no shell injection), PNG/JPEG/WebP/BMP/TIFF and quality/palette controls, Windows Share (`win_share`) and Email (Outlook inline/attachment + MAPI fallback). Only M20.3 (advanced HTTP uploader) was removed by user decision; IE/MSHTML capture, visual DAG editor and third-party DLL plugin engine remain structural plan exclusions.
- **M16 — Plugin destinations, Imgur, Office (v1.8.0):** done — built-in destination modules (Settings → Plugins), Imgur with own Client-ID and upload history/deletehash, Office 5 apps via late-bound COM on STA.
- **M17 — Intelligent OCR & privacy (v1.9.0):** done — OCR boxes, automatic background Library indexing with privacy exclusions, text/regex redaction with anti-leak verification, Text mode, linear recipes v2 with hotkeys.
- **M18 — Live MCP & CLI v2 (v1.10.0):** done — 8 MCP tools bridged to the live instance via IPC with AI privacy safety, full CLI v2 (`--capture`, `--recipe`, `--with-ocr`, `--json-blocks`, etc.).
- **M19 — Themes, Quick Preferences, performance, profiles (v1.11.0):** done — Light/Dark/System live themes, Quick Preferences, CaptureWait, RDP/working-set tuning, UI Automation snapping, secret-free profile export/import.
- **M20 — QR/barcodes & Collage (v1.12.0):** done — opt-in QR scan on capture + QR insert in Editor (`ZXing.Net` Apache-2.0), simple collage builder. Advanced custom HTTP uploader (M20.3) removed by user decision.
- **v2.x — MP4 screen recording with audio:** done — H.264 MP4 via Windows Media Foundation software encoder + optional WASAPI loopback/microphone AAC, floating HUD with Pause/Resume/mute/Stop.

## Third-party libraries

All dependencies are permissively licensed. Planned/used:

| Library | License |
|---|---|
| .NET / WPF / System.Drawing.Common | MIT |
| Microsoft.Data.Sqlite | MIT |
| System.Security.Cryptography.ProtectedData | MIT |
| CommunityToolkit.Mvvm | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| RapidOcrNet | Apache-2.0 |
| RapidOCR / PaddleOCR PP-OCRv5 models (bundled in RapidOcrNet) | Apache-2.0 |
| SkiaSharp | MIT |
| ZXing.Net (core only, no bindings) | Apache-2.0 |

## License

Licensed under either of

- Apache License, Version 2.0 ([LICENSE-APACHE](LICENSE-APACHE))
- MIT license ([LICENSE-MIT](LICENSE-MIT))

at your option.

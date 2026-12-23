# PrintSync

A modern, local-first screenshot app for Windows: fast capture, a clean editor with privacy redaction, offline OCR, a searchable recent-captures library, and configurable sharing.

Built from scratch in C# / WPF on .NET 10. No code, assets or translations are copied from Greenshot; the project is an independent clean-room implementation licensed under MIT OR Apache-2.0.

## Status

All planned milestones M1 through M7 are implemented (v1.0.0), plus M8–M9 enhancements (v1.1.0), v1.1.1 fixes, M10 foundations (v1.2.0), M11 daily-capture v2 (v1.3.0), M12 post-capture pipeline (v1.4.0 — Checkpoint 1: daily replacement) and **M13 object-based editor (v1.5.0)**. Current features:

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
- OCR (Copy text button on a capture): 100% local text extraction with bundled PP-OCRv5 Latin models via RapidOCR/ONNX (Portuguese and other Latin-script languages), tuned for low latency (capped ONNX threads + parallel line recognition), with the built-in Windows OCR as automatic fallback. Recognised text is copied to the clipboard and saved with the capture so the Recent sidebar can be searched by text (case-insensitive, accent-tolerant).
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
  - **Run at Windows startup** option in Settings (HKCU Run entry, starts minimized in the tray via `--minimized`).
  - **Self-contained single-file** publish for `win-x64` (no .NET runtime required on target machines; ONNX models ship alongside the exe).
  - **Installer** (Inno Setup, `installer/PrintSync.iss`) with English / pt-PT wizard, desktop/start-menu shortcuts, optional startup entry, and "Open with PrintSync" association for PNG/JPG/WebP (`PrintSync.exe <image>` opens it in the app).
  - **CI/CD**: GitLab CI (`.gitlab-ci.yml`) and GitHub Actions (`.github/workflows/ci.yml`, `release.yml`) for build, test, portable zip and tagged releases.
  - Editor, text prompt and capture overlays are fully localized in **English** and **Português (pt-PT)**.

- **Foundations (M10 / v1.2.0):**
  - **Single-instance & IPC:** a per-profile named Mutex plus user-restricted Named Pipe server (`PipeOptions.CurrentUserOnly`, length-prefixed JSON frames up to 64 MB) prevents multiple tray instances. Launching `PrintSync.exe` again forwards `show` (or `open_file` for a file path) to the running instance; `--minimized` exits quietly. Control commands: `PrintSync.exe --exit` (gracefully shuts down the running instance — also called by the Inno Setup installer before upgrading) and `PrintSync.exe --reload` (reloads `settings.json`). `--data-dir <path>` isolates settings, library, logs, Mutex and pipe for portable/testing use.
  - **Live settings hot-reload:** editing `settings.json` on disk reloads settings and re-registers hotkeys automatically (debounced, ignored while the Settings dialog is open).
  - **Diagnostics & logs:** daily rolling logs in `%LocalAppData%\PrintSync\logs` (14-day retention, live-readable while open, automatic redaction of Bearer tokens and secret/token/password assignments), global UI/unhandled exception hooks with a details dialog (Copy details / Open logs folder), a built-in Log Viewer with text filter and auto-refresh, and a one-click **Copy diagnostics report** button in Settings.
  - **Hotkeys v2:** press-to-capture hotkey boxes (no typing; handles Alt chords delivered via `Key.System`, Esc to revert, Backspace/Delete to clear, supports Enter, arrows, Home/End, PageUp/PageDown, Insert/Delete, Minus/Equals), three additional optional hotkeys (**Last region**, **Active window**, **Clipboard image**), per-action external-conflict reporting (e.g. Win32 error `1409` when Greenshot holds `Alt+PrintScreen` without blocking other shortcuts), and a **Greenshot preset** button (`Ctrl+PrintScreen`, `Alt+Ctrl+Enter`, `Alt+PrintScreen`, `Shift+PrintScreen`). Startup hotkey failures are surfaced in the status line and logs.
  - **Tabbed Settings & Per-Monitor DPI:** Settings organized into six tabs (General, Capture, Hotkeys, Library, Recipes, Export) with a fixed Save/Cancel footer; custom capture delay in milliseconds (`DelayMilliseconds`); explicit `PerMonitorV2` DPI and `longPathAware` manifest; Onboarding opens inline over Settings without closing it or altering `DialogResult`.

- **Daily capture v2 (M11 / v1.3.0):**
  - **Region overlay v2 & pixel loupe:** pure `SelectionSession` state machine (`Idle` → `Dragging` → `Adjusting`) with an independent handles layer (8 resize handles + interior move), clamped to screen bounds, arrow keys (1 px, Shift 10 px, Ctrl to resize), `Shift` 1:1 aspect lock and `Tab` cycle (1:1, 16:9, 4:3), Enter or double-click to confirm, and two-stage Esc (clear selection first, cancel overlay on second Esc). By default mouse-up enters Adjusting mode; `SelectionImmediateOnMouseUp` restores classic instant confirm. A pixel loupe (`19×15` neighbourhood, nearest-neighbour zoom) shows the exact center pixel HEX color, physical X/Y and selection W×H, flipping automatically near screen edges.
  - **Presets, Last Region & cursor capture:** `Last region` remembers both the rectangle and monitor signature (re-validated on topology change); Fullscreen presets menu covers all monitors, primary monitor, individual monitors and left/right/top/bottom halves, plus `auto` / `fixed` monitor mode in Settings. `Capture cursor` option draws the mouse pointer at its hotspot on captures. **Active window** hotkey/menu now reads the foreground window after hiding PrintSync, ignores our own PID and applies no minimum-size filter.
  - **Window capture modes, corners & rules:** `WindowCaptureMode` (`auto`, `screen`, `printwindow`), per-process `WindowCaptureRules` (mode override + optional corner removal), transparent rounded window corners with OS-aware default radius (8 px on Windows 11, 0 on Windows 10) and configurable border crop margins. Window menus show icons immediately and fill in window thumbnails in the background (bounded concurrency, minimized windows skipped, cache disposed cleanly).
  - **Clipboard & file import:** clipboard open prefers the native `PNG` stream (with retry against clipboard locks); **Open image file...** dialog and tray/menus support PNG/JPG/WebP via `LoadBitmapAnyFormat`; overlays use `Topmost=true`.

- **Post-capture pipeline & daily replacement (M12 / v1.4.0 — Checkpoint 1):**
  - **Destination pipeline (`Services/Destinations`):** `ExportContext` + `IDestinationHandler` + sequential `DestinationDispatcher` (deterministic clipboard ordering, per-destination exception isolation logged to `AppLog`, cancellation stops chained steps). Seven built-in destinations: `open_editor` (edited image replaces the context and flows to subsequent destinations), `save_direct` (no dialog), `save_as`, `copy_image`, `copy_ocr` (OCR saved to Library + copied), `copy_path` (saves first if needed, then copies path) and `upload` (link copied + recorded in the SQLite `uploads` table; MainWindow **Uploads** button copies recent upload links).
  - **Post-capture modes:** `preview` (default for upgrades), `picker` (destination popup near cursor with thumbnail drag-and-drop, large buttons, `1`–`9` keyboard shortcuts, `Esc`/`Deactivated` closes without running extra destinations and keeps MainWindow hidden) and `auto` (user-ordered `AutoPostDestinations` list). `SaveToLibrary` (default on) always keeps a safety copy in Library even when the Picker is dismissed. Recipes and Tray support the new post-actions (`picker`, `save_direct`, `upload`). Foreground window `Title`/`AppName` are captured **before** `Hide()`.
  - **Smart filenames & collision policy:** `FilenameTemplate` with `{date:FORMAT}`, `{counter}`/`{counter:000}`, `{title}`, `{app}`, `{mode}`, `{width}`, `{height}`, `{machine}`, `{user}`, legacy tokens and automatic conversion of Greenshot `${capturetime:d"..."}`, `${title}`, `${NUM}` patterns. `TitleFixRules` regex cleanup (case-insensitive, **200 ms timeout**, invalid patterns ignored) with editable rule list and live preview in Settings. `SanitizeFileName` strips control/invisible RTL spoofing characters, normalizes Form C, trims trailing dots/spaces, prefixes Windows reserved names (`CON`, `NUL`, `LPT1`…), caps length at 120 chars while keeping PT accents. `OutputFileIfExists` supports `auto_rename` (`name (1).png`), `overwrite` and `ask`. Counter advances only after a successful save. **Output folder** (`OutputDirectory`, default Desktop) is distinct from the capture-history **Library** (`%LocalAppData%\PrintSync\Library`, disk usage shown in Settings).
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

> Plano de implementação detalhado para paridade com o Greenshot 1.3.328 e próximos diferenciadores: [`IMPLEMENTATION_PLAN.md`](IMPLEMENTATION_PLAN.md) (`v1.1.1` hotfix + M10–M20).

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

## License

Licensed under either of

- Apache License, Version 2.0 ([LICENSE-APACHE](LICENSE-APACHE))
- MIT license ([LICENSE-MIT](LICENSE-MIT))

at your option.

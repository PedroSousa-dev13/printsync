# PrintSync

A modern, local-first screenshot app for Windows: fast capture, a clean editor with privacy redaction, offline OCR, a searchable recent-captures library, and configurable sharing.

Built from scratch in C# / WPF on .NET 10. No code, assets or translations are copied from Greenshot; the project is an independent clean-room implementation licensed under MIT OR Apache-2.0.

## Status

Active development — milestones M1 through M5 complete. Current features:

- Region capture with a full-desktop selection overlay (multi-monitor virtual screen)
- Full-screen capture
- Window capture: click-to-pick overlay (highlights the window under the cursor) and a window list in the Window menu and tray menu
- Configurable capture delay (Off / 2 / 5 / 10 s) with an on-screen countdown
- Preview, copy image to clipboard, save as PNG (configurable filename template)
- Recent-captures library: every capture is auto-saved to `%LocalAppData%\PrintSync\Library` and indexed in SQLite (newest 100 kept, oldest removed first)
- System tray icon: closing the window hides to tray; right-click for capture modes, delay, settings, show and explicit Exit
- Global hotkeys: `Ctrl+Shift+S` (region), `Ctrl+Shift+F` (full screen), `Ctrl+Shift+W` (window picker)
- Optional Print Screen takeover (Settings → Print Screen key, off by default): pauses Windows' "Print screen opens Snipping Tool" shortcut and maps Print Screen to Region (default), Full screen or Window capture. Turning the option off restores the previous Windows setting.
- Editor & privacy (Edit button on a capture): non-destructive annotations (arrow, rectangle, ellipse, line, text with colour swatches), crop, and privacy redaction with blur, pixelate and blackout; undo (Ctrl+Z); edited captures are auto-saved to the library and all exported PNGs have ancillary metadata chunks stripped (text, EXIF, timestamps, colour profiles).
- OCR (Copy text button on a capture): 100% local text extraction with bundled PP-OCRv5 Latin models via RapidOCR/ONNX (Portuguese and other Latin-script languages), tuned for low latency (capped ONNX threads + parallel line recognition), with the built-in Windows OCR as automatic fallback. Recognised text is copied to the clipboard and saved with the capture so the Recent sidebar can be searched by text (case-insensitive, accent-tolerant).
- Export & sharing: Save as PNG, JPEG or WebP (default format in Settings, filename templates); Upload to a generic HTTP multipart endpoint, a JSON webhook (base64 data URI) or an S3-compatible bucket (AWS Signature V4, path-style). Bearer tokens and S3 secret keys are encrypted at rest with Windows DPAPI (current user); the Upload button copies the returned link to the clipboard.

- Branding & UX (M5): custom multi-resolution app icon (executable, windows, tray and sidebar), refined dark theme (text inputs, tooltips, and dark context menus for both in-app menus and the system tray), first-run welcome/onboarding guide (reopenable from Settings), live UI language switching between **English** and **Português (pt-PT)** (plus automatic Windows language detection) and configurable library history size with a shortcut to open the local library folder.

See the roadmap below for what comes next.

## Requirements

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) to build from source

## Build and run

```powershell
dotnet build PrintSync.slnx
dotnet test PrintSync.slnx
dotnet run --project src/PrintSync/PrintSync.csproj
```

## Roadmap

- **M1 — Capture core:** done — region / full screen / window capture (click-to-pick + window list), configurable delay, system tray, recent-captures library (auto-save, max 100, SQLite index), configurable filename template
- **M2 — Editor & privacy:** done — arrows, shapes, text, crop, blur/pixelate/blackout, undo, PNG metadata stripping
- **M3 — OCR:** done — pluggable `IOcrProvider`, local RapidOCR/ONNX engine (PP-OCRv5 Latin, bundled models) with Windows OCR fallback, "Copy text", OCR search in history
- **M4 — Export & sharing:** done — PNG/JPG/WebP export, filename templates, generic HTTP / webhook / S3 (SigV4) uploaders, DPAPI-protected tokens
- **M5 — Branding & UX:** done — polished dark theme and dark context menus, custom icon, first-run onboarding guide, live i18n (English / pt-PT / automatic), language & library settings
- **M6 — Advanced:** scrolling capture, GIF/video clips, recipes, CLI/MCP integration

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

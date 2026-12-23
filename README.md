# PrintSync

A modern, local-first screenshot app for Windows: fast capture, a clean editor with privacy redaction, offline OCR, a searchable recent-captures library, and configurable sharing.

Built from scratch in C# / WPF on .NET 10. No code, assets or translations are copied from Greenshot; the project is an independent clean-room implementation licensed under MIT OR Apache-2.0.

## Status

Early development (v0.1 scaffold). Current prototype:

- Region capture with a full-desktop selection overlay (multi-monitor virtual screen)
- Full-screen capture
- Preview, copy image to clipboard, save as PNG
- Global hotkeys: `Ctrl+Shift+S` (region), `Ctrl+Shift+F` (full screen)

See the roadmap below for what comes next.

## Requirements

- Windows 10 / 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/) to build from source

## Build and run

```powershell
dotnet build PrintSync.slnx
dotnet run --project src/PrintSync/PrintSync.csproj
```

## Roadmap

- **M1 — Capture core:** region / full screen / window capture (click-to-pick + window list), configurable delay, system tray, recent-captures library (auto-save, max 100, SQLite index)
- **M2 — Editor & privacy:** arrows, shapes, text, crop, blur/pixelate/blackout, undo, metadata stripping
- **M3 — OCR:** pluggable `IOcrProvider`, local RapidOCR/ONNX engine (pt-PT), "Copy text", OCR search in history
- **M4 — Export & sharing:** PNG/JPG/WebP, filename templates, generic HTTP/S3/webhook uploaders, DPAPI-protected tokens
- **M5 — Branding & UX:** polished dark theme, own icon, onboarding, i18n (pt-PT), settings
- **M6 — Advanced:** scrolling capture, GIF/video clips, recipes, CLI/MCP integration

## Third-party libraries

All dependencies are permissively licensed. Planned/used:

| Library | License |
|---|---|
| .NET / WPF / System.Drawing.Common | MIT |
| Microsoft.Data.Sqlite | MIT |
| CommunityToolkit.Mvvm | MIT |
| Microsoft.ML.OnnxRuntime | MIT |
| RapidOCR / PaddleOCR models | Apache-2.0 (model weights to be verified) |

## License

Licensed under either of

- Apache License, Version 2.0 ([LICENSE-APACHE](LICENSE-APACHE))
- MIT license ([LICENSE-MIT](LICENSE-MIT))

at your option.

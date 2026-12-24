using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using PrintSync.Services.Capture;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Mcp;

/// <summary>
/// MCP tools exposed by PrintSync: screen/window/last-region/clipboard capture (with saved PNG,
/// optional Library save and privacy redaction), window/monitor listing, offline OCR and recipes.
/// </summary>
public sealed class PrintSyncTools : IDisposable
{
    public const int DefaultMaxBase64Length = 40 * 1024 * 1024;
    public const int PreviewMaxWidth = 1280;
    public const int CaptureRetentionDays = 7;
    public const string CaptureFolderName = "McpCaptures";

    public const string ToolsJson = """
        [
          {
            "name": "capture_screen",
            "description": "Capture the screen (whole virtual desktop, one monitor or a region), save it as a PNG file and return the path plus a preview image.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "monitor": { "type": "integer", "description": "Monitor index from list_windows (omit for the whole virtual desktop)" },
                "region": {
                  "type": "object",
                  "properties": {
                    "x": { "type": "integer" },
                    "y": { "type": "integer" },
                    "width": { "type": "integer" },
                    "height": { "type": "integer" }
                  },
                  "required": ["x", "y", "width", "height"],
                  "additionalProperties": false
                },
                "include_cursor": { "type": "boolean", "description": "Draw the mouse cursor (default: PrintSync setting)" },
                "save_to_library": { "type": "boolean", "description": "Add the capture to the PrintSync Library (default true)" },
                "redact_sensitive_windows": { "type": "boolean", "description": "Paint black boxes over protected processes visible in the capture (default false; a warning is always returned)" }
              },
              "additionalProperties": false
            }
          },
          {
            "name": "capture_window",
            "description": "Capture a single window without stealing focus. Provide exactly one of window_id (from list_windows), title_regex or process_name. Protected processes are blocked.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "window_id": { "type": "string", "description": "Stable window id from list_windows" },
                "title_regex": { "type": "string", "description": "Regular expression matched against window titles (200 ms timeout)" },
                "process_name": { "type": "string", "description": "Process name without .exe" },
                "include_cursor": { "type": "boolean" },
                "save_to_library": { "type": "boolean" }
              },
              "additionalProperties": false
            }
          },
          {
            "name": "capture_last_region",
            "description": "Repeat the last region capture saved in PrintSync settings.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "include_cursor": { "type": "boolean" },
                "save_to_library": { "type": "boolean" },
                "redact_sensitive_windows": { "type": "boolean" }
              },
              "additionalProperties": false
            }
          },
          {
            "name": "capture_clipboard",
            "description": "Capture the image currently on the Windows clipboard.",
            "inputSchema": {
              "type": "object",
              "properties": { "save_to_library": { "type": "boolean" } },
              "additionalProperties": false
            }
          },
          {
            "name": "list_windows",
            "description": "List visible top-level windows (with stable ids for capture_window) and monitors.",
            "inputSchema": {
              "type": "object",
              "properties": { "include_minimized": { "type": "boolean" } },
              "additionalProperties": false
            }
          },
          {
            "name": "ocr_image",
            "description": "Extract text locally (offline OCR) from a PNG/JPEG file path or base64-encoded PNG image.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Absolute path to an image file" },
                "image_base64": { "type": "string", "description": "Base64-encoded PNG image bytes (max 40 MB)" },
                "include_boxes": { "type": "boolean", "description": "Return JSON text with text blocks and coordinates" }
              },
              "additionalProperties": false
            }
          },
          {
            "name": "list_recipes",
            "description": "List recipes that are enabled for AI assistants via MCP.",
            "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false }
          },
          {
            "name": "run_recipe",
            "description": "Run a PrintSync recipe by name or id. Only recipes enabled for MCP can be run; interactive recipes require explicit permission in settings.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "recipe": { "type": "string", "description": "Recipe name or id (see list_recipes)" }
              },
              "required": ["recipe"],
              "additionalProperties": false
            }
          }
        ]
        """;

    private static readonly JsonElement EmptyArgs = JsonDocument.Parse("{}").RootElement.Clone();

    private readonly OcrService _ocr;
    private readonly bool _ownsOcr;
    private readonly McpToolHost _host;
    private readonly WindowSessionRegistry _windows;

    /// <summary>Maximum accepted length of the image_base64 argument (overridable in tests).</summary>
    public int MaxBase64Length { get; init; } = DefaultMaxBase64Length;

    public PrintSyncTools(OcrService? ocr = null, McpToolHost? host = null, WindowSessionRegistry? windows = null)
    {
        _ownsOcr = ocr is null;
        _ocr = ocr ?? OcrService.CreateDefault();
        _host = host ?? new McpToolHost();
        _windows = windows ?? new WindowSessionRegistry();
    }

    public async Task<JsonNode> CallAsync(string toolName, JsonElement args, string? clientName = null)
    {
        _ = clientName;
        try
        {
            AppSettings settings = _host.SettingsProvider() ?? new AppSettings();
            if (!settings.McpEnabled)
                return Error(Localization.Localizer.Instance.Get("Mcp_DisabledMessage"));

            if (args.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) args = EmptyArgs;
            if (args.ValueKind != JsonValueKind.Object) return Error("Arguments must be a JSON object.");

            return toolName switch
            {
                "capture_screen" => await CaptureScreenAsync(args, settings).ConfigureAwait(false),
                "capture_window" => await CaptureWindowAsync(args, settings).ConfigureAwait(false),
                "capture_last_region" => await CaptureLastRegionAsync(args, settings).ConfigureAwait(false),
                "capture_clipboard" => await CaptureClipboardAsync(args, settings).ConfigureAwait(false),
                "list_windows" => ListWindows(args),
                "ocr_image" => await OcrImageAsync(args).ConfigureAwait(false),
                "list_recipes" => ListRecipes(settings),
                "run_recipe" => await RunRecipeAsync(args, settings).ConfigureAwait(false),
                _ => Error($"Unknown tool: {toolName}")
            };
        }
        catch (Exception ex)
        {
            return Error(ex.Message);
        }
    }

    // ----- Capture tools -----

    private async Task<JsonNode> CaptureScreenAsync(JsonElement args, AppSettings settings)
    {
        bool includeCursor = GetBool(args, "include_cursor", settings.CaptureMousepointer);
        Rectangle rect;

        if (args.TryGetProperty("region", out JsonElement regionEl) && regionEl.ValueKind != JsonValueKind.Null)
        {
            string? regionError = null;
            if (regionEl.ValueKind != JsonValueKind.Object || !TryParseRegion(regionEl, out rect, out regionError))
                return Error(regionError ?? "region requires integer x, y, width and height.");
        }
        else if (GetInt(args, "monitor") is int monitorIndex)
        {
            MonitorInfo? monitor = _host.MonitorsProvider().FirstOrDefault(m => m.Index == monitorIndex);
            if (monitor is null)
                return Error($"Monitor {monitorIndex} was not found. Call list_windows to see monitor indexes.");
            rect = monitor.Bounds;
        }
        else
        {
            rect = new Rectangle(
                WindowCapture.VirtualScreenX,
                WindowCapture.VirtualScreenY,
                WindowCapture.VirtualScreenWidth,
                WindowCapture.VirtualScreenHeight);
        }

        using Bitmap bitmap = _host.CaptureRegion(rect, includeCursor);
        List<WindowInfo> sensitive = McpPrivacy.FindSensitiveWindows(_host.WindowsProvider(), settings, rect);
        return await FinalizeCaptureAsync(bitmap, rect, "screen", "MCP screen capture", "", args, settings, sensitive, allowRedact: true).ConfigureAwait(false);
    }

    private async Task<JsonNode> CaptureWindowAsync(JsonElement args, AppSettings settings)
    {
        string? windowId = GetString(args, "window_id")?.Trim();
        string? titleRegex = GetString(args, "title_regex");
        string? processName = GetString(args, "process_name")?.Trim();
        int provided = (string.IsNullOrWhiteSpace(windowId) ? 0 : 1)
            + (string.IsNullOrWhiteSpace(titleRegex) ? 0 : 1)
            + (string.IsNullOrWhiteSpace(processName) ? 0 : 1);
        if (provided != 1)
            return Error("Provide exactly one of window_id, title_regex or process_name.");

        WindowInfo? target;
        if (!string.IsNullOrWhiteSpace(windowId))
        {
            if (!_windows.TryResolve(windowId, out IntPtr handle, out string? idError))
                return Error(idError ?? "Unknown window id.");
            target = _host.ResolveWindow(handle);
            if (target is null)
                return Error($"Window '{windowId}' is no longer available. Call list_windows again.");
        }
        else if (!string.IsNullOrWhiteSpace(titleRegex))
        {
            Regex regex;
            try
            {
                regex = new Regex(titleRegex, RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200));
            }
            catch (ArgumentException ex)
            {
                return Error($"Invalid title_regex: {ex.Message}");
            }

            target = null;
            foreach (WindowInfo window in _host.WindowsProvider())
            {
                try
                {
                    if (regex.IsMatch(window.Title ?? ""))
                    {
                        target = window;
                        break;
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    // Skip slow-matching windows; regex timeout keeps this bounded.
                }
            }
            if (target is null) return Error($"No window title matches '{titleRegex}'.");
        }
        else
        {
            string process = processName!;
            if (process.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) process = process[..^4];
            target = _host.WindowsProvider().FirstOrDefault(w =>
                string.Equals(w.ProcessName, process, StringComparison.OrdinalIgnoreCase));
            if (target is null) return Error($"No window found for process '{process}'.");
        }

        if (PrivacyRules.IsSensitiveProcess(settings, target.ProcessName, target.Title))
            return Error($"Capture blocked by privacy settings for the protected process '{target.ProcessName}'.");

        bool includeCursor = GetBool(args, "include_cursor", settings.CaptureMousepointer);
        Rectangle rect = target.Rect;
        using Bitmap bitmap = _host.CaptureWindow(target, settings);
        if (includeCursor && !settings.CaptureMousepointer)
        {
            Rectangle effective = WindowCapture.GetEffectiveScreenRect(rect, settings);
            CursorCapture.DrawCursorOnBitmap(bitmap, effective);
        }
        return await FinalizeCaptureAsync(bitmap, rect, "window", target.Title ?? "", target.ProcessName, args, settings).ConfigureAwait(false);
    }

    private async Task<JsonNode> CaptureLastRegionAsync(JsonElement args, AppSettings settings)
    {
        var virtualBounds = new Rectangle(
            WindowCapture.VirtualScreenX,
            WindowCapture.VirtualScreenY,
            WindowCapture.VirtualScreenWidth,
            WindowCapture.VirtualScreenHeight);
        if (!PixelRegionHelper.TryParse(settings.LastCapturedRegion, out Rectangle region) ||
            PixelRegionHelper.Intersect(region, virtualBounds) is not Rectangle clipped)
            return Error("No last captured region is available. Capture a region in PrintSync first.");

        bool includeCursor = GetBool(args, "include_cursor", settings.CaptureMousepointer);
        using Bitmap bitmap = _host.CaptureRegion(clipped, includeCursor);
        List<WindowInfo> sensitive = McpPrivacy.FindSensitiveWindows(_host.WindowsProvider(), settings, clipped);
        return await FinalizeCaptureAsync(bitmap, clipped, "last_region", "MCP last region", "", args, settings, sensitive, allowRedact: true).ConfigureAwait(false);
    }

    private async Task<JsonNode> CaptureClipboardAsync(JsonElement args, AppSettings settings)
    {
        byte[]? bytes = await _host.ClipboardImageProvider().ConfigureAwait(false);
        if (bytes is null || bytes.Length == 0)
            return Error("The clipboard does not contain an image.");
        using var bitmap = new Bitmap(new MemoryStream(bytes, writable: false));
        var rect = new Rectangle(0, 0, bitmap.Width, bitmap.Height);
        return await FinalizeCaptureAsync(bitmap, rect, "clipboard", "MCP clipboard image", "", args, settings).ConfigureAwait(false);
    }

    private async Task<JsonNode> FinalizeCaptureAsync(
        Bitmap bitmap,
        Rectangle screenRect,
        string mode,
        string title,
        string processName,
        JsonElement args,
        AppSettings settings,
        IReadOnlyList<WindowInfo>? sensitiveWindows = null,
        bool allowRedact = false)
    {
        _ = settings;
        var warnings = new List<string>();
        int redacted = 0;

        if (allowRedact && sensitiveWindows is { Count: > 0 })
        {
            string names = string.Join(", ", sensitiveWindows
                .Select(w => w.ProcessName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase));
            if (names.Length == 0) names = "protected";
            if (GetBool(args, "redact_sensitive_windows", false))
            {
                redacted = McpPrivacy.RedactRectangles(bitmap, screenRect.X, screenRect.Y, sensitiveWindows.Select(w => w.Rect));
                warnings.Add($"Redacted {redacted} protected window(s): {names}");
            }
            else
            {
                warnings.Add($"Capture includes protected processes: {names}");
            }
        }

        byte[] png = ScreenCapture.ToPng(bitmap);
        string dir = _host.CaptureDirectoryProvider();
        Directory.CreateDirectory(dir);
        CleanupOldCaptures(dir);
        string path = Path.Combine(dir, $"{mode}_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
        await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);

        bool savedToLibrary = false;
        long? libraryId = null;
        if (GetBool(args, "save_to_library", true) && _host.LibrarySaver is not null)
        {
            try
            {
                CaptureRecord? record = _host.LibrarySaver(png, bitmap.Width, bitmap.Height, "MCP", title, processName ?? "");
                if (record is not null)
                {
                    savedToLibrary = true;
                    libraryId = record.Id;
                }
            }
            catch (Exception ex)
            {
                warnings.Add($"Library save failed: {ex.Message}");
            }
        }

        var summary = new JsonObject
        {
            ["path"] = path,
            ["width"] = bitmap.Width,
            ["height"] = bitmap.Height,
            ["format"] = "png",
            ["mimeType"] = "image/png",
            ["mode"] = mode,
            ["savedToLibrary"] = savedToLibrary
        };
        if (libraryId is long id) summary["libraryId"] = id;
        if (redacted > 0) summary["redactedSensitiveWindows"] = redacted;
        if (warnings.Count > 0) summary["warning"] = string.Join(" | ", warnings);

        byte[] previewPng = BuildPreview(bitmap);
        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = summary.ToJsonString() },
                new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(previewPng), ["mimeType"] = "image/png" }
            },
            ["isError"] = false
        };
    }

    private static byte[] BuildPreview(Bitmap bitmap)
    {
        if (bitmap.Width <= PreviewMaxWidth) return ScreenCapture.ToPng(bitmap);
        int height = Math.Max(1, bitmap.Height * PreviewMaxWidth / bitmap.Width);
        using var thumb = new Bitmap(PreviewMaxWidth, height);
        using (Graphics g = Graphics.FromImage(thumb))
            g.DrawImage(bitmap, 0, 0, thumb.Width, thumb.Height);
        return ScreenCapture.ToPng(thumb);
    }

    private static void CleanupOldCaptures(string directory)
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-CaptureRetentionDays);
            foreach (string file in Directory.EnumerateFiles(directory, "*.png"))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) < cutoff) File.Delete(file);
                }
                catch
                {
                    // Best-effort cleanup: a locked file is retried on the next capture.
                }
            }
        }
        catch
        {
            // Directory enumeration issues must never break a capture.
        }
    }

    // ----- Window/monitor listing -----

    private JsonNode ListWindows(JsonElement args)
    {
        bool includeMinimized = GetBool(args, "include_minimized", false);
        WindowInfo? active = _host.ActiveWindowProvider();

        var windowsJson = new JsonArray();
        foreach (WindowInfo window in _host.WindowsProvider())
        {
            bool minimized = window.IsMinimized || WindowCapture.IsWindowMinimized(window.Handle);
            if (minimized && !includeMinimized) continue;
            string id = _windows.Register(window.Handle);
            windowsJson.Add(new JsonObject
            {
                ["id"] = id,
                ["title"] = window.Title ?? "",
                ["processName"] = window.ProcessName ?? "",
                ["bounds"] = BoundsNode(window.Rect),
                ["minimized"] = minimized,
                ["active"] = active is not null && active.Handle == window.Handle
            });
        }

        var monitorsJson = new JsonArray();
        foreach (MonitorInfo monitor in _host.MonitorsProvider())
        {
            monitorsJson.Add(new JsonObject
            {
                ["index"] = monitor.Index,
                ["bounds"] = BoundsNode(monitor.Bounds),
                ["primary"] = monitor.IsPrimary,
                ["dpi"] = monitor.DpiScale
            });
        }

        var payload = new JsonObject { ["windows"] = windowsJson, ["monitors"] = monitorsJson };
        return TextResult(payload.ToJsonString());
    }

    private static JsonObject BoundsNode(Rectangle rect) => new()
    {
        ["x"] = rect.X,
        ["y"] = rect.Y,
        ["width"] = rect.Width,
        ["height"] = rect.Height
    };

    // ----- OCR -----

    private async Task<JsonNode> OcrImageAsync(JsonElement args)
    {
        byte[] bytes;
        string? base64 = GetString(args, "image_base64");
        if (!string.IsNullOrWhiteSpace(base64))
        {
            if (base64.Length > MaxBase64Length)
                return Error($"image_base64 is too large ({base64.Length} characters; limit {MaxBase64Length}).");
            try
            {
                bytes = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                return Error("image_base64 is not valid base64.");
            }
        }
        else
        {
            string? path = GetString(args, "path");
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return Error("Provide an existing 'path' or 'image_base64'.");
            bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
        }

        OcrResult result = await _ocr.RecognizeAsync(bytes).ConfigureAwait(false);
        if (!GetBool(args, "include_boxes", false))
            return TextResult(result.Text);

        var blocks = new JsonArray();
        foreach (OcrBlock block in result.Blocks)
        {
            blocks.Add(new JsonObject
            {
                ["text"] = block.Text,
                ["x"] = Math.Round(block.X, 2),
                ["y"] = Math.Round(block.Y, 2),
                ["width"] = Math.Round(block.Width, 2),
                ["height"] = Math.Round(block.Height, 2),
                ["confidence"] = block.Confidence.HasValue ? JsonValue.Create(Math.Round(block.Confidence.Value, 4)) : null
            });
        }
        var payload = new JsonObject
        {
            ["text"] = result.Text ?? "",
            ["provider"] = result.ProviderName ?? "",
            ["width"] = result.ImageWidth,
            ["height"] = result.ImageHeight,
            ["blocks"] = blocks
        };
        return TextResult(payload.ToJsonString());
    }

    // ----- Recipes -----

    /// <summary>True when the recipe needs user interaction (interactive region/window capture or a blocking prompt).</summary>
    public static bool IsInteractiveRecipe(CaptureRecipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        foreach (RecipeStep step in RecipeMigrator.ToSteps(recipe))
        {
            if (step.Type == RecipeStep.TypeCapture && (step.Mode is "region" or "window")) return true;
            if (step.Type == RecipeStep.TypeUserPrompt && !step.AutoConfirmInHeadless) return true;
        }
        return false;
    }

    private static JsonNode ListRecipes(AppSettings settings)
    {
        var recipes = new JsonArray();
        foreach (CaptureRecipe recipe in settings.Recipes)
        {
            if (!recipe.McpEnabled) continue;
            var steps = new JsonArray();
            foreach (RecipeStep step in RecipeMigrator.ToSteps(recipe))
                steps.Add(JsonValue.Create(step.Describe()));
            recipes.Add(new JsonObject
            {
                ["id"] = recipe.Id,
                ["name"] = recipe.Name,
                ["hotkey"] = recipe.Hotkey,
                ["interactive"] = IsInteractiveRecipe(recipe),
                ["steps"] = steps
            });
        }
        var payload = new JsonObject { ["recipes"] = recipes };
        return TextResult(payload.ToJsonString());
    }

    private async Task<JsonNode> RunRecipeAsync(JsonElement args, AppSettings settings)
    {
        string name = (GetString(args, "recipe") ?? "").Trim();
        if (name.Length == 0)
            return Error("Argument 'recipe' is required. Call list_recipes to see available recipes.");

        CaptureRecipe? recipe = settings.Recipes.FirstOrDefault(r =>
            r.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            r.Id.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (recipe is null)
            return Error($"Recipe '{name}' was not found. Call list_recipes to see available recipes.");
        if (!recipe.McpEnabled)
            return Error($"Recipe '{recipe.Name}' is not enabled for MCP. Enable 'Allow AI assistants to run this recipe via MCP' in the recipe settings.");

        bool interactive = IsInteractiveRecipe(recipe);
        if (interactive && !settings.McpAllowInteractiveRecipes)
            return Error($"Recipe '{recipe.Name}' contains interactive steps (region/window selection or prompts) and interactive recipes via MCP are disabled in PrintSync settings.");
        if (interactive && !_host.SupportsInteractiveRecipes)
            return Error("Interactive recipes require the PrintSync desktop app to be running.");
        if (_host.RecipeRunner is null)
            return Error("Recipe execution requires the PrintSync desktop app to be running.");

        RecipeRunResult result = await _host.RecipeRunner(recipe.Clone()).ConfigureAwait(false);

        var steps = new JsonArray();
        foreach (RecipeStepLog log in result.StepsLog)
        {
            steps.Add(new JsonObject
            {
                ["index"] = log.Index,
                ["type"] = log.Type,
                ["status"] = log.Status,
                ["message"] = log.Message,
                ["elapsedMs"] = log.ElapsedMs
            });
        }
        var payload = new JsonObject
        {
            ["ok"] = result.Success,
            ["recipe"] = recipe.Name,
            ["cancelled"] = result.Cancelled,
            ["error"] = result.Error,
            ["savedPath"] = result.SavedPath,
            ["url"] = result.Url,
            ["text"] = result.TextResult,
            ["emergencySaved"] = result.EmergencySaved,
            ["steps"] = steps
        };

        var content = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = payload.ToJsonString() });
        if (result.ImagePng is { Length: > 0 } png && TryBuildPreviewFromPng(png, out byte[]? preview))
        {
            content.Add(new JsonObject
            {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(preview!),
                ["mimeType"] = "image/png"
            });
        }
        return new JsonObject
        {
            ["content"] = content,
            ["isError"] = !result.Success
        };
    }

    private static bool TryBuildPreviewFromPng(byte[] png, out byte[]? preview)
    {
        preview = null;
        try
        {
            using var bitmap = new Bitmap(new MemoryStream(png, writable: false));
            preview = BuildPreview(bitmap);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // ----- Helpers -----

    private static JsonNode TextResult(string text) => new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = false
    };

    private static JsonNode Error(string message) => new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true
    };

    private static bool TryParseRegion(JsonElement element, out Rectangle rect, out string? error)
    {
        rect = Rectangle.Empty;
        error = null;
        if (!TryGetInt(element, "x", out int x) || !TryGetInt(element, "y", out int y) ||
            !TryGetInt(element, "width", out int width) || !TryGetInt(element, "height", out int height))
        {
            error = "region requires integer x, y, width and height.";
            return false;
        }
        if (width <= 0 || height <= 0 || width > 100_000 || height > 100_000)
        {
            error = "region width and height must be between 1 and 100000.";
            return false;
        }
        rect = new Rectangle(x, y, width, height);
        return true;
    }

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(name, out JsonElement prop) &&
            prop.ValueKind == JsonValueKind.Number &&
            prop.TryGetInt32(out value);
    }

    private static int? GetInt(JsonElement args, string name) =>
        TryGetInt(args, name, out int value) ? value : null;

    private static bool GetBool(JsonElement args, string name, bool fallback)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out JsonElement prop)) return fallback;
        if (prop.ValueKind == JsonValueKind.True) return true;
        if (prop.ValueKind == JsonValueKind.False) return false;
        return fallback;
    }

    private static string? GetString(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object &&
        args.TryGetProperty(name, out JsonElement prop) &&
        prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    public void Dispose()
    {
        if (_ownsOcr) _ocr.Dispose();
    }
}

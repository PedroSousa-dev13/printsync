using System.Drawing;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Mcp;

/// <summary>Concrete MCP tools exposed by PrintSync: screen capture (with saved PNG) and offline OCR.</summary>
public sealed class PrintSyncTools : IDisposable
{
    public const string ToolsJson = """
        [
          {
            "name": "capture_screen",
            "description": "Capture the full Windows virtual screen, save it as a PNG file and return the path plus a preview image.",
            "inputSchema": { "type": "object", "properties": {}, "additionalProperties": false }
          },
          {
            "name": "ocr_image",
            "description": "Extract text locally (offline OCR) from a PNG/JPEG file path or base64-encoded PNG image.",
            "inputSchema": {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "Absolute path to an image file" },
                "image_base64": { "type": "string", "description": "Base64-encoded PNG image bytes" }
              }
            }
          }
        ]
        """;

    private readonly OcrService _ocr = OcrService.CreateDefault();

    public async Task<JsonNode> CallAsync(string toolName, JsonElement args)
    {
        switch (toolName)
        {
            case "capture_screen":
            {
                using Bitmap screen = ScreenCapture.CaptureVirtualScreen();
                byte[] png = ScreenCapture.ToPng(screen);
                string dir = Path.Combine(AppSettings.DataDirectory, "McpCaptures");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, $"screen_{DateTime.Now:yyyyMMdd_HHmmss_fff}.png");
                await File.WriteAllBytesAsync(path, png).ConfigureAwait(false);

                byte[] previewPng = png;
                if (screen.Width > 1280)
                {
                    using var thumb = new Bitmap(1280, Math.Max(1, screen.Height * 1280 / screen.Width));
                    using (var g = Graphics.FromImage(thumb)) g.DrawImage(screen, 0, 0, thumb.Width, thumb.Height);
                    using var ms = new MemoryStream();
                    thumb.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    previewPng = ms.ToArray();
                }

                string summary = JsonSerializer.Serialize(new { path, width = screen.Width, height = screen.Height });
                return new JsonObject
                {
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = summary },
                        new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(previewPng), ["mimeType"] = "image/png" }
                    },
                    ["isError"] = false
                };
            }
            case "ocr_image":
            {
                byte[] bytes;
                if (args.TryGetProperty("image_base64", out JsonElement b64) && !string.IsNullOrWhiteSpace(b64.GetString()))
                    bytes = Convert.FromBase64String(b64.GetString()!);
                else if (args.TryGetProperty("path", out JsonElement p) && File.Exists(p.GetString()))
                    bytes = await File.ReadAllBytesAsync(p.GetString()!).ConfigureAwait(false);
                else
                    throw new ArgumentException("Provide an existing 'path' or 'image_base64'.");

                OcrResult result = await _ocr.RecognizeAsync(bytes).ConfigureAwait(false);
                return new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.Text }),
                    ["isError"] = false
                };
            }
            default:
                return new JsonObject
                {
                    ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"Unknown tool: {toolName}" }),
                    ["isError"] = true
                };
        }
    }

    public void Dispose() => _ocr.Dispose();
}

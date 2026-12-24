using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services;

namespace PrintSync.Services.Mcp;

/// <summary>
/// Transport-agnostic MCP JSON-RPC dispatcher (newline-delimited JSON stdio transport).
/// Separated from tool execution so protocol handling can be unit-tested with fake tools.
/// </summary>
public sealed class McpProtocol
{
    public const string DefaultProtocolVersion = "2024-11-05";
    private readonly Func<string, JsonElement, Task<JsonNode>> _toolExecutor;
    private readonly string _toolsListJson;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public McpProtocol(Func<string, JsonElement, Task<JsonNode>> toolExecutor, string toolsListJson)
    {
        _toolExecutor = toolExecutor;
        _toolsListJson = toolsListJson;
    }

    /// <summary>Sanitized client name reported by the MCP client during initialize (e.g. "WorkBuddy").</summary>
    public string? ClientName { get; private set; }

    public string? HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(line);
        }
        catch (JsonException)
        {
            return ErrorResponse(null, -32700, "Parse error");
        }

        if (root is not JsonObject obj) return ErrorResponse(null, -32600, "Invalid Request");

        JsonNode? idNode = obj["id"]?.DeepClone();
        string method = obj["method"]?.GetValue<string>() ?? "";
        JsonNode? paramsNode = obj["params"]?.DeepClone();

        // JSON-RPC notifications have no id and must not receive a response.
        bool isNotification = !obj.ContainsKey("id");

        try
        {
            switch (method)
            {
                case "initialize":
                    string requested = paramsNode?["protocolVersion"]?.GetValue<string>() ?? DefaultProtocolVersion;
                    try
                    {
                        string? rawName = paramsNode?["clientInfo"]?["name"]?.GetValue<string>();
                        if (!string.IsNullOrWhiteSpace(rawName))
                        {
                            string cleaned = new string(rawName.Where(c => !char.IsControl(c)).ToArray()).Trim();
                            if (cleaned.Length > 120) cleaned = cleaned[..120];
                            if (cleaned.Length > 0) ClientName = cleaned;
                        }
                    }
                    catch (Exception) { /* clientInfo is optional */ }
                    return ResultResponse(idNode, new JsonObject
                    {
                        ["protocolVersion"] = string.IsNullOrWhiteSpace(requested) ? DefaultProtocolVersion : requested,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                        ["serverInfo"] = new JsonObject { ["name"] = "printsync", ["version"] = AppVersion.Current }
                    });
                case "ping":
                    return isNotification ? null : ResultResponse(idNode, new JsonObject());
                case "tools/list":
                    JsonNode? toolsNode = JsonNode.Parse(_toolsListJson);
                    return ResultResponse(idNode, new JsonObject { ["tools"] = toolsNode });
                case "tools/call":
                {
                    if (isNotification) return null;
                    string name = paramsNode?["name"]?.GetValue<string>() ?? "";
                    JsonElement argsElement = JsonDocument.Parse(paramsNode?["arguments"]?.ToJsonString() ?? "{}").RootElement.Clone();
                    JsonNode result = _toolExecutor(name, argsElement).GetAwaiter().GetResult();
                    return ResultResponse(idNode, result);
                }
                default:
                    return isNotification ? null : ErrorResponse(idNode, -32601, $"Method not found: {method}");
            }
        }
        catch (Exception ex)
        {
            return isNotification ? null : ResultResponse(idNode, new JsonObject
            {
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = $"Tool error: {ex.Message}" }),
                ["isError"] = true
            });
        }
    }

    public void Run(TextReader input, TextWriter output, CancellationToken cancellationToken = default)
    {
        string? line;
        while ((line = input.ReadLine()) is not null && !cancellationToken.IsCancellationRequested)
        {
            string? response = HandleLine(line);
            if (response is not null)
            {
                output.WriteLine(response);
                output.Flush();
            }
        }
    }

    private static string ResultResponse(JsonNode? id, JsonNode result) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    }.ToJsonString(JsonOptions);

    private static string ErrorResponse(JsonNode? id, int code, string message) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    }.ToJsonString(JsonOptions);
}

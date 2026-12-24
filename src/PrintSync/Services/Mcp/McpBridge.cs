using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrintSync.Services.Ipc;

namespace PrintSync.Services.Mcp;

/// <summary>
/// Routes MCP tool calls to the live PrintSync desktop instance via the Named Pipe IPC.
/// Falls back to the standalone local executor only when the live instance is not running.
/// </summary>
public static class McpBridge
{
    public const int DefaultTimeoutMs = 180_000;
    public const int DefaultHandshakeTimeoutMs = 500;

    public static async Task<JsonNode> CallWithFallbackAsync(
        string pipeName,
        string tool,
        JsonElement args,
        string? clientName,
        Func<string, JsonElement, string?, Task<JsonNode>> localExecutor,
        Func<string, object?, int, Task<IpcResponse>>? sendAsync = null,
        int timeoutMs = DefaultTimeoutMs,
        int handshakeTimeoutMs = DefaultHandshakeTimeoutMs)
    {
        ArgumentNullException.ThrowIfNull(localExecutor);
        Func<string, object?, int, Task<IpcResponse>> send = sendAsync
            ?? ((cmd, payload, timeout) => IpcClient.SendAsync(pipeName, cmd, payload, timeout));

        // Fast handshake: when no desktop instance is listening, ConnectAsync waits for the full
        // timeout, so probe with a short ping before sending the (potentially long) tool call.
        try
        {
            await send("ping", new { client = new { type = "mcp", name = clientName } }, handshakeTimeoutMs).ConfigureAwait(false);
        }
        catch (IOException)
        {
            return await localExecutor(tool, args, clientName).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return await localExecutor(tool, args, clientName).ConfigureAwait(false);
        }

        IpcResponse response;
        try
        {
            response = await send("mcp_call", new { tool, arguments = args, clientName }, timeoutMs).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // The desktop instance closed between the handshake and the tool call.
            return await localExecutor(tool, args, clientName).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            // The live instance accepted the call but did not answer: never run a duplicate capture locally.
            return ErrorNode($"PrintSync live instance did not respond: {ex.Message}");
        }

        if (response.Ok && response.Data is JsonElement data)
        {
            try
            {
                JsonNode? node = JsonNode.Parse(data.GetRawText());
                return node ?? ErrorNode("Invalid MCP response from the live instance.");
            }
            catch (JsonException)
            {
                return ErrorNode("Invalid MCP response from the live instance.");
            }
        }

        return ErrorNode(response.Error ?? "PrintSync live instance rejected the MCP call.");
    }

    public static JsonNode ErrorNode(string message) => new JsonObject
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = message }),
        ["isError"] = true
    };
}

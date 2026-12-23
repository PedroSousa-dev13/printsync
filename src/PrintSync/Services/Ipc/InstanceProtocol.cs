using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;

namespace PrintSync.Services.Ipc;

public sealed record IpcRequest(string Id, string Cmd, JsonElement? Args);
public sealed record IpcResponse(string Id, bool Ok, JsonElement? Data, string? Error)
{
    public static IpcResponse Success(string id, object? data = null) =>
        new(id, true, data is null ? null : JsonSerializer.SerializeToElement(data), null);

    public static IpcResponse Fail(string id, string error) => new(id, false, null, error);
}

/// <summary>
/// Binary framing for local named pipes: [4-byte big-endian length][UTF-8 JSON payload].
/// Rejects non-positive or oversized lengths before allocating any payload buffer.
/// </summary>
public static class InstanceProtocol
{
    public const int MaxPayloadBytes = 64 * 1024 * 1024; // 64 MB (large enough for image base64 payloads)

    public static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> payload, CancellationToken cancellationToken = default)
    {
        if (payload.Length <= 0 || payload.Length > MaxPayloadBytes)
            throw new InvalidDataException($"Invalid IPC payload size {payload.Length}.");

        byte[] header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, payload.Length);
        await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one frame. Returns null only on a clean end-of-stream before any header byte.</summary>
    public static async Task<byte[]?> ReadFrameAsync(Stream stream, int maxPayloadBytes = MaxPayloadBytes, CancellationToken cancellationToken = default)
    {
        byte[] header = new byte[4];
        int got = 0;
        while (got < 4)
        {
            int n = await stream.ReadAsync(header.AsMemory(got, 4 - got), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (got == 0) return null;
                throw new EndOfStreamException("Stream closed in the middle of an IPC frame header.");
            }
            got += n;
        }

        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length <= 0 || length > maxPayloadBytes)
            throw new InvalidDataException($"Rejected IPC frame length {length} (max {maxPayloadBytes}).");

        byte[] payload = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int n = await stream.ReadAsync(payload.AsMemory(offset, length - offset), cancellationToken).ConfigureAwait(false);
            if (n == 0) throw new EndOfStreamException("Stream closed mid IPC payload.");
            offset += n;
        }
        return payload;
    }

    public static byte[] EncodeRequest(string id, string cmd, object? args = null)
    {
        return JsonSerializer.SerializeToUtf8Bytes(new { id, cmd, args });
    }

    public static byte[] EncodeResponse(string id, bool ok, object? data = null, string? error = null)
    {
        return JsonSerializer.SerializeToUtf8Bytes(new { id, ok, data, error });
    }

    public static IpcRequest? DecodeRequest(ReadOnlySpan<byte> payload)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(payload.ToArray());
            if (!TryGetString(doc.RootElement, "id", out string id) || !TryGetString(doc.RootElement, "cmd", out string cmd))
                return null;
            JsonElement? args = doc.RootElement.TryGetProperty("args", out JsonElement a) && a.ValueKind != JsonValueKind.Null
                ? a.Clone()
                : null;
            return new IpcRequest(id, cmd, args);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static IpcResponse? DecodeResponse(ReadOnlySpan<byte> payload)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(payload.ToArray());
            string id = TryGetString(doc.RootElement, "id", out string idVal) ? idVal : "";
            bool ok = doc.RootElement.TryGetProperty("ok", out JsonElement okProp) && okProp.ValueKind == JsonValueKind.True;
            JsonElement? data = doc.RootElement.TryGetProperty("data", out JsonElement d) && d.ValueKind != JsonValueKind.Null
                ? d.Clone()
                : null;
            string? error = TryGetString(doc.RootElement, "error", out string err) ? err : null;
            return new IpcResponse(id, ok, data, error);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetString(JsonElement root, string property, out string value)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty(property, out JsonElement prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? "";
            return value.Length > 0;
        }
        value = "";
        return false;
    }
}

using System.Collections.Concurrent;
using System.Globalization;

namespace PrintSync.Services.Mcp;

/// <summary>
/// Maps stable short window ids ("w1", "w2", ...) to HWNDs for the MCP list_windows/capture_window flow.
/// Ids expire after 15 minutes and are validated against the live window handle.
/// </summary>
public sealed class WindowSessionRegistry
{
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(15);

    private sealed record Entry(IntPtr Handle, DateTime CreatedUtc);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<IntPtr, string> _byHandle = new();
    private readonly object _sync = new();
    private readonly Func<IntPtr, bool> _isAlive;
    private readonly Func<DateTime> _utcNow;
    private readonly TimeSpan _lifetime;
    private int _nextId;

    public WindowSessionRegistry(Func<IntPtr, bool>? isAlive = null, Func<DateTime>? utcNow = null, TimeSpan? lifetime = null)
    {
        _isAlive = isAlive ?? WindowCapture.IsWindowAlive;
        _utcNow = utcNow ?? (static () => DateTime.UtcNow);
        _lifetime = lifetime ?? DefaultLifetime;
    }

    /// <summary>Returns the existing id for a live handle, or allocates a new "wN" id.</summary>
    public string Register(IntPtr handle)
    {
        lock (_sync)
        {
            if (_byHandle.TryGetValue(handle, out string? existing) && _entries.TryGetValue(existing, out Entry? entry))
            {
                if (_utcNow() - entry.CreatedUtc <= _lifetime) return existing;
                _entries.TryRemove(existing, out _);
                _byHandle.Remove(handle);
            }

            string id = "w" + (++_nextId).ToString(CultureInfo.InvariantCulture);
            _entries[id] = new Entry(handle, _utcNow());
            _byHandle[handle] = id;
            return id;
        }
    }

    /// <summary>Resolves an id to its HWND, checking expiry and that the window still exists.</summary>
    public bool TryResolve(string? id, out IntPtr handle, out string? error)
    {
        handle = IntPtr.Zero;
        error = null;
        string key = (id ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0)
        {
            error = "Window id is required.";
            return false;
        }
        if (!_entries.TryGetValue(key, out Entry? entry))
        {
            error = $"Unknown window id '{id}'. Call list_windows again to get current ids.";
            return false;
        }
        if (_utcNow() - entry.CreatedUtc > _lifetime)
        {
            _entries.TryRemove(key, out _);
            error = $"Window id '{id}' expired. Call list_windows again.";
            return false;
        }
        if (!_isAlive(entry.Handle))
        {
            error = $"Window '{id}' no longer exists. Call list_windows again.";
            return false;
        }
        handle = entry.Handle;
        return true;
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _byHandle.Clear();
        }
    }
}

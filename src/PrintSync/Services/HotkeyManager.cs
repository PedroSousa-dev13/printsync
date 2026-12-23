using System.Runtime.InteropServices;

namespace PrintSync.Services;

public interface IHotkeyNative
{
    bool Register(IntPtr hWnd, int id, uint fsModifiers, uint vk, out uint lastError);
    bool Unregister(IntPtr hWnd, int id);
}

public sealed class Win32HotkeyNative : IHotkeyNative
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public bool Register(IntPtr hWnd, int id, uint fsModifiers, uint vk, out uint lastError)
    {
        bool ok = RegisterHotKey(hWnd, id, fsModifiers, vk);
        lastError = ok ? 0u : (uint)Marshal.GetLastWin32Error();
        return ok;
    }

    public bool Unregister(IntPtr hWnd, int id) => UnregisterHotKey(hWnd, id);
}

public sealed class HotkeyApplyReport
{
    public List<string> RegisteredActions { get; } = new();
    public Dictionary<string, uint> FailedErrors { get; } = new();
    public bool AllSucceeded => FailedErrors.Count == 0;
}

/// <summary>
/// Registers global hotkeys dynamically with per-action result reporting so one conflicting hotkey
/// (e.g. owned by Greenshot) never blocks the others and WndProc dispatches by ID -> action name.
/// </summary>
public sealed class HotkeyManager
{
    public const uint ErrorHotkeyAlreadyRegistered = 1409;

    private readonly IntPtr _hWnd;
    private readonly IHotkeyNative _native;
    private readonly Dictionary<int, string> _actionById = new();
    private int _nextId = 100; // IDs 1..10 reserved for legacy Print Screen takeover

    public HotkeyManager(IntPtr hWnd, IHotkeyNative? native = null)
    {
        _hWnd = hWnd;
        _native = native ?? new Win32HotkeyNative();
    }

    public HotkeyApplyReport LastReport { get; private set; } = new();

    public HotkeyApplyReport Apply(IReadOnlyDictionary<string, HotkeyBinding> bindings)
    {
        UnregisterAll();
        var report = new HotkeyApplyReport();

        foreach ((string action, HotkeyBinding binding) in bindings.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            if (!binding.IsValid)
            {
                report.FailedErrors[action] = 87; // ERROR_INVALID_PARAMETER
                continue;
            }

            int id = _nextId++;
            if (_native.Register(_hWnd, id, binding.NativeModifiers, (uint)binding.VirtualKey, out uint lastError))
            {
                _actionById[id] = action;
                report.RegisteredActions.Add(action);
            }
            else
            {
                report.FailedErrors[action] = lastError;
            }
        }

        LastReport = report;
        return report;
    }

    public bool TryGetAction(int hotkeyId, out string action) => _actionById.TryGetValue(hotkeyId, out action!);

    public IReadOnlyDictionary<int, string> CurrentRegistrations() =>
        new Dictionary<int, string>(_actionById);

    public void UnregisterAll()
    {
        foreach (int id in _actionById.Keys.ToList())
        {
            try { _native.Unregister(_hWnd, id); } catch { }
        }
        _actionById.Clear();
    }
}

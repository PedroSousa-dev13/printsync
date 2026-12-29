using System.Runtime.InteropServices;
using System.Windows.Threading;
using PrintSync.Services.Logging;

namespace PrintSync.Services;

public enum PrintScreenFilterResult
{
    PassThrough,
    Swallow,
    SwallowAndTrigger
}

/// <summary>
/// Pure key-state filter for the Print Screen takeover hook: only plain Print Screen is swallowed,
/// modifier chords (Ctrl+PrtSc, Alt+PrtSc, etc. used by Greenshot/Windows) are left untouched.
/// </summary>
public sealed class PrintScreenKeyFilter
{
    public const int VkSnapshot = 0x2C;

    private bool _keyHeld;
    private bool _swallowPress;

    public bool KeyHeld => _keyHeld;
    public bool SwallowingCurrentPress => _swallowPress;

    public PrintScreenFilterResult Process(int virtualKey, bool isKeyDown, bool modifiersHeld)
    {
        if (virtualKey != VkSnapshot) return PrintScreenFilterResult.PassThrough;

        if (isKeyDown)
        {
            bool firstPress = !_keyHeld;
            _keyHeld = true;
            if (firstPress) _swallowPress = !modifiersHeld;

            if (!_swallowPress) return PrintScreenFilterResult.PassThrough;
            return firstPress ? PrintScreenFilterResult.SwallowAndTrigger : PrintScreenFilterResult.Swallow;
        }

        _keyHeld = false;
        bool swallowKeyUp = _swallowPress;
        _swallowPress = false;
        return swallowKeyUp ? PrintScreenFilterResult.Swallow : PrintScreenFilterResult.PassThrough;
    }

    public void Reset()
    {
        _keyHeld = false;
        _swallowPress = false;
    }
}

/// <summary>
/// Low-level keyboard hook (WH_KEYBOARD_LL) that intercepts plain Print Screen before Windows 11
/// shell/Snipping Tool handlers or clipboard behavior can consume it. Falls back cleanly by not
/// starting when SetWindowsHookEx fails so callers can use RegisterHotKey instead.
/// Must be started/disposed on the UI thread (which owns the message loop that services LL hooks).
/// </summary>
public sealed class PrintScreenKeyHook : IDisposable
{
    private const int WhKeyboardLl = 13;
    private const int HcAction = 0;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;

    private const int VkShift = 0x10;
    private const int VkControl = 0x11;
    private const int VkMenu = 0x12;
    private const int VkLeftWin = 0x5B;
    private const int VkRightWin = 0x5C;

    private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnhookWindowsHookEx(IntPtr hhk);

    [DllImport("user32.dll")]
    private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [StructLayout(LayoutKind.Sequential)]
    private struct KbdLlHookStruct
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private readonly Dispatcher _dispatcher;
    private readonly Action _onTriggered;
    private readonly PrintScreenKeyFilter _filter = new();
    private LowLevelKeyboardProc? _proc; // strong reference for the lifetime of the native hook
    private IntPtr _hookHandle = IntPtr.Zero;
    private bool _disposed;

    public PrintScreenKeyHook(Dispatcher dispatcher, Action onTriggered)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _onTriggered = onTriggered ?? throw new ArgumentNullException(nameof(onTriggered));
    }

    public bool IsActive => _hookHandle != IntPtr.Zero;

    /// <summary>Installs the global hook. Returns false (without throwing) if Windows refuses.</summary>
    public bool Start()
    {
        if (_disposed || IsActive) return IsActive;
        if (!_dispatcher.CheckAccess())
            throw new InvalidOperationException("PrintScreenKeyHook must be started on its Dispatcher thread.");

        try
        {
            _proc = HookCallback;
            IntPtr module = GetModuleHandle(null);
            _hookHandle = SetWindowsHookEx(WhKeyboardLl, _proc, module, 0);
            if (_hookHandle == IntPtr.Zero)
            {
                _proc = null;
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            _hookHandle = IntPtr.Zero;
            _proc = null;
            Logging.AppLog.Warn("Print Screen keyboard hook installation failed: " + ex.Message);
            return false;
        }
    }

    public void Stop()
    {
        _filter.Reset();
        if (_hookHandle != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hookHandle);
            _hookHandle = IntPtr.Zero;
        }
        _proc = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode == HcAction && lParam != IntPtr.Zero)
        {
            try
            {
                long msg = wParam.ToInt64();
                bool isKeyDown = msg == WmKeyDown || msg == WmSysKeyDown;
                bool isKeyUp = msg == WmKeyUp || msg == WmSysKeyUp;
                if (isKeyDown || isKeyUp)
                {
                    var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
                    bool modifiersHeld = IsAnyModifierHeld();
                    PrintScreenFilterResult result = _filter.Process((int)data.vkCode, isKeyDown, modifiersHeld);
                    if (result == PrintScreenFilterResult.SwallowAndTrigger)
                    {
                        // Post to the Dispatcher so the LL hook returns immediately (Windows removes
                        // hooks that block longer than LowLevelHooksTimeout).
                        _dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(() =>
                        {
                            try { _onTriggered(); }
                            catch (Exception ex) { AppLog.Warn("Print Screen hotkey handler failed", ex); }
                        }));
                    }

                    if (result != PrintScreenFilterResult.PassThrough)
                        return new IntPtr(1);
                }
            }
            catch
            {
                // Never break the global keyboard chain because of an exception inside the hook.
            }
        }

        return CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static bool IsAnyModifierHeld() =>
        IsDown(VkControl) || IsDown(VkMenu) || IsDown(VkShift) || IsDown(VkLeftWin) || IsDown(VkRightWin);

    private static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
}

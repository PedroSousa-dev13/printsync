namespace PrintSync.Services;

/// <summary>
/// Pure single-click vs double-click state machine for the tray icon (no WinForms timers inside).
/// Right clicks are ignored by this state machine (native context menu handles them).
/// </summary>
public sealed class TrayClickStateMachine
{
    public const int DefaultDoubleClickWindowMs = 450;

    private bool _pendingSingle;
    private long _deadlineMs;

    public bool HasPendingSingleClick => _pendingSingle;

    public IReadOnlyList<string> OnLeftClick(long nowMs, string leftAction, string doubleAction, int doubleClickWindowMs = DefaultDoubleClickWindowMs)
    {
        leftAction = AppSettings.NormalizeTrayAction(leftAction, "show_main");
        doubleAction = AppSettings.NormalizeTrayAction(doubleAction, "none");

        if (doubleAction == "none")
        {
            _pendingSingle = false;
            return [leftAction];
        }

        _pendingSingle = true;
        _deadlineMs = nowMs + Math.Max(50, doubleClickWindowMs);
        return [];
    }

    public IReadOnlyList<string> OnTimerTick(long nowMs, string leftAction)
    {
        if (!_pendingSingle || nowMs < _deadlineMs) return [];
        _pendingSingle = false;
        leftAction = AppSettings.NormalizeTrayAction(leftAction, "show_main");
        return [leftAction];
    }

    public IReadOnlyList<string> OnDoubleClick(string doubleAction)
    {
        _pendingSingle = false; // Always cancel a pending single-click action on double click.
        doubleAction = AppSettings.NormalizeTrayAction(doubleAction, "none");
        return doubleAction == "none" ? [] : [doubleAction];
    }

    public void Reset() => _pendingSingle = false;
}

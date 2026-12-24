using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Threading;
using PrintSync.Services.Ocr;

namespace PrintSync.Services.Capture;

/// <summary>Result of snapping the UI element under the cursor.</summary>
public sealed record UiSnapResult(
    Rectangle Bounds,
    Rectangle WindowBounds,
    string ControlType,
    string Name,
    int Level)
{
    public bool IsValid => Bounds.Width >= 2 && Bounds.Height >= 2;
}

/// <summary>
/// M19.4 optional UI Automation snapping for the window/region picker. All UIA queries run on a
/// background thread with an 80 ms timeout and at most one pending request, so slow COM/UIA calls
/// can never block or pile up on the overlay UI thread. Disabled by default.
/// </summary>
public sealed class UiAutomationSnapService : IDisposable
{
    private readonly Func<IReadOnlyCollection<string>> _excludedProcesses;
    private readonly Func<AppSettings?>? _settingsProvider;
    private readonly int _timeoutMs;
    private readonly Dispatcher _callbackDispatcher;
    private int _pending;
    private bool _disposed;

    public UiAutomationSnapService(
        Func<IReadOnlyCollection<string>> excludedProcesses,
        int timeoutMs = 80,
        Func<AppSettings?>? settingsProvider = null)
    {
        _excludedProcesses = excludedProcesses ?? throw new ArgumentNullException(nameof(excludedProcesses));
        _settingsProvider = settingsProvider;
        _timeoutMs = Math.Clamp(timeoutMs, 20, 500);
        _callbackDispatcher = Dispatcher.CurrentDispatcher;
    }

    /// <summary>Never query UIA for our own process, protected processes, or excluded processes.</summary>
    public static bool IsExcludedProcess(int pid, string? processName, IEnumerable<string>? excluded)
    {
        if (pid == Environment.ProcessId) return true;
        if (excluded is null) return false;
        string actual = (processName ?? "").Trim();
        if (actual.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) actual = actual[..^4];
        foreach (string? raw in excluded)
        {
            string name = (raw ?? "").Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length > 0 && actual.Length > 0
                && string.Equals(name, actual, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>True when an element is too small to be useful and we should climb to its parent.</summary>
    public static bool ShouldClimb(Rectangle rect, int minSize = 4) =>
        rect.Width < minSize || rect.Height < minSize;

    /// <summary>Clamps a candidate snap rectangle to the containing top-level window bounds.</summary>
    public static Rectangle ClampToWindow(Rectangle candidate, Rectangle windowBounds)
    {
        int x = Math.Max(candidate.X, windowBounds.X);
        int y = Math.Max(candidate.Y, windowBounds.Y);
        int right = Math.Min(candidate.Right, windowBounds.Right);
        int bottom = Math.Min(candidate.Bottom, windowBounds.Bottom);
        return new Rectangle(x, y, Math.Max(0, right - x), Math.Max(0, bottom - y));
    }

    /// <summary>
    /// Requests a snap at physical screen coordinates. Silently skips the request when a previous
    /// query is still pending or the feature is disabled. Results are delivered on the UI dispatcher.
    /// </summary>
    public void RequestSnap(double screenX, double screenY, Action<UiSnapResult?> onResult)
    {
        if (_disposed || onResult is null) return;
        AppSettings? settings = null;
        try { settings = _settingsProvider?.Invoke(); } catch { }
        if (settings is not null && !settings.UiSnappingEnabled) return;
        if (Interlocked.CompareExchange(ref _pending, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            UiSnapResult? result = null;
            try
            {
                Task<UiSnapResult?> query = Task.Run(() => Query(screenX, screenY));
                if (query.Wait(_timeoutMs))
                    result = query.Result;
            }
            catch { result = null; }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }

            try
            {
                if (_callbackDispatcher.HasShutdownStarted) return;
                _callbackDispatcher.BeginInvoke(new Action(() => onResult(result)));
            }
            catch { }
        });
    }

    private UiSnapResult? Query(double screenX, double screenY)
    {
        AutomationElement element = AutomationElement.FromPoint(new System.Windows.Point(screenX, screenY));
        if (element is null) return null;

        int pid = element.Current.ProcessId;
        string processName = "";
        try { processName = element.Current.Name ?? ""; } catch { }
        try
        {
            var process = System.Diagnostics.Process.GetProcessById(pid);
            processName = process.ProcessName;
        }
        catch { }

        AppSettings? settings = null;
        try { settings = _settingsProvider?.Invoke(); } catch { }
        if (IsExcludedProcess(pid, processName, _excludedProcesses())
            || (settings is not null && PrivacyRules.IsSensitiveProcess(settings, processName, element.Current.Name)))
            return null;

        Rectangle windowBounds = ToRectangle(element.Current.BoundingRectangle);
        try
        {
            AutomationElement? top = TreeWalker.ControlViewWalker.GetParent(element);
            while (top is not null && top.Current.ProcessId == pid)
            {
                AutomationElement? next = TreeWalker.ControlViewWalker.GetParent(top);
                if (next is null || next.Current.ProcessId != pid) break;
                top = next;
            }
            if (top is not null && top.Current.ProcessId == pid)
                windowBounds = ToRectangle(top.Current.BoundingRectangle);
        }
        catch { }

        Rectangle rect = ToRectangle(element.Current.BoundingRectangle);
        int level = 0;
        string controlType = SafeGet(() => element.Current.ControlType?.ProgrammaticName) ?? "";
        string name = SafeGet(() => element.Current.Name) ?? "";

        // Climb up to 2 ancestors when the element is tiny (e.g. a 1px icon or separator).
        AutomationElement? current = element;
        while (ShouldClimb(rect) && level < 2)
        {
            AutomationElement? parent = SafeGet(() => TreeWalker.ControlViewWalker.GetParent(current));
            if (parent is null || parent.Current.ProcessId != pid) break;
            Rectangle candidate = ClampToWindow(ToRectangle(parent.Current.BoundingRectangle), windowBounds);
            current = parent;
            level++;
            controlType = SafeGet(() => parent.Current.ControlType?.ProgrammaticName) ?? controlType;
            name = SafeGet(() => parent.Current.Name) ?? name;
            if (candidate.Width >= 4 && candidate.Height >= 4)
            {
                rect = candidate;
                break;
            }
            rect = candidate;
        }

        rect = ClampToWindow(rect, windowBounds);
        return new UiSnapResult(rect, windowBounds, controlType, name, level);
    }

    private static T? SafeGet<T>(Func<T> getter)
    {
        try { return getter(); }
        catch { return default; }
    }

    private static Rectangle ToRectangle(System.Windows.Rect r) =>
        new((int)Math.Floor(r.X), (int)Math.Floor(r.Y), (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));

    public void Dispose() => _disposed = true;
}

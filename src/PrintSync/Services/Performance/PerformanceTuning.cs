using System;
using System.Runtime.InteropServices;
using PrintSync.Services.Logging;

namespace PrintSync.Services.Performance;

/// <summary>
/// M19.3 performance switches: RDP-aware rendering, optional working-set trimming and OCR prewarm.
/// </summary>
public static class PerformanceTuning
{
    public const string Auto = "auto";
    public const string On = "on";
    public const string Off = "off";

    public static string NormalizeRdpMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        On or "true" or "1" => On,
        Off or "false" or "0" => Off,
        _ => Auto
    };

    /// <summary>True when the current session is a Remote Desktop / Terminal Services session.</summary>
    public static bool IsRdpSession()
    {
        try { return System.Windows.Forms.SystemInformation.TerminalServerSession; }
        catch { return false; }
    }

    /// <summary>Pure resolution of the RDP optimization switch (auto follows the session flag).</summary>
    public static bool EffectiveOptimizeForRdp(string? mode, bool? terminalServerSession = null)
    {
        string normalized = NormalizeRdpMode(mode);
        if (normalized == On) return true;
        if (normalized == Off) return false;
        return terminalServerSession ?? IsRdpSession();
    }

    /// <summary>
    /// Releases unused pages from the process working set (EmptyWorkingSet equivalent).
    /// Reduces reported RAM at the cost of page-in latency on the next capture.
    /// </summary>
    public static bool TrimWorkingSet()
    {
        try
        {
            return SetProcessWorkingSetSize(GetCurrentProcess(), unchecked((UIntPtr)(-1)), unchecked((UIntPtr)(-1)));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Working set trim failed: " + ex.Message);
            return false;
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, UIntPtr dwMinimumWorkingSetSize, UIntPtr dwMaximumWorkingSetSize);
}

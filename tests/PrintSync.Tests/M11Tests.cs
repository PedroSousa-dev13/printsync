using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using PrintSync.Controls;
using PrintSync.Services;
using PrintSync.Services.Capture;
using PointF = System.Drawing.PointF;

namespace PrintSync.Tests;

public sealed class M11Tests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "PrintSync.M11.Tests." + Guid.NewGuid().ToString("N"));

    public M11Tests() => Directory.CreateDirectory(_tempDir);

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    // ----- SelectionSession -----

    [Fact]
    public void SelectionSession_IdleDragAdjustFlowAndImmediateMode()
    {
        var session = new SelectionSession(1920, 1080);
        Assert.Equal(SelectionState.Idle, session.State);
        Assert.False(session.Nudge(1, 0, false));
        Assert.False(session.EndPointerUp(immediateOnMouseUp: false)); // no selection
        Assert.Equal(SelectionState.Idle, session.State);

        session.BeginPointerDown(new PointF(100, 100));
        Assert.Equal(SelectionState.Dragging, session.State);
        session.UpdatePointerMove(new PointF(500, 400), shiftLock: false);
        Assert.Equal(new Rectangle(100, 100, 400, 300), session.Selection);

        // Default mode: mouse up enters Adjusting without confirming.
        bool immediate = session.EndPointerUp(immediateOnMouseUp: false);
        Assert.False(immediate);
        Assert.Equal(SelectionState.Adjusting, session.State);
        Assert.Equal(new Rectangle(100, 100, 400, 300), session.Confirm());

        // Immediate mode confirms directly on mouse-up.
        var fast = new SelectionSession(1920, 1080);
        fast.BeginPointerDown(new PointF(10, 10));
        fast.UpdatePointerMove(new PointF(200, 150), false);
        Assert.True(fast.EndPointerUp(immediateOnMouseUp: true));
        Assert.Equal(new Rectangle(10, 10, 190, 140), fast.Confirm());
    }

    [Fact]
    public void SelectionSession_TinyClickReturnsToIdleWithoutCancellingOverlay()
    {
        var session = new SelectionSession(800, 600);
        session.BeginPointerDown(new PointF(50, 50));
        session.UpdatePointerMove(new PointF(52, 51), false);
        bool immediate = session.EndPointerUp(immediateOnMouseUp: true);
        Assert.False(immediate);
        Assert.Equal(SelectionState.Idle, session.State);
        Assert.Equal(Rectangle.Empty, session.Selection);
        // Overlay is still open; Escape in Idle is what requests overlay cancellation.
        Assert.True(session.Escape());
    }

    [Fact]
    public void SelectionSession_HitTestHandlesAndMoveAndResizeClamping()
    {
        var session = new SelectionSession(500, 500);
        session.BeginPointerDown(new PointF(100, 100));
        session.UpdatePointerMove(new PointF(300, 250), false);
        session.EndPointerUp(false);

        var rect = session.Selection; // 100,100,200,150
        Assert.Equal(SelectionHandle.TopLeft, SelectionSession.HitTest(new PointF(100, 100), rect, 6));
        Assert.Equal(SelectionHandle.TopRight, SelectionSession.HitTest(new PointF(300, 100), rect, 6));
        Assert.Equal(SelectionHandle.BottomLeft, SelectionSession.HitTest(new PointF(100, 250), rect, 6));
        Assert.Equal(SelectionHandle.BottomRight, SelectionSession.HitTest(new PointF(300, 250), rect, 6));
        Assert.Equal(SelectionHandle.Top, SelectionSession.HitTest(new PointF(200, 100), rect, 6));
        Assert.Equal(SelectionHandle.Bottom, SelectionSession.HitTest(new PointF(200, 250), rect, 6));
        Assert.Equal(SelectionHandle.Left, SelectionSession.HitTest(new PointF(100, 175), rect, 6));
        Assert.Equal(SelectionHandle.Right, SelectionSession.HitTest(new PointF(300, 175), rect, 6));
        Assert.Equal(SelectionHandle.Move, SelectionSession.HitTest(new PointF(200, 175), rect, 6));
        Assert.Equal(SelectionHandle.None, SelectionSession.HitTest(new PointF(50, 50), rect, 6));

        // Drag BottomRight handle far beyond image bounds -> clamps to (500, 500).
        session.BeginPointerDown(new PointF(300, 250));
        session.UpdatePointerMove(new PointF(900, 900), false);
        session.EndPointerUp(false);
        Assert.Equal(new Rectangle(100, 100, 400, 400), session.Selection);

        // Resize TopLeft handle beyond top-left edge -> clamps to (0, 0).
        session.BeginPointerDown(new PointF(100, 100));
        session.UpdatePointerMove(new PointF(-500, -500), false);
        session.EndPointerUp(false);
        Assert.Equal(new Rectangle(0, 0, 500, 500), session.Selection);

        // Move interior far to bottom-right -> clamped so whole rect stays inside bounds.
        session.BeginPointerDown(new PointF(200, 200));
        session.UpdatePointerMove(new PointF(999, 999), false);
        session.EndPointerUp(false);
        Assert.Equal(500, session.Selection.Right);
        Assert.Equal(500, session.Selection.Bottom);

        // Clicking outside existing selection starts a new selection.
        var outsideSession = new SelectionSession(500, 500);
        outsideSession.BeginPointerDown(new PointF(100, 100));
        outsideSession.UpdatePointerMove(new PointF(300, 250), false);
        outsideSession.EndPointerUp(false);
        outsideSession.BeginPointerDown(new PointF(50, 50));
        Assert.Equal(SelectionState.Dragging, outsideSession.State);
    }

    [Fact]
    public void SelectionSession_ArrowsMove1Or10AndCtrlResizesAndClamps()
    {
        var session = new SelectionSession(300, 300);
        session.BeginPointerDown(new PointF(50, 50));
        session.UpdatePointerMove(new PointF(150, 100), false);
        session.EndPointerUp(false); // 50,50,100,50

        Assert.True(session.Nudge(1, -1, resize: false));
        Assert.Equal(new Rectangle(51, 49, 100, 50), session.Selection);

        Assert.True(session.Nudge(10, 10, resize: false)); // Shift+Arrow
        Assert.Equal(new Rectangle(61, 59, 100, 50), session.Selection);

        Assert.True(session.Nudge(5, 5, resize: true)); // Ctrl+Arrow Right/Down grows
        Assert.Equal(new Rectangle(61, 59, 105, 55), session.Selection);

        Assert.True(session.Nudge(-5, -5, resize: true)); // Ctrl+Arrow Left/Up shrinks
        Assert.Equal(new Rectangle(61, 59, 100, 50), session.Selection);

        // Clamp resize at image bottom-right and min size.
        for (int i = 0; i < 100; i++) session.Nudge(50, 50, resize: true);
        Assert.Equal(300, session.Selection.Right);
        Assert.Equal(300, session.Selection.Bottom);
        for (int i = 0; i < 200; i++) session.Nudge(-50, -50, resize: true);
        Assert.True(session.Selection.Width >= session.MinSizePx);
        Assert.True(session.Selection.Height >= session.MinSizePx);
    }

    [Fact]
    public void SelectionSession_ShiftSquareLockAndTabAspectCycle()
    {
        var session = new SelectionSession(1920, 1080);
        session.BeginPointerDown(new PointF(100, 100));
        session.UpdatePointerMove(new PointF(400, 200), shiftLock: true); // Shift -> 1:1
        Assert.Equal(300, session.Selection.Width);
        Assert.Equal(300, session.Selection.Height);
        session.EndPointerUp(false);

        // Tab cycles Free -> 1:1 -> 16:9 -> 4:3 -> Free (session.Aspect stayed Free after Shift drag)
        Assert.Equal(AspectRatioPreset.Square11, session.CycleAspect());
        Assert.Equal(AspectRatioPreset.Widescreen169, session.CycleAspect());
        double ratio169 = session.Selection.Width / (double)session.Selection.Height;
        Assert.InRange(ratio169, 1.76, 1.79);
        Assert.Equal(AspectRatioPreset.Standard43, session.CycleAspect());
        Assert.Equal(AspectRatioPreset.Free, session.CycleAspect());
        Assert.Equal(AspectRatioPreset.Square11, session.CycleAspect());
        Assert.Equal(AspectRatioPreset.Widescreen169, session.CycleAspect());

        // Ratio-constrained corner resize: fresh session cycled to 16:9 keeps proportion when resizing BottomRight.
        var ratioSession = new SelectionSession(1920, 1080);
        ratioSession.CycleAspect(); // 1:1
        ratioSession.CycleAspect(); // 16:9
        ratioSession.BeginPointerDown(new PointF(100, 100));
        ratioSession.UpdatePointerMove(new PointF(500, 260), false);
        ratioSession.EndPointerUp(false);
        ratioSession.BeginPointerDown(new PointF(500, 260)); // grab BottomRight handle
        ratioSession.UpdatePointerMove(new PointF(700, 280), false);
        ratioSession.EndPointerUp(false);
        double r = ratioSession.Selection.Width / (double)ratioSession.Selection.Height;
        Assert.InRange(r, 1.76, 1.79);
    }

    [Fact]
    public void SelectionSession_TwoStageEscapeAndConfirmMinimum()
    {
        var session = new SelectionSession(400, 400);
        Assert.True(session.Escape()); // Escape in Idle cancels overlay

        var s2 = new SelectionSession(400, 400);
        s2.BeginPointerDown(new PointF(20, 20));
        s2.UpdatePointerMove(new PointF(100, 100), false);
        s2.EndPointerUp(false);
        Assert.Equal(SelectionState.Adjusting, s2.State);
        Assert.False(s2.Escape()); // first Escape clears selection
        Assert.Equal(SelectionState.Idle, s2.State);
        Assert.Null(s2.Confirm());
        Assert.True(s2.Escape());  // second Escape cancels overlay
    }

    [Fact]
    public void SelectionSession_DipPixelMappingMixedDpi()
    {
        // 1920x1080 physical screenshot shown in 1280x720 DIP overlay (1.5x DPI scale)
        PointF px = SelectionSession.DipToPixel(new PointF(128, 72), 1280, 720, 1920, 1080);
        Assert.Equal(192, (int)px.X);
        Assert.Equal(108, (int)px.Y);

        PointF dip = SelectionSession.PixelToDip(960, 540, 1280, 720, 1920, 1080);
        Assert.Equal(640, dip.X, 3);
        Assert.Equal(360, dip.Y, 3);
    }

    // ----- ScreenPresetCalculator -----

    private static MonitorInfo Mon(int idx, int x, int y, int w, int h, bool primary = false) =>
        new(idx, $@"\\.\\DISPLAY{idx + 1}", $"Monitor {idx + 1} ({w}x{h})", new Rectangle(x, y, w, h), new Rectangle(x, y, w, h - 40), primary, 1.0);

    [Fact]
    public void ScreenPresetCalculator_SingleMonitorAllPresets()
    {
        var monitors = new[] { Mon(0, 0, 0, 1920, 1080, primary: true) };
        var vb = monitors[0].Bounds;
        Assert.Equal(vb, ScreenPresetCalculator.Compute(ScreenPreset.All, monitors, vb));
        Assert.Equal(vb, ScreenPresetCalculator.Compute(ScreenPreset.Primary, monitors, vb));
        Assert.Equal(vb, ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, 99));
        Assert.Equal(new Rectangle(0, 0, 960, 1080), ScreenPresetCalculator.Compute(ScreenPreset.LeftHalf, monitors, vb));
        Assert.Equal(new Rectangle(960, 0, 960, 1080), ScreenPresetCalculator.Compute(ScreenPreset.RightHalf, monitors, vb));
        Assert.Equal(new Rectangle(0, 0, 1920, 540), ScreenPresetCalculator.Compute(ScreenPreset.TopHalf, monitors, vb));
        Assert.Equal(new Rectangle(0, 540, 1920, 540), ScreenPresetCalculator.Compute(ScreenPreset.BottomHalf, monitors, vb));
    }

    [Fact]
    public void ScreenPresetCalculator_TwoMonitorsNegativeOffset()
    {
        // Secondary monitor to the left of primary: X = -1920, width 1920; primary at X = 0 (2560x1440).
        var monitors = new[] { Mon(0, -1920, 0, 1920, 1080), Mon(1, 0, -200, 2560, 1440, primary: true) };
        var vb = new Rectangle(-1920, -200, 4480, 1440);

        Assert.Equal(new Rectangle(-1920, -200, 4480, 1440), ScreenPresetCalculator.Compute(ScreenPreset.All, monitors, vb));
        Assert.Equal(monitors[1].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Primary, monitors, vb));
        Assert.Equal(monitors[0].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, 0));
        Assert.Equal(monitors[1].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, 1));

        // Halves use full virtual union (including negative X offset).
        Assert.Equal(new Rectangle(-1920, -200, 2240, 1440), ScreenPresetCalculator.Compute(ScreenPreset.LeftHalf, monitors, vb));
        Assert.Equal(new Rectangle(320, -200, 2240, 1440), ScreenPresetCalculator.Compute(ScreenPreset.RightHalf, monitors, vb));
    }

    [Fact]
    public void ScreenPresetCalculator_ThreeMonitorsMixedVerticalStack()
    {
        var monitors = new[] { Mon(0, -1280, 0, 1280, 1024), Mon(1, 0, -1080, 1920, 1080), Mon(2, 0, 0, 1920, 1080, true) };
        var vb = ScreenPresetCalculator.GetUnion(monitors, Rectangle.Empty);
        Assert.Equal(new Rectangle(-1280, -1080, 3200, 2160), vb);

        Assert.Equal(monitors[2].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Primary, monitors, vb));
        Assert.Equal(monitors[0].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, 0));
        Assert.Equal(monitors[0].Bounds, ScreenPresetCalculator.Compute(ScreenPreset.Monitor, monitors, vb, -5)); // clamped
        var top = ScreenPresetCalculator.Compute(ScreenPreset.TopHalf, monitors, vb);
        var bottom = ScreenPresetCalculator.Compute(ScreenPreset.BottomHalf, monitors, vb);
        Assert.Equal(top.Height + bottom.Height, vb.Height);
        Assert.Equal(vb.Top, top.Top);
        Assert.Equal(vb.Bottom, bottom.Bottom);
    }

    // ----- RoundedCornerMask & CropMargins -----

    [Fact]
    public void RoundedCornerMask_ZeroAlphaAtFourCornersAndOpaqueCenter()
    {
        using var src = new Bitmap(200, 100, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(src)) g.Clear(Color.CornflowerBlue);

        using Bitmap masked = RoundedCornerMask.Apply(src, 20, CornerMask.All);
        Assert.Equal(0, masked.GetPixel(0, 0).A);
        Assert.Equal(0, masked.GetPixel(199, 0).A);
        Assert.Equal(0, masked.GetPixel(0, 99).A);
        Assert.Equal(0, masked.GetPixel(199, 99).A);
        Assert.Equal(255, masked.GetPixel(100, 50).A);
        Assert.Equal(255, masked.GetPixel(10, 50).A);
    }

    [Fact]
    public void RoundedCornerMask_LargeRadiusClampedAndSelectiveMask()
    {
        using var src = new Bitmap(80, 40, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(src)) g.Clear(Color.Red);

        using Bitmap huge = RoundedCornerMask.Apply(src, 9999);
        Assert.Equal(80, huge.Width);
        Assert.Equal(40, huge.Height);
        Assert.Equal(255, huge.GetPixel(40, 20).A);
        Assert.Equal(0, huge.GetPixel(0, 0).A);

        // Radius 0 returns unrounded copy
        using Bitmap noRound = RoundedCornerMask.Apply(src, 0);
        Assert.Equal(255, noRound.GetPixel(0, 0).A);

        // Only TopLeft rounded
        using Bitmap onlyTl = RoundedCornerMask.Apply(src, 12, CornerMask.TopLeft);
        Assert.Equal(0, onlyTl.GetPixel(0, 0).A);
        Assert.True(onlyTl.GetPixel(79, 0).A >= 250);
        Assert.True(onlyTl.GetPixel(40, 20).A >= 250);
    }

    [Fact]
    public void CropMarginsClampsAndMatchesEffectiveScreenRect()
    {
        using var src = new Bitmap(100, 80, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(src)) g.Clear(Color.Green);

        using Bitmap cropped = RoundedCornerMask.CropMargins(src, 10, 5, 20, 15);
        Assert.Equal(70, cropped.Width);
        Assert.Equal(60, cropped.Height);

        using Bitmap hugeMargins = RoundedCornerMask.CropMargins(src, 200, 200, 200, 200);
        Assert.True(hugeMargins.Width >= 1 && hugeMargins.Height >= 1);

        var winRect = new Rectangle(100, 200, 100, 80);
        var settings = new AppSettings { WindowCropLeft = 10, WindowCropTop = 5, WindowCropRight = 20, WindowCropBottom = 15 };
        Assert.Equal(new Rectangle(110, 205, 70, 60), WindowCapture.GetEffectiveScreenRect(winRect, settings));
    }

    // ----- WindowCaptureRules -----

    [Fact]
    public void WindowCaptureRules_MatchesCaseInsensitiveAndStripsExe()
    {
        var rules = new List<WindowCaptureRule>
        {
            new() { ProcessName = "idea64", ModeOverride = "Screen" },
            new() { ProcessName = "Citrix.EXE", ModeOverride = "printwindow" },
            new() { ProcessName = "", ModeOverride = "Screen" }
        };

        Assert.NotNull(WindowCaptureRules.FindRule(rules, "IDEA64"));
        Assert.Equal(WindowCaptureRules.ModeScreen, WindowCaptureRules.FindRule(rules, "idea64.exe")!.ModeOverride);
        Assert.Equal(WindowCaptureRules.ModePrintWindow, WindowCaptureRules.NormalizeModeOverride(WindowCaptureRules.FindRule(rules, "citrix")!.ModeOverride));
        Assert.Null(WindowCaptureRules.FindRule(rules, "otherapp"));
        Assert.Null(WindowCaptureRules.FindRule(rules, null));
        Assert.Null(WindowCaptureRules.FindRule(null, "idea64"));

        var normalized = WindowCaptureRules.NormalizeList(new[]
        {
            new WindowCaptureRule { ProcessName = "chrome.exe", ModeOverride = "screen" },
            new WindowCaptureRule { ProcessName = "CHROME", ModeOverride = "bogus" }, // duplicate ignored
            new WindowCaptureRule { ProcessName = "   ", ModeOverride = "Screen" }
        });
        Assert.Single(normalized);
        Assert.Equal("chrome", normalized[0].ProcessName);
        Assert.Equal("Screen", normalized[0].ModeOverride);
    }

    // ----- Cursor math & GDI leak safety -----

    [Fact]
    public void CursorPositionMath_HotspotOriginAndClipping()
    {
        var target = new Rectangle(100, 200, 500, 300);
        Point cursorScreen = new(150, 230);
        Point hotspot = new(4, 6);

        Assert.Equal(new Point(46, 24), CursorPositionMath.ComputeDrawPoint(cursorScreen, hotspot, target.Location));
        Assert.True(CursorPositionMath.IsInsideTarget(cursorScreen, target));
        Assert.False(CursorPositionMath.IsInsideTarget(new Point(50, 230), target));
        Assert.False(CursorPositionMath.IsInsideTarget(new Point(600, 500), target)); // exact right/bottom edge outside

        var rel = CursorPositionMath.ToRelative(cursorScreen, hotspot, target);
        Assert.True(rel.InsideTarget && rel.Visible);
        Assert.Equal(46, rel.X);
        Assert.Equal(24, rel.Y);
    }

    [DllImport("user32.dll")]
    private static extern int GetGuiResources(IntPtr hProcess, int uiFlags);

    [Fact]
    public void CursorCapture_RepeatedCallsDoNotLeakGdiHandles()
    {
        // Draw onto a full-screen-sized in-memory bitmap (never displayed on screen) repeatedly.
        var rect = new Rectangle(WindowCapture.VirtualScreenX, WindowCapture.VirtualScreenY, 64, 64);
        // Use a target origin near the current cursor so GetIconInfo/DrawIconEx path actually runs:
        Point cursor = Cursor.Position;
        var targetRect = new Rectangle(cursor.X - 10, cursor.Y - 10, 200, 200);
        using Bitmap bmp = new(200, 200, PixelFormat.Format32bppArgb);

        int before = GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 0);
        for (int i = 0; i < 40; i++)
            CursorCapture.DrawCursorOnBitmap(bmp, targetRect);
        int after = GetGuiResources(System.Diagnostics.Process.GetCurrentProcess().Handle, 0);

        Assert.InRange(after - before, -5, 5);
    }

    // ----- Magnifier placement & control -----

    [Fact]
    public void MagnifierPlacement_OffsetAndEdgeFlipping()
    {
        var size = new SizeF(250, 274);
        var container = new SizeF(1920, 1080);

        var normal = MagnifierPlacement.ComputePosition(new PointF(500, 500), size, container);
        Assert.Equal(522, normal.X, 1);
        Assert.Equal(522, normal.Y, 1);

        // Near right/bottom edges flips to left/top of cursor.
        var nearRightBottom = MagnifierPlacement.ComputePosition(new PointF(1890, 1050), size, container);
        Assert.True(nearRightBottom.X < 1890);
        Assert.True(nearRightBottom.Y < 1050);
        Assert.True(nearRightBottom.X + size.Width <= container.Width);
        Assert.True(nearRightBottom.Y + size.Height <= container.Height);

        // Tiny container clamps inside bounds without negative coordinates.
        var tiny = MagnifierPlacement.ComputePosition(new PointF(0, 0), size, new SizeF(100, 100));
        Assert.True(tiny.X >= 0 && tiny.Y >= 0);
    }

    [Fact]
    public void PixelMagnifierControl_ReadsExactCenterPixelColorFromBuffer()
    {
        RunInSta(() =>
        {
            // Build 64x64 BGRA32 bitmap with known solid color (R=10, G=20, B=30) except (10,10) = (R=255,G=0,B=128)
            var source = new System.Windows.Media.Imaging.WriteableBitmap(64, 64, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
            byte[] pixels = new byte[64 * 64 * 4];
            for (int i = 0; i < 64 * 64; i++)
            {
                pixels[i * 4] = 30;
                pixels[i * 4 + 1] = 20;
                pixels[i * 4 + 2] = 10;
                pixels[i * 4 + 3] = 255;
            }
            pixels[(10 * 64 + 10) * 4] = 128;     // B
            pixels[(10 * 64 + 10) * 4 + 1] = 0;   // G
            pixels[(10 * 64 + 10) * 4 + 2] = 255; // R
            source.WritePixels(new System.Windows.Int32Rect(0, 0, 64, 64), pixels, 64 * 4, 0);
            source.Freeze();

            var ctrl = new PixelMagnifierControl();
            ctrl.Attach(source, originScreenX: 1000, originScreenY: 2000);
            ctrl.UpdateMagnifier(new PointF(10, 10), 40, 20);

            Assert.Equal("#FF0080", ctrl.ColorText.Text);
            Assert.Contains("1010", ctrl.PosText.Text); // X: 1010
            Assert.Contains("2010", ctrl.PosText.Text); // Y: originScreenY(2000) + 10 = 2010
            Assert.Contains("40 × 20", ctrl.SizeText.Text);
        });
    }

    [Fact]
    public void AppSettings_M11SettingsRoundTripAndSanitization()
    {
        string path = Path.Combine(_tempDir, "settings.json");
        var settings = new AppSettings
        {
            SelectionImmediateOnMouseUp = true,
            ScreenCaptureMode = "fixed",
            FixedMonitorIndex = 1,
            CaptureMousepointer = true,
            WindowCaptureMode = "screen",
            WindowTransparentCorners = true,
            WindowCornerRadiusPx = 12,
            WindowCropLeft = 8,
            WindowCropTop = 2,
            WindowCropRight = 8,
            WindowCropBottom = 2,
            WindowCaptureRules =
            [
                new WindowCaptureRule { ProcessName = "idea64.exe", ModeOverride = "screen" },
                new WindowCaptureRule { ProcessName = "IDEA64", ModeOverride = "PrintWindow" }
            ],
            ShowWindowThumbnails = false,
            LastCapturedRegion = "10,20,300,200",
            LastCapturedMonitorDevice = "sig"
        };
        settings.Save(path);

        AppSettings loaded = AppSettings.Load(path);
        Assert.True(loaded.SelectionImmediateOnMouseUp);
        Assert.Equal("fixed", loaded.ScreenCaptureMode);
        Assert.Equal(1, loaded.FixedMonitorIndex);
        Assert.True(loaded.CaptureMousepointer);
        Assert.Equal("screen", loaded.WindowCaptureMode);
        Assert.True(loaded.WindowTransparentCorners);
        Assert.Equal(12, loaded.WindowCornerRadiusPx);
        Assert.False(loaded.ShowWindowThumbnails);
        Assert.Single(loaded.WindowCaptureRules); // duplicate ProcessName deduplicated on load
        Assert.Equal("idea64", loaded.WindowCaptureRules[0].ProcessName);
        Assert.Equal("Screen", loaded.WindowCaptureRules[0].ModeOverride);
        Assert.Equal("10,20,300,200", loaded.LastCapturedRegion);

        // Defaults on fresh settings object
        var fresh = new AppSettings();
        Assert.False(fresh.SelectionImmediateOnMouseUp);
        Assert.False(fresh.CaptureMousepointer);
        Assert.Equal("auto", fresh.ScreenCaptureMode);
        Assert.Equal("auto", fresh.WindowCaptureMode);
        Assert.True(fresh.ShowWindowThumbnails);
    }

    private static void RunInSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)), "STA thread timed out");
        if (error is not null) throw new Xunit.Sdk.XunitException("STA assertion failed: " + error);
    }
}

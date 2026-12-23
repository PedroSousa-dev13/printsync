using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using PrintSync.Services;
using PrintSync.Services.Destinations;
using PrintSync.Services.Editor;
using PrintSync.Services.Export;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using DrawingBitmap = System.Drawing.Bitmap;
using DrawingColor = System.Drawing.Color;
using DrawingPointF = System.Drawing.PointF;
using DrawingRect = System.Drawing.Rectangle;
using DrawingRectF = System.Drawing.RectangleF;
using Point = System.Windows.Point;
using IoPath = System.IO.Path;

namespace PrintSync.Views;

/// <summary>
/// Object-based capture editor v2 (M13): Selection tool with move/resize/rotate/duplicate/Z-order,
/// batched transactions, inline text editing, per-tool style memory, contextual PropertiesBar,
/// color picker + pipette, zoom/pan viewport, non-closing Save to Library and live destination export.
/// </summary>
public partial class EditorWindow : Window
{
    private enum Tool
    {
        Select, Arrow, Rectangle, Ellipse, Line, Text, Freehand, SpeechBubble, StepLabel,
        Highlight, Blur, Pixelate, Blackout, Crop
    }

    private enum GestureKind { None, DrawShape, FreehandDraw, MoveObjects, ResizeObject, RotateObject, Marquee, PanView }

    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(232, 216, 166)));
    private static readonly Brush HandleStrokeBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x0B, 0x0D, 0x12)));
    private static readonly Brush FaintAccentFill = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 232, 216, 166)));
    private static readonly Brush HighlightPreviewFill = Freeze(new SolidColorBrush(Color.FromArgb(0x55, 232, 216, 166)));
    private static readonly Brush BlackoutPreviewFill = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 21, 19, 12)));

    private readonly EditorDocument _doc;
    private readonly AppSettings? _settings;
    private readonly EditorSessionController? _session;
    private readonly DestinationDependencies? _destDeps;
    private readonly string _title;
    private readonly string _appName;

    private Tool _tool = Tool.Arrow;
    private readonly Dictionary<string, EditorToolStyle> _toolStyles = new();
    private readonly List<Guid> _selectedIds = [];

    // Internal cross-editor annotation clipboard (never touches Windows clipboard for objects).
    private static List<Annotation>? SharedAnnotationClipboard;
    private int _pasteCount;

    private EditorViewport _viewport;
    private bool _dragging;
    private GestureKind _gesture = GestureKind.None;
    private Handle _gestureHandle = Handle.None;
    private Point _startScreen;
    private Point _lastScreen;
    private DrawingPointF _startImage;
    private Annotation? _gestureOriginal;
    private double _gestureLastAngleDeg;
    private int _appliedMoveDx, _appliedMoveDy;
    private Guid _gestureObjectId;

    private Shape? _liveShape;
    private System.Windows.Shapes.Polyline? _freehandShape;
    private List<DrawingPointF>? _freehandPoints;
    private Rectangle? _marqueeShape;
    private bool _marqueeShift;
    private readonly Stopwatch _renderThrottle = Stopwatch.StartNew();

    private readonly DispatcherTimer _arrowBurstTimer;
    private bool _arrowBurstActive;

    private bool _inlineActive;
    private bool _inlineClosing;
    private bool _inlineIsNew;
    private Guid _inlineId;

    private bool _spaceDown;
    private bool _propSync;
    private bool _busyExporting;
    private bool _allowClose;
    private bool _confirmingClose;
    private int _nextStepNumber = 1;
    private byte[]? _previewPngBytes;

    public byte[]? EditedPng { get; private set; }

    /// <summary>Raised whenever Save (non-closing) persists to the Library via the session controller.</summary>
    public event Action<CaptureRecord>? SavedToLibrary;

    public EditorWindow(byte[] png)
        : this(png, null, null, null, "", "")
    {
    }

    public EditorWindow(
        byte[] png,
        AppSettings? settings,
        EditorSessionController? session = null,
        DestinationDependencies? destDeps = null,
        string title = "",
        string appName = "")
    {
        InitializeComponent();
        _doc = new EditorDocument(png);
        _settings = settings;
        _session = session;
        _destDeps = destDeps;
        _title = title ?? "";
        _appName = appName ?? "";

        foreach (AnnotationKind kind in Enum.GetValues<AnnotationKind>())
        {
            _toolStyles[kind.ToString()] = settings is not null
                ? EditorStyleStore.GetStyle(settings, kind, _doc.SuggestedStrokeWidth, _doc.SuggestedFontSize)
                : EditorToolStyle.DefaultForKind(kind, _doc.SuggestedStrokeWidth, _doc.SuggestedFontSize);
        }

        _viewport = new EditorViewport(800, 600, _doc.Width, _doc.Height);
        _arrowBurstTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _arrowBurstTimer.Tick += (_, _) => EndArrowBurst();

        PopulateFontFamilies();
        UpdateSizeText();
        UpdateStatusFlags();
        UpdateHint();
        RefreshPropertiesBar();
        RenderPreview();

        Loaded += (_, _) =>
        {
            _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
            UpdateImagePlacement();
            RedrawSelectionVisuals();
            Keyboard.Focus(this);
        };

        Overlay.MouseDown += (s, e) =>
        {
            if (e.MiddleButton == MouseButtonState.Pressed)
                Overlay_MouseMiddleButtonDown(s, e);
        };
        Overlay.MouseUp += (s, e) =>
        {
            if (e.MiddleButton == MouseButtonState.Pressed && _gesture == GestureKind.PanView)
                Overlay_MouseMiddleButtonUp(s, e);
        };

        Closing += Window_Closing;
        Localizer.Instance.LanguageChanged += (_, _) =>
        {
            UpdateHint();
            RefreshPropertiesBar();
        };
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush BrushFromDrawing(DrawingColor c)
    {
        var b = new SolidColorBrush(Color.FromArgb(c.A, c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private void PopulateFontFamilies()
    {
        var names = Fonts.SystemFontFamilies.Select(f => f.Source).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
        FontFamilyBox.ItemsSource = names;
    }

    // ----- Tool & style helpers -----

    private static AnnotationKind? KindForTool(Tool tool) => tool switch
    {
        Tool.Arrow => AnnotationKind.Arrow,
        Tool.Rectangle => AnnotationKind.Rectangle,
        Tool.Ellipse => AnnotationKind.Ellipse,
        Tool.Line => AnnotationKind.Line,
        Tool.Text => AnnotationKind.Text,
        Tool.Freehand => AnnotationKind.Freehand,
        Tool.SpeechBubble => AnnotationKind.SpeechBubble,
        Tool.StepLabel => AnnotationKind.StepLabel,
        Tool.Highlight => AnnotationKind.Highlight,
        Tool.Blur => AnnotationKind.Blur,
        Tool.Pixelate => AnnotationKind.Pixelate,
        Tool.Blackout => AnnotationKind.Blackout,
        _ => null
    };

    private EditorToolStyle StyleFor(AnnotationKind kind) =>
        _toolStyles.TryGetValue(kind.ToString(), out EditorToolStyle? s) ? s : EditorToolStyle.DefaultForKind(kind, _doc.SuggestedStrokeWidth, _doc.SuggestedFontSize);

    private void SetStyleForKind(AnnotationKind kind, EditorToolStyle style) =>
        _toolStyles[kind.ToString()] = EditorToolStyle.Sanitize(style, _doc.SuggestedStrokeWidth, _doc.SuggestedFontSize);

    private Annotation CreateFromStyle(AnnotationKind kind, int x, int y, int w, int h)
    {
        var style = StyleFor(kind);
        var a = new Annotation
        {
            Kind = kind,
            X = x,
            Y = y,
            Width = w,
            Height = h,
            FontSize = kind is AnnotationKind.StepLabel or AnnotationKind.Text or AnnotationKind.SpeechBubble ? style.FontSize : _doc.SuggestedFontSize,
            Text = ""
        };
        return EditorDocument.Sanitize(style.ApplyTo(a));
    }

    private Tool CurrentEffectiveContextToolKindAnnotation(out AnnotationKind? contextKind)
    {
        contextKind = null;
        if (_tool != Tool.Select)
        {
            contextKind = KindForTool(_tool);
            return _tool;
        }
        if (_selectedIds.Count > 0)
        {
            var selected = _selectedIds.Select(FindAnnotation).Where(a => a is not null).Select(a => a!).ToList();
            if (selected.Count > 0 && selected.All(a => a.Kind == selected[0].Kind))
                contextKind = selected[0].Kind;
        }
        return Tool.Select;
    }

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse(tag, out Tool tool) || tool == _tool && IsLoaded) return;

        if (IsLoaded)
        {
            CommitInlineText();
            EndArrowBurst();
            CancelActiveGesture(commitInstead: false);
            _tool = tool;
            if (_tool != Tool.Select) _selectedIds.Clear();
            _doc.CommitTransaction();
            RedrawSelectionVisuals();
            UpdateOverlayCursor();
            UpdateHint();
            RefreshPropertiesBar();
        }
        else
        {
            _tool = tool;
        }
    }

    private void SelectToolViaShortcut()
    {
        SelectToolRadio.IsChecked = true;
    }

    private void UpdateOverlayCursor()
    {
        if (_spaceDown) { Overlay.Cursor = Cursors.Hand; return; }
        Overlay.Cursor = _tool switch
        {
            Tool.Select => Cursors.Arrow,
            Tool.Text => Cursors.IBeam,
            _ => Cursors.Cross
        };
    }

    private void UpdateHint()
    {
        var loc = Localizer.Instance;
        HintText.Text = _tool switch
        {
            Tool.Select => loc.Get("Editor_Hint_Select"),
            Tool.Arrow => loc.Get("Editor_Hint_Arrow"),
            Tool.Rectangle => loc.Get("Editor_Hint_Rectangle"),
            Tool.Ellipse => loc.Get("Editor_Hint_Ellipse"),
            Tool.Line => loc.Get("Editor_Hint_Line"),
            Tool.Text => loc.Get("Editor_Hint_TextInline"),
            Tool.Freehand => loc.Get("Editor_Hint_Freehand"),
            Tool.SpeechBubble => loc.Get("Editor_Hint_SpeechBubble"),
            Tool.StepLabel => loc.Get("Editor_Hint_StepLabel"),
            Tool.Highlight => loc.Get("Editor_Hint_Highlight"),
            Tool.Blur => loc.Get("Editor_Hint_Blur"),
            Tool.Pixelate => loc.Get("Editor_Hint_Pixelate"),
            Tool.Blackout => loc.Get("Editor_Hint_Blackout"),
            Tool.Crop => loc.Get("Editor_Hint_Crop"),
            _ => ""
        };
    }

    private void UpdateStatusFlags()
    {
        UndoButton.IsEnabled = _doc.CanUndo;
        RedoButton.IsEnabled = _doc.CanRedo;
        SaveStateText.Text = _doc.IsDirty ? "●" : "✓";
        SaveStateText.ToolTip = _doc.IsDirty ? Localizer.Instance.Get("Editor_UnsavedDotTip") : Localizer.Instance.Get("Editor_SavedCleanTip");
    }

    // ----- Persistence: Save (non-closing), Apply (close with PNG), Close -----

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();
        PersistCurrentToSessionOrDefault(closeAfter: false);
    }

    /// <summary>Returns true when a Save succeeded (or produced an EditedPng fallback for non-Library editors).</summary>
    private bool PersistCurrentToSessionOrDefault(bool closeAfter)
    {
        try
        {
            using DrawingBitmap bmp = _doc.Render();
            byte[] png = ScreenCapture.ToPng(bmp);
            EditedPng = png;

            if (_session is not null)
            {
                EditorSaveResult result = _session.Save(png, bmp.Width, bmp.Height, _doc.Annotations);
                _doc.MarkClean();
                EditorStatusText.Text = Localizer.Instance.Format("Editor_SavedLibraryStatus", IoPath.GetFileName(result.Record.FilePath));
                SavedToLibrary?.Invoke(result.Record);
            }
            else if (_settings is not null && _session is null && _destDeps?.History is { } history && _sourceRecordForSave is not null)
            {
                bool ok = history.UpdatePng(_sourceRecordForSave.Id, png, bmp.Width, bmp.Height);
                if (ok)
                {
                    _doc.MarkClean();
                    EditorStatusText.Text = Localizer.Instance.Format("Editor_SavedLibraryStatus", IoPath.GetFileName(_sourceRecordForSave.FilePath));
                }
            }
            else if (!closeAfter)
            {
                // Standalone Save without Library target: ask where to save the flattened image (does not close editor).
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = "PNG (*.png)|*.png|JPEG (*.jpg)|*.jpg|WebP (*.webp)|*.webp",
                    FileName = string.IsNullOrWhiteSpace(_title) ? "PrintSync" : IoPath.GetFileNameWithoutExtension(_title),
                    InitialDirectory = _settings?.EffectiveOutputDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.Desktop)
                };
                if (dlg.ShowDialog(this) != true) return false;
                string ext = IoPath.GetExtension(dlg.FileName).ToLowerInvariant();
                var fmt = ext is ".jpg" or ".jpeg" ? ExportFormat.Jpeg : ext == ".webp" ? ExportFormat.Webp : ExportFormat.Png;
                byte[] bytes = ext == ".png" ? png : ImageEncoder.Encode(png, fmt);
                File.WriteAllBytes(dlg.FileName, bytes);
                _doc.MarkClean();
                EditorStatusText.Text = Localizer.Instance.Format("Editor_SavedFileStatus", IoPath.GetFileName(dlg.FileName));
            }

            UpdateStatusFlags();
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor Save failed", ex);
            EditorStatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }
    }

    private CaptureRecord? _sourceRecordForSave;

    public void SetSourceRecordForSave(CaptureRecord? record) => _sourceRecordForSave = record;

    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyAndClose();

    private void ApplyAndClose()
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();
        using DrawingBitmap bmp = _doc.Render();
        EditedPng = ScreenCapture.ToPng(bmp);
        _doc.MarkClean();
        _allowClose = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => ConfirmCloseIfDirty();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_allowClose) return;
        if (!_doc.IsDirty && !_inlineActive)
        {
            _allowClose = true;
            return;
        }
        e.Cancel = true;
        if (!_confirmingClose) ConfirmCloseIfDirty();
    }

    private void ConfirmCloseIfDirty()
    {
        if (_inlineActive)
        {
            // Finish inline editing into the model first so dirty check is accurate.
            CommitInlineText();
        }
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();

        if (!_doc.IsDirty)
        {
            _allowClose = true;
            DialogResult = false;
            return;
        }

        var loc = Localizer.Instance;
        _confirmingClose = true;
        try
        {
            MessageBoxResult choice = MessageBox.Show(
                this,
                loc.Get("Editor_UnsavedPrompt"),
                loc.Get("Editor_UnsavedTitle"),
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (choice == MessageBoxResult.Yes)
            {
                // Library sessions persist in place and close; standalone sessions return PNG via DialogResult.
                if (_session is not null || _sourceRecordForSave is not null)
                {
                    if (!PersistCurrentToSessionOrDefault(closeAfter: true)) return;
                    _allowClose = true;
                    DialogResult = true;
                }
                else
                {
                    ApplyAndClose();
                }
            }
            else if (choice == MessageBoxResult.No)
            {
                _allowClose = true;
                DialogResult = false;
            }
        }
        finally
        {
            _confirmingClose = false;
        }
    }

    // ----- Undo / Redo -----

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        if (_doc.Undo()) AfterDocStateChanged();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.Redo()) AfterDocStateChanged();
    }

    private void AfterDocStateChanged()
    {
        _selectedIds.RemoveAll(id => FindAnnotation(id) is null);
        _viewport.UpdateImageSize(_doc.Width, _doc.Height);
        UpdateSizeText();
        UpdateStatusFlags();
        RenderPreview();
        UpdateImagePlacement();
        RedrawSelectionVisuals();
        RefreshPropertiesBar();
    }

    // ----- Viewport & rendering -----

    private DrawingPointF ScreenToImage(Point screen, bool clampToImage = true)
    {
        DrawingPointF p = _viewport.ScreenToImage(new DrawingPointF((float)screen.X, (float)screen.Y));
        if (clampToImage)
        {
            p.X = (float)Math.Clamp(p.X, 0, _doc.Width);
            p.Y = (float)Math.Clamp(p.Y, 0, _doc.Height);
        }
        return p;
    }

    private Point ImageToScreen(double x, double y)
    {
        DrawingPointF p = _viewport.ImageToScreen(new DrawingPointF((float)x, (float)y));
        return new Point(p.X, p.Y);
    }

    private void UpdateImagePlacement()
    {
        PreviewImage.Width = Math.Max(1, _doc.Width * _viewport.Scale);
        PreviewImage.Height = Math.Max(1, _doc.Height * _viewport.Scale);
        PreviewImage.Margin = new Thickness(_viewport.OffsetX, _viewport.OffsetY, 0, 0);
        ZoomLevelText.Text = ((int)Math.Round(_viewport.Scale * 100)).ToString(System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    private void UpdateSizeText()
    {
        string text = $"{_doc.Width} × {_doc.Height} px";
        SizeText.Text = text;
        StatusSizeText.Text = text;
    }

    private void RenderPreview()
    {
        using DrawingBitmap bmp = _doc.Render();
        byte[] png = ScreenCapture.ToPng(bmp);
        _previewPngBytes = png;
        PreviewImage.Source = ScreenCapture.FromPng(png);
        UpdateSizeText();
        UpdateStatusFlags();
    }

    private void ThrottledRenderPreview()
    {
        if (_renderThrottle.ElapsedMilliseconds < 33) return;
        _renderThrottle.Restart();
        RenderPreview();
    }

    private void CanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_viewport is null) return;
        if (_viewport.CanvasWidth < 2 || _viewport.CanvasHeight < 2 || e.NewSize.Width < 2 || e.NewSize.Height < 2)
            _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
        else
            _viewport.UpdateCanvasSize(e.NewSize.Width, e.NewSize.Height);
        UpdateImagePlacement();
        RedrawSelectionVisuals();
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (_inlineActive || !CanvasHost.IsMouseOver) return;
        Point screen = e.GetPosition(Overlay);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            double factor = e.Delta > 0 ? 1.2 : 1.0 / 1.2;
            _viewport.ZoomAtFactor(new DrawingPointF((float)screen.X, (float)screen.Y), factor);
        }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            _viewport.PanBy(-e.Delta, 0);
        }
        else
        {
            _viewport.PanBy(0, -e.Delta);
        }
        UpdateImagePlacement();
        RedrawSelectionVisuals();
        if (_inlineActive) PositionInlineTextBox();
        e.Handled = true;
    }

    private void BestFit_Click(object sender, RoutedEventArgs e) => ApplyBestFit();

    private void ApplyBestFit()
    {
        _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
        UpdateImagePlacement();
        RedrawSelectionVisuals();
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        _viewport.ZoomAtFactor(new DrawingPointF((float)(Overlay.ActualWidth / 2), (float)(Overlay.ActualHeight / 2)), 1.25);
        UpdateImagePlacement();
        RedrawSelectionVisuals();
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        _viewport.ZoomAtFactor(new DrawingPointF((float)(Overlay.ActualWidth / 2), (float)(Overlay.ActualHeight / 2)), 1.0 / 1.25);
        UpdateImagePlacement();
        RedrawSelectionVisuals();
    }

    private void ZoomMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = CreateDarkContextMenu();
        foreach (double preset in EditorViewport.ZoomPresets)
        {
            int pct = (int)Math.Round(preset * 100);
            var item = new MenuItem { Header = $"{pct}%", Foreground = FindResource("Text") as Brush, Tag = preset };
            item.Click += (_, _) =>
            {
                _viewport.ZoomTo(preset, null);
                UpdateImagePlacement();
                RedrawSelectionVisuals();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var bestFitItem = new MenuItem { Header = Localizer.Instance.Get("Editor_BestFit"), Foreground = FindResource("Text") as Brush };
        bestFitItem.Click += (_, _) => ApplyBestFit();
        menu.Items.Add(bestFitItem);

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    // ----- Selection visuals & handles -----

    private Annotation? FindAnnotation(Guid id) => _doc.Annotations.FirstOrDefault(a => a.Id == id);

    private DrawingRectF BoundsOf(Guid id)
    {
        var a = FindAnnotation(id);
        return a is null ? DrawingRectF.Empty : EditorDocument.GetBounds(a);
    }

    private void RedrawSelectionVisuals()
    {
        SelectionCanvas.Children.Clear();
        _selectedIds.RemoveAll(id => FindAnnotation(id) is null);

        foreach (Guid id in _selectedIds)
        {
            var a = FindAnnotation(id)!;
            DrawingRectF bounds = EditorDocument.GetBounds(a);

            if (a.IsLineLike)
            {
                Point p1 = ImageToScreen(a.X, a.Y);
                Point p2 = ImageToScreen(a.X + a.Width, a.Y + a.Height);
                var line = new System.Windows.Shapes.Line
                {
                    X1 = p1.X, Y1 = p1.Y, X2 = p2.X, Y2 = p2.Y,
                    Stroke = AccentBrush, StrokeThickness = 1.5,
                    StrokeDashArray = new DoubleCollection { 4, 3 }
                };
                SelectionCanvas.Children.Add(line);
            }
            else
            {
                Point tl = ImageToScreen(bounds.Left, bounds.Top);
                Point tr = ImageToScreen(bounds.Right, bounds.Top);
                Point br = ImageToScreen(bounds.Right, bounds.Bottom);
                Point bl = ImageToScreen(bounds.Left, bounds.Bottom);
                if (a.RotationAngle != 0 && a.Kind != AnnotationKind.Freehand)
                {
                    var poly = new Polygon
                    {
                        Points = new PointCollection { tl, tr, br, bl },
                        Stroke = AccentBrush, StrokeThickness = 1.5,
                        Fill = Brushes.Transparent,
                        StrokeDashArray = new DoubleCollection { 4, 3 }
                    };
                    SelectionCanvas.Children.Add(poly);
                }
                else
                {
                    var rect = new Rectangle
                    {
                        Width = Math.Max(1, br.X - tl.X), Height = Math.Max(1, br.Y - tl.Y),
                        Stroke = AccentBrush, StrokeThickness = 1.5,
                        Fill = Brushes.Transparent,
                        StrokeDashArray = new DoubleCollection { 4, 3 }
                    };
                    Canvas.SetLeft(rect, tl.X);
                    Canvas.SetTop(rect, tl.Y);
                    SelectionCanvas.Children.Add(rect);
                }

                // Small connector to the rotation handle above the top-center handle.
                float centerXImg = bounds.X + bounds.Width / 2f;
                Point topMid = ImageToScreen(centerXImg, bounds.Top);
                var rotSpot = EditorHitTester.GetHandles(a, bounds, (float)(22.0 / _viewport.Scale))
                    .First(s => s.Handle == Handle.Rotate);
                Point rotScreen = ImageToScreen(rotSpot.Position.X, rotSpot.Position.Y);
                SelectionCanvas.Children.Add(new System.Windows.Shapes.Line
                {
                    X1 = topMid.X, Y1 = topMid.Y, X2 = rotScreen.X, Y2 = rotScreen.Y,
                    Stroke = AccentBrush, StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 2 }
                });
            }

            var spots = EditorHitTester.GetHandles(a, bounds, (float)(22.0 / _viewport.Scale));
            foreach (var spot in spots)
            {
                Point sp = ImageToScreen(spot.Position.X, spot.Position.Y);
                if (spot.Handle == Handle.Rotate || spot.Handle == Handle.Tail)
                {
                    double size = spot.Handle == Handle.Rotate ? 10 : 12;
                    var circle = new Ellipse
                    {
                        Width = size, Height = size,
                        Fill = spot.Handle == Handle.Tail ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8C, 0x42)) : AccentBrush,
                        Stroke = HandleStrokeBrush, StrokeThickness = 1.5
                    };
                    Canvas.SetLeft(circle, sp.X - size / 2);
                    Canvas.SetTop(circle, sp.Y - size / 2);
                    SelectionCanvas.Children.Add(circle);
                }
                else
                {
                    var sq = new Rectangle
                    {
                        Width = 8, Height = 8,
                        Fill = AccentBrush, Stroke = HandleStrokeBrush, StrokeThickness = 1.5
                    };
                    Canvas.SetLeft(sq, sp.X - 4);
                    Canvas.SetTop(sq, sp.Y - 4);
                    SelectionCanvas.Children.Add(sq);
                }
            }
        }
    }

    // ----- Mouse gestures -----

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point screen = e.GetPosition(Overlay);
        Point imageScreenPt = screen;
        DrawingPointF imagePt = ScreenToImage(imageScreenPt);

        if (_spaceDown)
        {
            BeginPanGesture(screen);
            e.Handled = true;
            return;
        }

        if (_inlineActive) CommitInlineText();

        if (_tool == Tool.Text)
        {
            var text = CreateFromStyle(AnnotationKind.Text, (int)Math.Round(imagePt.X), (int)Math.Round(imagePt.Y), 0, 0) with
            {
                Kind = AnnotationKind.Text,
                Text = ""
            };
            _doc.BeginTransaction();
            _doc.AddAnnotation(text);
            _selectedIds.Clear();
            _selectedIds.Add(text.Id);
            BeginInlineTextEditCore(text.Id, isNew: true, openTransaction: false);
            RedrawSelectionVisuals();
            e.Handled = true;
            return;
        }

        if (_tool == Tool.StepLabel)
        {
            var style = StyleFor(AnnotationKind.StepLabel);
            float d = Math.Max(16f, style.FontSize * 1.8f);
            int step = Math.Max(_nextStepNumber, _doc.Annotations.Where(a => a.Kind == AnnotationKind.StepLabel).Select(a => a.StepNumber).DefaultIfEmpty(0).Max() + 1);
            var label = CreateFromStyle(AnnotationKind.StepLabel, (int)Math.Round(imagePt.X - d / 2), (int)Math.Round(imagePt.Y - d / 2), (int)Math.Round(d), (int)Math.Round(d)) with
            {
                Kind = AnnotationKind.StepLabel,
                StepNumber = step
            };
            _nextStepNumber = step + 1;
            _doc.AddAnnotation(label);
            _selectedIds.Clear();
            _selectedIds.Add(label.Id);
            AfterDocStateChanged();
            e.Handled = true;
            return;
        }

        if (_tool == Tool.Select)
        {
            HandleSelectMouseDown(e, screen, imagePt);
            return;
        }

        // Draw tools (shapes, line/arrow, crop, freehand).
        _dragging = true;
        _startScreen = screen;
        _lastScreen = screen;
        _startImage = imagePt;
        Overlay.CaptureMouse();

        if (_tool == Tool.Freehand)
        {
            _gesture = GestureKind.FreehandDraw;
            _freehandPoints = [imagePt];
            _freehandShape = new System.Windows.Shapes.Polyline
            {
                Stroke = BrushFromDrawing(ColorParser.Parse(StyleFor(AnnotationKind.Freehand).Color)),
                StrokeThickness = Math.Max(1.5, StyleFor(AnnotationKind.Freehand).StrokeWidth * _viewport.Scale),
                StrokeLineJoin = PenLineJoin.Round,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false,
                Points = new PointCollection { screen }
            };
            Overlay.Children.Add(_freehandShape);
        }
        else
        {
            _gesture = GestureKind.DrawShape;
            RemoveLiveShape();
            _liveShape = CreateLiveShape();
            Overlay.Children.Add(_liveShape);
            UpdateLiveShape(screen);
        }
        e.Handled = true;
    }

    private void Overlay_MouseMiddleButtonDown(object sender, MouseButtonEventArgs e)
    {
        BeginPanGesture(e.GetPosition(Overlay));
        e.Handled = true;
    }

    private void BeginPanGesture(Point screen)
    {
        if (_inlineActive) CommitInlineText();
        _dragging = true;
        _gesture = GestureKind.PanView;
        _lastScreen = screen;
        Overlay.CaptureMouse();
        Overlay.Cursor = Cursors.SizeAll;
    }

    private void HandleSelectMouseDown(MouseButtonEventArgs e, Point screen, DrawingPointF imagePt)
    {
        float tol = (float)(4.0 / _viewport.Scale);
        float handleRadius = (float)(5.0 / _viewport.Scale);
        float rotateOffset = (float)(22.0 / _viewport.Scale);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);

        // Double-click on Text or SpeechBubble enters inline editing at that exact place.
        if (e.ClickCount >= 2)
        {
            Guid? hitId = EditorHitTester.HitTest(_doc.Annotations, imagePt, tol, BoundsOf);
            if (hitId is { } textId && FindAnnotation(textId) is { IsTextual: true })
            {
                _selectedIds.Clear();
                _selectedIds.Add(textId);
                RedrawSelectionVisuals();
                BeginInlineTextEdit(textId);
                e.Handled = true;
                return;
            }
        }

        EditorHitResult hit = EditorHitTester.HitTestHandlesOrBody(
            _doc.Annotations, imagePt, tol, BoundsOf, _selectedIds, handleRadius, rotateOffset);

        if (hit.AnnotationId is { } id && hit.Handle != Handle.None)
        {
            if (hit.Handle == Handle.Body)
            {
                if (shift)
                {
                    var toggled = EditorHitTester.ApplyClickSelection(_selectedIds, id, shiftPressed: true);
                    _selectedIds.Clear();
                    _selectedIds.AddRange(toggled);
                    RedrawSelectionVisuals();
                    RefreshPropertiesBar();
                    e.Handled = true;
                    return;
                }

                if (!_selectedIds.Contains(id))
                {
                    _selectedIds.Clear();
                    _selectedIds.Add(id);
                }
                RefreshPropertiesBar();
                RedrawSelectionVisuals();

                _gesture = GestureKind.MoveObjects;
                _gestureObjectId = id;
                _startImage = imagePt;
                _appliedMoveDx = _appliedMoveDy = 0;
                _doc.BeginTransaction();
                _dragging = true;
                Overlay.CaptureMouse();
                e.Handled = true;
                return;
            }

            // Handle gesture: rotation, endpoint, tail or resize handle.
            var ann = FindAnnotation(id)!;
            _gestureObjectId = id;
            _gestureOriginal = ann;
            _gestureHandle = hit.Handle;
            _startImage = imagePt;
            _startScreen = screen;

            if (hit.Handle == Handle.Rotate)
            {
                _gesture = GestureKind.RotateObject;
                DrawingPointF center = EditorDocument.GetVisualCenter(ann);
                Point centerScreen = ImageToScreen(center.X, center.Y);
                _gestureLastAngleDeg = AngleDegBetween(centerScreen, screen);
            }
            else
            {
                _gesture = GestureKind.ResizeObject;
            }

            _doc.BeginTransaction();
            _dragging = true;
            Overlay.CaptureMouse();
            e.Handled = true;
            return;
        }

        // Empty space: start marquee (Shift adds to current selection on release).
        _marqueeShift = shift;
        if (!shift) _selectedIds.Clear();
        _marqueeShape = new Rectangle
        {
            Stroke = AccentBrush, StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 3 },
            Fill = FaintAccentFill,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_marqueeShape, screen.X);
        Canvas.SetTop(_marqueeShape, screen.Y);
        _marqueeShape.Width = 0;
        _marqueeShape.Height = 0;
        Overlay.Children.Add(_marqueeShape);
        _startScreen = screen;
        _lastScreen = screen;
        _gesture = GestureKind.Marquee;
        _dragging = true;
        Overlay.CaptureMouse();
        RedrawSelectionVisuals();
        RefreshPropertiesBar();
        e.Handled = true;
    }

    private static double AngleDegBetween(Point center, Point point) =>
        Math.Atan2(point.Y - center.Y, point.X - center.X) * 180.0 / Math.PI;

    private static double WrapDelta180(double delta)
    {
        while (delta > 180.0) delta -= 360.0;
        while (delta < -180.0) delta += 360.0;
        return delta;
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        Point screen = e.GetPosition(Overlay);
        if (!_dragging) return;
        DrawingPointF imagePt = ScreenToImage(screen);

        switch (_gesture)
        {
            case GestureKind.PanView:
            {
                _viewport.PanBy(screen.X - _lastScreen.X, screen.Y - _lastScreen.Y);
                _lastScreen = screen;
                UpdateImagePlacement();
                RedrawSelectionVisuals();
                break;
            }
            case GestureKind.MoveObjects:
            {
                int totalDx = (int)Math.Round(imagePt.X - _startImage.X);
                int totalDy = (int)Math.Round(imagePt.Y - _startImage.Y);
                int dx = totalDx - _appliedMoveDx, dy = totalDy - _appliedMoveDy;
                if (dx != 0 || dy != 0)
                {
                    _doc.MoveAnnotations(_selectedIds, dx, dy);
                    _appliedMoveDx = totalDx;
                    _appliedMoveDy = totalDy;
                    ThrottledRenderPreview();
                    RedrawSelectionVisuals();
                    UpdateStatusFlags();
                }
                break;
            }
            case GestureKind.ResizeObject when _gestureOriginal is not null:
            {
                int dx = (int)Math.Round(imagePt.X - _startImage.X);
                int dy = (int)Math.Round(imagePt.Y - _startImage.Y);
                ResizeGestureByDelta(dx, dy, imagePt);
                ThrottledRenderPreview();
                RedrawSelectionVisuals();
                UpdateStatusFlags();
                break;
            }
            case GestureKind.RotateObject when _gestureOriginal is not null:
            {
                var origCenterImg = EditorDocument.GetVisualCenter(FindAnnotation(_gestureObjectId) ?? _gestureOriginal);
                Point centerScreen = ImageToScreen(origCenterImg.X, origCenterImg.Y);
                double curAngle = AngleDegBetween(centerScreen, screen);
                double delta = WrapDelta180(curAngle - _gestureLastAngleDeg);
                _gestureLastAngleDeg = curAngle;
                if (Math.Abs(delta) > 0.05)
                {
                    ApplyRotationDelta(new[] { _gestureObjectId }, delta);
                    ThrottledRenderPreview();
                    RedrawSelectionVisuals();
                    UpdateStatusFlags();
                }
                break;
            }
            case GestureKind.Marquee:
            {
                _lastScreen = screen;
                if (_marqueeShape is not null)
                {
                    Canvas.SetLeft(_marqueeShape, Math.Min(_startScreen.X, screen.X));
                    Canvas.SetTop(_marqueeShape, Math.Min(_startScreen.Y, screen.Y));
                    _marqueeShape.Width = Math.Abs(screen.X - _startScreen.X);
                    _marqueeShape.Height = Math.Abs(screen.Y - _startScreen.Y);
                }
                break;
            }
            case GestureKind.FreehandDraw when _freehandPoints is not null:
            {
                DrawingPointF last = _freehandPoints[^1];
                if (EditorHitTester.Distance(imagePt, last) >= 1.5f)
                {
                    _freehandPoints.Add(imagePt);
                    _freehandShape!.Points = new PointCollection(_freehandPoints.Select(p => ImageToScreen(p.X, p.Y)));
                }
                break;
            }
            case GestureKind.DrawShape:
            {
                _lastScreen = screen;
                UpdateLiveShape(screen);
                break;
            }
        }
    }

    private void ResizeGestureByDelta(int dx, int dy, DrawingPointF imagePt)
    {
        var orig = _gestureOriginal!;
        if (_gestureHandle is Handle.Start or Handle.End && orig.IsLineLike)
        {
            int startX = orig.X + dx, startY = orig.Y + dy;
            int endX = orig.X + orig.Width + dx, endY = orig.Y + orig.Height + dy;
            _doc.UpdateAnnotation(_gestureObjectId, a => _gestureHandle == Handle.Start
                ? a with { X = startX, Y = startY, Width = (orig.X + orig.Width) - startX, Height = (orig.Y + orig.Height) - startY }
                : a with { Width = endX - orig.X, Height = endY - orig.Y });
            return;
        }

        if (_gestureHandle == Handle.Tail)
        {
            _doc.UpdateTailPoint(_gestureObjectId, imagePt);
            return;
        }

        float l = orig.X, t = orig.Y, r = orig.X + orig.Width, b = orig.Y + orig.Height;
        switch (_gestureHandle)
        {
            case Handle.TopLeft: l += dx; t += dy; break;
            case Handle.Top: t += dy; break;
            case Handle.TopRight: r += dx; t += dy; break;
            case Handle.Right: r += dx; break;
            case Handle.BottomRight: r += dx; b += dy; break;
            case Handle.Bottom: b += dy; break;
            case Handle.BottomLeft: l += dx; b += dy; break;
            case Handle.Left: l += dx; break;
        }
        int nl = (int)MathF.Round(l), nt = (int)MathF.Round(t);
        int nr = (int)MathF.Round(r), nb = (int)MathF.Round(b);
        int w = Math.Max(2, nr - nl), h = Math.Max(2, nb - nt);
        bool keepAspect = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        _doc.ResizeAnnotation(_gestureObjectId, new DrawingRect(nl, nt, w, h), keepAspect);
    }

    private void ApplyRotationDelta(IReadOnlyCollection<Guid> ids, double deltaDeg)
    {
        var lineIds = ids.Where(id => FindAnnotation(id) is { } a && (a.IsLineLike || a.Kind == AnnotationKind.Freehand)).ToList();
        var restIds = ids.Where(id => FindAnnotation(id) is { } a && !a.IsLineLike && a.Kind != AnnotationKind.Freehand).ToList();
        if (lineIds.Count > 0) _doc.RotateAnnotations(lineIds, deltaDeg);
        foreach (Guid id in restIds)
        {
            if (FindAnnotation(id) is { } a)
                _doc.SetRotation(id, a.RotationAngle + deltaDeg);
        }
    }

    private void Overlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        FinishMouseGesture(e.GetPosition(Overlay), isMiddle: false);
    }

    private void Overlay_MouseMiddleButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        FinishMouseGesture(e.GetPosition(Overlay), isMiddle: true);
    }

    private void FinishMouseGesture(Point endScreen, bool isMiddle)
    {
        _ = isMiddle;
        var completedGesture = _gesture;
        _gesture = GestureKind.None;
        _dragging = false;
        _gestureHandle = Handle.None;
        if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();

        switch (completedGesture)
        {
            case GestureKind.PanView:
                UpdateOverlayCursor();
                break;

            case GestureKind.MoveObjects:
            case GestureKind.ResizeObject:
            case GestureKind.RotateObject:
                _doc.CommitTransaction();
                AfterDocStateChanged();
                break;

            case GestureKind.Marquee:
                RemoveMarqueeVisual();
                DrawingPointF m1 = ScreenToImage(_startScreen, clampToImage: false);
                DrawingPointF m2 = ScreenToImage(endScreen, clampToImage: false);
                var marqueeImg = new DrawingRectF(Math.Min(m1.X, m2.X), Math.Min(m1.Y, m2.Y), Math.Abs(m2.X - m1.X), Math.Abs(m2.Y - m1.Y));
                var hits = EditorHitTester.MarqueeSelect(_doc.Annotations, marqueeImg, BoundsOf);
                var merged = EditorHitTester.ApplyMarqueeSelection(_marqueeShift ? _selectedIds : Array.Empty<Guid>(), hits, _marqueeShift);
                _selectedIds.Clear();
                _selectedIds.AddRange(merged);
                RedrawSelectionVisuals();
                RefreshPropertiesBar();
                break;

            case GestureKind.FreehandDraw:
            {
                RemoveFreehandVisual();
                var pts = SimplifyPoints(_freehandPoints);
                _freehandPoints = null;
                if (pts.Count >= 2)
                {
                    var dataPts = pts.Select(p => new PointFData(p.X, p.Y)).ToList();
                    var ann = CreateFromStyle(AnnotationKind.Freehand, (int)Math.Round(pts[0].X), (int)Math.Round(pts[0].Y), 0, 0)
                        .WithPoints(dataPts) with { Kind = AnnotationKind.Freehand };
                    _doc.AddAnnotation(ann);
                    AfterDocStateChanged();
                }
                break;
            }

            case GestureKind.DrawShape:
            {
                RemoveLiveShape();
                DrawingPointF s = ScreenToImage(_startScreen);
                DrawingPointF t = ScreenToImage(endScreen);
                CreateShapeOrCropFromDrag(s, t, _startScreen, endScreen);
                break;
            }
        }
        UpdateOverlayCursor();
    }

    private static List<DrawingPointF> SimplifyPoints(List<DrawingPointF>? input)
    {
        if (input is null || input.Count < 2) return [];
        var result = new List<DrawingPointF> { input[0] };
        for (int i = 1; i < input.Count; i++)
            if (EditorHitTester.Distance(result[^1], input[i]) >= 0.8f) result.Add(input[i]);
        if (result.Count < 2) result.Add(input[^1]);
        return result;
    }

    private void CreateShapeOrCropFromDrag(DrawingPointF s, DrawingPointF t, Point sScreen, Point tScreen)
    {
        if ((tScreen - sScreen).Length < 4) return;

        int x1 = (int)Math.Round(s.X), y1 = (int)Math.Round(s.Y);
        int x2 = (int)Math.Round(t.X), y2 = (int)Math.Round(t.Y);
        int left = Math.Min(x1, x2), top = Math.Min(y1, y2);
        int width = Math.Abs(x2 - x1), height = Math.Abs(y2 - y1);

        if (_tool == Tool.Crop)
        {
            if (width < 2 || height < 2) return;
            if (_doc.Crop(left, top, width, height))
            {
                _selectedIds.Clear();
                _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
                AfterDocStateChanged();
                RefreshPropertiesBar();
            }
            return;
        }

        if (KindForTool(_tool) is not { } kind) return;
        Annotation ann = kind switch
        {
            AnnotationKind.Line or AnnotationKind.Arrow => CreateFromStyle(kind, x1, y1, x2 - x1, y2 - y1) with { Kind = kind, X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1 },
            _ when width < 3 || height < 3 => null!,
            _ => CreateFromStyle(kind, left, top, width, height) with { Kind = kind }
        };
        if (ann is null) return;
        _doc.AddAnnotation(ann);
        AfterDocStateChanged();
    }

    private void CancelActiveGesture(bool commitInstead)
    {
        if (!_dragging && !_doc.InTransaction) return;
        if (commitInstead && _dragging)
        {
            // Commit cleanly rather than leaving an open batch.
            _gesture = GestureKind.None;
            _dragging = false;
            RemoveLiveShape();
            RemoveFreehandVisual();
            RemoveMarqueeVisual();
            if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
            _doc.CommitTransaction();
            AfterDocStateChanged();
            return;
        }

        _gesture = GestureKind.None;
        _dragging = false;
        RemoveLiveShape();
        RemoveFreehandVisual();
        RemoveMarqueeVisual();
        if (Overlay.IsMouseCaptured) Overlay.ReleaseMouseCapture();
        _doc.CancelTransaction();
        AfterDocStateChanged();
        UpdateOverlayCursor();
    }

    private void RemoveLiveShape()
    {
        if (_liveShape is not null) { Overlay.Children.Remove(_liveShape); _liveShape = null; }
    }

    private void RemoveFreehandVisual()
    {
        if (_freehandShape is not null) { Overlay.Children.Remove(_freehandShape); _freehandShape = null; }
    }

    private void RemoveMarqueeVisual()
    {
        if (_marqueeShape is not null) { Overlay.Children.Remove(_marqueeShape); _marqueeShape = null; }
    }

    private Shape CreateLiveShape()
    {
        Shape shape;
        if (_tool is Tool.Line or Tool.Arrow)
        {
            shape = new System.Windows.Shapes.Line
            {
                Stroke = AccentBrush, StrokeThickness = 2,
                StrokeDashArray = _tool == Tool.Arrow ? new DoubleCollection { 4, 2 } : null
            };
        }
        else
        {
            Brush fill = _tool switch
            {
                Tool.Highlight => HighlightPreviewFill,
                Tool.Blur or Tool.Pixelate or Tool.Crop => FaintAccentFill,
                Tool.Blackout => BlackoutPreviewFill,
                Tool.SpeechBubble => new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255)),
                _ => Brushes.Transparent
            };
            shape = new Rectangle
            {
                Stroke = AccentBrush, StrokeThickness = 2, Fill = fill,
                RadiusX = _tool == Tool.SpeechBubble ? 10 : 2,
                RadiusY = _tool == Tool.SpeechBubble ? 10 : 2
            };
        }
        shape.IsHitTestVisible = false;
        return shape;
    }

    private void UpdateLiveShape(Point current)
    {
        if (_liveShape is System.Windows.Shapes.Line line)
        {
            line.X1 = _startScreen.X;
            line.Y1 = _startScreen.Y;
            line.X2 = current.X;
            line.Y2 = current.Y;
        }
        else if (_liveShape is Rectangle rect)
        {
            Canvas.SetLeft(rect, Math.Min(_startScreen.X, current.X));
            Canvas.SetTop(rect, Math.Min(_startScreen.Y, current.Y));
            rect.Width = Math.Abs(current.X - _startScreen.X);
            rect.Height = Math.Abs(current.Y - _startScreen.Y);
        }
    }

    private void Overlay_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point screen = e.GetPosition(Overlay);
        DrawingPointF imagePt = ScreenToImage(screen);
        Guid? hit = EditorHitTester.HitTest(_doc.Annotations, imagePt, (float)(4.0 / _viewport.Scale), BoundsOf);

        if (hit is { } id && !_selectedIds.Contains(id))
        {
            _selectedIds.Clear();
            _selectedIds.Add(id);
            RedrawSelectionVisuals();
            RefreshPropertiesBar();
        }

        if (_selectedIds.Count == 0)
        {
            e.Handled = true;
            return;
        }

        var loc = Localizer.Instance;
        var menu = CreateDarkContextMenu();
        void AddItem(string header, Action action, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, Foreground = FindResource("Text") as Brush };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        AddItem(loc.Get("ZOrder_BringToFront") + "  (Home)", () => { _doc.BringToFront(_selectedIds); AfterDocStateChanged(); });
        AddItem(loc.Get("ZOrder_BringForward") + "  (PgUp)", () => { _doc.BringForward(_selectedIds); AfterDocStateChanged(); });
        AddItem(loc.Get("ZOrder_SendBackward") + "  (PgDn)", () => { _doc.SendBackward(_selectedIds); AfterDocStateChanged(); });
        AddItem(loc.Get("ZOrder_SendToBack") + "  (End)", () => { _doc.SendToBack(_selectedIds); AfterDocStateChanged(); });
        menu.Items.Add(new Separator());
        bool singleText = _selectedIds.Count == 1 && FindAnnotation(_selectedIds[0]) is { IsTextual: true };
        AddItem(loc.Get("Object_EditText"), () =>
        {
            if (_selectedIds.Count == 1) BeginInlineTextEdit(_selectedIds[0]);
        }, singleText);
        AddItem(loc.Get("Action_Duplicate") + "  (Ctrl+D)", DuplicateSelected);
        AddItem(loc.Get("Recent_DeleteToolTip") + "  (Del)", DeleteSelected);

        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static ContextMenu CreateDarkContextMenu() => new()
    {
        Background = new SolidColorBrush(Color.FromRgb(0x16, 0x19, 0x22)),
        Foreground = new SolidColorBrush(Color.FromRgb(0xF2, 0xF1, 0xEC)),
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x2E, 0x34, 0x42)),
        BorderThickness = new Thickness(1),
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
        FontSize = 12
    };

    // ----- Inline text editing -----

    private void BeginInlineTextEdit(Guid id) => BeginInlineTextEditCore(id, isNew: false, openTransaction: true);

    private void BeginInlineTextEditCore(Guid id, bool isNew, bool openTransaction)
    {
        var a = FindAnnotation(id);
        if (a is null || !a.IsTextual) return;
        if (_inlineActive) CommitInlineText();

        if (openTransaction || !_doc.InTransaction) _doc.BeginTransaction();

        _inlineActive = true;
        _inlineClosing = false;
        _inlineIsNew = isNew;
        _inlineId = id;

        InlineTextBox.Text = a.Text;
        StyleInlineTextBox(a);
        PositionInlineTextBox();
        InlineTextBox.Visibility = Visibility.Visible;
        Keyboard.Focus(InlineTextBox);
        InlineTextBox.CaretIndex = InlineTextBox.Text.Length;
    }

    private void StyleInlineTextBox(Annotation a)
    {
        try { InlineTextBox.FontFamily = new System.Windows.Media.FontFamily(string.IsNullOrWhiteSpace(a.FontFamily) ? "Segoe UI" : a.FontFamily); }
        catch (ArgumentException) { InlineTextBox.FontFamily = new System.Windows.Media.FontFamily("Segoe UI"); }
        InlineTextBox.FontSize = Math.Max(10, a.FontSize * _viewport.Scale);
        InlineTextBox.FontWeight = a.FontBold ? FontWeights.Bold : FontWeights.Normal;
        InlineTextBox.FontStyle = a.FontItalic ? FontStyles.Italic : FontStyles.Normal;
        DrawingColor textCol = ColorParser.Parse(a.Color);
        InlineTextBox.Foreground = ColorParser.Luminance(textCol) > 145
            ? new SolidColorBrush(Color.FromArgb(255, textCol.R, textCol.G, textCol.B))
            : Brushes.White;
    }

    private void PositionInlineTextBox()
    {
        var a = FindAnnotation(_inlineId);
        if (a is null) return;
        Point topLeft = ImageToScreen(a.X, a.Y);
        double w = a.Kind == AnnotationKind.SpeechBubble
            ? Math.Max(80, (a.Width - 20) * _viewport.Scale)
            : Math.Max(170, ((a.WrapWidth > 0 ? a.WrapWidth : EditorDocument.GetBounds(a).Width + 48) * _viewport.Scale));
        InlineTextBox.Width = w;
        if (a.Kind == AnnotationKind.SpeechBubble) InlineTextBox.Height = Math.Max(36, (a.Height - 14) * _viewport.Scale);
        else { InlineTextBox.ClearValue(FrameworkElement.HeightProperty); }
        double offsetX = a.Kind == AnnotationKind.SpeechBubble ? (topLeft.X + 8 * _viewport.Scale) : topLeft.X;
        InlineTextBox.Margin = new Thickness(offsetX, topLeft.Y, 0, 0);
    }

    private void CommitInlineText()
    {
        if (!_inlineActive || _inlineClosing) return;
        _inlineClosing = true;
        string text = InlineTextBox.Text;
        Guid id = _inlineId;
        bool isNew = _inlineIsNew;

        InlineTextBox.Visibility = Visibility.Collapsed;
        _inlineActive = false;
        _inlineId = Guid.Empty;

        try
        {
            if (!_doc.InTransaction) _doc.BeginTransaction();
            if (isNew && string.IsNullOrWhiteSpace(text)) _doc.DeleteAnnotations([id]);
            else _doc.UpdateAnnotation(id, a => a with { Text = text });
            _doc.CommitTransaction();
        }
        finally
        {
            _inlineClosing = false;
        }
        RenderPreview();
        RedrawSelectionVisuals();
        RefreshPropertiesBar();
        Keyboard.Focus(this);
    }

    private void CancelInlineText()
    {
        if (!_inlineActive) return;
        _inlineClosing = true;
        Guid id = _inlineId;
        bool isNew = _inlineIsNew;
        InlineTextBox.Visibility = Visibility.Collapsed;
        _inlineActive = false;
        _inlineId = Guid.Empty;

        try
        {
            if (isNew)
            {
                if (!_doc.InTransaction) _doc.BeginTransaction();
                _doc.DeleteAnnotations([id]);
                _doc.CommitTransaction(); // net-zero diff vs before creation -> no undo entry added
            }
            else
            {
                _doc.CancelTransaction();
            }
        }
        finally { _inlineClosing = false; }

        RenderPreview();
        RedrawSelectionVisuals();
        RefreshPropertiesBar();
        Keyboard.Focus(this);
    }

    private void InlineTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            CommitInlineText();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CancelInlineText();
        }
    }

    private void InlineTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_inlineActive && !_inlineClosing) CommitInlineText();
    }

    // ----- PropertiesBar -----

    private void RefreshPropertiesBar()
    {
        if (PropertiesBar is null) return;
        _ = CurrentEffectiveContextToolKindAnnotation(out AnnotationKind? kind);
        contextKindForBar = kind;

        if (kind is null && _tool is Tool.Select or Tool.Crop)
        {
            PropertiesBar.Visibility = Visibility.Collapsed;
            return;
        }
        if (kind is null) { PropertiesBar.Visibility = Visibility.Collapsed; return; }

        var selected = _selectedIds.Select(FindAnnotation).Where(a => a is not null).Select(a => a!).ToList();
        var representative = selected.Count > 0 ? selected[0] : null;
        bool mixedColor = selected.Count > 1 && selected.Select(s => s.Color.ToLowerInvariant()).Distinct().Count() > 1;
        bool mixedFill = selected.Count > 1 && selected.Select(s => s.FillColor.ToLowerInvariant()).Distinct().Count() > 1;

        PropertiesBar.Visibility = Visibility.Visible;
        bool isText = kind is AnnotationKind.Text or AnnotationKind.SpeechBubble;
        bool isShape = kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.SpeechBubble
            or AnnotationKind.StepLabel or AnnotationKind.Highlight;

        LineColorGroup.Visibility = kind is not (AnnotationKind.Blur or AnnotationKind.Pixelate or AnnotationKind.Blackout)
            ? Visibility.Visible : Visibility.Collapsed;
        FillGroup.Visibility = isShape ? Visibility.Visible : Visibility.Collapsed;
        StrokeGroup.Visibility = kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse or AnnotationKind.Line or AnnotationKind.Arrow
            or AnnotationKind.Freehand or AnnotationKind.SpeechBubble ? Visibility.Visible : Visibility.Collapsed;
        ArrowHeadGroup.Visibility = kind is AnnotationKind.Line or AnnotationKind.Arrow ? Visibility.Visible : Visibility.Collapsed;
        ShadowGroup.Visibility = kind is not (AnnotationKind.Blur or AnnotationKind.Pixelate or AnnotationKind.Blackout or AnnotationKind.Highlight or AnnotationKind.StepLabel or AnnotationKind.Image)
            ? Visibility.Visible : Visibility.Collapsed;
        FontGroup.Visibility = isText ? Visibility.Visible : Visibility.Collapsed;
        TextBgGroup.Visibility = kind == AnnotationKind.Text ? Visibility.Visible : Visibility.Collapsed;
        BlurGroup.Visibility = kind == AnnotationKind.Blur ? Visibility.Visible : Visibility.Collapsed;
        PixelGroup.Visibility = kind == AnnotationKind.Pixelate ? Visibility.Visible : Visibility.Collapsed;

        _propSync = true;
        try
        {
            string colorHex = representative?.Color ?? StyleFor(kind.Value).Color;
            string fillHex = representative?.FillColor ?? StyleFor(kind.Value).FillColor;
            DrawingColor lc = ColorParser.Parse(colorHex);
            LineColorButton.Background = mixedColor ? new SolidColorBrush(Color.FromRgb(0x55, 0x59, 0x63)) : BrushFromDrawing(lc);
            LineColorHexText.Text = mixedColor ? "···" : ColorParser.ToHex(lc, lc.A < 255);

            DrawingColor fc = ColorParser.Parse(fillHex, DrawingColor.Transparent);
            FillColorButton.Background = mixedFill || fc.A == 0
                ? new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x38))
                : BrushFromDrawing(fc);
            FillColorButton.Content = fc.A == 0 ? new TextBlock { Text = "Ø", Foreground = Brushes.Gray, FontSize = 12, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null;
            FillColorHexText.Text = mixedFill ? "···" : fc.A == 0 ? "Transparent" : ColorParser.ToHex(fc, true);

            StrokeStepper.Value = Math.Clamp(representative?.StrokeWidth ?? StyleFor(kind.Value).StrokeWidth, 1, 30);

            string arrowStyle = representative?.ArrowHeadStyle ?? StyleFor(kind.Value).ArrowHeadStyle;
            foreach (ComboBoxItem item in ArrowHeadBox.Items)
            {
                if (string.Equals(item.Tag as string, arrowStyle, StringComparison.OrdinalIgnoreCase)) { ArrowHeadBox.SelectedItem = item; break; }
            }

            ShadowToggle.IsChecked = representative?.Shadow ?? StyleFor(kind.Value).Shadow;
            string family = representative?.FontFamily ?? StyleFor(kind.Value).FontFamily;
            FontFamilyBox.SelectedItem = family;
            FontSizeStepper.Value = Math.Clamp(representative?.FontSize ?? StyleFor(kind.Value).FontSize, 6, 144);
            BoldToggle.IsChecked = representative?.FontBold ?? StyleFor(kind.Value).FontBold;
            ItalicToggle.IsChecked = representative?.FontItalic ?? StyleFor(kind.Value).FontItalic;

            string ha = representative?.TextHAlign ?? StyleFor(kind.Value).TextHAlign;
            string va = representative?.TextVAlign ?? StyleFor(kind.Value).TextVAlign;
            HAlignNear.IsChecked = ha == "Near"; HAlignCenter.IsChecked = ha == "Center"; HAlignFar.IsChecked = ha == "Far";
            VAlignNear.IsChecked = va == "Near"; VAlignCenter.IsChecked = va == "Center"; VAlignFar.IsChecked = va == "Far";

            bool textBg = representative?.ShowTextBackground ?? StyleFor(kind.Value).ShowTextBackground;
            TextBgToggle.IsChecked = textBg;
            DrawingColor bgCol = ColorParser.Parse(representative?.TextBackgroundColor ?? StyleFor(kind.Value).TextBackgroundColor, DrawingColor.FromArgb(150, 0, 0, 0));
            TextBgColorButton.Background = BrushFromDrawing(bgCol);
            TextBgColorButton.IsEnabled = textBg;

            double blurVal = representative?.BlurRadius ?? (double)Math.Clamp(Math.Min(kind == AnnotationKind.Blur ? representative?.Width ?? 200 : 200, 200) / 10, 4, 24);
            if (representative is { BlurRadius: { } br }) blurVal = br;
            BlurRadiusSlider.Value = Math.Clamp(blurVal, 2, 60);
            BlurRadiusText.Text = ((int)BlurRadiusSlider.Value).ToString();

            double pixVal = representative?.PixelSize ?? (representative is { } pr ? Math.Clamp(Math.Min(pr.Width, pr.Height) / 8, 8, 28) : 12);
            PixelSizeSlider.Value = Math.Clamp(pixVal, 2, 60);
            PixelSizeText.Text = ((int)PixelSizeSlider.Value).ToString();
        }
        finally { _propSync = false; }
    }

    private AnnotationKind? contextKindForBar;
    private readonly HashSet<string> _dirtyStyleKinds = new(StringComparer.Ordinal);

    private void MutateSelectionAndStyle(Func<Annotation, Annotation> change, Func<EditorToolStyle, EditorToolStyle> updateStyle)
    {
        if (_propSync || contextKindForBar is not { } kind) return;
        var updatedStyle = updateStyle(StyleFor(kind).Clone());
        SetStyleForKind(kind, updatedStyle);
        _dirtyStyleKinds.Add(kind.ToString());

        var targetIds = _selectedIds.ToList();
        if (targetIds.Count > 0)
        {
            _doc.BeginTransaction();
            foreach (Guid id in targetIds)
            {
                var existing = FindAnnotation(id);
                if (existing is null || (_tool == Tool.Select && existing.Kind != kind)) continue;
                _doc.UpdateAnnotation(id, a => change(a));
            }
            _doc.CommitTransaction();
            RenderPreview();
            RedrawSelectionVisuals();
        }
        UpdateStatusFlags();
        RefreshSwatchOnlyOrLightRefresh();
    }

    private void RefreshSwatchOnlyOrLightRefresh()
    {
        // Avoid resetting focused TextBox/Slider positions during continuous slider drags; only refresh hex/swatch labels.
        if (contextKindForBar is not { } kind) return;
        var rep = _selectedIds.Count > 0 ? FindAnnotation(_selectedIds[0]) : null;
        DrawingColor lc = ColorParser.Parse(rep?.Color ?? StyleFor(kind).Color);
        LineColorButton.Background = BrushFromDrawing(lc);
        LineColorHexText.Text = ColorParser.ToHex(lc, lc.A < 255);
        DrawingColor fc = ColorParser.Parse(rep?.FillColor ?? StyleFor(kind).FillColor, DrawingColor.Transparent);
        FillColorButton.Background = fc.A == 0 ? new SolidColorBrush(Color.FromRgb(0x2A, 0x2E, 0x38)) : BrushFromDrawing(fc);
        FillColorButton.Content = fc.A == 0 ? new TextBlock { Text = "Ø", Foreground = Brushes.Gray, FontSize = 12, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null;
        FillColorHexText.Text = fc.A == 0 ? "Transparent" : ColorParser.ToHex(fc, true);
        TextBgColorButton.Background = BrushFromDrawing(ColorParser.Parse(rep?.TextBackgroundColor ?? StyleFor(kind).TextBackgroundColor, DrawingColor.FromArgb(150, 0, 0, 0)));
        TextBgColorButton.IsEnabled = TextBgToggle.IsChecked == true;
        BlurRadiusText.Text = ((int)BlurRadiusSlider.Value).ToString();
        PixelSizeText.Text = ((int)PixelSizeSlider.Value).ToString();
    }

    private void PickColorForTarget(bool isFill, bool allowTransparent)
    {
        var existing = _selectedIds.Count > 0 ? FindAnnotation(_selectedIds[0]) : null;
        string currentHex = isFill
            ? existing?.FillColor ?? (contextKindForBar is { } k1 ? StyleFor(k1).FillColor : "#00000000")
            : existing?.Color ?? (contextKindForBar is { } k2 ? StyleFor(k2).Color : "#E8D8A6");

        var picker = new ColorPickerWindow(currentHex, allowTransparent, _settings) { Owner = this };
        if (picker.ShowDialog() != true) return;
        string hex = picker.SelectedHex;
        if (isFill)
            MutateSelectionAndStyle(a => a with { FillColor = hex }, s => { s.FillColor = hex; return s; });
        else
            MutateSelectionAndStyle(a => a with { Color = hex }, s => { s.Color = hex; return s; });
    }

    private void LineColorButton_Click(object sender, RoutedEventArgs e) => PickColorForTarget(isFill: false, allowTransparent: false);
    private void FillColorButton_Click(object sender, RoutedEventArgs e) => PickColorForTarget(isFill: true, allowTransparent: true);

    private void FillTransparent_Click(object sender, RoutedEventArgs e) =>
        MutateSelectionAndStyle(a => a with { FillColor = "#00000000" }, s => { s.FillColor = "#00000000"; return s; });

    private void StrokeStepper_ValueChanged(double value) =>
        MutateSelectionAndStyle(a => a with { StrokeWidth = (int)Math.Round(value) }, s => { s.StrokeWidth = (int)Math.Round(value); return s; });

    private void ArrowHeadBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_propSync || ArrowHeadBox.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
        MutateSelectionAndStyle(a => a with { ArrowHeadStyle = tag }, s => { s.ArrowHeadStyle = tag; return s; });
    }

    private void Shadow_Changed(object sender, RoutedEventArgs e)
    {
        if (_propSync) return;
        bool shadow = ShadowToggle.IsChecked == true;
        MutateSelectionAndStyle(a => a with { Shadow = shadow }, s => { s.Shadow = shadow; return s; });
    }

    private void FontFamilyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_propSync || FontFamilyBox.SelectedItem is not string family) return;
        MutateSelectionAndStyle(a => a with { FontFamily = family }, s => { s.FontFamily = family; return s; });
    }

    private void FontSizeStepper_ValueChanged(double value) =>
        MutateSelectionAndStyle(a => a with { FontSize = (float)value }, s => { s.FontSize = (float)value; return s; });

    private void FontStyleToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_propSync) return;
        if (ReferenceEquals(sender, BoldToggle))
        {
            bool b = BoldToggle.IsChecked == true;
            MutateSelectionAndStyle(a => a with { FontBold = b }, s => { s.FontBold = b; return s; });
        }
        else
        {
            bool it = ItalicToggle.IsChecked == true;
            MutateSelectionAndStyle(a => a with { FontItalic = it }, s => { s.FontItalic = it; return s; });
        }
    }

    private void TextAlign_Changed(object sender, RoutedEventArgs e)
    {
        if (_propSync || sender is not RadioButton { Tag: string align }) return;
        if (ReferenceEquals(sender, HAlignNear) || ReferenceEquals(sender, HAlignCenter) || ReferenceEquals(sender, HAlignFar))
            MutateSelectionAndStyle(a => a with { TextHAlign = align }, s => { s.TextHAlign = align; return s; });
        else
            MutateSelectionAndStyle(a => a with { TextVAlign = align }, s => { s.TextVAlign = align; return s; });
    }

    private void TextBgToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_propSync) return;
        bool on = TextBgToggle.IsChecked == true;
        TextBgColorButton.IsEnabled = on;
        MutateSelectionAndStyle(a => a with { ShowTextBackground = on }, s => { s.ShowTextBackground = on; return s; });
    }

    private void TextBgColor_Click(object sender, RoutedEventArgs e)
    {
        string current = _selectedIds.Count > 0 ? FindAnnotation(_selectedIds[0])?.TextBackgroundColor ?? "#96000000" : StyleFor(AnnotationKind.Text).TextBackgroundColor;
        var picker = new ColorPickerWindow(current, allowTransparent: true, _settings) { Owner = this };
        if (picker.ShowDialog() != true) return;
        string hex = picker.SelectedHex;
        MutateSelectionAndStyle(a => a with { TextBackgroundColor = hex }, s => { s.TextBackgroundColor = hex; return s; });
    }

    private void BlurRadiusSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_propSync) return;
        int radius = (int)Math.Round(e.NewValue);
        MutateSelectionAndStyle(a => a with { BlurRadius = radius }, s => s);
    }

    private void PixelSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_propSync) return;
        int px = (int)Math.Round(e.NewValue);
        MutateSelectionAndStyle(a => a with { PixelSize = px }, s => s);
    }

    // ----- Keyboard shortcuts, clipboard, Z-order, arrow burst coalescing -----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_inlineActive) return; // InlineTextBox handles its own keys (Enter/Esc/text input).

        ModifierKeys mods = Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(ModifierKeys.Control);

        if (e.Key == Key.Space)
        {
            if (!_spaceDown)
            {
                _spaceDown = true;
                Overlay.Cursor = Cursors.Hand;
            }
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.Z && !mods.HasFlag(ModifierKeys.Shift))
        {
            Undo_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && (e.Key == Key.Y || (e.Key == Key.Z && mods.HasFlag(ModifierKeys.Shift))))
        {
            Redo_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.S)
        {
            CommitInlineText();
            EndArrowBurst();
            PersistCurrentToSessionOrDefault(closeAfter: false);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.A)
        {
            _selectedIds.Clear();
            _selectedIds.AddRange(_doc.Annotations.Select(a => a.Id));
            RedrawSelectionVisuals();
            RefreshPropertiesBar();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.D)
        {
            DuplicateSelected();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.C)
        {
            CopySelectionToInternalClipboard();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.X)
        {
            CopySelectionToInternalClipboard();
            DeleteSelected();
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.V)
        {
            PasteClipboard();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            if (_selectedIds.Count > 0) { DeleteSelected(); e.Handled = true; }
            return;
        }

        // Arrow-key nudging with 400 ms coalesced transaction (holding an arrow for 50px = 1 Undo).
        if (_selectedIds.Count > 0 && e.Key is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            int step = mods.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            int dx = e.Key == Key.Left ? -step : e.Key == Key.Right ? step : 0;
            int dy = e.Key == Key.Up ? -step : e.Key == Key.Down ? step : 0;
            if (!_arrowBurstActive)
            {
                _doc.BeginTransaction();
                _arrowBurstActive = true;
            }
            _arrowBurstTimer.Stop();
            _arrowBurstTimer.Start();
            _doc.MoveAnnotations(_selectedIds, dx, dy);
            ThrottledRenderPreview();
            RedrawSelectionVisuals();
            UpdateStatusFlags();
            e.Handled = true;
            return;
        }

        if (_selectedIds.Count > 0 && e.Key is Key.Home or Key.End or Key.PageUp or Key.PageDown)
        {
            EndArrowBurst();
            switch (e.Key)
            {
                case Key.Home: _doc.BringToFront(_selectedIds); break;
                case Key.End: _doc.SendToBack(_selectedIds); break;
                case Key.PageUp: _doc.BringForward(_selectedIds); break;
                case Key.PageDown: _doc.SendBackward(_selectedIds); break;
            }
            AfterDocStateChanged();
            e.Handled = true;
            return;
        }

        if (!ctrl && e.Key == Key.V && !mods.HasFlag(ModifierKeys.Alt))
        {
            SelectToolViaShortcut();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (_gesture != GestureKind.None || _dragging) { CancelActiveGesture(commitInstead: false); return; }
            if (_selectedIds.Count > 0) { _selectedIds.Clear(); RedrawSelectionVisuals(); RefreshPropertiesBar(); return; }
            if (_tool != Tool.Select) { SelectToolViaShortcut(); return; }
            ConfirmCloseIfDirty();
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space)
        {
            _spaceDown = false;
            UpdateOverlayCursor();
            if (!_dragging) e.Handled = true;
        }
    }

    private void EndArrowBurst()
    {
        _arrowBurstTimer.Stop();
        if (_arrowBurstActive)
        {
            _arrowBurstActive = false;
            _doc.CommitTransaction();
            RenderPreview();
            RedrawSelectionVisuals();
            RefreshPropertiesBar();
        }
    }

    private void CopySelectionToInternalClipboard()
    {
        if (_selectedIds.Count == 0) return;
        var list = _selectedIds.Select(FindAnnotation).Where(a => a is not null).Select(a => AnnotationComparer.Clone(a!)).ToList();
        if (list.Count > 0)
        {
            SharedAnnotationClipboard = list;
            _pasteCount = 0;
            EditorStatusText.Text = Localizer.Instance.Format("Editor_CopiedCountStatus", list.Count);
        }
    }

    private void DuplicateSelected()
    {
        if (_selectedIds.Count == 0) return;
        var ids = _doc.DuplicateAnnotations(_selectedIds, 16);
        if (ids.Count > 0)
        {
            _selectedIds.Clear();
            _selectedIds.AddRange(ids);
            AfterDocStateChanged();
        }
    }

    private void DeleteSelected()
    {
        if (_selectedIds.Count == 0) return;
        _doc.DeleteAnnotations(_selectedIds.ToList());
        _selectedIds.Clear();
        AfterDocStateChanged();
    }

    private void PasteClipboard()
    {
        if (SharedAnnotationClipboard is { Count: > 0 } clip)
        {
            _pasteCount++;
            int offset = 16 * _pasteCount;
            var ids = _doc.AddAnnotations(clip, offset);
            _selectedIds.Clear();
            _selectedIds.AddRange(ids);
            AfterDocStateChanged();
            EditorStatusText.Text = Localizer.Instance.Format("Editor_PastedCountStatus", ids.Count);
            return;
        }
        // Internal object clipboard empty -> paste an external OS clipboard image as an Image object (spec M13.3).
        _ = PasteOsClipboardImageAsync();
    }

    private async Task PasteOsClipboardImageAsync()
    {
        try
        {
            byte[]? png = await ClipboardHelper.TryGetImageAsync();
            if (png is null || png.Length == 0) return;
            using var ms = new MemoryStream(png, writable: false);
            using var bmp = new DrawingBitmap(ms);
            InsertBitmapAsImageObject(bmp);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor Ctrl+V image paste failed: " + ex.Message);
        }
    }

    private void InsertBitmapAsImageObject(DrawingBitmap bmp)
    {
        double maxW = _doc.Width * 0.8, maxH = _doc.Height * 0.8;
        double scale = Math.Min(1.0, Math.Min(maxW / Math.Max(1, bmp.Width), maxH / Math.Max(1, bmp.Height)));
        int w = Math.Max(8, (int)Math.Round(bmp.Width * scale));
        int h = Math.Max(8, (int)Math.Round(bmp.Height * scale));
        var r = new DrawingRect((_doc.Width - w) / 2, (_doc.Height - h) / 2, w, h);
        Guid id = _doc.AddImageAnnotation(bmp, r);
        _selectedIds.Clear();
        _selectedIds.Add(id);
        AfterDocStateChanged();
    }

    // ----- Destinations menu inside editor (executes on live snapshot without closing) -----

    private void Destinations_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();

        var settings = _settings ?? new AppSettings();
        string[] exportOrder = ["save_direct", "save_as", "copy_image", "copy_ocr", "upload", "copy_path"];
        byte[]? png = _previewPngBytes;
        int w = _doc.Width, h = _doc.Height;
        if (png is null)
        {
            using var b = _doc.Render();
            png = ScreenCapture.ToPng(b);
        }
        var ctx = new ExportContext
        {
            Settings = settings, PngBytes = png, Width = w, Height = h,
            Title = _title, AppName = _appName, Mode = "edit",
            SourceRecordId = _session?.CurrentRecord?.Id ?? _sourceRecordForSave?.Id
        };

        DestinationDependencies deps = _destDeps ?? new DestinationDependencies { SettingsProvider = () => settings };
        var dispatcher = new DestinationDispatcher(CoreDestinationFactory.CreateHandlers(deps));
        var available = dispatcher.GetAvailableInOrder(settings, ctx, exportOrder);

        var menu = CreateDarkContextMenu();
        foreach (var handler in available)
        {
            string id = handler.Id;
            var item = new MenuItem
            {
                Header = $"{DestinationCatalog.ShortGlyphFor(id)}  {DestinationCatalog.LabelFor(id)}",
                Foreground = FindResource("Text") as Brush
            };
            item.Click += async (_, _) => await RunDestinationFromEditorAsync(id);
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            var empty = new MenuItem { Header = Localizer.Instance.Get("Editor_NoDestinationsAvailable"), IsEnabled = false };
            menu.Items.Add(empty);
        }

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private async Task RunDestinationFromEditorAsync(string id)
    {
        if (_busyExporting) return;
        _busyExporting = true;
        try
        {
            var settings = _settings ?? new AppSettings();
            byte[] png;
            int w, h;
            using (DrawingBitmap bmp = _doc.Render())
            {
                png = ScreenCapture.ToPng(bmp);
                w = bmp.Width;
                h = bmp.Height;
            }
            var ctx = new ExportContext
            {
                Settings = settings, PngBytes = png, Width = w, Height = h,
                Title = _title, AppName = _appName, Mode = "edit",
                SourceRecordId = _session?.CurrentRecord?.Id ?? _sourceRecordForSave?.Id
            };
            DestinationDependencies deps = _destDeps ?? new DestinationDependencies { SettingsProvider = () => settings };
            var dispatcher = new DestinationDispatcher(CoreDestinationFactory.CreateHandlers(deps));
            DestinationDispatchSummary summary = await dispatcher.RunAsync(settings, ctx, [id]);
            EditorStatusText.Text = summary.Errors.Count > 0
                ? string.Join(" · ", summary.Errors)
                : summary.LastMessage ?? DestinationCatalog.LabelFor(id);
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor destination failed: " + id, ex);
            EditorStatusText.Text = ex.Message;
        }
        finally
        {
            _busyExporting = false;
        }
    }

    // ----- Window lifecycle -----

    protected override void OnClosed(EventArgs e)
    {
        _arrowBurstTimer.Stop();
        if (_settings is not null)
        {
            try
            {
                foreach (string key in _dirtyStyleKinds)
                {
                    if (Enum.TryParse<AnnotationKind>(key, out var kind) && _toolStyles.TryGetValue(key, out var style))
                        EditorStyleStore.SetStyle(_settings, kind, style);
                }
                if (_dirtyStyleKinds.Count > 0) _settings.Save();
            }
            catch (Exception ex)
            {
                AppLog.Warn("Failed to persist editor styles: " + ex.Message);
            }
        }
        _doc.Dispose();
        base.OnClosed(e);
    }
}

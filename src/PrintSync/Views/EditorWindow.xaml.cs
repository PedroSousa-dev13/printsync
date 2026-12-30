using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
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
using PrintSync.Services.Ocr;
using PrintSync.Services.Theme;
using Forms = System.Windows.Forms;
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
        Select, Arrow, Rectangle, Ellipse, Line, Text, Freehand, SpeechBubble, StepLabel, Magnify,
        Highlight, Blur, Pixelate, Blackout, Crop
    }

    private enum GestureKind { None, DrawShape, FreehandDraw, MoveObjects, ResizeObject, RotateObject, Marquee, PanView }

    private Brush AccentBrush => (Brush)FindResource("Accent");
    private Brush HandleStrokeBrush => (Brush)FindResource("AccentForeground");
    private Brush FaintAccentFill => (Brush)FindResource("OverlayFillAccent");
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
    private DrawingRect? _cropRegion;
    private DrawingRect? _cropCandidate;
    private Shape? _cropCandidateShape;
    private string _cropMode = "Free";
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
    private bool _stepStartExplicit;
    private bool _stepStartDirty;
    private OcrService? _localOcr;
    private byte[]? _previewPngBytes;

    public byte[]? EditedPng { get; private set; }

    /// <summary>Raised whenever Save (non-closing) persists to the Library via the session controller.</summary>
    public event Action<CaptureRecord>? SavedToLibrary;

    public void ShowInitialWarning(string message)
    {
        Loaded += (_, _) =>
        {
            EditorStatusText.Text = message;
            MessageBox.Show(this, message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        };
    }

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
        : this(new EditorDocument(png), settings, session, destDeps, title, appName)
    {
    }

    public EditorWindow(
        EditorDocument document,
        AppSettings? settings,
        EditorSessionController? session = null,
        DestinationDependencies? destDeps = null,
        string title = "",
        string appName = "")
    {
        _propSync = true;
        InitializeComponent();
        _propSync = false;
        _doc = document ?? throw new ArgumentNullException(nameof(document));
        _settings = settings;
        _session = session;
        _destDeps = destDeps;
        _title = title ?? "";
        _appName = appName ?? "";
        _nextStepNumber = EditorUiRules.NormalizeStepStart(settings?.EditorStepStart ?? 1);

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
        Localizer.Instance.LanguageChanged += EditorLanguageChanged;
    }

    private void EditorLanguageChanged(object? sender, EventArgs e)
    {
        UpdateHint();
        UpdateStatusFlags();
        RefreshPropertiesBar();
    }

    private void EditorWindow_SourceInitialized(object? sender, EventArgs e)
    {
        // Keep maximized borderless window inside the monitor work area so the bottom action bar stays above the taskbar.
        WorkAreaMaximizer.Attach(this);
        try
        {
            Forms.Screen screen = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
            Matrix toDip = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            DrawingRect workAreaPixels = screen.WorkingArea;
            Point topLeft = toDip.Transform(new Point(workAreaPixels.Left, workAreaPixels.Top));
            Point bottomRight = toDip.Transform(new Point(workAreaPixels.Right, workAreaPixels.Bottom));
            double maxWidth = Math.Max(1, bottomRight.X - topLeft.X - 24);
            double maxHeight = Math.Max(1, bottomRight.Y - topLeft.Y - 32);

            MinWidth = Math.Min(MinWidth, maxWidth);
            MinHeight = Math.Min(MinHeight, maxHeight);
            Width = Math.Min(Width, maxWidth);
            Height = Math.Min(Height, maxHeight);

            if (Owner is Window owner)
            {
                Left = Math.Clamp(owner.Left + (owner.ActualWidth - Width) / 2, topLeft.X, bottomRight.X - Width);
                Top = Math.Clamp(owner.Top + (owner.ActualHeight - Height) / 2, topLeft.Y, bottomRight.Y - Height);
            }
            else
            {
                Left = Math.Clamp(Left, topLeft.X, bottomRight.X - Width);
                Top = Math.Clamp(Top, topLeft.Y, bottomRight.Y - Height);
            }
        }
        catch
        {
            // Keep the XAML size if current-monitor work-area information is unavailable.
        }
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
        Tool.Magnify => AnnotationKind.Magnify,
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
            ClearCropCandidate();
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
            Tool.Magnify => loc.Get("Editor_Hint_Magnify"),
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
        UndoHistoryButton.IsEnabled = _doc.CanUndo;
        RedoButton.IsEnabled = _doc.CanRedo;
        Title = Localizer.Instance.Get("Editor_Title") + (_doc.IsDirty ? " ●" : "");
    }

    // ----- Persistence: Save (non-closing), Apply (close with PNG), Close -----

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();
        await PersistCurrentToSessionOrDefaultAsync(closeAfter: false);
    }

    private void SaveProject_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "PrintSync project (*.psync)|*.psync",
            DefaultExt = ".psync",
            AddExtension = true,
            FileName = string.IsNullOrWhiteSpace(_title) ? "PrintSync.psync" : IoPath.GetFileNameWithoutExtension(_title) + ".psync",
            InitialDirectory = _settings?.EffectiveOutputDirectory ?? AppSettings.DefaultOutputDirectory,
            Title = Localizer.Instance.Get("Editor_SaveProject")
        };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            ProjectFileService.Save(dialog.FileName, _doc);
            using DrawingBitmap rendered = _doc.Render();
            byte[] png = ScreenCapture.ToPng(rendered);
            EditedPng = png;
            string message = Localizer.Instance.Format("Editor_ProjectSaved", IoPath.GetFileName(dialog.FileName));
            if (_session is not null)
            {
                try
                {
                    EditorSaveResult result = _session.Save(png, rendered.Width, rendered.Height, _doc.Annotations, _doc);
                    SavedToLibrary?.Invoke(result.Record);
                    if (result.SidecarError is not null)
                    {
                        AppLog.Warn("Project saved, but the Library sidecar could not be updated: " + result.SidecarError);
                        message += " · " + Localizer.Instance.Get("Editor_SidecarSaveFailed");
                        MessageBox.Show(this, Localizer.Instance.Format("Editor_SidecarSaveWarning", result.SidecarError),
                            "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn("Project saved, but the Library image could not be updated", ex);
                    message += " · " + Localizer.Instance.Get("Editor_LibraryUpdateFailed");
                    MessageBox.Show(this, Localizer.Instance.Format("Editor_ProjectSavedLibraryWarning", ex.Message),
                        "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            _doc.MarkClean();
            UpdateStatusFlags();
            EditorStatusText.Text = message;
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor project save failed", ex);
            EditorStatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool _saveInProgress;

    /// <summary>Returns true when a Save succeeded (or produced an EditedPng fallback for non-Library editors).</summary>
    private async Task<bool> PersistCurrentToSessionOrDefaultAsync(bool closeAfter)
    {
        if (_saveInProgress) return false;
        _saveInProgress = true;
        try
        {
            using DrawingBitmap bmp = _doc.Render();
            byte[] png = ScreenCapture.ToPng(bmp);
            EditedPng = png;

            if (_session is not null)
            {
                EditorSaveResult result = _session.Save(png, bmp.Width, bmp.Height, _doc.Annotations, _doc);
                SavedToLibrary?.Invoke(result.Record);
                EditorStatusText.Text = Localizer.Instance.Format("Editor_SavedLibraryStatus", IoPath.GetFileName(result.Record.FilePath));
                if (result.SidecarError is not null)
                {
                    AppLog.Warn("Library PNG saved, but the editable sidecar failed: " + result.SidecarError);
                    EditorStatusText.Text += " · " + Localizer.Instance.Get("Editor_SidecarSaveFailed");
                    UpdateStatusFlags();
                    MessageBox.Show(this, Localizer.Instance.Format("Editor_SidecarSaveWarning", result.SidecarError),
                        "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return false;
                }
                _doc.MarkClean();
            }
            else if (_settings is not null && _session is null && _destDeps?.History is { } history && _sourceRecordForSave is not null)
            {
                bool ok = history.UpdatePng(_sourceRecordForSave.Id, png, bmp.Width, bmp.Height);
                if (!ok) throw new IOException(Localizer.Instance.Get("Editor_LibraryUpdateFailed"));
                _doc.MarkClean();
                EditorStatusText.Text = Localizer.Instance.Format("Editor_SavedLibraryStatus", IoPath.GetFileName(_sourceRecordForSave.FilePath));
            }
            else if (!closeAfter)
            {
                // Standalone Save without Library target: ask where to save the flattened image (does not close editor).
                ExportFormat defaultFmt = ImageEncoder.Parse(_settings?.ExportFormat);
                var dlg = new Microsoft.Win32.SaveFileDialog
                {
                    Filter = SaveDialogFormats.BuildFilter(),
                    FilterIndex = SaveDialogFormats.GetFilterIndex(defaultFmt),
                    DefaultExt = "." + ImageEncoder.Extension(defaultFmt),
                    AddExtension = true,
                    FileName = string.IsNullOrWhiteSpace(_title) ? "PrintSync" : IoPath.GetFileNameWithoutExtension(_title),
                    InitialDirectory = _settings?.EffectiveOutputDirectory ?? AppSettings.DefaultOutputDirectory
                };
                if (dlg.ShowDialog(this) != true) return false;
                string path = SaveDialogFormats.NormalizePath(dlg.FileName, SaveDialogFormats.GetFormatAtFilterIndex(dlg.FilterIndex));
                ExportFormat fmt = SaveDialogFormats.FormatForExtension(path, defaultFmt);
                ImageEncodeOptions? encodeOptions = _settings is not null
                    ? QualityPromptHelper.ApplyInteractiveQuality(_settings, fmt, this)
                    : new ImageEncodeOptions();
                if (encodeOptions is null) return false;
                byte[] bytes = await ImageEncoder.EncodeAsync(png, fmt, encodeOptions, new PrintSync.Services.Integrations.ProcessRunner());
                await File.WriteAllBytesAsync(path, bytes);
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
        finally
        {
            _saveInProgress = false;
        }
    }

    private CaptureRecord? _sourceRecordForSave;

    public void SetSourceRecordForSave(CaptureRecord? record) => _sourceRecordForSave = record;

    private void MinimizeWindow_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void ToggleWindowState_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        UpdateWindowStateButton();
    }

    private void EditorWindow_StateChanged(object? sender, EventArgs e) => UpdateWindowStateButton();

    private void UpdateWindowStateButton()
    {
        if (MaximizeWindowButton is null) return;
        MaximizeWindowButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
    }

    private async void Apply_Click(object sender, RoutedEventArgs e) => await ApplyAndCloseAsync();

    private async Task ApplyAndCloseAsync()
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();
        if (_session is not null)
        {
            if (!await PersistCurrentToSessionOrDefaultAsync(closeAfter: true)) return;
        }
        else
        {
            using DrawingBitmap bmp = _doc.Render();
            EditedPng = ScreenCapture.ToPng(bmp);
        }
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

    private async void ConfirmCloseIfDirty()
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
                    if (!await PersistCurrentToSessionOrDefaultAsync(closeAfter: true)) return;
                    _allowClose = true;
                    DialogResult = true;
                }
                else
                {
                    await ApplyAndCloseAsync();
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

    private void UndoHistory_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        IReadOnlyList<string> labels = _doc.GetUndoHistoryLabels();
        var menu = CreateEditorMenu();
        int shown = Math.Min(labels.Count, 20);
        for (int i = 0; i < shown; i++)
        {
            int steps = i + 1;
            string friendly = FriendlyUndoAction(labels[i]);
            string header = i == 0
                ? Localizer.Instance.Format("Editor_UndoMenuItemOne", friendly)
                : Localizer.Instance.Format("Editor_UndoMenuItemMany", friendly, steps);
            var item = new MenuItem { Header = header };
            item.Click += (_, _) =>
            {
                if (_doc.UndoSteps(steps) > 0) AfterDocStateChanged();
            };
            menu.Items.Add(item);
        }
        menu.PlacementTarget = UndoHistoryButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private static string FriendlyUndoAction(string raw)
    {
        string key = EditorUiRules.UndoCategory(raw) switch
        {
            "add" => "Editor_UndoAction_Add",
            "duplicate" => "Editor_UndoAction_Duplicate",
            "delete" => "Editor_UndoAction_Delete",
            "move" => "Editor_UndoAction_Move",
            "crop" => "Editor_UndoAction_Crop",
            "rotate" => "Editor_UndoAction_Rotate",
            "zorder" => "Editor_UndoAction_ZOrder",
            "base" => "Editor_UndoAction_Image",
            "redact" => "Editor_UndoAction_Redact",
            _ => "Editor_UndoAction_Edit"
        };
        return Localizer.Instance.Get(key);
    }

    private void RotateSelectedBy(double degrees)
    {
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        if (_selectedIds.Count == 0) return;
        if (_doc.RotateAnnotations(_selectedIds.ToArray(), degrees)) AfterDocStateChanged();
    }

    private void RedactText_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        try
        {
            byte[] png;
            int w, h;
            using (DrawingBitmap bmp = _doc.Render())
            {
                png = ScreenCapture.ToPng(bmp);
                w = bmp.Width;
                h = bmp.Height;
            }
            OcrService ocr = _destDeps?.Ocr ?? (_localOcr ??= OcrService.CreateDefault());
            var dialog = new RedactTextWindow(png, ocr, w, h) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            ApplyRedactionMatches(dialog.ConfirmedMatches, dialog.AnnotationRequest);
        }
        catch (Exception ex)
        {
            AppLog.Error("Automatic text redaction failed", ex);
            EditorStatusText.Text = ex.Message;
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private bool _copyingText;

    private async void CopyText_Click(object sender, RoutedEventArgs e)
    {
        if (_copyingText) return;
        _copyingText = true;
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        try
        {
            byte[] png;
            using (DrawingBitmap bmp = _doc.Render())
                png = ScreenCapture.ToPng(bmp);

            BitmapSource source = ScreenCapture.FromPng(png);
            var overlay = new TextAreaSelectWindow(source, this);
            if (overlay.ShowDialog() != true || overlay.SelectedRect is not DrawingRect selected)
                return;

            OcrService ocr = _destDeps?.Ocr ?? (_localOcr ??= OcrService.CreateDefault());
            EditorStatusText.Text = Localizer.Instance.Get("Status_OcrReading");
            (byte[] croppedPng, OcrResult result) = await TextAreaSelection.CropAndRecognizeAreaAsync(ocr, png, selected);
            string text = TextAreaSelection.ResolveAreaText(result);
            if (text.Length == 0)
            {
                EditorStatusText.Text = Localizer.Instance.Format("Status_OcrNoText", result.ProviderName);
                return;
            }

            if (TextAreaSelection.ShouldShowRegionPicker(_settings?.AutoCopyOcrText ?? false, result))
            {
                BitmapSource cropSource = ScreenCapture.FromPng(croppedPng);
                var picker = new TextSelectOverlayWindow(
                    cropSource, TextAreaSelection.SelectableBlocks(result), isScreenCapture: false, owner: this);
                bool? picked = picker.ShowDialog();
                if (picked == true && !string.IsNullOrWhiteSpace(picker.UrlToOpen))
                {
                    string url = picker.UrlToOpen!;
                    if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
                        && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
                    {
                        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                        EditorStatusText.Text = Localizer.Instance.Format("TextMode_UrlOpened", url);
                    }
                    else
                    {
                        EditorStatusText.Text = Localizer.Instance.Get("Status_OcrCancelled");
                    }
                    return;
                }
                if (picked != true || string.IsNullOrWhiteSpace(picker.SelectedText))
                {
                    EditorStatusText.Text = Localizer.Instance.Get("Status_OcrCancelled");
                    return;
                }
                string copiedText = picker.SelectedText.Trim();
                EditorStatusText.Text = Localizer.Instance.Format(
                    "Status_OcrCopied", copiedText.Length, result.ProviderName, "");
                return;
            }

            bool copied = await ClipboardHelper.CopyTextAsync(text);
            EditorStatusText.Text = copied
                ? Localizer.Instance.Format("Status_OcrCopied", text.Length, result.ProviderName, "")
                : Localizer.Instance.Format("Status_OcrCopyBusy", result.ProviderName, "");
        }
        catch (Exception ex)
        {
            AppLog.Error("Editor copy text failed", ex);
            EditorStatusText.Text = Localizer.Instance.Format("Status_OcrFailed", ex.Message);
        }
        finally
        {
            _copyingText = false;
        }
    }

    private void ApplyRedactionMatches(IReadOnlyList<RedactionMatch> matches, RedactionRequest request)
    {
        if (matches.Count == 0) return;
        _doc.BeginTransaction("TextRedaction");
        var ids = new List<Guid>();
        foreach (RedactionMatch match in matches)
        {
            Annotation annotation = TextRedactionService.CreateAnnotation(match, request, _doc.Width, _doc.Height);
            _doc.AddAnnotation(annotation);
            ids.Add(annotation.Id);
        }
        _doc.CommitTransaction();
        _selectedIds.Clear();
        _selectedIds.AddRange(ids);
        AfterDocStateChanged();
        EditorStatusText.Text = Localizer.Instance.Format("Editor_RedactedCount", ids.Count);
    }

    private void StepStartStepper_ValueChanged(double value)
    {
        if (_propSync) return;
        _nextStepNumber = EditorUiRules.NormalizeStepStart((int)Math.Round(value));
        _stepStartExplicit = true;
        _stepStartDirty = true;
        if (_settings is not null) _settings.EditorStepStart = _nextStepNumber;
    }

    private void InsertImage_Click(object sender, RoutedEventArgs e)
    {
        var menu = BuildInsertMenu();
        menu.PlacementTarget = InsertImageButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu BuildInsertMenu()
    {
        var menu = CreateEditorMenu();
        AddImageCommand(menu, "Editor_InsertImageFile", "IconFolder", () => InsertImageFromFile());
        AddImageCommand(menu, "Editor_InsertImageClipboard", "IconPaste", () => _ = InsertImageFromClipboardAsync());
        AddImageCommand(menu, "Editor_InsertImageWindow", "IconWindow", () => _ = InsertImageFromWindowAsync());
        AddImageCommand(menu, "Editor_InsertQr", "IconInsertQr", () => InsertQrCode());
        return menu;
    }

    private void InsertQrCode()
    {
        try
        {
            CommitInlineText();
            EndArrowBurst();
            var dialog = new QrCodeInsertWindow(_settings) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.GeneratedQr is null) return;
            using DrawingBitmap bmp = dialog.GeneratedQr;
            InsertBitmapAsImageObject(bmp);
            EditorStatusText.Text = Localizer.Instance.Get("Editor_InsertQr");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor insert QR code failed: " + ex.Message);
            MessageBox.Show(this, Localizer.Instance.Format("Editor_InsertImageFailed", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void InsertImageFromFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.Instance.Get("Editor_InsertImageTitle"),
            Filter = Localizer.Instance.Get("Editor_InsertImageFilter"),
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            CommitInlineText();
            EndArrowBurst();
            using DrawingBitmap bmp = ScreenCapture.LoadBitmapAnyFormat(dialog.FileName);
            InsertBitmapAsImageObject(bmp);
            EditorStatusText.Text = Localizer.Instance.Format("Editor_InsertedImageFrom", IoPath.GetFileName(dialog.FileName));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor insert image from file failed: " + ex.Message);
            MessageBox.Show(this, Localizer.Instance.Format("Editor_InsertImageFailed", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task InsertImageFromClipboardAsync()
    {
        try
        {
            CommitInlineText();
            EndArrowBurst();
            byte[]? png = await ClipboardHelper.TryGetImageAsync();
            if (png is null || png.Length == 0)
            {
                EditorStatusText.Text = Localizer.Instance.Get("Editor_ClipboardNoImage");
                MessageBox.Show(this, Localizer.Instance.Get("Editor_ClipboardNoImage"), "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            using var ms = new MemoryStream(png, writable: false);
            using var bmp = new DrawingBitmap(ms);
            InsertBitmapAsImageObject(bmp);
            EditorStatusText.Text = Localizer.Instance.Get("Editor_InsertedImageFromClipboard");
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor insert image from clipboard failed: " + ex.Message);
            MessageBox.Show(this, Localizer.Instance.Format("Editor_InsertImageFailed", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task InsertImageFromWindowAsync()
    {
        CommitInlineText();
        EndArrowBurst();
        CancelActiveGesture(commitInstead: true);
        bool wasVisible = IsVisible;
        bool captured = false;
        try
        {
            if (IsVisible) Hide();
            await Task.Delay(140).ConfigureAwait(true);

            var windows = WindowCapture.GetWindows();
            var overlay = new WindowPickOverlay(windows);
            bool? ok = overlay.ShowDialog();
            WindowInfo? selected = overlay.SelectedWindow;
            if (ok != true || selected is null) return;

            using DrawingBitmap bmp = WindowCapture.Capture(selected, _settings);
            if (wasVisible)
            {
                Show();
                Activate();
            }
            InsertBitmapAsImageObject(bmp);
            EditorStatusText.Text = Localizer.Instance.Format("Editor_InsertedImageFrom", selected.Title);
            captured = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Editor insert image from window failed: " + ex.Message);
            EditorStatusText.Text = Localizer.Instance.Format("Editor_InsertWindowFailed", ex.Message);
        }
        finally
        {
            if (wasVisible && !IsVisible && !captured)
            {
                try { Show(); Activate(); } catch { }
            }
        }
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
        UpdateCropCandidatePreview();
    }

    private void UpdateCropCandidatePreview()
    {
        if (_cropCandidateShape is not null) Overlay.Children.Remove(_cropCandidateShape);
        _cropCandidateShape = null;
        if (_cropCandidate is not { } crop || Overlay is null) return;

        Point topLeft = ImageToScreen(crop.Left, crop.Top);
        Point bottomRight = ImageToScreen(crop.Right, crop.Bottom);
        _cropCandidateShape = new System.Windows.Shapes.Rectangle
        {
            Width = Math.Max(1, bottomRight.X - topLeft.X),
            Height = Math.Max(1, bottomRight.Y - topLeft.Y),
            Stroke = AccentBrush,
            StrokeThickness = 2,
            Fill = (Brush)FindResource("OverlayFillAccent"),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(_cropCandidateShape, topLeft.X);
        Canvas.SetTop(_cropCandidateShape, topLeft.Y);
        Overlay.Children.Add(_cropCandidateShape);
    }

    private void SetCropCandidate(DrawingRect candidate)
    {
        _cropRegion = candidate;
        _cropCandidate = _cropMode switch
        {
            "FullWidth" => new DrawingRect(0, candidate.Y, _doc.Width, candidate.Height),
            "FullHeight" => new DrawingRect(candidate.X, 0, candidate.Width, _doc.Height),
            _ => candidate
        };
        UpdateCropCandidatePreview();
        RefreshPropertiesBar();
        HintText.Text = Localizer.Instance.Get("Editor_Hint_CropConfirm");
    }

    private void ClearCropCandidate()
    {
        _cropRegion = _cropCandidate = null;
        UpdateCropCandidatePreview();
        if (IsInitialized) RefreshPropertiesBar();
    }

    private void CropConfirm_Click(object sender, RoutedEventArgs e) => ConfirmCropCandidate();
    private void CropCancel_Click(object sender, RoutedEventArgs e)
    {
        ClearCropCandidate();
        UpdateHint();
    }

    private void CropModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CropModeBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        _cropMode = mode is "FullWidth" or "FullHeight" ? mode : "Free";
        if (_cropRegion is { } region) SetCropCandidate(region);
    }

    private void CropAuto_Click(object sender, RoutedEventArgs e)
    {
        using DrawingBitmap rendered = _doc.Render();
        SetCropCandidate(AutoCropDetector.Detect(rendered));
    }

    private void ImageMenu_Click(object sender, RoutedEventArgs e)
    {
        CommitInlineText();
        EndArrowBurst();
        if (_doc.InTransaction) _doc.CommitTransaction();

        var menu = BuildImageMenu();
        menu.PlacementTarget = ImageMenuButton;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private ContextMenu BuildImageMenu()
    {
        var menu = CreateEditorMenu();
        AddImageCommand(menu, "Editor_Resize", "IconResize", OpenResizeDialog);
        menu.Items.Add(new Separator());
        AddImageCommand(menu, "Editor_RotateClockwise", "IconRotateClockwise", () => ApplyBaseTransform(() => _doc.RotateBase90(clockwise: true), refit: true));
        AddImageCommand(menu, "Editor_RotateCounterClockwise", "IconRotateCounterClockwise", () => ApplyBaseTransform(() => _doc.RotateBase90(clockwise: false), refit: true));
        AddImageCommand(menu, "Editor_FlipHorizontal", "IconFlipHorizontal", () => ApplyBaseTransform(() => _doc.FlipBase(horizontal: true, vertical: false), refit: false));
        AddImageCommand(menu, "Editor_FlipVertical", "IconFlipVertical", () => ApplyBaseTransform(() => _doc.FlipBase(horizontal: false, vertical: true), refit: false));
        menu.Items.Add(new Separator());
        AddImageCommand(menu, "Editor_EffectGrayscale", "IconEffectGrayscale", () => ApplyBaseTransform(() => _doc.ApplyBaseFilter("grayscale"), refit: false));
        AddImageCommand(menu, "Editor_EffectInvert", "IconEffectInvert", () => ApplyBaseTransform(() => _doc.ApplyBaseFilter("invert"), refit: false));
        menu.Items.Add(new Separator());
        AddImageCommand(menu, "Editor_AddBorder", "IconAddBorder", ApplyBorderEffect);
        AddImageCommand(menu, "Editor_AddDropShadow", "IconAddDropShadow", ApplyDropShadowEffect);
        AddImageCommand(menu, "Editor_AddTornEdges", "IconAddTornEdges", ApplyTornEdgesEffect);
        return menu;
    }

    private void ApplyBorderEffect()
    {
        AppSettings settings = _settings ?? new AppSettings();
        var dialog = new ImageEffectOptionsWindow(ImageEffectKind.Border, settings, _doc) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        settings.EditorBorderWidth = dialog.BorderWidth;
        settings.EditorBorderColor = dialog.BorderColorHex;
        SaveImageEffectSettings();
        try
        {
            ApplyBaseTransform(() => EditorImageEffectService.Apply(_doc, dialog.SelectedOptions!), refit: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not apply the editor border effect", ex);
            EditorStatusText.Text = ex.Message;
        }
    }

    private void ApplyDropShadowEffect()
    {
        AppSettings settings = _settings ?? new AppSettings();
        var dialog = new ImageEffectOptionsWindow(ImageEffectKind.DropShadow, settings, _doc) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        settings.EditorShadowOffsetX = dialog.ShadowOffsetX;
        settings.EditorShadowOffsetY = dialog.ShadowOffsetY;
        settings.EditorShadowBlurRadius = dialog.ShadowBlurRadius;
        settings.EditorShadowDarknessPercent = dialog.ShadowDarknessPercent;
        SaveImageEffectSettings();

        try
        {
            ApplyBaseTransform(() => EditorImageEffectService.Apply(_doc, dialog.SelectedOptions!), refit: true);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not apply the editor drop shadow effect", ex);
            EditorStatusText.Text = ex.Message;
        }
    }

    private void ApplyTornEdgesEffect()
    {
        AppSettings settings = _settings ?? new AppSettings();
        var dialog = new ImageEffectOptionsWindow(ImageEffectKind.TornEdges, settings, _doc) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        settings.EditorTornToothHeight = dialog.TornToothHeight;
        settings.EditorTornHorizontalRange = dialog.TornHorizontalRange;
        settings.EditorTornVerticalRange = dialog.TornVerticalRange;
        settings.EditorTornLeft = dialog.TornLeft;
        settings.EditorTornRight = dialog.TornRight;
        settings.EditorTornTop = dialog.TornTop;
        settings.EditorTornBottom = dialog.TornBottom;
        settings.EditorTornGenerateShadow = dialog.TornGenerateShadow;
        SaveImageEffectSettings();

        try
        {
            ApplyBaseTransform(() => EditorImageEffectService.Apply(_doc, dialog.SelectedOptions!), refit: false);
        }
        catch (Exception ex)
        {
            AppLog.Error("Could not apply the editor torn edge effect", ex);
            EditorStatusText.Text = ex.Message;
        }
    }

    private void SaveImageEffectSettings()
    {
        if (_settings is null) return;
        try { _settings.Save(); }
        catch (Exception ex) { AppLog.Warn("Could not save editor effect preferences", ex); }
    }

    private void AddImageCommand(ContextMenu menu, string key, string icon, Action command)
    {
        var item = new MenuItem
        {
            Header = Localizer.Instance.Get(key),
            Icon = new System.Windows.Shapes.Path
            {
                Style = (Style)FindResource("LineIcon"),
                Data = (Geometry)FindResource(icon)
            }
        };
        item.Click += (_, _) => command();
        menu.Items.Add(item);
    }

    private void ApplyBaseTransform(Func<bool> transform, bool refit)
    {
        if (!transform()) return;
        if (refit) _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
        AfterDocStateChanged();
    }

    private void OpenResizeDialog()
    {
        var dialog = new ResizeImageWindow(_doc.Width, _doc.Height) { Owner = this };
        if (dialog.ShowDialog() == true)
            ApplyBaseTransform(() => _doc.ResizeBase(dialog.TargetWidth, dialog.TargetHeight), refit: true);
    }

    private void ConfirmCropCandidate()
    {
        if (_cropCandidate is not { } crop) return;
        if (!_doc.Crop(crop.X, crop.Y, crop.Width, crop.Height))
        {
            ClearCropCandidate();
            return;
        }
        _cropRegion = _cropCandidate = null;
        _selectedIds.Clear();
        _viewport.ComputeBestFit(Overlay.ActualWidth, Overlay.ActualHeight, _doc.Width, _doc.Height);
        AfterDocStateChanged();
        UpdateHint();
    }

    private void UpdateSizeText()
    {
        StatusSizeText.Text = $"{_doc.Width} × {_doc.Height} px";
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
        if (e.NewSize.Width < 2 || e.NewSize.Height < 2) return;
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
        var menu = CreateEditorMenu();
        foreach (double preset in EditorViewport.ZoomPresets)
        {
            int pct = (int)Math.Round(preset * 100);
            var item = new MenuItem
            {
                Header = $"{pct}%", Tag = preset, IsCheckable = true,
                IsChecked = Math.Abs(_viewport.Scale - preset) < 0.0001
            };
            item.Click += (_, _) =>
            {
                _viewport.ZoomTo(preset, null);
                UpdateImagePlacement();
                RedrawSelectionVisuals();
            };
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var bestFitItem = new MenuItem { Header = Localizer.Instance.Get("Editor_BestFit") };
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

        // Keep the active drawing tool for consecutive annotations, while allowing
        // the selected object to be repositioned or resized directly with the mouse.
        if (_tool != Tool.Select && _selectedIds.Count > 0)
        {
            var selectedHit = EditorHitTester.HitTestHandlesOrBody(
                _doc.Annotations, imagePt, (float)(4.0 / _viewport.Scale), BoundsOf,
                _selectedIds, (float)(5.0 / _viewport.Scale), (float)(22.0 / _viewport.Scale));
            if (selectedHit.AnnotationId is { } selectedId && _selectedIds.Contains(selectedId))
            {
                HandleSelectMouseDown(e, screen, imagePt);
                return;
            }
        }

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
            int step = EditorUiRules.NextStepNumberFor(
                _doc.Annotations.Where(a => a.Kind == AnnotationKind.StepLabel).Select(a => a.StepNumber),
                _nextStepNumber, _stepStartExplicit);
            var label = CreateFromStyle(AnnotationKind.StepLabel, (int)Math.Round(imagePt.X - d / 2), (int)Math.Round(imagePt.Y - d / 2), (int)Math.Round(d), (int)Math.Round(d)) with
            {
                Kind = AnnotationKind.StepLabel,
                StepNumber = step
            };
            _nextStepNumber = EditorUiRules.NormalizeStepStart(step + 1);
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
        if (!_dragging)
        {
            if (_tool != Tool.Select && _selectedIds.Count > 0)
            {
                DrawingPointF hoverImage = ScreenToImage(screen);
                var hit = EditorHitTester.HitTestHandlesOrBody(
                    _doc.Annotations, hoverImage, (float)(4.0 / _viewport.Scale), BoundsOf,
                    _selectedIds, (float)(5.0 / _viewport.Scale), (float)(22.0 / _viewport.Scale));
                Overlay.Cursor = hit.AnnotationId is { } id && _selectedIds.Contains(id)
                    ? Cursors.SizeAll
                    : _tool == Tool.Text ? Cursors.IBeam : Cursors.Cross;
            }
            return;
        }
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
                    _selectedIds.Clear();
                    _selectedIds.Add(ann.Id);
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
            if ((_cropMode != "FullWidth" && width < 2) || (_cropMode != "FullHeight" && height < 2)) return;
            SetCropCandidate(new DrawingRect(left, top, width, height));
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
        _selectedIds.Clear();
        _selectedIds.Add(ann.Id);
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
        else if (_tool == Tool.Ellipse)
        {
            shape = new System.Windows.Shapes.Ellipse
            {
                Stroke = AccentBrush,
                StrokeThickness = 2,
                Fill = Brushes.Transparent
            };
        }
        else
        {
            Brush fill = _tool switch
            {
                Tool.Highlight => HighlightPreviewFill,
                Tool.Magnify => FaintAccentFill,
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
        else if (_liveShape is System.Windows.Shapes.Ellipse ellipse)
        {
            Canvas.SetLeft(ellipse, Math.Min(_startScreen.X, current.X));
            Canvas.SetTop(ellipse, Math.Min(_startScreen.Y, current.Y));
            ellipse.Width = Math.Abs(current.X - _startScreen.X);
            ellipse.Height = Math.Abs(current.Y - _startScreen.Y);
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

        var loc = Localizer.Instance;
        var menu = CreateEditorMenu();
        void AddItem(string header, Action action, bool enabled = true, string shortcut = "")
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled, InputGestureText = shortcut };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }

        bool hasSelection = _selectedIds.Count > 0;
        AddItem(loc.Get("ZOrder_BringToFront"), () => { _doc.BringToFront(_selectedIds); AfterDocStateChanged(); }, hasSelection, "Home");
        AddItem(loc.Get("ZOrder_BringForward"), () => { _doc.BringForward(_selectedIds); AfterDocStateChanged(); }, hasSelection, "PgUp");
        AddItem(loc.Get("ZOrder_SendBackward"), () => { _doc.SendBackward(_selectedIds); AfterDocStateChanged(); }, hasSelection, "PgDn");
        AddItem(loc.Get("ZOrder_SendToBack"), () => { _doc.SendToBack(_selectedIds); AfterDocStateChanged(); }, hasSelection, "End");
        menu.Items.Add(new Separator());
        bool singleText = _selectedIds.Count == 1 && FindAnnotation(_selectedIds[0]) is { IsTextual: true };
        AddItem(loc.Get("Object_EditText"), () =>
        {
            if (_selectedIds.Count == 1) BeginInlineTextEdit(_selectedIds[0]);
        }, singleText);
        AddItem(loc.Get("Editor_RotateObjectsCw"), () => RotateSelectedBy(90), hasSelection, "Ctrl+.");
        AddItem(loc.Get("Editor_RotateObjectsCcw"), () => RotateSelectedBy(-90), hasSelection, "Ctrl+,");
        AddItem(loc.Get("Template_SaveSelection"), SaveSelectionAsTemplate, hasSelection);
        var insertTemplateItem = new MenuItem { Header = loc.Get("Template_Insert") };
        IReadOnlyList<string> templateFiles = AnnotationTemplateService.ListFiles();
        if (templateFiles.Count == 0)
        {
            insertTemplateItem.Items.Add(new MenuItem
            {
                Header = loc.Get("Template_NoTemplates"),
                IsEnabled = false
            });
        }
        else
        {
            const int maxListedTemplates = 24;
            var iconTargets = new List<(string Path, Image Icon)>();
            foreach (string templatePath in templateFiles.Take(maxListedTemplates))
            {
                var iconImage = new Image
                {
                    Width = 32,
                    Height = 20,
                    Stretch = Stretch.Uniform,
                    SnapsToDevicePixels = true
                };
                var templateItem = new MenuItem
                {
                    Header = new TextBlock
                    {
                        Text = IoPath.GetFileNameWithoutExtension(templatePath),
                        MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis
                    },
                    Icon = iconImage
                };
                string capturedPath = templatePath;
                templateItem.ToolTip = IoPath.GetFileNameWithoutExtension(templatePath) + Environment.NewLine + loc.Get("Template_ItemTooltip");
                templateItem.Click += (_, _) => InsertAnnotationTemplate(capturedPath);
                templateItem.PreviewMouseRightButtonDown += (_, args) =>
                {
                    args.Handled = true;
                    menu.IsOpen = false;
                    DeleteAnnotationTemplate(capturedPath);
                };
                templateItem.KeyDown += (_, args) =>
                {
                    if (args.Key == Key.Delete)
                    {
                        args.Handled = true;
                        menu.IsOpen = false;
                        DeleteAnnotationTemplate(capturedPath);
                    }
                };

                insertTemplateItem.Items.Add(templateItem);
                iconTargets.Add((templatePath, iconImage));
            }
            if (templateFiles.Count > maxListedTemplates)
            {
                insertTemplateItem.Items.Add(new MenuItem
                {
                    Header = loc.Format("Template_MoreInFolder", templateFiles.Count - maxListedTemplates),
                    IsEnabled = false
                });
            }
            _ = PopulateTemplateIconsAsync(iconTargets);
        }
        insertTemplateItem.Items.Add(new Separator());
        var openFolderItem = new MenuItem { Header = loc.Get("Template_OpenFolder") };
        openFolderItem.Click += (_, _) => OpenTemplatesFolder();
        insertTemplateItem.Items.Add(openFolderItem);
        menu.Items.Add(insertTemplateItem);
        menu.Items.Add(new Separator());
        AddItem(loc.Get("Action_Duplicate"), DuplicateSelected, hasSelection, "Ctrl+D");
        AddItem(loc.Get("Editor_DeleteSelection"), DeleteSelected, hasSelection, "Del");

        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private void SaveSelectionAsTemplate()
    {
        List<Annotation> annotations = _doc.Annotations.Where(annotation => _selectedIds.Contains(annotation.Id)).ToList();
        if (annotations.Count == 0) return;
        var prompt = new TextPromptWindow(
            Localizer.Instance.Get("Template_NameTitle"),
            Localizer.Instance.Get("Template_NameHint"),
            Localizer.Instance.Get("Template_NameConfirm")) { Owner = this };
        if (prompt.ShowDialog() != true) return;
        try
        {
            string path = AnnotationTemplateService.Save(prompt.EnteredText, _doc, annotations);
            EditorStatusText.Text = Localizer.Instance.Format("Template_Saved", IoPath.GetFileNameWithoutExtension(path));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Annotation template save failed: " + ex.Message);
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void InsertAnnotationTemplate(string path)
    {
        try
        {
            CommitInlineText();
            EndArrowBurst();
            if (_doc.InTransaction) _doc.CommitTransaction();
            AnnotationTemplateData template = AnnotationTemplateService.Load(path);
            double sx = (double)_doc.Width / template.ReferenceWidth;
            double sy = (double)_doc.Height / template.ReferenceHeight;
            List<Annotation> scaled = template.Annotations
                .Select(annotation => AnnotationTemplateService.ScaleAndOffset(annotation, sx, sy, 0, 0))
                .ToList();
            List<Guid> insertedIds = _doc.AddAnnotationsWithImages(scaled, template.Images);
            _selectedIds.Clear();
            _selectedIds.AddRange(insertedIds);
            AfterDocStateChanged();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Annotation template load failed for '{path}': {ex.Message}");
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task PopulateTemplateIconsAsync(List<(string Path, Image Icon)> targets)
    {
        foreach ((string path, Image icon) in targets)
        {
            byte[]? png = await Task.Run(() => AnnotationTemplateService.GetThumbnailPng(path)).ConfigureAwait(true);
            if (png is null || icon.Source is not null) continue;
            try
            {
                using var stream = new MemoryStream(png, writable: false);
                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.StreamSource = stream;
                bitmap.EndInit();
                bitmap.Freeze();
                icon.Source = bitmap;
            }
            catch (Exception ex)
            {
                AppLog.Warn("Template thumbnail decode failed: " + ex.Message);
            }
        }
    }

    private void OpenTemplatesFolder()
    {
        try
        {
            string dir = AnnotationTemplateService.TemplateDirectory;
            IoPath.GetFullPath(dir);
            Directory.CreateDirectory(dir);
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(dir);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to open templates folder: " + ex.Message);
        }
    }

    private void DeleteAnnotationTemplate(string path)
    {
        string name = IoPath.GetFileNameWithoutExtension(path);
        if (MessageBox.Show(this, Localizer.Instance.Format("Template_DeleteConfirm", name),
                Localizer.Instance.Get("Template_Delete"), MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        try
        {
            if (File.Exists(path)) File.Delete(path);
            EditorStatusText.Text = Localizer.Instance.Format("Template_Deleted", name);
        }
        catch (Exception ex)
        {
            AppLog.Warn("Failed to delete annotation template: " + ex.Message);
            MessageBox.Show(this, ex.Message, "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static ContextMenu CreateEditorMenu() => new()
    {
        MinWidth = 184,
        MaxWidth = 440,
        MaxHeight = Math.Max(160, SystemParameters.WorkArea.Height - 32)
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
        Color ink = Color.FromRgb(textCol.R, textCol.G, textCol.B);
        Color background = ((SolidColorBrush)FindResource("OverlayScrimEditor")).Color;
        if (ThemeService.ContrastRatio(ink, background) >= 4.5)
            InlineTextBox.Foreground = new SolidColorBrush(ink);
        else
            InlineTextBox.SetResourceReference(ForegroundProperty, "Text");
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

        if (kind is null && _tool == Tool.Crop)
        {
            PropertiesBar.Visibility = CropActionGroup.Visibility = Visibility.Visible;
            ConfirmCropButton.IsEnabled = CancelCropButton.IsEnabled = _cropCandidate.HasValue;
            LineColorGroup.Visibility = FillGroup.Visibility = StrokeGroup.Visibility = ArrowHeadGroup.Visibility = Visibility.Collapsed;
            ShadowGroup.Visibility = FontGroup.Visibility = TextBgGroup.Visibility = BlurGroup.Visibility = PixelGroup.Visibility = Visibility.Collapsed;
            HighlightModeGroup.Visibility = MagnificationGroup.Visibility = StepStartGroup.Visibility = Visibility.Collapsed;
            return;
        }
        if (kind is null && _tool == Tool.Select)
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
        CropActionGroup.Visibility = Visibility.Collapsed;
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
        HighlightModeGroup.Visibility = kind == AnnotationKind.Highlight ? Visibility.Visible : Visibility.Collapsed;
        MagnificationGroup.Visibility = kind == AnnotationKind.Magnify ? Visibility.Visible : Visibility.Collapsed;
        StepStartGroup.Visibility = kind == AnnotationKind.StepLabel ? Visibility.Visible : Visibility.Collapsed;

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
            FillColorHexText.Text = mixedFill ? "···" : fc.A == 0 ? Localizer.Instance.Get("ColorPicker_Transparent") : ColorParser.ToHex(fc, true);

            StrokeStepper.Value = Math.Clamp(representative?.StrokeWidth ?? StyleFor(kind.Value).StrokeWidth, 1, 30);
            StepStartStepper.Value = EditorUiRules.NextStepNumberFor(
                _doc.Annotations.Where(a => a.Kind == AnnotationKind.StepLabel).Select(a => a.StepNumber),
                _nextStepNumber, _stepStartExplicit);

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

            string highlightMode = EditorToolStyle.NormalizeHighlightMode(representative?.HighlightMode ?? StyleFor(kind.Value).HighlightMode);
            HighlightModeBox.SelectedItem = HighlightModeBox.Items.OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag as string, highlightMode, StringComparison.OrdinalIgnoreCase));

            double magnification = representative?.MagnificationFactor ?? StyleFor(kind.Value).MagnificationFactor;
            MagnificationSlider.Value = Math.Clamp(magnification, 1.25, 5.0);
            MagnificationText.Text = $"{MagnificationSlider.Value:0.##}×";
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
        FillColorHexText.Text = fc.A == 0 ? Localizer.Instance.Get("ColorPicker_Transparent") : ColorParser.ToHex(fc, true);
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

    private void HighlightModeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_propSync || HighlightModeBox.SelectedItem is not ComboBoxItem { Tag: string mode }) return;
        mode = EditorToolStyle.NormalizeHighlightMode(mode);
        MutateSelectionAndStyle(a => a with { HighlightMode = mode }, s => { s.HighlightMode = mode; return s; });
    }

    private void MagnificationSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // XAML can raise ValueChanged while the Slider's Minimum is being applied,
        // before the adjacent value TextBlock has been created.
        if (_propSync || MagnificationText is null) return;
        double factor = Math.Clamp(e.NewValue, 1.25, 5.0);
        MagnificationText.Text = $"{factor:0.##}×";
        MutateSelectionAndStyle(a => a with { MagnificationFactor = factor }, s => { s.MagnificationFactor = factor; return s; });
    }

    // ----- Keyboard shortcuts, clipboard, Z-order, arrow burst coalescing -----

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Let property fields handle text entry and native dropdown navigation.
        if (_inlineActive || Keyboard.FocusedElement is TextBox or ComboBoxItem or ComboBox { IsDropDownOpen: true }) return;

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
        if (ctrl && e.Key == Key.P)
        {
            _ = RunDestinationFromEditorAsync("print");
            e.Handled = true;
            return;
        }
        if (ctrl && mods.HasFlag(ModifierKeys.Shift) && e.Key == Key.S)
        {
            SaveProject_Click(sender, e);
            e.Handled = true;
            return;
        }
        if (ctrl && e.Key == Key.S)
        {
            CommitInlineText();
            EndArrowBurst();
            _ = PersistCurrentToSessionOrDefaultAsync(closeAfter: false);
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
        if (ctrl && (e.Key == Key.OemPeriod || e.Key == Key.OemComma))
        {
            RotateSelectedBy(e.Key == Key.OemPeriod ? 90 : -90);
            e.Handled = true;
            return;
        }
        if (ctrl && mods.HasFlag(ModifierKeys.Shift) && e.Key == Key.R)
        {
            RedactText_Click(sender, e);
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
            if (_cropCandidate.HasValue) { ClearCropCandidate(); UpdateHint(); return; }
            if (_gesture != GestureKind.None || _dragging) { CancelActiveGesture(commitInstead: false); return; }
            if (_selectedIds.Count > 0) { _selectedIds.Clear(); RedrawSelectionVisuals(); RefreshPropertiesBar(); return; }
            if (_tool != Tool.Select) { SelectToolViaShortcut(); return; }
            ConfirmCloseIfDirty();
        }
        if (e.Key == Key.Enter && _cropCandidate.HasValue)
        {
            e.Handled = true;
            ConfirmCropCandidate();
            return;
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
        List<string> exportOrder = DestinationCatalog.BuildEditorOrder(settings);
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

        var menu = CreateEditorMenu();
        foreach (var handler in available)
        {
            string id = handler.Id;
            string label = DestinationCatalog.LabelFor(id, settings);
            var item = new MenuItem
            {
                Header = new TextBlock { Text = label, MaxWidth = 360, TextTrimming = TextTrimming.CharacterEllipsis },
                ToolTip = label
            };
            item.Click += async (_, _) => await RunDestinationFromEditorAsync(id);
            menu.Items.Add(item);
        }

        if (available.Count == 0)
        {
            var empty = new MenuItem { Header = Localizer.Instance.Get("Editor_NoDestinationsAvailable"), IsEnabled = false };
            menu.Items.Add(empty);
        }

        menu.Items.Add(new Separator());
        var openOnceItem = new MenuItem
        {
            Header = Localizer.Instance.Get("Editor_OpenInExternalApp")
        };
        openOnceItem.Click += async (_, _) =>
        {
            using DrawingBitmap bmp = _doc.Render();
            byte[] currentPng = ScreenCapture.ToPng(bmp);
            bool opened = await ExternalCommandDestinationHandler.OpenOnceInChosenAppAsync(currentPng, this);
            if (opened) EditorStatusText.Text = Localizer.Instance.Get("ExtCmd_OpenedInApp");
        };
        menu.Items.Add(openOnceItem);

        menu.PlacementTarget = sender as UIElement;
        menu.Placement = PlacementMode.Top;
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
                : summary.LastMessage ?? DestinationCatalog.LabelFor(id, settings);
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
        Localizer.Instance.LanguageChanged -= EditorLanguageChanged;
        _arrowBurstTimer.Stop();
        try { _localOcr?.Dispose(); } catch { }
        _localOcr = null;
        if (_settings is not null)
        {
            try
            {
                foreach (string key in _dirtyStyleKinds)
                {
                    if (Enum.TryParse<AnnotationKind>(key, out var kind) && _toolStyles.TryGetValue(key, out var style))
                        EditorStyleStore.SetStyle(_settings, kind, style);
                }
                if (_dirtyStyleKinds.Count > 0 || _stepStartDirty) _settings.Save();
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

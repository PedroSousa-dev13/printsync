using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using PrintSync.Services;
using PrintSync.Services.Editor;
using Bitmap = System.Drawing.Bitmap;

namespace PrintSync.Views;

/// <summary>
/// Interactive capture editor: annotations and privacy effects are stored non-destructively
/// in an <see cref="EditorDocument"/>; the preview is rendered from the same path used on Apply.
/// </summary>
public partial class EditorWindow : Window
{
    private enum Tool
    {
        Arrow, Rectangle, Ellipse, Line, Text, Highlight, Blur, Pixelate, Blackout, Crop
    }

    private static readonly Brush AccentBrush = Freeze(new SolidColorBrush(Color.FromRgb(232, 216, 166)));
    private static readonly Brush AccentFaint = Freeze(new SolidColorBrush(Color.FromArgb(0x26, 232, 216, 166)));
    private static readonly Brush BlackoutPreview = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 21, 19, 12)));

    private readonly EditorDocument _doc;
    private Tool _tool = Tool.Arrow;
    private string _color = "#E8D8A6";
    private bool _dragging;
    private Point _startScreen;
    private Point _startImage;
    private Shape? _liveShape;

    public byte[]? EditedPng { get; private set; }

    public EditorWindow(byte[] png)
    {
        InitializeComponent();
        _doc = new EditorDocument(png);
        _tool = Tool.Arrow;
        _color = "#E8D8A6";
        UpdateSizeText();
        UpdateHint();
        RenderPreview();
        PrintSync.Services.Localization.Localizer.Instance.LanguageChanged += (_, _) => UpdateHint();
    }

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    // ----- Toolbar -----

    private void Tool_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton { Tag: string tag }) return;
        if (!Enum.TryParse(tag, out Tool tool)) return;
        _tool = tool;
        UpdateHint();
    }

    private void Color_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || sender is not RadioButton { Tag: string hex }) return;
        _color = hex;
    }

    private void UpdateHint()
    {
        var loc = PrintSync.Services.Localization.Localizer.Instance;
        HintText.Text = _tool switch
        {
            Tool.Arrow => loc.Get("Editor_Hint_Arrow"),
            Tool.Rectangle => loc.Get("Editor_Hint_Rectangle"),
            Tool.Ellipse => loc.Get("Editor_Hint_Ellipse"),
            Tool.Line => loc.Get("Editor_Hint_Line"),
            Tool.Text => loc.Get("Editor_Hint_Text"),
            Tool.Highlight => loc.Get("Editor_Hint_Highlight"),
            Tool.Blur => loc.Get("Editor_Hint_Blur"),
            Tool.Pixelate => loc.Get("Editor_Hint_Pixelate"),
            Tool.Blackout => loc.Get("Editor_Hint_Blackout"),
            Tool.Crop => loc.Get("Editor_Hint_Crop"),
            _ => ""
        };
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (!_doc.Undo()) return;
        RenderPreview();
        UpdateSizeText();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        if (!_doc.Redo()) return;
        RenderPreview();
        UpdateSizeText();
    }

    private void Apply_Click(object sender, RoutedEventArgs e) => ApplyAndClose();

    private void ApplyAndClose()
    {
        using Bitmap bmp = _doc.Render();
        EditedPng = ScreenCapture.ToPng(bmp);
        _doc.MarkClean();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => ConfirmCloseIfDirty();

    private void ConfirmCloseIfDirty()
    {
        if (!_doc.IsDirty)
        {
            DialogResult = false;
            return;
        }

        var loc = PrintSync.Services.Localization.Localizer.Instance;
        MessageBoxResult choice = MessageBox.Show(
            this,
            loc.Get("Editor_UnsavedPrompt"),
            loc.Get("Editor_UnsavedTitle"),
            MessageBoxButton.YesNoCancel,
            MessageBoxImage.Question);

        if (choice == MessageBoxResult.Yes)
        {
            ApplyAndClose();
        }
        else if (choice == MessageBoxResult.No)
        {
            DialogResult = false;
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Undo_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Y && Keyboard.Modifiers == ModifierKeys.Control)
        {
            Redo_Click(sender, e);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && !_dragging)
        {
            // Escape never silently throws away edits: clean sessions close, dirty sessions confirm.
            ConfirmCloseIfDirty();
            e.Handled = true;
        }
    }

    // ----- Canvas coordinates -----

    private (double OffsetX, double OffsetY, double Scale) GetFit()
    {
        double cw = Overlay.ActualWidth, ch = Overlay.ActualHeight;
        if (cw <= 0 || ch <= 0 || _doc.Width <= 0 || _doc.Height <= 0) return (0, 0, 1);
        double scale = Math.Min(cw / _doc.Width, ch / _doc.Height);
        return ((cw - _doc.Width * scale) / 2, (ch - _doc.Height * scale) / 2, scale);
    }

    private Point ToImage(Point screen)
    {
        var (ox, oy, scale) = GetFit();
        double x = Math.Clamp((screen.X - ox) / scale, 0, _doc.Width);
        double y = Math.Clamp((screen.Y - oy) / scale, 0, _doc.Height);
        return new Point(x, y);
    }

    // ----- Mouse interaction -----

    private void Overlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Point screen = e.GetPosition(Overlay);
        Point image = ToImage(screen);

        if (_tool == Tool.Text)
        {
            var prompt = new TextPromptWindow { Owner = this };
            if (prompt.ShowDialog() == true && !string.IsNullOrWhiteSpace(prompt.EnteredText))
            {
                _doc.AddAnnotation(new Annotation
                {
                    Kind = AnnotationKind.Text,
                    X = (int)Math.Round(image.X),
                    Y = (int)Math.Round(image.Y),
                    Color = _color,
                    FontSize = _doc.SuggestedFontSize,
                    Text = prompt.EnteredText
                });
                RenderPreview();
            }
            e.Handled = true;
            return;
        }

        _dragging = true;
        _startScreen = screen;
        _startImage = image;
        Overlay.CaptureMouse();
        RemoveLiveShape();
        _liveShape = CreateLiveShape();
        Overlay.Children.Add(_liveShape);
        UpdateLiveShape(screen);
        e.Handled = true;
    }

    private void Overlay_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging || _liveShape is null) return;
        UpdateLiveShape(e.GetPosition(Overlay));
    }

    private void Overlay_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Overlay.ReleaseMouseCapture();

        Point endScreen = e.GetPosition(Overlay);
        Point endImage = ToImage(endScreen);
        RemoveLiveShape();

        if ((endScreen - _startScreen).Length < 4) return;

        int x1 = (int)Math.Round(_startImage.X);
        int y1 = (int)Math.Round(_startImage.Y);
        int x2 = (int)Math.Round(endImage.X);
        int y2 = (int)Math.Round(endImage.Y);
        int left = Math.Min(x1, x2), top = Math.Min(y1, y2);
        int width = Math.Abs(x2 - x1), height = Math.Abs(y2 - y1);

        if (_tool == Tool.Crop)
        {
            if (width < 2 || height < 2) return;
            if (_doc.Crop(left, top, width, height))
            {
                RenderPreview();
                UpdateSizeText();
            }
            return;
        }

        Annotation? annotation = _tool switch
        {
            Tool.Line => new Annotation
            {
                Kind = AnnotationKind.Line, X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1,
                Color = _color, StrokeWidth = _doc.SuggestedStrokeWidth
            },
            Tool.Arrow => new Annotation
            {
                Kind = AnnotationKind.Arrow, X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1,
                Color = _color, StrokeWidth = _doc.SuggestedStrokeWidth
            },
            _ when width < 3 || height < 3 => null,
            Tool.Rectangle => MakeShape(AnnotationKind.Rectangle, left, top, width, height),
            Tool.Ellipse => MakeShape(AnnotationKind.Ellipse, left, top, width, height),
            Tool.Highlight => MakeShape(AnnotationKind.Highlight, left, top, width, height),
            Tool.Blur => MakeShape(AnnotationKind.Blur, left, top, width, height),
            Tool.Pixelate => MakeShape(AnnotationKind.Pixelate, left, top, width, height),
            Tool.Blackout => MakeShape(AnnotationKind.Blackout, left, top, width, height),
            _ => null
        };

        if (annotation is null) return;
        _doc.AddAnnotation(annotation);
        RenderPreview();
    }

    private Annotation MakeShape(AnnotationKind kind, int left, int top, int width, int height) => new()
    {
        Kind = kind,
        X = left,
        Y = top,
        Width = width,
        Height = height,
        Color = _color,
        StrokeWidth = _doc.SuggestedStrokeWidth
    };

    private Shape CreateLiveShape()
    {
        Shape shape;
        if (_tool is Tool.Line or Tool.Arrow)
        {
            shape = new Line
            {
                Stroke = AccentBrush,
                StrokeThickness = 2,
                StrokeDashArray = _tool == Tool.Arrow ? new DoubleCollection { 4, 2 } : null
            };
        }
        else
        {
            Brush fill = _tool switch
            {
                Tool.Highlight => new SolidColorBrush(Color.FromArgb(0x55, 232, 216, 166)),
                Tool.Blur or Tool.Pixelate or Tool.Crop => AccentFaint,
                Tool.Blackout => BlackoutPreview,
                _ => Brushes.Transparent
            };
            shape = new Rectangle
            {
                Stroke = AccentBrush,
                StrokeThickness = 2,
                Fill = fill,
                RadiusX = 2,
                RadiusY = 2
            };
        }
        shape.IsHitTestVisible = false;
        return shape;
    }

    private void UpdateLiveShape(Point current)
    {
        if (_liveShape is Line line)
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

    private void RemoveLiveShape()
    {
        if (_liveShape is null) return;
        Overlay.Children.Remove(_liveShape);
        _liveShape = null;
    }

    // ----- Rendering -----

    private void RenderPreview()
    {
        using Bitmap bmp = _doc.Render();
        PreviewImage.Source = ScreenCapture.ToBitmapSource(bmp);
        UndoButton.IsEnabled = _doc.CanUndo;
        RedoButton.IsEnabled = _doc.CanRedo;
    }

    private void UpdateSizeText() => SizeText.Text = $"{_doc.Width} × {_doc.Height} px";

    protected override void OnClosed(EventArgs e)
    {
        _doc.Dispose();
        base.OnClosed(e);
    }
}

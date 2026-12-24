using System.Collections.ObjectModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using Color = System.Drawing.Color;

namespace PrintSync.Views;

/// <summary>M20.2 simple collage builder: add captures, reorder, tune layout, save through the normal pipeline.</summary>
public partial class CollageWindow : Window
{
    private sealed class CollageItem
    {
        public required Bitmap Bitmap { get; init; }
        public required BitmapSource Thumbnail { get; init; }
        public required string Label { get; init; }
    }

    private readonly AppSettings? _settings;
    private readonly string? _libraryDirectory;
    private readonly ObservableCollection<CollageItem> _items = [];
    private Color _background = Color.FromArgb(255, 255, 255, 255);

    public byte[]? ResultPng { get; private set; }
    public int ResultWidth { get; private set; }
    public int ResultHeight { get; private set; }

    public CollageWindow(AppSettings? settings = null, IEnumerable<CaptureRecord>? recentCaptures = null, string? libraryDirectory = null)
    {
        InitializeComponent();
        _settings = settings;
        _libraryDirectory = libraryDirectory;
        ImagesList.ItemsSource = _items;
        LayoutBox.SelectedIndex = 0;
        ColumnsBox.SelectedIndex = 0;

        // Preload up to 2 newest Library captures so the user can start immediately.
        if (recentCaptures is not null)
        {
            int added = 0;
            foreach (CaptureRecord record in recentCaptures)
            {
                if (added >= 2) break;
                try
                {
                    if (!File.Exists(record.FilePath)) continue;
                    using var bmp = ScreenCapture.LoadBitmapAnyFormat(record.FilePath);
                    AddBitmap(new Bitmap(bmp), Path.GetFileName(record.FilePath));
                    added++;
                }
                catch (Exception ex) { AppLog.Warn("Could not preload collage image: " + ex.Message); }
            }
        }
        RefreshPreview();
    }

    private void AddBitmap(Bitmap bitmap, string label)
    {
        if (_items.Count >= CollageComposer.MaxImages)
        {
            bitmap.Dispose();
            MessageBox.Show(this, Localizer.Instance.Format("Collage_Failed", $"max {CollageComposer.MaxImages}"),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        BitmapSource thumbnail = ScreenCapture.FromPng(ScreenCapture.ToPng(bitmap));
        _items.Add(new CollageItem { Bitmap = bitmap, Thumbnail = thumbnail, Label = label });
        ImagesList.SelectedIndex = _items.Count - 1;
        RefreshPreview();
    }

    private void AddFromLibrary_Click(object sender, RoutedEventArgs e) =>
        AddFromFiles(initialDirectory: _libraryDirectory ?? "");

    private void AddFromFile_Click(object sender, RoutedEventArgs e) => AddFromFiles(initialDirectory: "");

    private void AddFromFiles(string initialDirectory)
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Localizer.Instance.Get("Collage_AddFromFile"),
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.webp|All files|*.*",
            CheckFileExists = true,
            Multiselect = true
        };
        if (initialDirectory.Length > 0 && Directory.Exists(initialDirectory)) dialog.InitialDirectory = initialDirectory;
        if (dialog.ShowDialog(this) != true) return;
        foreach (string file in dialog.FileNames)
        {
            try
            {
                using var bmp = ScreenCapture.LoadBitmapAnyFormat(file);
                AddBitmap(new Bitmap(bmp), Path.GetFileName(file));
            }
            catch (Exception ex)
            {
                AppLog.Warn("Could not load collage image: " + ex.Message);
                MessageBox.Show(this, Localizer.Instance.Format("Collage_Failed", ex.Message),
                    "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }

    private async void AddFromClipboard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            byte[]? png = await ClipboardHelper.TryGetImageAsync();
            if (png is null || png.Length == 0) return;
            using var ms = new MemoryStream(png, writable: false);
            AddBitmap(new Bitmap(ms), Localizer.Instance.Get("Collage_AddFromClipboard"));
        }
        catch (Exception ex)
        {
            AppLog.Warn("Could not load clipboard image for collage: " + ex.Message);
            MessageBox.Show(this, Localizer.Instance.Format("Collage_Failed", ex.Message),
                "PrintSync", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        int idx = ImagesList.SelectedIndex;
        if (idx <= 0) return;
        _items.Move(idx, idx - 1);
        ImagesList.SelectedIndex = idx - 1;
        RefreshPreview();
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        int idx = ImagesList.SelectedIndex;
        if (idx < 0 || idx >= _items.Count - 1) return;
        _items.Move(idx, idx + 1);
        ImagesList.SelectedIndex = idx + 1;
        RefreshPreview();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        int idx = ImagesList.SelectedIndex;
        if (idx < 0 || idx >= _items.Count) return;
        _items[idx].Bitmap.Dispose();
        _items.RemoveAt(idx);
        ImagesList.SelectedIndex = Math.Min(idx, _items.Count - 1);
        RefreshPreview();
    }

    private void ImagesList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshPreview();

    private void Options_Changed(object sender, SelectionChangedEventArgs e) => RefreshPreview();
    private void Options_TextChanged(object sender, TextChangedEventArgs e) => RefreshPreview();

    private void Background_Click(object sender, RoutedEventArgs e)
    {
        var picker = new ColorPickerWindow(ColorParser.ToHex(_background), false, _settings) { Owner = this };
        if (picker.ShowDialog() == true)
        {
            _background = Color.FromArgb(255, picker.SelectedColor.R, picker.SelectedColor.G, picker.SelectedColor.B);
            if (BackgroundButton.Content is Border border)
                border.Background = new System.Windows.Media.SolidColorBrush(
                    System.Windows.Media.Color.FromArgb(_background.A, _background.R, _background.G, _background.B));
            RefreshPreview();
        }
    }

    private CollageOptions BuildOptions() => new()
    {
        Layout = ComboTag(LayoutBox),
        Columns = int.TryParse(ComboTag(ColumnsBox), NumberStyles.Integer, CultureInfo.InvariantCulture, out int c) && c > 0 ? c : null,
        CellWidth = ParseInt(CellWidthBox.Text, 0),
        Padding = ParseInt(PaddingBox.Text, 16),
        Margin = ParseInt(MarginBox.Text, 16),
        BorderWidth = ParseInt(BorderBox.Text, 0),
        BackgroundColor = _background
    };

    private static int ParseInt(string text, int fallback) =>
        int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

    private static string ComboTag(ComboBox box) => (box.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "";

    private void RefreshPreview()
    {
        if (_items.Count == 0)
        {
            PreviewImage.Source = null;
            DimensionText.Text = "";
            EmptyHint.Visibility = Visibility.Visible;
            return;
        }
        EmptyHint.Visibility = Visibility.Collapsed;
        try
        {
            using Bitmap composed = CollageComposer.Compose(_items.Select(i => i.Bitmap).ToList(), BuildOptions());
            PreviewImage.Source = ScreenCapture.FromPng(ScreenCapture.ToPng(composed));
            DimensionText.Text = $"{composed.Width} × {composed.Height} px";
        }
        catch (Exception ex)
        {
            PreviewImage.Source = null;
            DimensionText.Text = ex.Message;
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_items.Count < 2)
        {
            MessageBox.Show(this, Localizer.Instance.Get("Collage_Empty"), "PrintSync",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        try
        {
            using Bitmap composed = CollageComposer.Compose(_items.Select(i => i.Bitmap).ToList(), BuildOptions());
            ResultPng = ScreenCapture.ToPng(composed);
            ResultWidth = composed.Width;
            ResultHeight = composed.Height;
            DialogResult = true;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, Localizer.Instance.Format("Collage_Failed", ex.Message), "PrintSync",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    protected override void OnClosed(EventArgs e)
    {
        foreach (CollageItem item in _items) item.Bitmap.Dispose();
        _items.Clear();
        base.OnClosed(e);
    }
}

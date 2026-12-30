using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PrintSync.Controls;
using PrintSync.Services;
using PrintSync.Services.Editor;
using PrintSync.Services.Theme;
using PrintSync.Views;

namespace PrintSync.Tests;

[Collection("LocalizerState")]
public sealed class InterfaceTests
{
    [Theory]
    [InlineData("#0078D4")]
    [InlineData("#E8D8A6")]
    [InlineData("#FF3388")]
    [InlineData("#111111")]
    [InlineData("#FFFFFF")]
    public void SystemAccent_KeepsButtonTextReadableAcrossStates(string accent)
    {
        foreach (var source in new[] { ThemeService.DarkPalette, ThemeService.LightPalette })
        {
            var palette = ThemeService.WithAccent(source, ThemeService.ParseColor(accent));
            Color Read(string key) => ThemeService.ParseColor(palette.GetHex(key)!);
            foreach (var key in new[] { "Accent", "PrimaryHover", "AccentDeep" })
                Assert.True(ThemeService.ContrastRatio(Read("AccentForeground"), Read(key)) >= 4.5, key);
        }
    }

    [Fact]
    public void ChangingToolBarHeight_RefitsTheImageUntilTheUserZoomsOrPans()
    {
        var viewport = new EditorViewport(800, 600, 500, 500);
        viewport.UpdateCanvasSize(800, 400);
        Assert.Equal(0.8, viewport.Scale, 6);
        Assert.Equal(200, viewport.OffsetX);
        Assert.Equal(0, viewport.OffsetY);

        viewport.ZoomTo(2);
        viewport.PanBy(20, 10);
        var center = viewport.ScreenToImage(new System.Drawing.PointF(400, 200));
        viewport.UpdateCanvasSize(800, 350);
        Assert.Equal(2, viewport.Scale);
        Assert.Equal(center, viewport.ScreenToImage(new System.Drawing.PointF(400, 175)));

        viewport.ComputeBestFit(800, 350, 500, 500);
        viewport.UpdateCanvasSize(800, 500);
        Assert.Equal(1, viewport.Scale);
    }

    // One WPF Application per process. Load the real templates without showing windows,
    // registering hotkeys, starting a capture or using the user's settings.
    [Fact]
    public async Task Dialogs_InitializeAndPreserveUserChoices()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var app = new App();
                try
                {
                    app.InitializeComponent();
                    CheckAreaPicker();
                    CheckResize();
                    CheckQuickPreferences();
                    CheckNotificationActions();
                }
                finally
                {
                    app.Shutdown();
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }

    private static void CheckAreaPicker()
    {
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(120, 80, 96, 96,
            PixelFormats.Gray8, null, new byte[120 * 80], 120);
        var dialog = new TextSelectOverlayWindow(bitmap,
        [
            new() { Text = "A", X = 10, Y = 5, Width = 60, Height = 14 },
            new() { Text = "B", X = 10, Y = 35, Width = 60, Height = 14 }
        ], isScreenCapture: false);
        Assert.False(dialog.CopyButton.IsEnabled);
        Assert.Empty(dialog.RecognizedTextBox.Text);
        var selectAll = Assert.IsType<MenuItem>(dialog.RecognizedTextBox.ContextMenu.Items[1]);
        selectAll.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.True(dialog.CopyButton.IsEnabled);
        Assert.Equal($"A{Environment.NewLine}B", dialog.RecognizedTextBox.Text);
        dialog.Close();
    }

    private static void CheckResize()
    {
        var dialog = new ResizeImageWindow(1024, 768);
        var width = Assert.IsType<NumericStepper>(dialog.FindName("WidthStepper"));
        var height = Assert.IsType<NumericStepper>(dialog.FindName("HeightStepper"));
        width.Value = 640;
        Assert.Equal(480, dialog.TargetHeight);
        height.Value = 600;
        Assert.Equal(800, dialog.TargetWidth);
        Assert.IsType<CheckBox>(dialog.FindName("KeepAspectCheck")).IsChecked = false;
        width.Value = 700;
        Assert.Equal(600, dialog.TargetHeight);
        dialog.Close();
    }

    private static void CheckQuickPreferences()
    {
        foreach (string format in new[] { "bmp", "tiff", "jpg", "webp", "png" })
        {
            var settings = new AppSettings { ExportFormat = format, DelayMilliseconds = 750 };
            var dialog = new QuickSettingsWindow(settings);
            dialog.ApplyTo(settings);
            Assert.Equal(format, settings.ExportFormat);
            Assert.Equal(750, settings.EffectiveDelayMilliseconds);

            Assert.IsType<ComboBox>(dialog.FindName("QuickDelayBox")).SelectedIndex = 0;
            dialog.ApplyTo(settings);
            Assert.Equal(0, settings.EffectiveDelayMilliseconds);
            dialog.Close();
        }
    }

    private static void CheckNotificationActions()
    {
        string existing = typeof(InterfaceTests).Assembly.Location;
        int edits = 0, reveals = 0;
        var folderOnly = new ToastNotificationWindow("PrintSync", "Saved", null, 6, existing, null, null, () => reveals++);
        Assert.Equal(Visibility.Visible, folderOnly.FolderButton.Visibility);
        Assert.Equal(Visibility.Collapsed, folderOnly.OpenButton.Visibility);
        Assert.Equal(Visibility.Collapsed, folderOnly.CopyLinkButton.Visibility);
        folderOnly.FolderButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, reveals);

        var info = new ToastNotificationWindow("PrintSync", "Info", null, 6, null, null, null, () => { });
        Assert.Equal(Visibility.Collapsed, info.ActionRow.Visibility);
        Assert.Equal(Visibility.Collapsed, info.ThumbHost.Visibility);
        info.Close();

        var capture = new ToastNotificationWindow("PrintSync", "Copied", null, 6, null, "https://example.org", () => edits++, null);
        Assert.Equal(Visibility.Visible, capture.OpenButton.Visibility);
        Assert.Equal(Visibility.Visible, capture.CopyLinkButton.Visibility);
        Assert.Equal(Visibility.Collapsed, capture.FolderButton.Visibility);
        capture.OpenButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(1, edits);
        Assert.Equal(1, reveals);
    }
}

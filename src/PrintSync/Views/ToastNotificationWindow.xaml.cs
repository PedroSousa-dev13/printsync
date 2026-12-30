using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PrintSync.Services;
using PrintSync.Services.Localization;

namespace PrintSync.Views;

/// <summary>
/// Non-activating WPF toast window (works on Windows 11 builds where the WinRT ToastNotifier fails).
/// Never steals keyboard focus (ShowActivated=false, Focusable=false), pauses timeout on hover,
/// and offers concrete Open / Folder / Copy link actions.
/// </summary>
public partial class ToastNotificationWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly TimeSpan _duration;
    private TimeSpan _remaining;
    private readonly Action? _openInEditor;
    private readonly Action? _revealFile;
    private readonly Action? _bodyClickAction;
    private readonly string? _url;
    private readonly Action<string>? _statusCallback;

    public ToastNotificationWindow(
        string title,
        string message,
        BitmapSource? thumbnail,
        int timeoutSeconds,
        string? filePathForActions,
        string? url,
        Action? openInEditor,
        Action? revealFile,
        Action<string>? statusCallback = null,
        Action? bodyClickAction = null)
    {
        InitializeComponent();
        _openInEditor = openInEditor;
        _revealFile = revealFile;
        _bodyClickAction = bodyClickAction;
        _url = url;
        _statusCallback = statusCallback;

        TitleText.Text = string.IsNullOrWhiteSpace(title) ? "PrintSync" : title;
        MessageText.Text = message ?? "";
        ThumbImage.Source = thumbnail;
        ThumbHost.Visibility = DimensionsText.Visibility = thumbnail is null ? Visibility.Collapsed : Visibility.Visible;
        if (thumbnail is not null) DimensionsText.Text = $"{thumbnail.PixelWidth} × {thumbnail.PixelHeight} px";

        bool canEdit = _openInEditor is not null;
        bool canReveal = _revealFile is not null && File.Exists(filePathForActions);
        bool canCopyLink = !string.IsNullOrWhiteSpace(_url);
        OpenButton.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        FolderButton.Visibility = canReveal ? Visibility.Visible : Visibility.Collapsed;
        CopyLinkButton.Visibility = canCopyLink ? Visibility.Visible : Visibility.Collapsed;
        ActionRow.Visibility = canEdit || canReveal || canCopyLink ? Visibility.Visible : Visibility.Collapsed;
        Card.Cursor = _bodyClickAction is not null ? Cursors.Hand : Cursors.Arrow;

        _duration = _remaining = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 2, 60));
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += OnTimerTick;
        Loaded += (_, _) =>
        {
            _timer.Start();
            ToastManager.PositionToasts();
        };
        Closed += (_, _) => _timer.Stop();
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_isPaused) return;
        _remaining -= _timer.Interval;
        TimeoutScale.ScaleX = Math.Max(0, _remaining / _duration);
        if (_remaining <= TimeSpan.Zero) CloseToast();
    }

    private bool _isPaused;

    private void Window_MouseEnter(object sender, MouseEventArgs e)
    {
        _isPaused = true;
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        _isPaused = false;
        if (_remaining < TimeSpan.FromSeconds(1.5)) _remaining = TimeSpan.FromSeconds(1.5);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseToast();
        try { _openInEditor?.Invoke(); }
        catch (Exception ex) { Services.Logging.AppLog.Warn("Toast open-in-editor action failed", ex); }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseToast();
        try { _revealFile?.Invoke(); }
        catch (Exception ex) { Services.Logging.AppLog.Warn("Toast reveal-file action failed", ex); }
    }

    private async void CopyLink_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (!string.IsNullOrWhiteSpace(_url))
        {
            bool ok = await ClipboardHelper.CopyTextAsync(_url);
            _statusCallback?.Invoke(ok ? Localizer.Instance.Get("Status_LinkCopiedShort") : Localizer.Instance.Get("Status_ClipboardCopyFailed"));
        }
        CloseToast();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseToast();
    }

    private void Card_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_bodyClickAction is null) return;
        if (e.OriginalSource is DependencyObject dep)
        {
            // Ignore clicks on buttons (handled by their own Click handlers).
            DependencyObject? cur = dep;
            while (cur is not null && cur != Card)
            {
                if (cur is System.Windows.Controls.Button) return;
                cur = System.Windows.Media.VisualTreeHelper.GetParent(cur);
            }
        }

        CloseToast();
        try { _bodyClickAction?.Invoke(); }
        catch (Exception ex) { Services.Logging.AppLog.Warn("Toast body-click action failed", ex); }
    }

    public void CloseToast()
    {
        _timer.Stop();
        try { Close(); } catch { }
    }
}

/// <summary>Tracks active toasts and stacks up to 3 in the bottom-right corner of the primary work area.</summary>
public static class ToastManager
{
    private const int MaxVisibleToasts = 3;
    private const double MarginRight = 16;
    private const double MarginBottom = 16;
    private const double Spacing = 10;

    private static readonly List<ToastNotificationWindow> Active = new();

    public static void ShowFromCapture(
        AppSettings settings,
        byte[] pngBytes,
        string message,
        string? filePath,
        string? url,
        Func<byte[], Action>? buildOpenInEditor,
        Action<string>? statusCallback = null)
    {
        try
        {
            var bitmap = ScreenCapture.FromPng(pngBytes);
            var openAction = buildOpenInEditor?.Invoke(pngBytes);
            Show(settings, message, bitmap, filePath, url, openAction, statusCallback);
        }
        catch (Exception ex)
        {
            Services.Logging.AppLog.Warn("Failed to display toast: " + ex.Message);
        }
    }

    public static void Show(
        AppSettings settings,
        string message,
        BitmapSource? thumbnail,
        string? filePath,
        string? url,
        Action? openInEditor,
        Action<string>? statusCallback = null)
    {
        if (!settings.ShowToastNotifications) return;

        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            Active.RemoveAll(w => !w.IsVisible);
            while (Active.Count >= MaxVisibleToasts)
            {
                var oldest = Active[0];
                Active.RemoveAt(0);
                oldest.CloseToast();
            }

            void Reveal()
            {
                try
                {
                    if (File.Exists(filePath))
                        Process.Start("explorer.exe", $"/select,\"{filePath}\"");
                }
                catch (Exception ex) { Services.Logging.AppLog.Warn("Could not open the capture location in Explorer", ex); }
            }

            Action? revealAction = File.Exists(filePath) ? Reveal : null;
            Action? bodyClick = AppSettings.NormalizeNotificationClickAction(settings.NotificationClickAction) switch
            {
                "open_in_editor" => openInEditor,
                "open_in_explorer" => revealAction,
                _ => null
            };

            var win = new ToastNotificationWindow(
                "PrintSync",
                message,
                thumbnail,
                settings.NotificationTimeoutSeconds,
                filePath,
                url,
                openInEditor,
                revealAction,
                statusCallback,
                bodyClick);

            win.Closed += (_, _) =>
            {
                Active.Remove(win);
                PositionToasts();
            };

            Active.Add(win);
            win.Opacity = 0;
            win.Loaded += (_, _) => win.Opacity = 1;
            win.Show();
        });
    }

    public static void PositionToasts()
    {
        System.Windows.Application.Current?.Dispatcher.Invoke(() =>
        {
            var area = SystemParameters.WorkArea;
            double yBottom = area.Bottom - MarginBottom;
            // In a small work area, expire an older notification instead of overlapping its actions.
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var w = Active[i];
                if (!w.IsLoaded) continue;
                w.UpdateLayout();
                double h = w.ActualHeight > 0 ? w.ActualHeight : w.DesiredSize.Height;
                double width = w.ActualWidth > 0 ? w.ActualWidth : w.Width;
                if (yBottom - h < area.Top + 8 && i < Active.Count - 1)
                {
                    w.CloseToast(); // Closed repositions the remaining windows.
                    return;
                }
                w.Left = Math.Max(area.Left, area.Right - width - MarginRight);
                w.Top = Math.Max(area.Top + 8, yBottom - h);
                yBottom = w.Top - Spacing;
            }
        });
    }
}

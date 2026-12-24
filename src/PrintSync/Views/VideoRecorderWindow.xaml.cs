using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using PrintSync.Services.Localization;
using PrintSync.Services.Logging;
using PrintSync.Services.Video;

namespace PrintSync.Views;

/// <summary>Floating MP4 recording HUD: elapsed time, pause/resume, mute toggles and Stop.</summary>
public partial class VideoRecorderWindow : Window
{
    private readonly VideoRecorderOptions _options;
    private readonly VideoRecorder _recorder = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly DispatcherTimer _timer;
    private volatile bool _stopRequested;

    public Task<string> RecordingTask { get; private set; } = Task.FromResult("");
    public string? OutputPath { get; private set; }
    public string? AudioWarning { get; private set; }
    public string? ErrorMessage { get; private set; }
    public bool HasAudio => _options.CaptureSystemAudio || _options.CaptureMic;

    public VideoRecorderWindow(VideoRecorderOptions options)
    {
        InitializeComponent();
        _options = options;
        _recorder.ShouldStop = () => _stopRequested;
        _recorder.OnTick = elapsed => Dispatcher.BeginInvoke(() =>
        {
            ElapsedText.Text = FrameScheduler.FormatElapsed(elapsed.Ticks);
            RecDot.Opacity = _recorder.IsPaused ? 0.3 : 1.0;
        });
        SystemAudioButton.Visibility = options.CaptureSystemAudio ? Visibility.Visible : Visibility.Collapsed;
        MicButton.Visibility = options.CaptureMic ? Visibility.Visible : Visibility.Collapsed;
        FileText.Text = options.OutputPath;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => RecDot.Opacity = _recorder.IsPaused ? 0.3 : (RecDot.Opacity > 0.6 ? 0.45 : 1.0);
        _timer.Start();
        RecordingTask = StartAsync();
    }

    private async Task<string> StartAsync()
    {
        try
        {
            OutputPath = await _recorder.RecordAsync(_options, _cts.Token).ConfigureAwait(false);
            AudioWarning = _recorder.AudioWarning;
        }
        catch (OperationCanceledException) { /* user stopped */ }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            AppLog.Error("MP4 recording failed", ex);
        }
        finally
        {
            _timer.Stop();
            try { _ = Dispatcher.BeginInvoke(new Action(Close)); } catch { }
        }
        return OutputPath ?? "";
    }

    private void Pause_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder.IsPaused)
        {
            _recorder.Resume();
            PauseButton.Content = Localizer.Instance.Get("Video_Pause");
        }
        else
        {
            _recorder.Pause();
            PauseButton.Content = Localizer.Instance.Get("Video_Resume");
        }
    }

    private void SystemAudio_Click(object sender, RoutedEventArgs e)
    {
        _recorder.SystemAudioMuted = !_recorder.SystemAudioMuted;
        SystemAudioButton.Opacity = _recorder.SystemAudioMuted ? 0.45 : 1.0;
    }

    private void Mic_Click(object sender, RoutedEventArgs e)
    {
        _recorder.MicMuted = !_recorder.MicMuted;
        MicButton.Opacity = _recorder.MicMuted ? 0.45 : 1.0;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        _stopRequested = true;
        _cts.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        _stopRequested = true;
        _cts.Cancel();
        _timer.Stop();
        _recorder.Dispose();
        base.OnClosed(e);
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
}

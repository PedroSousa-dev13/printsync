using System.IO;
using System.Media;

namespace PrintSync.Services;

/// <summary>
/// Plays the optional capture/notification sound asynchronously without blocking the UI.
/// "default"/"" uses a soft system sound; a valid existing .wav path is played via a retained SoundPlayer.
/// </summary>
public static class NotificationSoundHelper
{
    private static readonly object Sync = new();
    private static SoundPlayer? _activePlayer;

    public static void PlayCameraSound(AppSettings settings)
    {
        if (!settings.PlayCameraSound) return;
        Play(settings.NotificationSoundPath);
    }

    public static void Play(string? soundPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(soundPath) &&
                !soundPath.Trim().Equals("default", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(soundPath.Trim()))
            {
                lock (Sync)
                {
                    try { _activePlayer?.Dispose(); } catch { }
                    _activePlayer = new SoundPlayer(soundPath.Trim());
                    _activePlayer.LoadAsync();
                    _activePlayer.Play();
                }
                return;
            }

            SystemSounds.Asterisk.Play();
        }
        catch (Exception ex)
        {
            Logging.AppLog.Warn("Failed to play notification sound: " + ex.Message);
        }
    }
}

using System.Windows;
using PrintSync.Services.Logging;
using PrintSync.Views;

namespace PrintSync.Services.Export;

public static class QualityPromptHelper
{
    /// <summary>
    /// Returns options for an interactive save (or null if the user cancelled the quality prompt).
    /// Automatic/background destinations never prompt and always receive configured options.
    /// </summary>
    public static ImageEncodeOptions? ApplyInteractiveQuality(AppSettings settings, ExportFormat format, Window? owner)
    {
        var options = ImageEncodeOptions.FromSettings(settings);
        if (!settings.PromptQualityOnSave || (format != ExportFormat.Jpeg && format != ExportFormat.Webp)) return options;

        int current = format == ExportFormat.Jpeg ? options.JpegQuality : options.WebpQuality;
        var dialog = new QualityWindow(current);
        Window? effectiveOwner = owner is { IsVisible: true } ? owner : Application.Current?.MainWindow;
        if (effectiveOwner is { IsVisible: true }) dialog.Owner = effectiveOwner;
        if (dialog.ShowDialog() != true) return null;

        if (format == ExportFormat.Jpeg) settings.JpegQuality = dialog.Quality;
        else settings.WebpQuality = dialog.Quality;
        if (dialog.DontAskAgain) settings.PromptQualityOnSave = false;
        try { settings.Save(); }
        catch (Exception ex) { AppLog.Warn("Failed to persist quality settings: " + ex.Message); }

        return options.WithQuality(format, dialog.Quality);
    }
}

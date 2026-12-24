using System.Globalization;
using System.Text;

namespace PrintSync.Services;

/// <summary>
/// Accent-insensitive search over capture library records. Matches OCR text, window title,
/// capture mode, file name and formatted timestamps — not just OCR text.
/// </summary>
public static class LibraryFilter
{
    public static List<CaptureRecord> Apply(IEnumerable<CaptureRecord> records, string? query)
    {
        string trimmed = query?.Trim() ?? "";
        if (trimmed.Length == 0) return records.ToList();

        string foldedQuery = FoldAccents(trimmed);
        return records.Where(r => Matches(r, foldedQuery)).ToList();
    }

    /// <summary>Matches a single record against an already accent-folded query.</summary>
    public static bool Matches(
        string? ocrText,
        string? title,
        string? mode,
        string? filePath,
        DateTimeOffset timestamp,
        string foldedQuery,
        string? qrText = null)
    {
        if (string.IsNullOrEmpty(foldedQuery)) return true;

        return ContainsFolded(ocrText, foldedQuery)
            || ContainsFolded(qrText, foldedQuery)
            || ContainsFolded(title, foldedQuery)
            || ContainsFolded(mode, foldedQuery)
            || ContainsFolded(System.IO.Path.GetFileName(filePath ?? ""), foldedQuery)
            || ContainsFolded(timestamp.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), foldedQuery)
            || ContainsFolded(timestamp.ToLocalTime().ToString("dd/MM/yyyy", CultureInfo.InvariantCulture), foldedQuery)
            || ContainsFolded(timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), foldedQuery)
            || ContainsFolded(timestamp.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture), foldedQuery);
    }

    public static bool Matches(CaptureRecord record, string foldedQuery) =>
        Matches(record.OcrText, record.Title, record.Mode, record.FilePath, record.Timestamp, foldedQuery, record.QrText);

    private static bool ContainsFolded(string? value, string foldedQuery) =>
        !string.IsNullOrEmpty(value) &&
        FoldAccents(value).Contains(foldedQuery, StringComparison.OrdinalIgnoreCase);

    public static string FoldAccents(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (char c in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }
}

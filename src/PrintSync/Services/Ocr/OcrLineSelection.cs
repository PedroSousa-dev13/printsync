namespace PrintSync.Services.Ocr;

/// <summary>Keep selection by line identity, and copy in reading order even for disjoint clicks.</summary>
internal sealed class OcrLineSelection(IReadOnlyList<OcrLine> lines)
{
    private readonly HashSet<OcrLine> _selected = new(ReferenceEqualityComparer.Instance);

    public int Count => _selected.Count;
    public bool Contains(OcrLine line) => _selected.Contains(line);
    public string Text => string.Join(Environment.NewLine, lines.Where(Contains).Select(line => line.Text));

    public void Click(OcrLine? line, bool control)
    {
        if (!control) _selected.Clear();
        if (line is null) return;
        if (!_selected.Add(line)) _selected.Remove(line);
    }

    public void Select(IEnumerable<OcrLine> selection, bool additive)
    {
        if (!additive) _selected.Clear();
        _selected.UnionWith(selection);
    }
}

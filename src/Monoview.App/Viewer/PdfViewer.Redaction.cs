using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Monoview.Engine;
using Windows.Foundation;
using PageRotation = Monoview.Engine.Rotation;

namespace Monoview.App.Viewer;

/// <summary>
/// Areas marked for redaction. They live here only, never in the document, so no save writes them. The window turns
/// them into a redacted copy.
/// </summary>
public sealed partial class PdfViewer
{
    private readonly List<RedactionMark> _redactions = new();

    public IReadOnlyList<RedactionMark> RedactionMarks => _redactions;

    public event EventHandler? RedactionMarksChanged;

    /// <summary>Mark for redaction in the selection's menu: the window marks it and shows the markup bar.</summary>
    public event EventHandler? RedactSelectionRequested;

    public void SetRedactionMarks(IEnumerable<RedactionMark> marks)
    {
        var next = marks.ToList(); // may be built from our own list
        if (next.Count == 0 && _redactions.Count == 0) return;
        _redactions.Clear();
        _redactions.AddRange(next);
        RefreshAllOverlays();
        RedactionMarksChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Marks the selected text. False when none of it could be marked, so the caller can say so.</summary>
    public async Task<bool> MarkSelectionForRedactionAsync()
    {
        if (!HasSelection) return false;
        var (start, end) = OrderedSelection();
        var marks = new List<RedactionMark>();
        for (int page = start.Page; page <= end.Page; page++)
        {
            var text = await GetTextAsync(page);
            if (text is null) return false; // all or nothing: a page left out would stay readable
            int from = page == start.Page ? start.Caret : 0;
            int to = page == end.Page ? end.Caret : text.Length;
            marks.AddRange(text.GetRedactionRects(from, to - from, _doc.PageSizes[page]).Select(r => new RedactionMark(page, r)));
        }
        if (marks.Count == 0) return false;
        ClearSelection();
        SetRedactionMarks(_redactions.Concat(marks));
        return true;
    }

    /// <summary>The Redact tool let go: a drag marks the area, a click on a mark takes it off.</summary>
    private void MarkOrUnmark(int page, NormRect shown)
    {
        double width = shown.Width * _w[page], height = shown.Height * _h[page];
        if (width >= 3 && height >= 3)
        {
            SetRedactionMarks(_redactions.Append(new RedactionMark(page, FromShown(shown))));
            return;
        }
        if (width >= 3 || height >= 3) return; // a flat drag marks nothing
        var (x, y) = Unrotate((shown.Left, shown.Top));
        int hit = _redactions.FindLastIndex(m => m.PageIndex == page && m.Area.Contains(x, y));
        if (hit >= 0) SetRedactionMarks(_redactions.Where((_, i) => i != hit));
    }

    private void DrawRedactionMarks(PageView view)
    {
        double w = _w[view.Index], h = _h[view.Index];
        foreach (var mark in _redactions.Where(m => m.PageIndex == view.Index))
        {
            var shown = PageRotation.ToView(mark.Area, _rotation);
            var box = RedactionBox();
            box.Width = Math.Max(1, shown.Width * w);
            box.Height = Math.Max(1, shown.Height * h);
            Canvas.SetLeft(box, shown.Left * w);
            Canvas.SetTop(box, shown.Top * h);
            view.Overlay.Children.Add(box);
        }
    }

    /// <summary>See-through, so you can check what a mark covers; the copy gets solid black.</summary>
    private static Rectangle RedactionBox() => new()
    {
        Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(120, 0, 0, 0)),
        Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 196, 43, 28)),
        StrokeThickness = 1.5,
    };
}

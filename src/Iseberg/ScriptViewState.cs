using Avalonia.Controls.Primitives;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;

namespace Iseberg;

/// <summary>In-memory view of an unchanged script, independent of the workbench's shared editor.</summary>
internal sealed record ScriptViewState(int TopLine, double ClippedHeight, double HorizontalOffset,
    (TextViewPosition Start, TextViewPosition End, bool Rectangular)? Selection,
    (int Start, int End)[] Collapsed)
{
    public static ScriptViewState Capture(TextArea area, FoldingManager? folding)
    {
        var view = area.TextView;
        var line = view.GetDocumentLineByVisualTop(view.VerticalOffset).LineNumber;
        var selection = area.Selection;
        var rectangular = selection is RectangleSelection;
        return new(line, view.VerticalOffset - view.GetVisualTopByDocumentLine(line), view.HorizontalOffset,
            selection.IsEmpty && !rectangular ? null : (selection.StartPosition, selection.EndPosition, rectangular),
            (folding?.AllFoldings ?? []).Where(f => f.IsFolded).Select(f => (f.StartOffset, f.EndOffset)).ToArray());
    }

    public void Restore(TextArea area, FoldingManager? folding)
    {
        if (folding is not null)
            foreach (var (start, end) in Collapsed)
                folding.CreateFolding(start, end).IsFolded = true;

        if (Selection is { } selection)
            area.Selection = selection.Rectangular
                ? new RectangleSelection(area, selection.Start, selection.End)
                : area.Selection.StartSelectionOrSetEndpoint(selection.Start, selection.End);

        // Switching documents discards measured wrap heights. Anchor to the same document line
        // and set the text view directly before the ScrollViewer measures its new extent.
        var view = area.TextView;
        var clipped = ClippedHeight;
        if (clipped >= view.DefaultLineHeight)
        {
            var line = view.GetOrConstructVisualLine(area.Document.GetLineByNumber(TopLine));
            if (clipped >= line.Height) clipped = 0; // Wrapping or zoom changed in another tab.
        }
        ((IScrollable)view).Offset = new(HorizontalOffset, view.GetVisualTopByDocumentLine(TopLine) + clipped);
    }
}

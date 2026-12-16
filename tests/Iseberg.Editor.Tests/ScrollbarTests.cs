using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using AvaloniaEdit.Document;
using Xunit;

namespace Iseberg.Editor.Tests;

public sealed class ScrollbarTests
{
    [AvaloniaFact]
    public void LongScriptHasFullSizeDraggableThumbsWithoutHover()
    {
        var script = new string('x', 3000) + new string('\n', 5000);
        using var control = new PowerShellEditorControl(new TextDocument(script));
        var window = new Window { Content = control, Width = 640, Height = 400 };
        window.Show();
        try
        {
            window.UpdateLayout();
            var viewer = Assert.Single(control.TextEditor.GetVisualDescendants().OfType<ScrollViewer>());
            var bars = viewer.GetVisualDescendants().OfType<ScrollBar>().ToArray();
            foreach (var orientation in new[] { Orientation.Horizontal, Orientation.Vertical })
            {
                var bar = Assert.Single(bars, candidate => candidate.Orientation == orientation);
                Assert.True(bar.IsExpanded);
                var thumb = Assert.Single(bar.GetVisualDescendants().OfType<Thumb>());
                Assert.True(thumb.IsEffectivelyVisible);
                var vertical = orientation == Orientation.Vertical;
                Assert.True((vertical ? thumb.Bounds.Width : thumb.Bounds.Height) >= 16);
                Assert.True((vertical ? thumb.Bounds.Height : thumb.Bounds.Width) >= 32);

                var from = thumb.TranslatePoint(new Point(thumb.Bounds.Width / 2, thumb.Bounds.Height / 2), window)!.Value;
                var to = from + (vertical ? new Vector(0, 24) : new Vector(24, 0));
                window.MouseMove(from);
                window.MouseDown(from, MouseButton.Left);
                window.MouseMove(to);
                window.MouseUp(to, MouseButton.Left);
                window.UpdateLayout();
                Assert.True((vertical ? viewer.Offset.Y : viewer.Offset.X) > 0);
            }
        }
        finally { window.Close(); }
    }
}

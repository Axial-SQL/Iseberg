using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Search;
using Iseberg.Core;
using Xunit;

namespace Iseberg.Tests;

public sealed class EditorNavigationTests
{
    private const string Script = """
        function Invoke-Deploy {
            function Write-Step {
                'phase one'
            }
        }
        function Stop-ServiceSafe {
            'phase two'
        }
        """;

    private static async Task ShowScriptAsync(MainWindow window, SessionModel session, string script = Script)
    {
        session.Files.Add(new ScriptTab(new ScriptFile("deploy.ps1") { Text = script }));
        session.SelectedFile = session.Files[0];
        window.Workbench.Sessions.Add(session);
        window.Workbench.SelectedSession = session;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var view = window.Editor.ScriptEditorView;
        await view.AnalyzeAsync();
    }

    [AvaloniaFact]
    public async Task FindAcceptsTypingAndNavigatesFoldedMatchesWithoutEditingTheScript()
    {
        var window = new MainWindow([], initializeOnOpen: false);
        var session = new SessionModel("PowerShell 1");
        try
        {
            await ShowScriptAsync(window, session);
            var view = window.Editor.ScriptEditorView;
            var editor = view.TextEditor;
            var manager = Assert.IsAssignableFrom<FoldingManager>(editor.TextArea.TextView.GetService(typeof(FoldingManager)));
            var toolbar = window.FindControl<Border>("WorkbenchToolbar")!;
            var buttons = toolbar.GetLogicalDescendants().OfType<Button>();
            var fold = buttons.Single(button => button.Tag as string == "Fold");
            view.FocusEditor();
            fold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(manager.AllFoldings, section => Assert.True(section.IsFolded));

            void Press(PhysicalKey key, RawInputModifiers modifiers = RawInputModifiers.None)
            {
                window.KeyPressQwerty(key, modifiers);
                Dispatcher.UIThread.RunJobs();
            }

            Press(PhysicalKey.F, RawInputModifiers.Control);
            var panel = Assert.Single(editor.GetVisualDescendants().OfType<SearchPanel>());
            Assert.Same(editor.SearchPanel, panel);
            Assert.True(panel.IsKeyboardFocusWithin);
            window.KeyTextInput("phase ");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("phase ", editor.SelectedText);
            var count = panel.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_MessageContent");
            Assert.StartsWith("1", count.Text);
            Assert.Equal(Script.IndexOf("phase one", StringComparison.Ordinal), editor.SelectionStart);
            Assert.False(manager.AllFoldings.First().IsFolded);
            Assert.True(manager.AllFoldings.Last().IsFolded);
            Press(PhysicalKey.Enter);
            Assert.Equal(Script.IndexOf("phase two", StringComparison.Ordinal), editor.SelectionStart);
            Assert.False(manager.AllFoldings.Last().IsFolded);
            Assert.StartsWith("2", count.Text);
            Press(PhysicalKey.Enter, RawInputModifiers.Shift);
            Assert.Equal(Script.IndexOf("phase one", StringComparison.Ordinal), editor.SelectionStart);
            Press(PhysicalKey.Escape);
            Assert.True(panel.IsClosed);
            Assert.True(editor.TextArea.IsFocused);
            view.IsReadOnly = true;
            editor.Select(Script.IndexOf("ServiceSafe", StringComparison.Ordinal), "ServiceSafe".Length);
            buttons.Single(button => button.Tag as string == "Find").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ServiceSafe", panel.SearchPattern);
            Press(PhysicalKey.F, RawInputModifiers.Control);
            Assert.Same(panel, Assert.Single(editor.GetVisualDescendants().OfType<SearchPanel>()));
            window.KeyTextInput("missing text");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("missing text", panel.SearchPattern);
            Assert.Equal(0, editor.SelectionLength);
            Press(PhysicalKey.Escape);
            Assert.Equal(Script, editor.Text);
        }
        finally
        {
            await session.Engine.DisposeAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FunctionPickerFiltersAndRevealsNestedDefinitionsAndExpandAllHandlesMixedFolds()
    {
        var window = new MainWindow([], initializeOnOpen: false);
        var session = new SessionModel("PowerShell 1");
        try
        {
            await ShowScriptAsync(window, session);
            var view = window.Editor.ScriptEditorView;
            var editor = view.TextEditor;
            var manager = Assert.IsAssignableFrom<FoldingManager>(editor.TextArea.TextView.GetService(typeof(FoldingManager)));
            var button = window.FindControl<Button>("FunctionButton")!;
            var expand = window.FindControl<Button>("ExpandAllButton")!;
            Assert.True(button.IsEnabled);
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            var content = Assert.IsAssignableFrom<Control>(flyout.Content);
            var filter = content.GetLogicalDescendants().OfType<TextBox>().Single();
            var list = content.GetLogicalDescendants().OfType<ListBox>().Single();

            window.FindControl<Button>("FoldButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(manager.AllFoldings, section => Assert.True(section.IsFolded));
            var open = button.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(open, MouseButton.Left);
            window.MouseUp(open, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(filter.IsFocused);
            Assert.Equal(3, list.ItemCount);
            var popup = TopLevel.GetTopLevel(filter)!;
            popup.KeyTextInput("rItE-");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Write-Step", Assert.IsType<ScriptFunction>(Assert.Single(list.Items)).Name);
            popup.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Equal(Script.IndexOf("function Write-Step", StringComparison.Ordinal), editor.CaretOffset);
            Assert.True(editor.TextArea.IsFocused);
            Assert.Equal(new[] { false, false, true }, manager.AllFoldings.Select(f => f.IsFolded));
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(manager.AllFoldings, section => Assert.False(section.IsFolded));
            expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.All(manager.AllFoldings, section => Assert.False(section.IsFolded));
            Assert.Equal(Script, editor.Text);

            window.KeyPressQwerty(PhysicalKey.O, RawInputModifiers.Control | RawInputModifiers.Shift);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(3, list.ItemCount);
            popup = TopLevel.GetTopLevel(filter)!;
            popup.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
            Assert.Equal(1, list.SelectedIndex);
            var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(2));
            var click = row.TranslatePoint(new Point(12, row.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(click, MouseButton.Left);
            popup.MouseUp(click, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            Assert.Equal(Script.IndexOf("function Stop-ServiceSafe", StringComparison.Ordinal), editor.CaretOffset);

            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            session.Files.Add(new ScriptTab(new ScriptFile("empty.ps1") { Text = "# function Example {}" }));
            session.SelectedFile = session.Files[1];
            await view.AnalyzeAsync();
            Assert.False(flyout.IsOpen);
            Assert.False(button.IsEnabled);
            Assert.False(expand.IsEnabled);
            view.Document.Text = "function Get-NewValue {}";
            await view.AnalyzeAsync();
            Assert.True(button.IsEnabled);
            Assert.False(expand.IsEnabled);
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Get-NewValue", Assert.IsType<ScriptFunction>(Assert.Single(list.Items)).Name);
        }
        finally
        {
            await session.Engine.DisposeAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FunctionPickerSortsByNameOrLineAndNavigatesFilteredDuplicates()
    {
        const string script = """
            function Move-Item {}
            function get-Item {}
            function Stop-Job {}
            function Get-Item {}
            """;
        var window = new MainWindow([], initializeOnOpen: false);
        var session = new SessionModel("PowerShell 1");
        try
        {
            await ShowScriptAsync(window, session, script);
            var button = window.FindControl<Button>("FunctionButton")!;
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            var content = Assert.IsAssignableFrom<Control>(flyout.Content);
            var list = content.GetLogicalDescendants().OfType<ListBox>().Single();
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();

            void ClickHeader(string name)
            {
                var header = content.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == name);
                var target = TopLevel.GetTopLevel(header)!;
                var point = header.TranslatePoint(new Point(header.Bounds.Width / 2, header.Bounds.Height / 2), target)!.Value;
                target.MouseDown(point, MouseButton.Left);
                target.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            void AssertLines(params int[] lines) =>
                Assert.Equal(lines, list.Items.Cast<ScriptFunction>().Select(f => f.Line));

            AssertLines(1, 2, 3, 4);
            ClickHeader("FunctionNameHeader");
            AssertLines(2, 4, 1, 3);
            ClickHeader("FunctionNameHeader");
            AssertLines(3, 1, 2, 4);
            ClickHeader("FunctionLineHeader");
            AssertLines(1, 2, 3, 4);
            ClickHeader("FunctionLineHeader");
            AssertLines(4, 3, 2, 1);

            flyout.Hide();
            Dispatcher.UIThread.RunJobs();
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();
            AssertLines(4, 3, 2, 1);
            var popup = TopLevel.GetTopLevel(list)!;
            popup.KeyTextInput("iTeM");
            Dispatcher.UIThread.RunJobs();
            AssertLines(4, 2, 1);
            popup.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.False(flyout.IsOpen);
            var editor = window.Editor.ScriptEditorView.TextEditor;
            Assert.Equal(script.IndexOf("function Get-Item", StringComparison.Ordinal), editor.CaretOffset);
        }
        finally
        {
            await session.Engine.DisposeAsync();
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task FunctionPickerReservesADraggableScrollbarOnlyWhenNeeded()
    {
        var window = new MainWindow([], initializeOnOpen: false);
        var session = new SessionModel("PowerShell 1");
        try
        {
            var script = string.Join('\n', Enumerable.Range(1, 120).Select(i => $"function Get-Item{i} {{}}"));
            await ShowScriptAsync(window, session, script);
            var button = window.FindControl<Button>("FunctionButton")!;
            var flyout = Assert.IsType<Flyout>(button.Flyout);
            flyout.ShowAt(button);
            Dispatcher.UIThread.RunJobs();

            var content = Assert.IsAssignableFrom<Control>(flyout.Content);
            var list = content.GetLogicalDescendants().OfType<ListBox>().Single();
            var viewer = list.GetVisualDescendants().OfType<ScrollViewer>().Single();
            var bar = viewer.GetVisualDescendants().OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
            var thumb = bar.GetVisualDescendants().OfType<Thumb>().Single();
            Assert.False(viewer.AllowAutoHide);
            Assert.True(bar.Bounds.Width >= 18);
            Assert.True(thumb.Bounds.Width >= 16 && thumb.Bounds.Height >= 32);

            var popup = TopLevel.GetTopLevel(list)!;
            var edge = thumb.TranslatePoint(new Point(thumb.Bounds.Width - 2, thumb.Bounds.Height / 2), popup)!.Value;
            popup.MouseDown(edge, MouseButton.Left);
            popup.MouseMove(edge + new Point(0, 80));
            popup.MouseUp(edge + new Point(0, 80), MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewer.Offset.Y > 0);
            Assert.True(flyout.IsOpen);

            content.GetLogicalDescendants().OfType<TextBox>().Single().Text = "Item120";
            Dispatcher.UIThread.RunJobs();
            Assert.Single(list.Items);
            Assert.False(bar.IsVisible);
        }
        finally
        {
            await session.Engine.DisposeAsync();
            window.Close();
        }
    }
}

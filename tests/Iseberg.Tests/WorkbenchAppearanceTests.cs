using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Iseberg.Core;
using Xunit;

namespace Iseberg.Tests;

[Collection(PowerShellPolicyCollection.Name)]
public sealed class WorkbenchAppearanceTests
{
    [AvaloniaFact]
    public void SystemAppearanceTracksTheHostAndLeavesSavedPalettesAlone()
    {
        var application = Application.Current!;
        var original = application.RequestedThemeVariant;
        var preferences = new UserSettings();
        preferences.Theme.Colors["Script.Background"] = "#112233";
        var window = new MainWindow([], initializeOnOpen: false);
        var custom = new MainWindow([], initializeOnOpen: false, preferences: preferences);
        try
        {
            window.Show();
            custom.Show();
            application.RequestedThemeVariant = ThemeVariant.Light;
            DesktopTheme.Refresh(false);
            var light = DesktopTheme.Brush("ControlBrush");
            var editor = window.FindEditor("ScriptEditor")!;
            Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(editor.Background).Color);
            application.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();
            Assert.True(DesktopTheme.IsDark);
            Assert.NotEqual(((ISolidColorBrush)light).Color, ((ISolidColorBrush)DesktopTheme.Brush("ControlBrush")).Color);
            Assert.Equal(Color.Parse("#151C28"), Assert.IsAssignableFrom<ISolidColorBrush>(editor.Background).Color);
            Assert.Equal(Color.Parse("#112233"), Assert.IsAssignableFrom<ISolidColorBrush>(custom.FindEditor("ScriptEditor")!.Background).Color);
            DesktopTheme.Refresh(true);
            Assert.False(DesktopTheme.IsDark);
            Assert.Equal(DesktopTheme.Brush("WindowBrush"), editor.Background);
            DesktopTheme.Refresh(false);
            Assert.Equal(Color.Parse("#151C28"), Assert.IsAssignableFrom<ISolidColorBrush>(editor.Background).Color);
            Assert.Equal(ThemeVariant.Dark, application.RequestedThemeVariant);
        }
        finally
        {
            custom.Close();
            window.Close();
            application.RequestedThemeVariant = original;
            DesktopTheme.Refresh();
        }
    }

    [AvaloniaFact]
    public async Task ToolbarAtMinimumWidthTracksHostCapabilitiesAndExecution()
    {
        await using var workbench = new WorkbenchControl(new() { EnableCommandsPane = false, EnableDebuggerPane = false });
        var window = new Window { Width = 760, Height = 500, Content = workbench };
        try
        {
            window.Show();
            await workbench.InitializeAsync();
            window.UpdateLayout();
            var toolbar = workbench.FindControl<Border>("WorkbenchToolbar")!;
            var buttons = toolbar.GetLogicalDescendants().OfType<Button>().ToDictionary(button => (string)button.Tag!);
            Assert.False(buttons["Commands"].IsVisible);
            Assert.False(buttons["DebuggerPanes"].IsVisible);
            Assert.Contains("active", buttons["Top"].Classes);
            Assert.True(buttons["Run"].IsEnabled);
            Assert.False(buttons["Stop"].IsEnabled);
            foreach (var button in buttons.Values.Where(button => button.IsVisible))
            {
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)));
                Assert.NotNull(ToolTip.GetTip(button));
                var origin = button.TranslatePoint(default, toolbar)!.Value;
                Assert.InRange(origin.X + button.Bounds.Width, 1, toolbar.Bounds.Width);
                Assert.InRange(origin.Y + button.Bounds.Height, 1, toolbar.Bounds.Height);
            }
            buttons["Right"].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("active", buttons["Right"].Classes);
            Assert.DoesNotContain("active", buttons["Top"].Classes);
            workbench.ScriptEditorView.Document.Text = "1 + 2";
            Dispatcher.UIThread.RunJobs();
            Assert.True(buttons["Undo"].IsEnabled);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task SyntaxErrorButtonNavigatesAndDisappearsAfterACorrection()
    {
        await using var control = new WorkbenchControl(new() { EnableCommandsPane = false });
        var window = new Window { Content = control };
        try
        {
            window.Show();
            await control.InitializeAsync();
            var editor = control.ScriptEditorView;
            var button = control.FindControl<Button>("DiagnosticButton")!;
            editor.Document.Text = "Get-Process\nif (";
            editor.CaretOffset = 0;
            var result = await editor.AnalyzeAsync();
            Assert.True(button.IsVisible);
            Assert.Contains(UiText.Get("NextDiagnostic"), AutomationProperties.GetName(button));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(editor.CaretOffset > 0);
            Assert.Contains(result.Diagnostics, issue => issue.Span.Start == editor.CaretOffset);
            editor.Document.Text = "Get-Process";
            await editor.AnalyzeAsync();
            Assert.False(button.IsVisible);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task FileMenuListsRecentPathsAboveExitAndReopensTheSelectedScript()
    {
        var first = Path.GetFullPath(Path.Combine("scripts", "report_daily.ps1"));
        var second = Path.GetFullPath(Path.Combine(new string('a', 150), new string('b', 150), "report_daily.ps1"));
        var preferences = new UserSettings { RecentFileCount = 2, RecentFiles = [first, second, "older.ps1"] };
        await using var control = new WorkbenchControl(new() { CreateInitialSession = false, Preferences = preferences });
        var window = new Window { Content = control, Width = 1180, Height = 780 };
        window.Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        try
        {
            window.Show();
            await control.InitializeAsync();
            var session = new SessionModel("PowerShell 1");
            var script = new ScriptTab(ScriptFile.FromBytes(second, []));
            session.Files.Add(script);
            control.Workbench.Sessions.Add(session);
            control.Workbench.SelectedSession = session;

            void Click(Control target)
            {
                var point = target.TranslatePoint(new Point(5, 5), window)!.Value;
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }

            var file = control.FindControl<MenuItem>("FileMenu")!;
            window.UpdateLayout();
            Click(file);
            Assert.True(file.IsSubMenuOpen);
            var items = file.Items;
            Assert.Equal("CloseSession", Assert.IsType<MenuItem>(items[^6]).Tag);
            Assert.True(Assert.IsType<Separator>(items[^5]).IsVisible);
            Assert.Equal(first, Assert.IsType<TextBlock>(Assert.IsType<MenuItem>(items[^4]).Header).Text);
            var recent = Assert.IsType<MenuItem>(items[^3]);
            var label = Assert.IsType<TextBlock>(recent.Header);
            Assert.Equal(second, label.Text);
            Assert.Equal(TextTrimming.PrefixCharacterEllipsis, label.TextTrimming);
            Assert.True(label.Bounds.Width > 500, $"Recent path bounds: {label.Bounds}");
            Assert.Equal(second, ToolTip.GetTip(recent));
            Assert.Equal(second, AutomationProperties.GetName(recent));
            Assert.True(Assert.IsType<Separator>(items[^2]).IsVisible);
            Assert.Equal("Exit", Assert.IsType<MenuItem>(items[^1]).Tag);

            var count = items.Count;
            Click(label);
            Assert.False(file.IsSubMenuOpen);
            Assert.Same(script, session.SelectedFile);
            Assert.Single(session.Files);
            Assert.Equal(count, items.Count);
            Assert.Equal(second, ToolTip.GetTip(Assert.IsType<MenuItem>(items[^4])));
            Assert.Equal(first, ToolTip.GetTip(Assert.IsType<MenuItem>(items[^3])));
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task DisabledRecentFilesLeaveOnlyOneSeparatorAboveExit()
    {
        var preferences = new UserSettings { RecentFileCount = 0, RecentFiles = ["hidden.ps1"] };
        await using var control = new WorkbenchControl(new() { CreateInitialSession = false, Preferences = preferences });
        var window = new Window { Content = control };
        try
        {
            window.Show();
            await control.InitializeAsync();
            var file = control.FindControl<MenuItem>("FileMenu")!;
            var visible = file.Items.OfType<Control>().Where(item => item.IsVisible).ToArray();
            Assert.Equal("CloseSession", visible[^3].Tag);
            Assert.IsType<Separator>(visible[^2]);
            Assert.Equal("Exit", visible[^1].Tag);
            Assert.DoesNotContain(file.Items.OfType<MenuItem>(), item => item.Tag is null);
        }
        finally { window.Close(); }
    }

    [Fact]
    public void FileTooltipDisambiguatesSameNamePaths()
    {
        var file = ScriptFile.FromBytes(Path.Combine(Path.GetTempPath(), "folder", "example.ps1"), []);
        Assert.Equal("example.ps1", file.Title);
        Assert.Equal(file.Path, file.ToolTip);
    }
}

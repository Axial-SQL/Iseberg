using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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

    [Fact]
    public void FileTooltipDisambiguatesSameNamePaths()
    {
        var file = ScriptFile.FromBytes(Path.Combine(Path.GetTempPath(), "folder", "example.ps1"), []);
        Assert.Equal("example.ps1", file.Title);
        Assert.Equal(file.Path, file.ToolTip);
    }
}

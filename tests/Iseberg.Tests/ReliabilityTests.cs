using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Iseberg.Core;
using Xunit;

namespace Iseberg.Tests;

[Collection(PowerShellPolicyCollection.Name)]
public sealed class ReliabilityTests
{
    [Fact]
    public async Task CorruptMisplacedAndUnsupportedRecordsLeaveOtherDraftsRecoverable()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-recovery-");
        try
        {
            var recovery = new ScriptRecovery(directory.FullName);
            var draft = new RecoveredScript(Guid.NewGuid(), "draft.ps1", null, "unsaved");
            string FileName(Guid id) => Path.Combine(directory.FullName, id.ToString("N") + ".json");
            await File.WriteAllTextAsync(FileName(draft.Id), JsonSerializer.Serialize(draft));
            await File.WriteAllTextAsync(FileName(Guid.NewGuid()), JsonSerializer.Serialize(draft));
            await File.WriteAllTextAsync(FileName(Guid.NewGuid()), "{");
            var unsupported = draft with { Id = Guid.NewGuid(), Encoding = new(-1, true) };
            await File.WriteAllTextAsync(FileName(unsupported.Id), JsonSerializer.Serialize(unsupported));
            var failures = new List<string>();
            var records = await recovery.ReadAsync((path, _) => failures.Add(path));
            Assert.Equal(draft, Assert.Single(records));
            Assert.Equal(3, failures.Count);
            Assert.DoesNotContain(FileName(draft.Id), failures);
            Assert.Equal(4, directory.GetFiles().Length);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void NullSessionNameIsARecoverableConfigurationError()
    {
        var saved = JsonSerializer.Deserialize<WorkbenchState>("""{"Sessions":[{"Name":null}]}""")!;
        Assert.Throws<InvalidDataException>(saved.Validate);
    }

    [Fact]
    public async Task SimultaneousWritersCannotBothSpendTheSameVersion()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-save-");
        var path = Path.Combine(directory.FullName, "shared.ps1");
        try
        {
            await File.WriteAllTextAsync(path, "original");
            var writers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => ScriptFile.OpenAsync(path)));
            var results = await Task.WhenAll(writers.Select(async (file, index) =>
            {
                file.Text = $"revision {index}";
                try { await file.SaveAsync(path); return true; }
                catch (FileConflictException) { return false; }
            }));
            Assert.Single(results, saved => saved);
            var winner = Assert.Single(writers, file => !file.IsDirty);
            Assert.Equal(winner.Text, await File.ReadAllTextAsync(path));
            Assert.Single(directory.GetFiles());
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task SettingsAreFrozenBeforeWriteAndPrivateOnUnix()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-settings-");
        var path = Path.Combine(directory.FullName, "settings.json");
        try
        {
            var settings = new UserSettings { RecentFiles = ["first.ps1"] };
            var save = settings.SaveAsync(path);
            settings.RecentFiles.Clear();
            await save;
            Assert.Equal("first.ps1", Assert.Single((await UserSettings.LoadAsync(path)).RecentFiles));
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task StopAfterConcurrentDisposalIsHarmless()
    {
        var session = new PowerShellSession();
        await session.InitializeAsync();
        await Task.WhenAll(session.DisposeAsync().AsTask(), session.DisposeAsync().AsTask()).WaitAsync(TimeSpan.FromSeconds(10));
        await session.StopAsync();
        Assert.Equal(SessionState.Disposed, session.State);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => session.ExecuteAsync("1"));
    }

    [Fact]
    public async Task DisposalCancelsAnInFlightDiscoveryAndRejectsQueuedMetadataWork()
    {
        await using var session = new PowerShellSession();
        await session.InitializeAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Output += entry => { if (entry.Kind == OutputKind.Output && entry.Text.Contains("discovering")) started.TrySetResult(); };
        await session.ExecuteAsync("function global:Get-Command { Write-Host 'discovering'; Start-Sleep -Seconds 45 }");
        var discovery = session.GetCommandsAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var pending = session.GetCommandFormAsync("Get-Process");
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => pending);
        Assert.Equal(SessionState.Disposed, session.State);
    }

    [Fact]
    public async Task CommandFormPreservesTypographicApostrophesAsLiteralText()
    {
        await using var session = new PowerShellSession();
        await session.InitializeAsync();
        var form = new CommandForm(await session.GetCommandFormAsync("Write-Output"));
        var input = form.Value("InputObject");
        input.Included = true;
        input.Text = "today\u2019s summary";
        var result = form.Build();
        Assert.True(result.IsValid);
        var entries = new List<OutputEntry>();
        session.Output += entries.Add;
        await session.ExecuteAsync(result.Script);
        Assert.Contains(entries, e => e.Kind == OutputKind.Output && e.Text.Contains(input.Text));
    }

    [AvaloniaFact]
    public async Task OpenCoalescesDuplicatePathsAndSaveAsProtectsAnotherOpenDocument()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-open-");
        var path = Path.Combine(directory.FullName, "test.ps1");
        var control = new WorkbenchControl(new() { EnableCommandsPane = false });
        var host = new Window { Content = control };
        try
        {
            host.Show();
            await control.InitializeAsync();
            await File.WriteAllTextAsync(path, "42");
            await Task.WhenAll(control.OpenFileAsync(path), control.OpenFileAsync(path));
            var session = control.Workbench.SelectedSession!;
            Assert.Single(session.Files, tab => tab.File.Path == path);
            var other = control.CreateDocument("other");
            await Assert.ThrowsAsync<InvalidOperationException>(() => control.SaveDocumentAsync(other, path));
            Assert.True(other.File.IsDirty);
            Assert.Equal("42", await File.ReadAllTextAsync(path));
        }
        finally { await control.DisposeAsync(); host.Close(); directory.Delete(true); }
    }

    [AvaloniaFact]
    public async Task RunningANamedDocumentRejectsExternalChangesBeforeLaunchingThePipeline()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-run-");
        var path = Path.Combine(directory.FullName, "test.ps1");
        var control = new WorkbenchControl(new() { EnableCommandsPane = false });
        var host = new Window { Content = control };
        try
        {
            host.Show();
            await control.InitializeAsync();
            await File.WriteAllTextAsync(path, "1");
            await control.OpenFileAsync(path);
            await File.WriteAllTextAsync(path, "2");
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => control.RunDocumentAsync());
            Assert.Contains("changed", error.Message);
            Assert.Equal("1", control.ScriptEditorView.Document.Text);
            Assert.Equal(SessionState.Ready, control.Workbench.SelectedSession!.Engine.State);
        }
        finally { await control.DisposeAsync(); host.Close(); directory.Delete(true); }
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RunWithoutSavingMustStillMatchTheRequestedDocument(bool modify)
    {
        var control = new WorkbenchControl(new() { EnableCommandsPane = false, Preferences = new() { PromptToSaveBeforeRun = true } });
        var host = new Window { Content = control };
        try
        {
            host.Show();
            await control.InitializeAsync();
            var session = control.Workbench.SelectedSession!;
            var tab = control.CreateDocument("'original'");
            var run = control.RunDocumentAsync();
            var dialog = Assert.Single(host.OwnedWindows);
            if (modify) tab.Document.Text = "'replacement'";
            else control.CreateDocument("'different tab'");
            dialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Content as string == "Run without saving")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => run);
            Assert.Contains("changed", error.Message);
            Assert.Equal(SessionState.Ready, session.Engine.State);
            Assert.DoesNotContain("original", session.Console.Document.Text);
            Assert.DoesNotContain("replacement", session.Console.Document.Text);
        }
        finally { await control.DisposeAsync(); host.Close(); }
    }

    [AvaloniaFact]
    public async Task EditsDuringSaveRemainDirtyAndHaveARecoveryCopy()
    {
        var directory = Directory.CreateTempSubdirectory("iseberg-inflight-");
        var settings = Path.Combine(directory.FullName, "settings.json");
        var control = new WorkbenchControl(new() { EnablePersistence = true, SettingsPath = settings, EnableCommandsPane = false });
        var host = new Window { Content = control };
        try
        {
            host.Show();
            await control.InitializeAsync();
            var tab = control.CreateDocument("captured");
            var path = Path.Combine(directory.FullName, "test.ps1");
            tab.File.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(ScriptFile.SavedVersion)) tab.Document.Text = "newer";
            };
            Assert.True(await control.SaveDocumentAsync(tab, path));
            Assert.True(tab.File.IsDirty);
            Assert.Equal("captured", await File.ReadAllTextAsync(path));
            var record = Path.Combine(settings + ".recovery", tab.RecoveryId.ToString("N") + ".json");
            Assert.Equal("newer", JsonSerializer.Deserialize<RecoveredScript>(await File.ReadAllTextAsync(record))!.Text);
        }
        finally { await control.DisposeAsync(); host.Close(); directory.Delete(true); }
    }
}

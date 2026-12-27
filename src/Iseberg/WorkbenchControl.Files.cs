using Avalonia.Automation;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Text;
using Avalonia.Controls;
using Iseberg.Core;

namespace Iseberg;

public sealed partial class WorkbenchControl
{
    private readonly Dictionary<Guid, string?> notifiedFileVersions = [];
    private bool checkingExternalFiles;
    private readonly HashSet<ScriptTab> fileOperations = [];

    private async Task<bool> WithFileOperationAsync(ScriptTab tab, Func<Task<bool>> action)
    {
        if (!fileOperations.Add(tab))
            throw new InvalidOperationException("Wait for the current save or reload to finish.");
        try { return await action(); }
        finally { fileOperations.Remove(tab); }
    }

    private void VerifyOwnedFile(SessionModel owner, ScriptTab tab)
    {
        if (windowClosed || !Workbench.Sessions.Contains(owner) || !owner.Files.Contains(tab))
            throw new InvalidOperationException("The script was closed during the operation.");
    }

    private async Task UpdateRecoveryAfterSaveAsync(SessionModel owner, ScriptTab tab)
    {
        if (!hostingOptions.EnablePersistence) return;
        await autoSaveTask;
        VerifyOwnedFile(owner, tab);
        // A save acknowledges its original snapshot only. Preserve any newer edits.
        if (!tab.File.IsDirty) RemoveRecovery(tab.RecoveryId);
        else if (settings.AutoSaveMinutes > 0) await recovery.SaveAsync(tab.RecoveryId, tab.File, owner.Name);
    }

    private async Task VerifyRunTargetAsync(SessionModel session, ScriptTab tab, Guid runspaceId)
    {
        VerifyOwnedFile(session, tab);
        var file = tab.File;
        if (file.Path is null || file.IsDirty || !FileInCurrentRunspace(session, tab) || session.Engine.RunspaceId != runspaceId)
            throw new InvalidOperationException("The document or connection changed. Check the script before running again.");
        var expectedPath = file.Path;
        var expectedVersion = file.SavedVersion;
        var changed = file.IsRemote ? await session.Engine.HasRemoteFileChangesAsync(file) : await file.HasExternalChangesAsync();
        VerifyOwnedFile(session, tab);
        if (changed || file != tab.File || file.IsDirty || file.Path != expectedPath || file.SavedVersion != expectedVersion ||
            session.Engine.RunspaceId != runspaceId || fileOperations.Contains(tab))
            throw new InvalidOperationException("The script changed before execution. Reload or save it before running again.");
    }

    private async Task<ScriptFile?> ReadFileAsync(SessionModel owner, string path, bool remote, ScriptEncoding? encoding = null)
    {
        try
        {
            return remote ? await owner.Engine.OpenRemoteFileAsync(path, encoding) : await ScriptFile.OpenAsync(path, encoding);
        }
        catch (DecoderFallbackException) when (encoding is null)
        {
            var selection = await new EncodingWindow(new(65001, false), canReload: false, openingFile: true).ShowDialog<EncodingSelection?>(HostWindow);
            if (selection is null) return null;
            return remote ? await owner.Engine.OpenRemoteFileAsync(path, selection.Encoding) :
                await ScriptFile.OpenAsync(path, selection.Encoding);
        }
    }

    /// <summary>Reloads an owned document with optional encoding and dirty-edit confirmation. Returns false on cancellation.</summary>
    public async Task<bool> ReloadFileAsync(ScriptTab tab, ScriptEncoding? encoding = null, bool confirm = true)
    {
        VerifyAvailable();
        return await WithFileOperationAsync(tab, () => ReloadCoreAsync(tab, encoding, confirm));
    }

    private async Task<bool> ReloadCoreAsync(ScriptTab tab, ScriptEncoding? encoding, bool confirm)
    {
        var owner = DocumentOwner(tab);
        if (owner.Engine.State is SessionState.Running or SessionState.Debugging or SessionState.NestedPrompt)
            throw new InvalidOperationException("Stop execution before reloading a script.");
        if (tab.File.Path is not { } path) throw new InvalidOperationException("Save the script before reloading it.");
        if (tab.File.IsRemote && !FileInCurrentRunspace(owner, tab))
            throw new InvalidOperationException("Reopen the remote document in its owning connection.");
        if (confirm && tab.File.IsDirty &&
            await Dialogs.ChooseAsync(HostWindow, UiText.Get("ReloadFile"), string.Format(UiText.Get("ReloadConfirm"), tab.File.Name),
                UiText.Get("ReloadFile"), UiText.Get("Cancel")) != UiText.Get("ReloadFile"))
            return false;
        var text = tab.Document.Text;
        var previousEncoding = tab.File.EncodingChoice;
        var replacement = await ReadFileAsync(owner, path, tab.File.IsRemote, encoding ?? tab.File.EncodingChoice);
        if (replacement is null) return false;
        VerifyOwnedFile(owner, tab);
        if (owner.Engine.State is SessionState.Running or SessionState.Debugging or SessionState.NestedPrompt ||
            tab.File.Path != path || tab.File.RemoteRunspaceId != replacement.RemoteRunspaceId ||
            tab.Document.Text != text || tab.File.EncodingChoice != previousEncoding)
            throw new InvalidOperationException("The document was edited while reading the file. Reload was canceled.");
        if (displayedFile == tab) tab.File.CaretOffset = ScriptEditor.CaretOffset;
        tab.Reload(replacement);
        notifiedFileVersions.Remove(tab.RecoveryId);
        await UpdateRecoveryAfterSaveAsync(owner, tab);
        if (displayedFile == tab)
        {
            ScriptEditor.CaretOffset = tab.File.CaretOffset;
            AnalyzeScript();
            RefreshCaret();
        }
        return true;
    }

    private async Task ChooseEncodingAsync()
    {
        if (displayedFile is not { } tab) return;
        var selection = await new EncodingWindow(tab.File.EncodingChoice, tab.File.Path is not null).ShowDialog<EncodingSelection?>(HostWindow);
        if (selection is null) return;
        if (selection.Reload) await ReloadFileAsync(tab, selection.Encoding);
        else tab.File.SetEncoding(selection.Encoding);
        RefreshCaret();
    }

    /// <summary>Checks open files for external content changes and offers reload/keep-edits prompts.</summary>
    public async Task CheckExternalFilesAsync()
    {
        if (checkingExternalFiles || closingInProgress || restoringWorkbench) return;
        checkingExternalFiles = true;
        try
        {
            foreach (var session in Workbench.Sessions.ToArray())
            {
                if (session.Engine.State is not (SessionState.Ready or SessionState.Starting)) continue;
                foreach (var tab in session.Files.ToArray())
                {
                    if (windowClosed || closingInProgress) return;
                    if (fileOperations.Contains(tab) || !session.Files.Contains(tab) || tab.File.Path is not { } path ||
                        tab.File.IsRemote && (!FileInCurrentRunspace(session, tab) || session.Engine.State != SessionState.Ready)) continue;
                    var version = tab.File.IsRemote ? await session.Engine.GetRemoteFileVersionAsync(path) :
                        await ScriptFile.ReadVersionAsync(path);
                    if (windowClosed || closingInProgress) return;
                    if (!Workbench.Sessions.Contains(session) || !session.Files.Contains(tab) || fileOperations.Contains(tab) ||
                        tab.File.Path != path || session.Engine.State is not (SessionState.Ready or SessionState.Starting)) continue;
                    if (version == tab.File.SavedVersion)
                    {
                        notifiedFileVersions.Remove(tab.RecoveryId);
                        continue;
                    }
                    if (notifiedFileVersions.TryGetValue(tab.RecoveryId, out var notified) && notified == version) continue;
                    notifiedFileVersions[tab.RecoveryId] = version;
                    var choice = await Dialogs.ChooseAsync(HostWindow, UiText.Get("ExternalChange"),
                        string.Format(UiText.Get("ExternalChangeHint"), path), UiText.Get("ReloadFile"), UiText.Get("KeepEdits"));
                    if (choice == UiText.Get("ReloadFile"))
                    {
                        notifiedFileVersions.Remove(tab.RecoveryId);
                        await ReloadFileAsync(tab, confirm: false);
                    }
                }
            }
        }
        finally { checkingExternalFiles = false; }
    }

    private async Task<bool> SaveWithConflictCheckAsync(SessionModel owner, ScriptTab tab, string path, bool remote)
    {
        VerifyOwnedFile(owner, tab);
        if (!remote && owner.Files.Any(other => other != tab && !other.File.IsRemote && SameScript(other.File.Path, path)))
            throw new InvalidOperationException("This destination is already open in this PowerShell tab.");
        var runspaceId = owner.Engine.RunspaceId;
        if (remote && tab.File.IsRemote && !FileInCurrentRunspace(owner, tab))
            throw new InvalidOperationException("Reopen the remote document in its owning connection before saving.");
        var version = remote ? await owner.Engine.GetRemoteFileVersionAsync(path) : await ScriptFile.ReadVersionAsync(path);
        var original = remote ? tab.File.IsRemote && string.Equals(tab.File.Path, path, StringComparison.Ordinal) :
            !tab.File.IsRemote && SameScript(tab.File.Path, path);
        if (original ? version != tab.File.SavedVersion : version is not null)
        {
            var choice = await Dialogs.ChooseAsync(HostWindow, UiText.Get("ExternalChange"),
                string.Format(UiText.Get("SaveConflictHint"), path),
                original && version is not null ?
                    [UiText.Get("ReloadFile"), UiText.Get("OverwriteFile"), UiText.Get("Cancel")] :
                    [UiText.Get("OverwriteFile"), UiText.Get("Cancel")]);
            if (choice == UiText.Get("ReloadFile"))
            {
                await ReloadCoreAsync(tab, null, confirm: false);
                return false;
            }
            if (choice != UiText.Get("OverwriteFile")) return false;
        }
        VerifyOwnedFile(owner, tab);
        if (remote && owner.Engine.RunspaceId != runspaceId)
            throw new InvalidOperationException("The remote connection changed before saving. Reopen the destination.");
        if (remote) await owner.Engine.SaveRemoteFileAsync(tab.File, path, version);
        else await tab.File.SaveAsync(path, version);
        notifiedFileVersions.Remove(tab.RecoveryId);
        return true;
    }

    private async Task PickFilesAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = "Open script",
            AllowMultiple = true,
            FileTypeFilter = [new("PowerShell scripts") { Patterns = ["*.ps1", "*.psm1", "*.psd1"] }, FilePickerFileTypes.All]
        });
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath() ?? throw new IOException("Only local script files are supported.");
            await OpenFileAsync(path);
        }
    }

    /// <summary>Opens or selects a local script in the selected session, preserving encoding and duplicate-file prompts.</summary>
    public async Task OpenFileAsync(string path)
    {
        VerifyAvailable();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Workbench.SelectedSession is not { } session) throw new InvalidOperationException("Create or select a PowerShell session before opening a file.");
        var fullPath = Path.GetFullPath(path);
        if (settings.WarnDuplicateFiles && Workbench.Sessions.Where(s => s != session).SelectMany(s => s.Files)
                .Any(t => !t.File.IsRemote && string.Equals(t.File.Path, fullPath, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) &&
            await Dialogs.ChooseAsync(HostWindow, "Duplicate file", "This script is already open in another PowerShell tab. Open another editable copy?", "Open", "Cancel") != "Open")
            return;
        var existing = session.Files.FirstOrDefault(tab => !tab.File.IsRemote && string.Equals(tab.File.Path, fullPath,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var file = existing is null ? await ReadFileAsync(session, fullPath, remote: false) : existing.File;
        if (file is null) return;
        if (windowClosed || closingInProgress) throw new InvalidOperationException("The workbench closed while reading the file.");
        if (!Workbench.Sessions.Contains(session)) throw new InvalidOperationException("The PowerShell tab was closed while opening the file.");
        existing = session.Files.FirstOrDefault(tab => !tab.File.IsRemote && SameScript(tab.File.Path, fullPath));
        var tab = existing ?? new ScriptTab(file);
        if (existing is null)
        {
            tab.ReplaceBreakpoints(session.Breakpoints.Where(breakpoint => breakpoint.Spec.Kind == BreakpointKind.Line &&
                !session.Engine.IsRemote && SameScript(breakpoint.Spec.ScriptPath, fullPath)).Select(breakpoint => breakpoint.Spec));
            session.Files.Add(tab);
        }
        session.SelectedFile = tab;
        if (Workbench.SelectedSession == session) DisplayFile();
        RememberFile(fullPath);
        if (initialized && !restoringWorkbench) await SaveWorkbenchAsync();
    }

    private Task<bool> SaveFileAsync(ScriptTab tab, bool saveAs = false, string? targetPath = null) =>
        WithFileOperationAsync(tab, () => SaveCoreAsync(tab, saveAs, targetPath));

    private async Task<bool> SaveCoreAsync(ScriptTab tab, bool saveAs, string? targetPath)
    {
        var owner = DocumentOwner(tab);
        if (tab.File.IsRemote || tab.File.Path is null && owner.Engine.IsRemote)
        {
            var previousRemotePath = tab.File.Path;
            var remotePath = targetPath ?? tab.File.Path;
            if (remotePath is null || saveAs && targetPath is null)
                remotePath = await Dialogs.AskAsync(HostWindow, UiText.Get("SaveRemoteFile"), UiText.Get("RemoteFilePath"), remotePath ?? "");
            if (remotePath is null) return false;
            if (!await SaveWithConflictCheckAsync(owner, tab, remotePath, remote: true)) return false;
            await UpdateRecoveryAfterSaveAsync(owner, tab);
            if (previousRemotePath is not null && !string.Equals(previousRemotePath, tab.File.Path, StringComparison.Ordinal))
                await owner.Engine.SetBreakpointsAsync(previousRemotePath, []);
            await owner.Engine.SetLineBreakpointsAsync(tab.File.Path!, tab.LineBreakpoints);
            tab.AcknowledgeBreakpointLines();
            await RefreshDebuggerAsync(owner, reconcile: true);
            RefreshCaret();
            return true;
        }
        var path = targetPath ?? tab.File.Path;
        if (path is null || saveAs && targetPath is null)
        {
            var result = await StorageProvider.SaveFilePickerAsync(new()
            {
                Title = "Save script",
                SuggestedFileName = tab.File.Name,
                DefaultExtension = "ps1",
                ShowOverwritePrompt = true,
                FileTypeChoices = [new("PowerShell script") { Patterns = ["*.ps1"] }, FilePickerFileTypes.All]
            });
            if (result is null) return false;
            path = result.TryGetLocalPath() ?? throw new IOException("Only local script files are supported.");
        }
        path = Path.GetFullPath(path);
        var previousPath = tab.File.Path;
        if (!await SaveWithConflictCheckAsync(owner, tab, path, remote: false)) return false;
        await UpdateRecoveryAfterSaveAsync(owner, tab);
        if (FileInCurrentRunspace(owner, tab) && (owner.Engine.State == SessionState.Ready || owner.Engine.IsDebuggerPaused))
        {
            if (previousPath is not null && !SameScript(previousPath, tab.File.Path))
                await owner.Engine.SetBreakpointsAsync(previousPath, []);
            await owner.Engine.SetLineBreakpointsAsync(tab.File.Path!, tab.LineBreakpoints);
            tab.AcknowledgeBreakpointLines();
            await RefreshDebuggerAsync(owner, reconcile: true);
        }
        RememberFile(path);
        RefreshCaret();
        return true;
    }

    private void RememberFile(string path)
    {
        settings.RecentFiles.RemoveAll(p => string.Equals(p, path, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        settings.RecentFiles.Insert(0, path);
        if (settings.RecentFiles.Count > settings.RecentFileCount) settings.RecentFiles.RemoveRange(settings.RecentFileCount, settings.RecentFiles.Count - settings.RecentFileCount);
        PopulateRecentMenu();
    }

    private void PopulateRecentMenu()
    {
        var items = FileMenu.Items;
        var index = items.IndexOf(RecentFilesSeparator) + 1;
        for (var i = items.IndexOf(ExitSeparator) - 1; i >= index; i--)
            items.RemoveAt(i);

        RecentFilesSeparator.IsVisible = settings.RecentFiles.Count > 0 && settings.RecentFileCount > 0;
        foreach (var recent in settings.RecentFiles.Take(settings.RecentFileCount))
        {
            // A text header keeps underscores literal and leaves the filename visible when space runs out.
            var item = new MenuItem
            {
                Header = new TextBlock { Text = recent, TextTrimming = TextTrimming.PrefixCharacterEllipsis }
            };
            AutomationProperties.SetName(item, recent);
            ToolTip.SetTip(item, recent);
            item.Click += async (_, _) =>
            {
                // Selecting an open tab can rebuild the list before Avalonia dismisses the menu.
                WorkbenchMenu.Close();
                await GuardAsync(() => OpenFileAsync(recent));
            };
            items.Insert(index++, item);
        }
    }

    private async Task<bool> ConfirmSaveAsync(ScriptTab tab)
    {
        if (fileOperations.Contains(tab)) throw new InvalidOperationException("Wait for the save or reload to finish before closing.");
        if (!tab.File.IsDirty) return true;
        var result = await Dialogs.ChooseAsync(HostWindow, "Save changes", $"Save changes to {tab.File.Name}?", "Save", "Don't Save", "Cancel");
        if (result == "Don't Save") return true;
        if (result != "Save" || !await SaveFileAsync(tab)) return false;
        if (tab.File.IsDirty) throw new InvalidOperationException("The document was edited while saving. Closing was canceled to preserve those edits.");
        return true;
    }

    private async Task<bool> CloseFileAsync(SessionModel session, ScriptTab tab)
    {
        if (session.Engine.State is SessionState.Running or SessionState.Debugging or SessionState.NestedPrompt)
            throw new InvalidOperationException("Stop execution before closing a script.");
        if (!await ConfirmSaveAsync(tab)) return false;
        var closingText = tab.File.Text;
        var closingEncoding = tab.File.EncodingChoice;
        await autoSaveTask;
        if (tab.File.Path is not null && FileInCurrentRunspace(session, tab)) await session.Engine.SetBreakpointsAsync(tab.File.Path, []);
        if (tab.File.Text != closingText || tab.File.EncodingChoice != closingEncoding || fileOperations.Contains(tab))
            throw new InvalidOperationException("The document changed while closing. Check your changes and try again.");
        RemoveRecovery(tab.RecoveryId);
        notifiedFileVersions.Remove(tab.RecoveryId);
        Scripting.Tab(session).Forget(tab);
        session.Files.Remove(tab);
        await RefreshDebuggerAsync(session, reconcile: true);
        if (session.SelectedFile == tab) session.SelectedFile = session.Files.LastOrDefault();
        if (session.Files.Count == 0 && Workbench.SelectedSession == session) NewFile();
        DisplayFile();
        return true;
    }

    private async void OnCloseFile(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: ScriptTab tab } && Workbench.SelectedSession is { } session)
            await GuardAsync(() => CloseFileAsync(session, tab));
    }

    private async void OnCloseSession(object? sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Control { DataContext: SessionModel session })
            await GuardAsync(async () => await CloseSessionCoreAsync(session));
    }

    private async Task<bool> CloseSessionCoreAsync(SessionModel session)
    {
        if (session.Engine.State is SessionState.Running or SessionState.Debugging or SessionState.NestedPrompt)
        {
            if (await Dialogs.ChooseAsync(HostWindow, "Stop execution", "Stop the running command and close this PowerShell tab?", "Stop", "Cancel") != "Stop")
                return false;
            await session.Engine.StopAsync();
        }
        var confirmed = new List<(ScriptTab Tab, string Text, ScriptEncoding Encoding)>();
        foreach (var file in session.Files.ToArray())
        {
            if (!await ConfirmSaveAsync(file)) return false;
            confirmed.Add((file, file.File.Text, file.File.EncodingChoice));
        }
        if (session.Engine.State == SessionState.Ready)
            await RefreshDebuggerAsync(session, reconcile: true);
        await SaveDebuggerSettingsAsync(session);
        await autoSaveTask;
        if (session.Files.Count != confirmed.Count || confirmed.Any(item => !session.Files.Contains(item.Tab) ||
            item.Tab.File.Text != item.Text || item.Tab.File.EncodingChoice != item.Encoding || fileOperations.Contains(item.Tab)))
            throw new InvalidOperationException("Documents changed while closing. Review them before closing the tab.");
        foreach (var file in session.Files)
        {
            RemoveRecovery(file.RecoveryId);
            notifiedFileVersions.Remove(file.RecoveryId);
        }
        await session.Engine.DisposeAsync();
        Workbench.Sessions.Remove(session);
        if (Workbench.SelectedSession == session) Workbench.SelectedSession = Workbench.Sessions.LastOrDefault();
        if (Workbench.Sessions.Count == 0 && !closingInProgress) await NewSessionAsync();
        DisplaySession();
        return true;
    }
}

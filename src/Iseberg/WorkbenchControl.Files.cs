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
        var changed = file.IsRemote ? await session.Engine.HasRemoteFileChangesAsync(file) : await file.HasExternalChangesAsync();
        VerifyOwnedFile(session, tab);
        if (changed || file != tab.File || file.IsDirty || session.Engine.RunspaceId != runspaceId || fileOperations.Contains(tab))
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
}

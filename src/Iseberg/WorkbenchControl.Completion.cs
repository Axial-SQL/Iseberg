using System.Management.Automation;
using AvaloniaEdit;
using Iseberg.Core;
using SessionState = Iseberg.Core.SessionState;

namespace Iseberg;

public sealed partial class WorkbenchControl
{
    private Task ShowCompletionAsync() => RequestCompletionAsync(editTarget == ConsoleEditor ? ConsoleEditor : ScriptEditor);

    private void ScheduleCompletion(TextEditor editor, string? entered)
    {
        completionTimer.Stop();
        if (entered?.Length != 1 || !EditorAnalysis.IsCompletionTrigger(entered[0]) ||
            !(editor == ScriptEditor ? settings.ScriptIntelliSense : settings.ConsoleIntelliSense)) return;
        automaticCompletionEditor = editor;
        completionTimer.Start();
    }

    private async Task CompleteAfterTypingAsync(TextEditor editor)
    {
        if (windowClosed || closingInProgress) return;
        var document = editor.Document;
        var caret = editor.CaretOffset;
        var start = editor == ConsoleEditor ? displayedSession?.Console.InputStart ?? document.TextLength : 0;
        if (caret < start) return;
        var version = document.Version;
        var text = document.GetText(start, document.TextLength - start);
        var filter = await Task.Run(() => EditorAnalysis.CompletionFilter(text, caret - start), windowCancellation.Token);
        if (windowClosed || closingInProgress || filter is null || !editor.IsKeyboardFocusWithin ||
            editor.Document != document || caret != editor.CaretOffset || version.CompareAge(document.Version) != 0) return;
        Completion?.Close();
        await RequestCompletionAsync(editor, filter);
    }

    private async Task<CompletionSet?> GetCompletionAsync(SessionModel session, string text, int caret, CancellationToken cancellationToken = default)
    {
        completionNotice = null;
        completionPending = true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(settings.IntelliSenseTimeoutSeconds));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        try { return await session.Engine.CompleteAsync(text, caret, cancellation.Token); }
        catch (InvalidOperationException) when (session.Engine.State != SessionState.Ready && !session.Engine.IsDebuggerPaused && !session.Engine.IsNestedPromptActive)
        { return null; }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            if (displayedSession == session)
            {
                completionNotice = UiText.Get("CompletionTimedOut");
                StatusText.Text = completionNotice;
            }
            System.Diagnostics.Trace.TraceWarning("PowerShell completion timed out.");
            return null;
        }
        finally { completionPending = false; }
    }

    private async Task RequestCompletionAsync(TextEditor editor, IReadOnlySet<CompletionResultType>? filter = null)
    {
        if (displayedSession is not { } session || (session.Engine.State != SessionState.Ready && !session.Engine.IsDebuggerPaused && !session.Engine.IsNestedPromptActive) ||
            session.Evaluating || Completion is not null || completionPending ||
            editor.IsReadOnly && !(editor == ScriptEditor && session.Engine.IsDebuggerPaused)) return;
        if (editor == ScriptEditor)
        {
            scriptCompletionFilter = filter;
            try { await ScriptEditorControl.ShowCompletionAsync(windowCancellation.Token); }
            catch (OperationCanceledException) { }
            return;
        }
        var revision = session.DebugRevisionCounter;
        var document = editor.Document;
        var start = editor == ConsoleEditor ? session.Console.InputStart : 0;
        if (editor.CaretOffset < start) return;
        var version = document.Version;
        var text = document.GetText(start, document.TextLength - start);
        var caret = editor.CaretOffset - start;
        var results = await GetCompletionAsync(session, text, caret, windowCancellation.Token);
        if (windowClosed || results is null || displayedSession != session || revision != session.DebugRevisionCounter || editor.Document != document ||
            version.CompareAge(document.Version) != 0 || editor.CaretOffset != start + caret || editTarget is not null && editTarget != editor ||
            results.Start < 0 || results.Start > caret || results.Length < 0 || results.Length > text.Length - results.Start) return;
        var matches = results.Matches.Where(m => filter is null || filter.Contains(m.ResultType)).ToArray();
        if (matches.Length == 0) return;
        var popup = EditorCompletionPopup.Show(editor.TextArea, new(start + results.Start, results.Length),
            matches.Select(match => new PowerShellCompletion(match)),
            settings.ConsoleCompletionOnEnter, text.Substring(results.Start, caret - results.Start));
        Completion = popup;
        popup.Closed += (_, _) => { if (Completion == popup) Completion = null; };
        if (filter?.Contains(CompletionResultType.ProviderContainer) == true && results.Length == 0)
            popup.CompletionList.SelectedItem = null;
    }
}

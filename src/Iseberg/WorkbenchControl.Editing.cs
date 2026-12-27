using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using AvaloniaEdit;
using Iseberg.Core;

namespace Iseberg;

public sealed partial class WorkbenchControl
{
    private async Task ReplaceAsync()
    {
        if (ScriptEditor.IsReadOnly) throw new InvalidOperationException("Resume or stop debugging before replacing script text.");
        await new ReplaceWindow(ScriptEditor).ShowDialog(HostWindow);
        ScriptEditor.TextArea.Focus();
    }

    private bool CanToggleFolds => hostingOptions.ShowScriptPane && settings.ShowOutlining &&
        colorizer.Analysis?.Folds.Count > 0 && folding is not null;

    private void ToggleAllFolds()
    {
        if (folding is null) return;
        // A collapsed parent hides its children, even when the children are still expanded.
        var hiddenUntil = -1;
        var collapse = false;
        foreach (var section in folding.AllFoldings)
        {
            if (section.StartOffset < hiddenUntil) continue;
            if (!section.IsFolded) { collapse = true; break; }
            hiddenUntil = section.EndOffset;
        }

        SetAllFolds(collapse);
    }

    private void SetAllFolds(bool collapse)
    {
        if (folding is null) return;
        // AvaloniaEdit reopens folds containing a moving caret. Keep it on the visible header.
        var caret = ScriptEditor.CaretOffset;
        foreach (var section in folding.AllFoldings)
        {
            if (collapse && section.StartOffset < caret && caret < section.EndOffset)
            {
                caret = section.StartOffset;
                ScriptEditor.CaretOffset = caret;
            }
            section.IsFolded = collapse;
        }
    }

    private bool sortFunctionsByName;
    private bool functionSortDescending;

    private bool CanGoToFunction => hostingOptions.ShowScriptPane && colorizer.Analysis?.Functions.Count > 0;

    private void OnFunctionPickerOpened(object? sender, EventArgs e)
    {
        FunctionFilter.Text = "";
        ApplyFunctionSort();
    }

    private void OnFunctionSort(object? sender, RoutedEventArgs e)
    {
        var byName = sender == FunctionNameHeader;
        functionSortDescending = byName == sortFunctionsByName && !functionSortDescending;
        sortFunctionsByName = byName;
        ApplyFunctionSort();
    }

    private void ApplyFunctionSort()
    {
        var arrow = functionSortDescending ? " ▼" : " ▲";
        var status = UiText.Get(functionSortDescending ? "SortDescending" : "SortAscending");
        FunctionNameHeader.Content = UiText.Get("Name") + (sortFunctionsByName ? arrow : "");
        FunctionLineHeader.Content = UiText.Get("Line") + (sortFunctionsByName ? "" : arrow);
        AutomationProperties.SetItemStatus(FunctionNameHeader, sortFunctionsByName ? status : "");
        AutomationProperties.SetItemStatus(FunctionLineHeader, sortFunctionsByName ? "" : status);
        FilterFunctions();
        FunctionFilter.Focus();
    }

    private void OnFunctionFilterChanged(object? sender, TextChangedEventArgs e) => FilterFunctions();

    private void FilterFunctions()
    {
        IEnumerable<ScriptFunction> functions = colorizer.Analysis?.Functions ?? [];
        var query = FunctionFilter.Text?.Trim();
        if (!string.IsNullOrEmpty(query))
            functions = functions.Where(f => f.Name.Contains(query, StringComparison.OrdinalIgnoreCase));

        // Analysis supplies source order. Stable name sorting keeps duplicates in that order.
        if (sortFunctionsByName)
            functions = functionSortDescending
                ? functions.OrderByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
                : functions.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase);
        else if (functionSortDescending)
            functions = functions.Reverse();

        FunctionList.ItemsSource = functions.ToArray();
        var hasMatches = FunctionList.ItemCount > 0;
        FunctionList.IsVisible = hasMatches;
        NoFunctionMatches.IsVisible = !hasMatches;
        FunctionList.SelectedIndex = hasMatches ? 0 : -1;
        if (hasMatches) FunctionList.ScrollIntoView(0);
    }

    private void OnFunctionPickerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && (FunctionFilter.IsKeyboardFocusWithin || FunctionList.IsKeyboardFocusWithin))
        {
            e.Handled = true;
            if (FunctionList.SelectedItem is ScriptFunction function) GoToFunction(function);
        }
        else if (e.Key is Key.Up or Key.Down && FunctionFilter.IsKeyboardFocusWithin && FunctionList.ItemCount > 0)
        {
            e.Handled = true;
            FunctionList.SelectedIndex = Math.Clamp(FunctionList.SelectedIndex + (e.Key == Key.Down ? 1 : -1),
                0, FunctionList.ItemCount - 1);
            FunctionList.ScrollIntoView(FunctionList.SelectedIndex);
        }
    }

    private void OnFunctionTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is Control source && source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is ScriptFunction function)
            GoToFunction(function);
    }

    private void GoToFunction(ScriptFunction function)
    {
        FunctionButton.Flyout?.Hide();
        // Ignore an old popup event after changing documents or editing the script.
        if (colorizer.Analysis?.Functions.Contains(function) != true) return;
        foreach (var fold in folding?.AllFoldings ?? [])
            if ((fold.StartOffset <= function.StartOffset && function.StartOffset < fold.EndOffset) ||
                (fold.StartOffset >= function.StartOffset && fold.EndOffset == function.EndOffset))
                fold.IsFolded = false;
        ScriptEditor.TextArea.ClearSelection();
        ScriptEditor.CaretOffset = function.StartOffset;
        ScriptEditor.ScrollTo(function.Line, ScriptEditor.TextArea.Caret.Column);
        ScriptEditor.TextArea.Focus();
    }

    private void NavigateBrace(bool select)
    {
        var editor = editTarget == ConsoleEditor ? ConsoleEditor : ScriptEditor;
        var start = editor == ConsoleEditor ? displayedSession?.Console.InputStart ?? editor.Document.TextLength : 0;
        if (editor.CaretOffset < start) return;
        var pair = EditorAnalysis.MatchingBrace(editor.Document.GetText(start, editor.Document.TextLength - start), editor.CaretOffset - start);
        if (pair is not { } braces) { StatusText.Text = UiText.Get("NoMatchingBrace"); return; }
        var relativeCaret = editor.CaretOffset - start;
        var atOpen = relativeCaret == braces.Open || relativeCaret != braces.Close && relativeCaret - 1 == braces.Open;
        if (editor == ScriptEditor)
            foreach (var fold in (folding?.AllFoldings ?? []).Where(f => f.StartOffset <= start + braces.Close && f.EndOffset >= start + braces.Open))
                fold.IsFolded = false;
        if (select) editor.Select(start + braces.Open, braces.Close - braces.Open + 1);
        else editor.CaretOffset = start + (atOpen ? braces.Close : braces.Open);
        editor.ScrollTo(editor.TextArea.Caret.Line, editor.TextArea.Caret.Column);
        editor.TextArea.Focus();
    }

    private async Task GoToLineAsync()
    {
        var input = await Dialogs.AskAsync(HostWindow, "Go to line", $"Line number (1 - {ScriptEditor.Document.LineCount}):");
        if (input is null) return;
        if (!int.TryParse(input, out var line) || line < 1 || line > ScriptEditor.Document.LineCount)
            throw new InvalidOperationException("Enter a valid line number.");
        ScriptEditor.TextArea.Caret.Line = line;
        ScriptEditor.ScrollToLine(line);
        ScriptEditor.TextArea.Focus();
    }

    private async Task InsertSnippetAsync()
    {
        if (ScriptEditor.IsReadOnly || displayedFile is null) return;
        var snippets = await LoadSnippetsAsync();
        var snippet = await new SnippetWindow(snippets).ShowDialog<PowerShellSnippet?>(HostWindow);
        if (snippet is null || ScriptEditor.IsReadOnly) return;
        var firstLine = ScriptEditor.Document.GetLineByNumber(1);
        var newLine = firstLine.DelimiterLength == 0 ? Environment.NewLine :
            ScriptEditor.Document.GetText(firstLine.EndOffset, firstLine.DelimiterLength);
        InsertSnippet(ScriptEditor, snippet, newLine);
        ScriptEditor.TextArea.Focus();
    }

    public static void InsertSnippet(TextEditor editor, PowerShellSnippet snippet, string newLine)
    {
        if (editor.IsReadOnly) throw new InvalidOperationException(UiText.Get("ReadOnlyReplace"));
        var offset = editor.SelectionStart;
        var line = editor.Document.GetLineByOffset(offset);
        var prefix = editor.Document.GetText(line.Offset, offset - line.Offset);
        var indentation = new string(prefix.TakeWhile(c => c is ' ' or '\t').ToArray());
        var expanded = snippet.Expand(indentation, newLine);
        editor.Document.Replace(offset, editor.SelectionLength, expanded.Text);
        editor.TextArea.ClearSelection();
        editor.CaretOffset = offset + expanded.Caret;
    }

    private async Task<IReadOnlyList<PowerShellSnippet>> LoadSnippetsAsync(bool includeDefaults = true)
    {
        var loaded = displayedSession is { } session ? await session.Engine.Snippets.LoadAsync() : await SnippetCatalog.LoadAsync();
        if (loaded.Errors.Count > 0)
        {
            var message = string.Join(Environment.NewLine, loaded.Errors);
            System.Diagnostics.Trace.TraceError("Could not load snippets: {0}", message);
            await Dialogs.ChooseAsync(HostWindow, UiText.Get("SnippetLoadError"), message, UiText.Get("OK"));
        }
        return (includeDefaults && settings.UseDefaultSnippets ? SnippetCatalog.BuiltIns : [])
            .Concat(loaded.Snippets).Distinct().ToArray();
    }

    private async Task CreateSnippetAsync()
    {
        if (ScriptEditor.IsReadOnly || ScriptEditor.SelectionLength == 0)
            throw new InvalidOperationException(UiText.Get("SelectSnippetCode"));
        var code = ScriptEditor.SelectedText;
        var title = await Dialogs.AskAsync(HostWindow, UiText.Get("CreateSnippet"), UiText.Get("SnippetTitle"));
        if (title is null) return;
        if (string.IsNullOrWhiteSpace(title)) throw new InvalidOperationException(UiText.Get("SnippetTitleRequired"));
        var description = await Dialogs.AskAsync(HostWindow, UiText.Get("CreateSnippet"), UiText.Get("SnippetDescription"));
        if (description is null) return;
        var author = await Dialogs.AskAsync(HostWindow, UiText.Get("CreateSnippet"), UiText.Get("SnippetAuthor"));
        if (author is null) return;
        await SnippetCatalog.SaveAsync(Path.Combine(hostingOptions.SnippetDirectory ?? SnippetCatalog.UserDirectory, Guid.NewGuid().ToString("N") + ".snippets.ps1xml"),
            [new(title, description, author, code)]);
        StatusText.Text = UiText.Get("SnippetSaved");
    }

    private async Task ImportSnippetsAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new()
        {
            Title = UiText.Get("ImportSnippets"), AllowMultiple = true,
            FileTypeFilter = [new("PowerShell snippets") { Patterns = ["*.snippets.ps1xml"] }]
        });
        var imported = new List<PowerShellSnippet>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath() ?? throw new IOException("Only local snippet files are supported.");
            imported.AddRange(SnippetCatalog.Parse(await File.ReadAllTextAsync(path)));
        }
        if (imported.Count == 0) return;
        var existing = await LoadSnippetsAsync(includeDefaults: false);
        var added = imported.Distinct().Except(existing).ToArray();
        if (added.Length > 0)
            await SnippetCatalog.SaveAsync(Path.Combine(hostingOptions.SnippetDirectory ?? SnippetCatalog.UserDirectory, Guid.NewGuid().ToString("N") + ".snippets.ps1xml"), added);
        StatusText.Text = string.Format(UiText.Get("SnippetsImported"), added.Length);
    }

    private async Task ExportSnippetsAsync()
    {
        var snippets = await LoadSnippetsAsync(includeDefaults: false);
        if (snippets.Count == 0) throw new InvalidOperationException(UiText.Get("NoCustomSnippets"));
        var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = UiText.Get("ExportSnippets"), SuggestedFileName = "Custom.snippets.ps1xml", ShowOverwritePrompt = true,
            FileTypeChoices = [new("PowerShell snippets") { Patterns = ["*.snippets.ps1xml"] }]
        });
        if (file is null) return;
        await SnippetCatalog.SaveAsync(file.TryGetLocalPath() ?? throw new IOException("Only local snippet files are supported."), snippets);
    }
}

using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Iseberg.Core;
using Xunit;

namespace Iseberg.Tests;

[Collection(PowerShellPolicyCollection.Name)]
public sealed class ResponsivenessTests
{
    [AvaloniaFact]
    public void BatchingRetainsTextOrderStyleBoundariesAndTheProtectedInput()
    {
        var buffer = new ConsoleBuffer();
        buffer.ShowPrompt("PS> ");
        buffer.Input = "pending";
        var lines = Enumerable.Range(0, 10000).Select(i => new OutputEntry($"line {i}\n")).ToArray();
        foreach (var batch in lines.Chunk(2000)) buffer.AppendBatch(batch);
        var transcript = string.Concat(lines.Select(line => line.Text));
        Assert.Equal(transcript + "PS> pending", buffer.Document.Text);
        Assert.Single(buffer.Spans);
        buffer.AppendBatch([new("\x1b[3"), new("1mred"), new(" text"), new("\x1b[0m"), new("warning", OutputKind.Warning)]);
        Assert.Equal("#800000", buffer.Spans[1].Style?.Foreground);
        Assert.Equal(OutputKind.Warning, buffer.Spans[^1].Kind);
        Assert.Equal(transcript + "red textwarningPS> pending", buffer.Document.Text);
        Assert.Equal(buffer.TranscriptEnd + 4, buffer.InputStart);
        Assert.False(buffer.CanInsert(buffer.InputStart - 1));
        Assert.Equal("pending", buffer.Input);
    }

    [AvaloniaFact]
    public void LongUnbrokenLinesDoNotLeaveAnOrphanSurrogateAfterTrimming()
    {
        var buffer = new ConsoleBuffer();
        buffer.ShowPrompt("> ");
        buffer.Append(new(new string('a', 110001) + "\U0001F642" + new string('z', 399999)));
        Assert.Equal('z', buffer.Document.GetCharAt(0));
        Assert.Equal(399999, buffer.TranscriptEnd);
        Assert.Equal(0, Assert.Single(buffer.Spans).Start);
        Assert.Equal(buffer.Document.TextLength, buffer.InputStart);
    }

    [AvaloniaFact]
    public async Task ASlowConsumerKeepsRecentOutputWarnsOnceAndRecoversAfterClearHost()
    {
        var session = new SessionModel("Console");
        await using var engine = session.Engine;
        await engine.InitializeAsync();
        session.FlushOutput();
        session.Console.Input = "draft";
        await engine.ExecuteAsync("$Host.UI.Write(('x' * 410000)); $Host.UI.Write('last-marker')");
        Drain(session);
        var transcript = session.Console.Document.Text;
        Assert.InRange(transcript.Length, 300000, 400000);
        Assert.Contains("last-marker", transcript);
        Assert.Equal(2, transcript.Split(UiText.Get("OutputTruncated")).Length);
        Assert.Equal("draft", session.Console.Input);
        await engine.ExecuteAsync("'before-marker'; Clear-Host; 'after-marker'");
        Drain(session);
        Assert.DoesNotContain("before-marker", session.Console.Document.Text);
        Assert.DoesNotContain("last-marker", session.Console.Document.Text);
        Assert.Contains("after-marker", session.Console.Document.Text);
        Assert.Equal("draft", session.Console.Input);

        static void Drain(SessionModel session)
        {
            for (var i = 0; i < 16; i++)
                if (!session.FlushOutput()) return;
            Assert.Fail("The pending output did not drain.");
        }
    }

    [AvaloniaFact]
    public async Task AnObsoleteParseCannotPublishDiagnosticsOnANewDocument()
    {
        await using var control = new WorkbenchControl(new() { EnableCommandsPane = false });
        var host = new Window { Content = control };
        try
        {
            host.Show();
            var editor = control.ScriptEditorView;
            editor.Document.Text = string.Concat(Enumerable.Repeat("Get-Process\n", 4000)) + "if (";
            var first = editor.AnalyzeAsync();
            editor.Document.Text = "$answer = 42";
            var current = await editor.AnalyzeAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
            Assert.Equal(EditorAnalysisState.Available, current.State);
            Assert.Empty(current.Diagnostics);
            Assert.Equal(current, editor.Analysis);
        }
        finally { host.Close(); }
    }
}

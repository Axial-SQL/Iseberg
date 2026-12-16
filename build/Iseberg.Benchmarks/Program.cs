using System.Diagnostics;
using System.Runtime.InteropServices;
using Iseberg;
using Iseberg.Core;

Console.WriteLine($"{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}");
var script = string.Concat(Enumerable.Repeat("$answer = Get-Process -Id $PID\n", 1000)) + "Get-Process";
var output = Enumerable.Repeat(new OutputEntry("sample output line\n"), 2000).ToArray();

Measure("24 ordinary completion checks, 1001 lines", () =>
{
    for (var i = 0; i < 24; i++)
        if (EditorAnalysis.CompletionFilter(script, script.Length) is not null)
            throw new InvalidOperationException("Unexpected automatic completion.");
});
Measure("10000 output lines, batches of 2000", () =>
{
    var buffer = new ConsoleBuffer();
    buffer.ShowPrompt("PS> ");
    buffer.Input = "draft";
    for (var i = 0; i < 5; i++) buffer.AppendBatch(output);
    if (buffer.Input != "draft" || buffer.TranscriptEnd != 10000 * output[0].Text.Length || buffer.Spans.Count != 1)
        throw new InvalidOperationException("Transcript mismatch.");
});

static void Measure(string name, Action action)
{
    for (var i = 0; i < 2; i++) action();
    var times = new double[7];
    var allocations = new long[7];
    for (var i = 0; i < times.Length; i++)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        action();
        times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        allocations[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
    }
    Array.Sort(times);
    Array.Sort(allocations);
    Console.WriteLine($"{name}: median {times[3]:F4} ms, {allocations[3]:N0} thread bytes allocated");
}

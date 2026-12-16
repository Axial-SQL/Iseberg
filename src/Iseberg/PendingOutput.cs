using Iseberg.Core;

namespace Iseberg;

// The pipeline must never wait for a UI callback. Retain the newest output, matching
// the transcript's rolling history, and tell the user when the producer gets ahead.
internal sealed class PendingOutput
{
    private const int MaxEntries = 16384;
    private const int MaxCharacters = 384000;
    private readonly Queue<OutputEntry> entries = new();
    private readonly object sync = new();
    private int characters;
    private bool cleared;
    private bool truncated;

    internal bool IsEmpty
    {
        get { lock (sync) return entries.Count == 0 && !cleared; }
    }

    internal void Enqueue(OutputEntry entry)
    {
        lock (sync)
        {
            if (entry.Text.Length > MaxCharacters)
            {
                var offset = entry.Text.Length - MaxCharacters;
                if (char.IsLowSurrogate(entry.Text[offset])) offset++;
                entry = entry with { Text = entry.Text[offset..], CodeStart = Math.Max(0, entry.CodeStart - offset) };
                truncated = true;
            }
            // Split large writes so the next short message cannot evict the entire history.
            // Commands carry a prompt offset and must remain one record.
            const int chunkSize = 32000;
            var start = 0;
            while (entry.Kind != OutputKind.Command && entry.Text.Length - start > chunkSize)
            {
                var end = start + chunkSize;
                if (char.IsLowSurrogate(entry.Text[end]) || entry.Text[end - 1] == '\r') end--;
                Add(entry with { Text = entry.Text[start..end] });
                start = end;
            }
            Add(start == 0 ? entry : entry with { Text = entry.Text[start..] });
        }
    }

    private void Add(OutputEntry entry)
    {
        while (entries.Count >= MaxEntries || characters + entry.Text.Length > MaxCharacters)
        {
            characters -= entries.Dequeue().Text.Length;
            truncated = true;
        }
        characters += entry.Text.Length;
        entries.Enqueue(entry);
    }

    internal void Clear(bool clearTranscript)
    {
        lock (sync)
        {
            entries.Clear();
            characters = 0;
            truncated = false;
            cleared = clearTranscript;
        }
    }

    internal bool Drain(ConsoleBuffer target)
    {
        bool clear, warn;
        List<OutputEntry>? batch = null;
        lock (sync)
        {
            clear = cleared;
            warn = truncated;
            cleared = truncated = false;
            if (entries.Count > 0)
            {
                batch = new(Math.Min(entries.Count, 2000));
                var size = 0;
                while (batch.Count < 2000 && size < 128000 && entries.TryDequeue(out var entry))
                {
                    batch.Add(entry);
                    size += entry.Text.Length;
                }
                characters -= size;
            }
        }
        if (clear) target.Clear();
        if (warn) target.MarkOutputGap();
        if (batch is not null) target.AppendBatch(batch);
        return clear || batch is not null;
    }
}

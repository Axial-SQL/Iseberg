using System.Text.Json;

namespace Iseberg.Core;

public sealed record RecoveredScript(Guid Id, string Name, string? Path, string Text, int OwnerProcessId = 0,
    DateTime OwnerStartedUtc = default, ScriptEncoding? Encoding = null, string? SessionName = null);

public sealed class ScriptRecovery(string? directory = null)
{
    private readonly string directory = directory ?? System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Iseberg", "Recovery");
    private readonly int ownerProcessId = Environment.ProcessId;
    private readonly DateTime ownerStartedUtc = CurrentStartTime();

    private static DateTime CurrentStartTime()
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return process.StartTime.ToUniversalTime();
    }

    public async Task SaveAsync(Guid id, ScriptFile file, string? sessionName = null)
    {
        if (!file.IsDirty) { Remove(id); return; }
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else
        {
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        await PrivateFile.WriteJsonAsync(SnapshotPath(id), new RecoveredScript(id, file.Name, file.Path, file.Text,
            ownerProcessId, ownerStartedUtc, file.EncodingChoice, sessionName));
    }

    public Task<IReadOnlyList<RecoveredScript>> ReadAsync() => ReadAsync(null);

    /// <summary>Report unreadable records individually and leave them on disk. Without a handler the first error propagates.</summary>
    public async Task<IReadOnlyList<RecoveredScript>> ReadAsync(Action<string, Exception>? onError)
    {
        if (!Directory.Exists(directory)) return [];
        var scripts = new List<RecoveredScript>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order())
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                    4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                var script = await JsonSerializer.DeserializeAsync<RecoveredScript>(stream)
                    ?? throw new InvalidDataException($"Empty recovery file: {path}");
                // Never let a misplaced record authorize removal of a different draft.
                if (script.Id == Guid.Empty || !string.Equals(Path.GetFileName(path), script.Id.ToString("N") + ".json",
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ||
                    string.IsNullOrWhiteSpace(script.Name) || script.Text is null)
                    throw new InvalidDataException($"Invalid recovery file: {path}");
                if (script.Encoding is not null) _ = script.Encoding.CreateEncoding();
                if (!OwnerIsRunning(script)) scripts.Add(script);
            }
            catch (Exception error) when (onError is not null && error is IOException or InvalidDataException or
                UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception)
            {
                onError(path, error);
            }
        }
        return scripts;
    }

    public void Remove(Guid id)
    {
        try { File.Delete(SnapshotPath(id)); }
        catch (DirectoryNotFoundException)
        {
            // No snapshot remains when autosave never created the directory or it was removed.
        }
    }
    private static bool OwnerIsRunning(RecoveredScript script)
    {
        if (script.OwnerProcessId <= 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(script.OwnerProcessId);
            return !process.HasExited && process.StartTime.ToUniversalTime() == script.OwnerStartedUtc;
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }
    private string SnapshotPath(Guid id) => System.IO.Path.Combine(directory, id.ToString("N") + ".json");
}

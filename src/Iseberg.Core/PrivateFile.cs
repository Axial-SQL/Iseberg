using System.Text.Json;

namespace Iseberg.Core;

// User settings, workbench manifests and drafts use the same private, same-directory commit.
internal static class PrivateFile
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static FileStream Create(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    internal static Task WriteJsonAsync<T>(string path, T snapshot, bool indent = false) =>
        WriteAsync(path, stream => JsonSerializer.SerializeAsync(stream, snapshot, indent ? Indented : null));

    internal static Task WriteSettingsAsync(string path, UserSettings settings)
    {
        // Snapshot mutable collections on the caller's thread, before any asynchronous I/O.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, Indented);
        return WriteAsync(path, stream => stream.WriteAsync(bytes).AsTask());
    }

    private static async Task WriteAsync(string path, Func<FileStream, Task> write)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var created = false;
        try
        {
            await using (var stream = Create(temporary))
            {
                created = true;
                await write(stream).ConfigureAwait(false);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (created) File.Delete(temporary); }
    }
}

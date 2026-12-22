using System.Text;

namespace Veuz.Server.FileSystem;

/// <summary>
/// Writes files atomically via a sibling temp file and overwrite rename so partial writes
/// never corrupt Target Repo documents or external Session state.
/// </summary>
internal static class AtomicFileWriter
{
    public static async Task WriteUtf8Async(string destinationPath, string content, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    public static async Task WriteStreamAsync(
        string destinationPath,
        string fileLabel,
        Func<FileStream, CancellationToken, Task> writeAsync,
        CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{fileLabel}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await writeAsync(stream, ct);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort temp cleanup.
        }
    }
}

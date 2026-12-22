using System.Text.Json;
using Veuz.Server.FileSystem;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

/// <summary>An unsent raw ADR / GLOSSARY edit tracked externally for Stage 1 Live Send.</summary>
public sealed record QueuedDocEdit(
    string DocPath,
    string Diff,
    DateTimeOffset UpdatedAt);

internal sealed record QueuedDocEditsDocument(IReadOnlyList<QueuedDocEdit> Edits);

/// <summary>
/// Tracks unsent raw ADR and <c>GLOSSARY.md</c> edits in an external Session sidecar
/// (<c>&lt;sessionDir&gt;/queued-edits.json</c>) so Stage 1's queued-changes badge and Live Send
/// batch them without writing metadata into the Target Repo (ADR-0004).
/// </summary>
internal sealed class DocEditQueueStore(SessionStore sessionStore) : IDisposable
{
    private const string QueueFileName = "queued-edits.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<QueuedDocEdit>> ListAsync(TargetRepo repo, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await LoadUnlockedAsync(repo, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RecordEditAsync(
        TargetRepo repo,
        string docPath,
        string diff,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(diff))
        {
            return;
        }

        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadUnlockedAsync(repo, ct);
            var now = DateTimeOffset.UtcNow;
            var next = existing
                .Where(e => !string.Equals(e.DocPath, docPath, StringComparison.Ordinal))
                .Append(new QueuedDocEdit(docPath, diff, now))
                .ToArray();

            await SaveUnlockedAsync(repo, next, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ClearAsync(
        TargetRepo repo,
        IReadOnlyCollection<string> sentDocPaths,
        CancellationToken ct)
    {
        if (sentDocPaths.Count == 0)
        {
            return;
        }

        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadUnlockedAsync(repo, ct);
            if (existing.Count == 0)
            {
                return;
            }

            var sentSet = new HashSet<string>(sentDocPaths, StringComparer.Ordinal);
            var remaining = existing
                .Where(e => !sentSet.Contains(e.DocPath))
                .ToArray();

            await SaveUnlockedAsync(repo, remaining, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<IReadOnlyList<QueuedDocEdit>> LoadUnlockedAsync(TargetRepo repo, CancellationToken ct)
    {
        var path = GetQueueFilePath(repo);
        if (!File.Exists(path))
        {
            return [];
        }

        await using var stream = File.OpenRead(path);
        var document = await JsonSerializer.DeserializeAsync<QueuedDocEditsDocument>(stream, JsonOptions, ct);
        return document?.Edits ?? [];
    }

    private Task SaveUnlockedAsync(TargetRepo repo, IReadOnlyList<QueuedDocEdit> edits, CancellationToken ct) =>
        AtomicFileWriter.WriteStreamAsync(
            GetQueueFilePath(repo),
            QueueFileName,
            (stream, token) => JsonSerializer.SerializeAsync(stream, new QueuedDocEditsDocument(edits), JsonOptions, token),
            ct);

    private string GetQueueFilePath(TargetRepo repo)
    {
        var sessionDir = sessionStore.GetSessionDirectory(repo);
        if (!PathContainment.TryResolve(sessionDir, QueueFileName, out var resolved))
        {
            throw new InvalidOperationException("Resolved queued edits sidecar path escaped the Session directory.");
        }

        return resolved;
    }
}

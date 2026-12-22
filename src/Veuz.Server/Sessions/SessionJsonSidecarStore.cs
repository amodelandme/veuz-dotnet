using System.Text.Json;
using Veuz.Server.FileSystem;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Sessions;

/// <summary>
/// Thread-safe JSON sidecar store persisted inside the external Session directory
/// (<c>&lt;sessionDir&gt;/&lt;fileName&gt;</c>), keeping every Target Repo clean (ADR-0004).
/// </summary>
internal sealed class SessionJsonSidecarStore<TDocument>(
    SessionStore sessionStore,
    string fileName) : IDisposable
    where TDocument : class
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<TResult> ReadAsync<TResult>(
        TargetRepo repo,
        Func<TDocument?, TResult> selector,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var document = await LoadUnlockedAsync(repo, ct);
            return selector(document);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<TResult> UpdateAsync<TResult>(
        TargetRepo repo,
        Func<TDocument?, (TDocument? Updated, TResult Result)> mutator,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = await LoadUnlockedAsync(repo, ct);
            var (updated, result) = mutator(current);
            if (updated is not null)
            {
                await SaveUnlockedAsync(repo, updated, ct);
            }

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<TDocument?> LoadUnlockedAsync(TargetRepo repo, CancellationToken ct)
    {
        var path = GetSidecarPath(repo);
        if (!File.Exists(path))
        {
            return null;
        }

        await using var stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<TDocument>(stream, JsonOptions, ct);
    }

    private Task SaveUnlockedAsync(TargetRepo repo, TDocument document, CancellationToken ct) =>
        AtomicFileWriter.WriteStreamAsync(
            GetSidecarPath(repo),
            fileName,
            (stream, token) => JsonSerializer.SerializeAsync(stream, document, JsonOptions, token),
            ct);

    private string GetSidecarPath(TargetRepo repo)
    {
        var sessionDir = sessionStore.GetSessionDirectory(repo);
        if (!PathContainment.TryResolve(sessionDir, fileName, out var resolved))
        {
            throw new InvalidOperationException($"Resolved sidecar path '{fileName}' escaped the Session directory.");
        }

        return resolved;
    }
}

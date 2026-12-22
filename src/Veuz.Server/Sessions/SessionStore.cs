using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Veuz.Server.FileSystem;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Sessions;

/// <summary>
/// Persisted metadata for a Session against a Target Repo, stored outside the repo (ADR-0004).
/// </summary>
public sealed record SessionMetadata(
    string SessionId,
    string RepoName,
    string RepoRootPath,
    string ActiveStageId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? ActiveRunner = null,
    string? ActiveModel = null,
    string? LastInvokedRunner = null,
    string? LastInvokedModel = null,
    IReadOnlyList<string>? SettledDecisions = null);

/// <summary>
/// Reads and writes Session metadata and canonical transcripts in a user-level external data
/// directory (<c>&lt;DataDirectory&gt;/sessions/&lt;repoKey&gt;/</c>), keeping every Target Repo
/// free of <c>veuz-dotnet</c> state (ADR-0004, ADR-0006).
/// </summary>
public sealed class SessionStore : IDisposable
{
    private const string DefaultStageId = "grill-and-adr";
    private const string DefaultRunnerId = "codex";
    private const string SessionFileName = "session.json";
    private const string TranscriptFileName = "transcript.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _dataRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SessionStore(string? configuredDataDirectory)
    {
        var rawRoot = string.IsNullOrWhiteSpace(configuredDataDirectory)
            ? GetDefaultDataDirectory()
            : configuredDataDirectory;
        Directory.CreateDirectory(rawRoot);
        _dataRoot = PathContainment.Canonicalize(rawRoot);
    }

    /// <summary>Canonical root of the external data directory.</summary>
    public string DataRoot => _dataRoot;

    /// <summary>Returns the external directory reserved for <paramref name="repo"/>'s Session files.</summary>
    public string GetSessionDirectory(TargetRepo repo) =>
        ResolveSessionPath(Path.Combine("sessions", ComputeRepoKey(repo.RootPath)));

    /// <summary>
    /// Loads the existing Session for <paramref name="repo"/> if present, or creates and
    /// persists a new Session atomically in the external data directory.
    /// </summary>
    public async Task<SessionMetadata> OpenOrCreateAsync(TargetRepo repo, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await OpenOrCreateUnlockedAsync(repo, refreshUpdatedAt: true, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SessionMetadata> LoadSessionAsync(TargetRepo repo, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await OpenOrCreateUnlockedAsync(repo, refreshUpdatedAt: false, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<TranscriptEntry>> LoadTranscriptAsync(TargetRepo repo, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return await LoadTranscriptUnlockedAsync(repo, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AppendTranscriptEntryAsync(TargetRepo repo, TranscriptEntry entry, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadTranscriptUnlockedAsync(repo, ct);
            var updated = new SessionTranscriptDocument([.. existing, entry]);
            await WriteAtomicAsync(GetTranscriptFilePath(repo), updated, TranscriptFileName, ct);
        }
        finally
        {
            _gate.Release();
        }
    }

    internal async Task<TranscriptStatusUpdateResult> UpdateTranscriptEntryStatusAsync(
        TargetRepo repo,
        string entryId,
        string status,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadTranscriptUnlockedAsync(repo, ct);
            var index = -1;
            for (var i = 0; i < existing.Count; i++)
            {
                if (string.Equals(existing[i].Id, entryId, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                return TranscriptStatusUpdateResult.NotFound();
            }

            var target = existing[index];
            if (!string.Equals(target.Role, "assistant", StringComparison.Ordinal) || target.IsError)
            {
                return TranscriptStatusUpdateResult.NotEligible();
            }

            var updatedEntry = target with { Status = status };
            var next = existing.ToArray();
            next[index] = updatedEntry;
            await WriteAtomicAsync(GetTranscriptFilePath(repo), new SessionTranscriptDocument(next), TranscriptFileName, ct);
            return TranscriptStatusUpdateResult.Updated(next);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Persists the user's selected runner/model without overwriting <c>LastInvokedRunner</c> /
    /// <c>LastInvokedModel</c>, so the next Agent Runner invocation still detects the switch and
    /// injects a structured handoff payload.
    /// </summary>
    public async Task<SessionMetadata> UpdateRunnerSelectionAsync(
        TargetRepo repo,
        string runner,
        string? model,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = await OpenOrCreateUnlockedAsync(repo, refreshUpdatedAt: false, ct);
            var updated = current with
            {
                ActiveRunner = runner,
                ActiveModel = NormalizeModel(model),
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await WriteAtomicAsync(GetSessionFilePath(repo), updated, SessionFileName, ct);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Records the runner/model actually invoked for a turn so subsequent turns know whether a
    /// mid-Session handoff is needed.
    /// </summary>
    public async Task<SessionMetadata> RecordTurnInvocationAsync(
        TargetRepo repo,
        string runner,
        string? model,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = await OpenOrCreateUnlockedAsync(repo, refreshUpdatedAt: false, ct);
            var normalizedModel = NormalizeModel(model);
            var updated = current with
            {
                ActiveRunner = runner,
                ActiveModel = normalizedModel,
                LastInvokedRunner = runner,
                LastInvokedModel = normalizedModel,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await WriteAtomicAsync(GetSessionFilePath(repo), updated, SessionFileName, ct);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<SessionMetadata> AddSettledDecisionAsync(TargetRepo repo, string decision, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var current = await OpenOrCreateUnlockedAsync(repo, refreshUpdatedAt: false, ct);
            var decisions = current.SettledDecisions is { Count: > 0 } existing
                ? [.. existing, decision]
                : new List<string> { decision };
            var updated = current with
            {
                SettledDecisions = decisions,
                UpdatedAt = DateTimeOffset.UtcNow,
            };
            await WriteAtomicAsync(GetSessionFilePath(repo), updated, SessionFileName, ct);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    public static string GetDefaultDataDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData, "veuz-dotnet");
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".local", "share", "veuz-dotnet");
    }

    private async Task<SessionMetadata> OpenOrCreateUnlockedAsync(
        TargetRepo repo,
        bool refreshUpdatedAt,
        CancellationToken ct)
    {
        var sessionFile = GetSessionFilePath(repo);
        if (File.Exists(sessionFile))
        {
            await using var readStream = File.OpenRead(sessionFile);
            var existing = await JsonSerializer.DeserializeAsync<SessionMetadata>(readStream, JsonOptions, ct);
            if (existing is not null)
            {
                if (!refreshUpdatedAt)
                {
                    return existing;
                }

                var refreshed = existing with
                {
                    RepoName = repo.Name,
                    RepoRootPath = repo.RootPath,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                await WriteAtomicAsync(sessionFile, refreshed, SessionFileName, ct);
                return refreshed;
            }
        }

        var now = DateTimeOffset.UtcNow;
        var created = new SessionMetadata(
            SessionId: Guid.NewGuid().ToString("N"),
            RepoName: repo.Name,
            RepoRootPath: repo.RootPath,
            ActiveStageId: DefaultStageId,
            CreatedAt: now,
            UpdatedAt: now,
            ActiveRunner: DefaultRunnerId);

        await WriteAtomicAsync(sessionFile, created, SessionFileName, ct);
        return created;
    }

    private async Task<IReadOnlyList<TranscriptEntry>> LoadTranscriptUnlockedAsync(TargetRepo repo, CancellationToken ct)
    {
        var transcriptFile = GetTranscriptFilePath(repo);
        if (!File.Exists(transcriptFile))
        {
            return [];
        }

        await using var stream = File.OpenRead(transcriptFile);
        var document = await JsonSerializer.DeserializeAsync<SessionTranscriptDocument>(stream, JsonOptions, ct);
        return document?.Entries ?? [];
    }

    private string GetSessionFilePath(TargetRepo repo) =>
        ResolveSessionPath(Path.Combine("sessions", ComputeRepoKey(repo.RootPath), SessionFileName));

    private string GetTranscriptFilePath(TargetRepo repo) =>
        ResolveSessionPath(Path.Combine("sessions", ComputeRepoKey(repo.RootPath), TranscriptFileName));

    private string ResolveSessionPath(string relativePath)
    {
        if (!PathContainment.TryResolve(_dataRoot, relativePath, out var resolved))
        {
            throw new InvalidOperationException("Resolved Session path escaped the data root.");
        }

        return resolved;
    }

    private static string? NormalizeModel(string? model) =>
        string.IsNullOrWhiteSpace(model) ? null : model.Trim();

    private static string ComputeRepoKey(string canonicalRootPath)
    {
        var normalized = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? canonicalRootPath.ToLowerInvariant()
            : canonicalRootPath;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash);
    }

    private static Task WriteAtomicAsync<T>(
        string destinationPath,
        T payload,
        string fileLabel,
        CancellationToken ct) =>
        AtomicFileWriter.WriteStreamAsync(
            destinationPath,
            fileLabel,
            (stream, token) => JsonSerializer.SerializeAsync(stream, payload, JsonOptions, token),
            ct);
}

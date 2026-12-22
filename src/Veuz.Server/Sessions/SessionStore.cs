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
    DateTimeOffset UpdatedAt);

/// <summary>
/// Reads and writes Session metadata in a user-level external data directory
/// (<c>&lt;DataDirectory&gt;/sessions/&lt;repoKey&gt;/session.json</c>), keeping every
/// Target Repo free of <c>veuz-dotnet</c> state.
/// </summary>
public sealed class SessionStore
{
    private const string DefaultStageId = "grill-and-adr";
    private const string SessionFileName = "session.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _dataRoot;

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
    public string GetSessionDirectory(TargetRepo repo)
    {
        var relative = Path.Combine("sessions", ComputeRepoKey(repo.RootPath));
        if (!PathContainment.TryResolve(_dataRoot, relative, out var resolved))
        {
            throw new InvalidOperationException("Resolved Session directory escaped the data root.");
        }

        return resolved;
    }

    /// <summary>
    /// Loads the existing Session for <paramref name="repo"/> if present, or creates and
    /// persists a new Session atomically in the external data directory.
    /// </summary>
    public async Task<SessionMetadata> OpenOrCreateAsync(TargetRepo repo, CancellationToken ct)
    {
        var sessionFile = GetSessionFilePath(repo);
        if (File.Exists(sessionFile))
        {
            await using var readStream = File.OpenRead(sessionFile);
            var existing = await JsonSerializer.DeserializeAsync<SessionMetadata>(readStream, JsonOptions, ct);
            if (existing is not null)
            {
                var refreshed = existing with
                {
                    RepoName = repo.Name,
                    RepoRootPath = repo.RootPath,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                await WriteAtomicAsync(sessionFile, refreshed, ct);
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
            UpdatedAt: now);

        await WriteAtomicAsync(sessionFile, created, ct);
        return created;
    }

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

    private string GetSessionFilePath(TargetRepo repo)
    {
        var relative = Path.Combine("sessions", ComputeRepoKey(repo.RootPath), SessionFileName);
        if (!PathContainment.TryResolve(_dataRoot, relative, out var resolved))
        {
            throw new InvalidOperationException("Resolved Session file escaped the data root.");
        }

        return resolved;
    }

    private static string ComputeRepoKey(string canonicalRootPath)
    {
        var normalized = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? canonicalRootPath.ToLowerInvariant()
            : canonicalRootPath;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash);
    }

    private static async Task WriteAtomicAsync(string destinationPath, SessionMetadata metadata, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{SessionFileName}.{Guid.NewGuid():N}.tmp");
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(stream, metadata, JsonOptions, ct);
            }

            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort temp cleanup.
        }
    }
}

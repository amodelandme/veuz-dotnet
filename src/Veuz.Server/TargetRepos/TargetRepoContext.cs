using Veuz.Server.Sessions;

namespace Veuz.Server.TargetRepos;

/// <summary>Atomic snapshot of the active Target Repo and its external Session metadata.</summary>
public sealed record TargetRepoSnapshot(TargetRepo? Repo, SessionMetadata? Session);

/// <summary>
/// Thread-safe holder for the active Target Repo and its external Session metadata.
/// A singleton so the Repo Picker can switch repositories without restarting the server.
/// </summary>
public sealed class TargetRepoContext(TargetRepo? current = null, SessionMetadata? currentSession = null)
{
    internal event Action<TargetRepo>? Opened;
    private readonly Lock _gate = new();
    private TargetRepo? _current = current;
    private SessionMetadata? _currentSession = currentSession;

    /// <summary>The open Target Repo, or <c>null</c> when launched outside a git repository.</summary>
    public TargetRepo? Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Returns both the active Target Repo and its Session metadata under one lock.</summary>
    public TargetRepoSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new TargetRepoSnapshot(_current, _currentSession);
        }
    }

    /// <summary>Atomically switches the active Target Repo and its Session metadata.</summary>
    public void Switch(TargetRepo repo, SessionMetadata session)
    {
        lock (_gate)
        {
            _current = repo;
            _currentSession = session;
            Opened?.Invoke(repo);
        }
    }

    /// <summary>
    /// Updates the stored Session metadata only if <paramref name="repo"/> is still the active
    /// Target Repo, preventing stale async completions from reverting a repo switch.
    /// </summary>
    public void TryUpdateSession(TargetRepo repo, SessionMetadata session)
    {
        lock (_gate)
        {
            if (_current is not null && string.Equals(_current.RootPath, repo.RootPath, StringComparison.Ordinal))
            {
                _currentSession = session;
            }
        }
    }
}

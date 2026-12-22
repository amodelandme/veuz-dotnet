using System.Threading.Channels;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

/// <summary>Event emitted over SSE when a watched Target Repo document changes on disk.</summary>
public sealed record DocChangedEvent(string Path, string ChangeType);

/// <summary>
/// Watches <c>GLOSSARY.md</c> and Markdown files under <c>docs/</c> or <c>Docs/</c> inside the
/// active Target Repo and broadcasts debounced change notifications to SSE subscribers.
/// </summary>
internal sealed class DocWatchService : IDisposable
{
    private static readonly TimeSpan DebounceWindow = TimeSpan.FromMilliseconds(80);

    private readonly Lock _gate = new();
    private readonly List<Subscriber> _subscribers = [];
    private readonly Dictionary<string, Timer> _pendingTimers = new(StringComparer.Ordinal);
    private FileSystemWatcher? _watcher;
    private string? _watchedRoot;
    private TargetRepo? _watchedRepo;
    private bool _disposed;

    public DocSubscription Subscribe(TargetRepo repo)
    {
        var channel = Channel.CreateBounded<DocChangedEvent>(new BoundedChannelOptions(32)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest,
        });
        var subscriber = new Subscriber(channel);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            EnsureWatcherLocked(repo);
            _subscribers.Add(subscriber);
        }

        return new DocSubscription(channel.Reader, () => RemoveSubscriber(subscriber));
    }

    public void EnsureWatching(TargetRepo repo)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            EnsureWatcherLocked(repo);
        }
    }

    public void Dispose()
    {
        List<Timer> timers;
        List<Subscriber> subscribers;
        FileSystemWatcher? watcher;

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            watcher = _watcher;
            _watcher = null;
            _watchedRoot = null;
            _watchedRepo = null;
            timers = [.. _pendingTimers.Values];
            _pendingTimers.Clear();
            subscribers = [.. _subscribers];
            _subscribers.Clear();
        }

        watcher?.Dispose();
        foreach (var timer in timers)
        {
            timer.Dispose();
        }

        foreach (var subscriber in subscribers)
        {
            subscriber.Channel.Writer.TryComplete();
        }
    }

    private void EnsureWatcherLocked(TargetRepo repo)
    {
        if (string.Equals(_watchedRoot, repo.RootPath, StringComparison.Ordinal))
        {
            return;
        }

        _watcher?.Dispose();
        foreach (var timer in _pendingTimers.Values)
        {
            timer.Dispose();
        }

        _pendingTimers.Clear();

        _watchedRoot = repo.RootPath;
        _watchedRepo = repo;

        var watcher = new FileSystemWatcher(repo.RootPath)
        {
            Filter = "*.md",
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
        };

        watcher.Changed += OnFileEvent;
        watcher.Created += OnFileEvent;
        watcher.Deleted += OnFileEvent;
        watcher.Renamed += OnRenamedEvent;
        watcher.EnableRaisingEvents = true;

        _watcher = watcher;
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        var changeType = e.ChangeType switch
        {
            WatcherChangeTypes.Created => "created",
            WatcherChangeTypes.Deleted => "deleted",
            _ => "changed",
        };
        ScheduleNotification(e.FullPath, changeType);
    }

    private void OnRenamedEvent(object sender, RenamedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.OldFullPath))
        {
            ScheduleNotification(e.OldFullPath, "deleted");
        }

        ScheduleNotification(e.FullPath, "created");
    }

    private void ScheduleNotification(string fullPath, string changeType)
    {
        TargetRepo? repo;
        lock (_gate)
        {
            if (_disposed || _watchedRepo is null)
            {
                return;
            }

            repo = _watchedRepo;
        }

        var rawRelative = Path.GetRelativePath(repo.RootPath, fullPath).Replace(Path.DirectorySeparatorChar, '/');
        if (!TargetRepoDocs.IsAllowedDocRelativePath(rawRelative))
        {
            return;
        }

        // Skip symlinks pointing outside the Target Repo if the file exists.
        if (File.Exists(fullPath) && !repo.TryResolvePath(rawRelative, out _))
        {
            return;
        }

        var evt = new DocChangedEvent(rawRelative, changeType);
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (_pendingTimers.TryGetValue(rawRelative, out var existing))
            {
                existing.Dispose();
            }

            _pendingTimers[rawRelative] = new Timer(
                static state =>
                {
                    var (service, changed) = ((DocWatchService, DocChangedEvent))state!;
                    service.FlushNotification(changed);
                },
                (this, evt),
                DebounceWindow,
                Timeout.InfiniteTimeSpan);
        }
    }

    private void FlushNotification(DocChangedEvent changed)
    {
        Subscriber[] snapshot;
        lock (_gate)
        {
            if (_pendingTimers.Remove(changed.Path, out var timer))
            {
                timer.Dispose();
            }

            if (_disposed || _subscribers.Count == 0)
            {
                return;
            }

            snapshot = [.. _subscribers];
        }

        foreach (var subscriber in snapshot)
        {
            subscriber.Channel.Writer.TryWrite(changed);
        }
    }

    private void RemoveSubscriber(Subscriber subscriber)
    {
        lock (_gate)
        {
            _subscribers.Remove(subscriber);
        }

        subscriber.Channel.Writer.TryComplete();
    }

    private sealed record Subscriber(Channel<DocChangedEvent> Channel);
}

internal sealed class DocSubscription(ChannelReader<DocChangedEvent> reader, Action onDispose) : IDisposable
{
    public ChannelReader<DocChangedEvent> Reader => reader;

    public void Dispose() => onDispose();
}

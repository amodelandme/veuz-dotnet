using System.Text.Json;
using Veuz.Server.FileSystem;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

/// <summary>A single message inside a block-anchored ADR / GLOSSARY comment thread.</summary>
public sealed record DocCommentMessage(
    string Id,
    string Author,
    string Body,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt = null);

/// <summary>
/// A Google-Docs/PR-style inline comment thread anchored to a Markdown block in a Target Repo
/// document, persisted exclusively in the external Session directory (ADR-0004).
/// </summary>
public sealed record DocCommentThread(
    string Id,
    string DocPath,
    string BlockId,
    string? HeadingPath,
    string? BlockExcerpt,
    string Status,
    IReadOnlyList<DocCommentMessage> Messages,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>An unsent user comment message on an open ADR/GLOSSARY thread.</summary>
public sealed record QueuedDocComment(
    string ThreadId,
    string MessageId,
    string DocPath,
    string? HeadingPath,
    string? BlockExcerpt,
    string Body);

/// <summary>Persisted sidecar wrapper stored at <c>&lt;sessionDir&gt;/comments.json</c>.</summary>
internal sealed record DocCommentsDocument(IReadOnlyList<DocCommentThread> Threads);

/// <summary>
/// Persists block-anchored inline ADR / <c>GLOSSARY.md</c> comment threads in external Session
/// sidecars so zero comment metadata is ever written into any Target Repo (ADR-0004).
/// </summary>
internal sealed class DocCommentStore(SessionStore sessionStore) : IDisposable
{
    private const string CommentsFileName = "comments.json";
    private const int MaxExcerptLength = 160;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<IReadOnlyList<DocCommentThread>> ListAsync(
        TargetRepo repo,
        string? docPath,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var threads = await LoadUnlockedAsync(repo, ct);
            if (string.IsNullOrWhiteSpace(docPath))
            {
                return threads;
            }

            return threads
                .Where(t => string.Equals(t.DocPath, docPath, StringComparison.Ordinal))
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocCommentThread> CreateAsync(
        TargetRepo repo,
        string docPath,
        string blockId,
        string? headingPath,
        string? blockExcerpt,
        string body,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadUnlockedAsync(repo, ct);
            var now = DateTimeOffset.UtcNow;
            var message = new DocCommentMessage(
                Id: Guid.NewGuid().ToString("N"),
                Author: "user",
                Body: body.Trim(),
                CreatedAt: now);

            var thread = new DocCommentThread(
                Id: Guid.NewGuid().ToString("N"),
                DocPath: docPath,
                BlockId: blockId.Trim(),
                HeadingPath: NormalizeOptional(headingPath),
                BlockExcerpt: TruncateOptional(blockExcerpt, MaxExcerptLength),
                Status: "open",
                Messages: [message],
                CreatedAt: now,
                UpdatedAt: now);

            await SaveUnlockedAsync(repo, [.. existing, thread], ct);
            return thread;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocCommentThread?> AddReplyAsync(
        TargetRepo repo,
        string threadId,
        string body,
        string author,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadUnlockedAsync(repo, ct);
            var index = FindThreadIndex(existing, threadId);
            if (index < 0)
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            var reply = new DocCommentMessage(
                Id: Guid.NewGuid().ToString("N"),
                Author: author,
                Body: body.Trim(),
                CreatedAt: now,
                SentAt: string.Equals(author, "agent", StringComparison.Ordinal) ? now : null);

            var target = existing[index];
            var updated = target with
            {
                Messages = [.. target.Messages, reply],
                UpdatedAt = now,
            };

            var next = existing.ToArray();
            next[index] = updated;
            await SaveUnlockedAsync(repo, next, ct);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<DocCommentThread?> UpdateStatusAsync(
        TargetRepo repo,
        string threadId,
        string status,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var existing = await LoadUnlockedAsync(repo, ct);
            var index = FindThreadIndex(existing, threadId);
            if (index < 0)
            {
                return null;
            }

            var target = existing[index];
            var updated = target with
            {
                Status = status,
                UpdatedAt = DateTimeOffset.UtcNow,
            };

            var next = existing.ToArray();
            next[index] = updated;
            await SaveUnlockedAsync(repo, next, ct);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<QueuedDocComment>> ListUnsentOpenCommentsAsync(
        TargetRepo repo,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var threads = await LoadUnlockedAsync(repo, ct);
            var unsent = new List<QueuedDocComment>();
            foreach (var thread in threads)
            {
                if (!string.Equals(thread.Status, "open", StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var message in thread.Messages)
                {
                    if (string.Equals(message.Author, "user", StringComparison.Ordinal) && message.SentAt is null)
                    {
                        unsent.Add(new QueuedDocComment(
                            thread.Id,
                            message.Id,
                            thread.DocPath,
                            thread.HeadingPath,
                            thread.BlockExcerpt,
                            message.Body));
                    }
                }
            }

            return unsent;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MarkMessagesSentAsync(
        TargetRepo repo,
        IReadOnlyCollection<string> messageIds,
        CancellationToken ct)
    {
        if (messageIds.Count == 0)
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

            var idSet = new HashSet<string>(messageIds, StringComparer.Ordinal);
            var now = DateTimeOffset.UtcNow;
            var changed = false;
            var updatedThreads = new DocCommentThread[existing.Count];

            for (var i = 0; i < existing.Count; i++)
            {
                var thread = existing[i];
                var threadChanged = false;
                var updatedMessages = new DocCommentMessage[thread.Messages.Count];
                for (var j = 0; j < thread.Messages.Count; j++)
                {
                    var message = thread.Messages[j];
                    if (message.SentAt is null && idSet.Contains(message.Id))
                    {
                        updatedMessages[j] = message with { SentAt = now };
                        threadChanged = true;
                        changed = true;
                    }
                    else
                    {
                        updatedMessages[j] = message;
                    }
                }

                updatedThreads[i] = threadChanged
                    ? thread with { Messages = updatedMessages, UpdatedAt = now }
                    : thread;
            }

            if (changed)
            {
                await SaveUnlockedAsync(repo, updatedThreads, ct);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose() => _gate.Dispose();

    private async Task<IReadOnlyList<DocCommentThread>> LoadUnlockedAsync(TargetRepo repo, CancellationToken ct)
    {
        var path = GetCommentsFilePath(repo);
        if (!File.Exists(path))
        {
            return [];
        }

        await using var stream = File.OpenRead(path);
        var document = await JsonSerializer.DeserializeAsync<DocCommentsDocument>(stream, JsonOptions, ct);
        return document?.Threads ?? [];
    }

    private Task SaveUnlockedAsync(TargetRepo repo, IReadOnlyList<DocCommentThread> threads, CancellationToken ct) =>
        AtomicFileWriter.WriteStreamAsync(
            GetCommentsFilePath(repo),
            CommentsFileName,
            (stream, token) => JsonSerializer.SerializeAsync(stream, new DocCommentsDocument(threads), JsonOptions, token),
            ct);

    private string GetCommentsFilePath(TargetRepo repo)
    {
        var sessionDir = sessionStore.GetSessionDirectory(repo);
        if (!PathContainment.TryResolve(sessionDir, CommentsFileName, out var resolved))
        {
            throw new InvalidOperationException("Resolved comments sidecar path escaped the Session directory.");
        }

        return resolved;
    }

    private static int FindThreadIndex(IReadOnlyList<DocCommentThread> threads, string threadId)
    {
        for (var i = 0; i < threads.Count; i++)
        {
            if (string.Equals(threads[i].Id, threadId, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? TruncateOptional(string? value, int maxLength)
    {
        var normalized = NormalizeOptional(value);
        if (normalized is null)
        {
            return null;
        }

        return normalized.Length <= maxLength ? normalized : $"{normalized[..maxLength]}…";
    }
}

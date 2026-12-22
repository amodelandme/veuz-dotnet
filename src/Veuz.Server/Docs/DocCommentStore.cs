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

internal sealed record DocCommentsDocument(IReadOnlyList<DocCommentThread> Threads);

/// <summary>
/// Persists block-anchored inline ADR / <c>GLOSSARY.md</c> comment threads in external Session
/// sidecars so zero comment metadata is ever written into any Target Repo (ADR-0004).
/// </summary>
internal sealed class DocCommentStore(SessionStore sessionStore) : IDisposable
{
    public const string OpenStatus = "open";
    public const string ResolvedStatus = "resolved";
    public const string UserAuthor = "user";
    public const string AgentAuthor = "agent";

    private const int MaxExcerptLength = 160;
    private readonly SessionJsonSidecarStore<DocCommentsDocument> _sidecar = new(sessionStore, "comments.json");

    public Task<IReadOnlyList<DocCommentThread>> ListAsync(
        TargetRepo repo,
        string? docPath,
        CancellationToken ct) =>
        _sidecar.ReadAsync<IReadOnlyList<DocCommentThread>>(
            repo,
            doc =>
            {
                var threads = doc?.Threads ?? [];
                return string.IsNullOrWhiteSpace(docPath)
                    ? threads
                    : threads.Where(t => string.Equals(t.DocPath, docPath, StringComparison.Ordinal)).ToArray();
            },
            ct);

    public Task<DocCommentThread> CreateAsync(
        TargetRepo repo,
        string docPath,
        string blockId,
        string? headingPath,
        string? blockExcerpt,
        string body,
        CancellationToken ct) =>
        _sidecar.UpdateAsync(
            repo,
            doc =>
            {
                var existing = doc?.Threads ?? [];
                var now = DateTimeOffset.UtcNow;
                var message = new DocCommentMessage(
                    Id: Guid.NewGuid().ToString("N"),
                    Author: UserAuthor,
                    Body: body.Trim(),
                    CreatedAt: now);

                var thread = new DocCommentThread(
                    Id: Guid.NewGuid().ToString("N"),
                    DocPath: docPath,
                    BlockId: blockId.Trim(),
                    HeadingPath: NormalizeOptional(headingPath),
                    BlockExcerpt: TruncateOptional(blockExcerpt, MaxExcerptLength),
                    Status: OpenStatus,
                    Messages: [message],
                    CreatedAt: now,
                    UpdatedAt: now);

                return (new DocCommentsDocument([.. existing, thread]), thread);
            },
            ct);

    public Task<DocCommentThread?> AddReplyAsync(
        TargetRepo repo,
        string threadId,
        string body,
        string author,
        CancellationToken ct) =>
        _sidecar.UpdateAsync<DocCommentThread?>(
            repo,
            doc =>
            {
                var existing = doc?.Threads ?? [];
                var index = FindThreadIndex(existing, threadId);
                if (index < 0)
                {
                    return (null, null);
                }

                var now = DateTimeOffset.UtcNow;
                var reply = new DocCommentMessage(
                    Id: Guid.NewGuid().ToString("N"),
                    Author: author,
                    Body: body.Trim(),
                    CreatedAt: now,
                    SentAt: string.Equals(author, AgentAuthor, StringComparison.Ordinal) ? now : null);

                var target = existing[index];
                var updated = target with
                {
                    Messages = [.. target.Messages, reply],
                    UpdatedAt = now,
                };

                var next = existing.ToArray();
                next[index] = updated;
                return (new DocCommentsDocument(next), updated);
            },
            ct);

    public Task<DocCommentThread?> UpdateStatusAsync(
        TargetRepo repo,
        string threadId,
        string status,
        CancellationToken ct) =>
        _sidecar.UpdateAsync<DocCommentThread?>(
            repo,
            doc =>
            {
                var existing = doc?.Threads ?? [];
                var index = FindThreadIndex(existing, threadId);
                if (index < 0)
                {
                    return (null, null);
                }

                var target = existing[index];
                var updated = target with
                {
                    Status = status,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };

                var next = existing.ToArray();
                next[index] = updated;
                return (new DocCommentsDocument(next), updated);
            },
            ct);

    public Task<IReadOnlyList<QueuedDocComment>> ListUnsentOpenCommentsAsync(
        TargetRepo repo,
        CancellationToken ct) =>
        _sidecar.ReadAsync<IReadOnlyList<QueuedDocComment>>(
            repo,
            doc =>
            {
                var threads = doc?.Threads ?? [];
                var unsent = new List<QueuedDocComment>();
                foreach (var thread in threads)
                {
                    if (!string.Equals(thread.Status, OpenStatus, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    foreach (var message in thread.Messages)
                    {
                        if (string.Equals(message.Author, UserAuthor, StringComparison.Ordinal) && message.SentAt is null)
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
            },
            ct);

    public Task MarkMessagesSentAsync(
        TargetRepo repo,
        IReadOnlyCollection<string> messageIds,
        CancellationToken ct)
    {
        if (messageIds.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _sidecar.UpdateAsync(
            repo,
            doc =>
            {
                var existing = doc?.Threads ?? [];
                if (existing.Count == 0)
                {
                    return (null, false);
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

                return changed ? (new DocCommentsDocument(updatedThreads), true) : (null, false);
            },
            ct);
    }

    public void Dispose() => _sidecar.Dispose();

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

using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

/// <summary>
/// An unsent raw ADR / GLOSSARY edit tracked externally for Stage 1 Live Send.
/// Preserves the pre-queue <see cref="BaselineContent"/> so multiple saves before Live Send
/// produce a cumulative diff (and reverting removes the entry), and tags each save with a
/// <see cref="RevisionId"/> so edits saved during a streaming turn are never cleared by that turn.
/// </summary>
public sealed record QueuedDocEdit(
    string RevisionId,
    string DocPath,
    string BaselineContent,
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
    private readonly SessionJsonSidecarStore<QueuedDocEditsDocument> _sidecar = new(sessionStore, "queued-edits.json");

    public Task<IReadOnlyList<QueuedDocEdit>> ListAsync(TargetRepo repo, CancellationToken ct) =>
        _sidecar.ReadAsync<IReadOnlyList<QueuedDocEdit>>(repo, doc => doc?.Edits ?? [], ct);

    public Task RecordEditAsync(
        TargetRepo repo,
        string docPath,
        string previousContent,
        string newContent,
        CancellationToken ct) =>
        _sidecar.UpdateAsync(
            repo,
            doc =>
            {
                var existing = doc?.Edits ?? [];
                var prior = existing.FirstOrDefault(e => string.Equals(e.DocPath, docPath, StringComparison.Ordinal));
                var baseline = prior?.BaselineContent ?? previousContent;
                var cumulativeDiff = UnifiedDiff.Create(docPath, baseline, newContent);

                var others = existing
                    .Where(e => !string.Equals(e.DocPath, docPath, StringComparison.Ordinal));

                if (string.IsNullOrEmpty(cumulativeDiff))
                {
                    if (prior is null)
                    {
                        return (null, false);
                    }

                    return (new QueuedDocEditsDocument(others.ToArray()), true);
                }

                var updated = new QueuedDocEdit(
                    RevisionId: Guid.NewGuid().ToString("N"),
                    DocPath: docPath,
                    BaselineContent: baseline,
                    Diff: cumulativeDiff,
                    UpdatedAt: DateTimeOffset.UtcNow);

                return (new QueuedDocEditsDocument(others.Append(updated).ToArray()), true);
            },
            ct);

    /// <summary>
    /// Clears only queued edits whose <see cref="QueuedDocEdit.RevisionId"/> matches the snapshot
    /// sent to the Agent Runner, preserving any newer edits saved while the turn was streaming.
    /// </summary>
    public Task ClearMatchingRevisionsAsync(
        TargetRepo repo,
        IReadOnlyDictionary<string, string> sentEditRevisions,
        CancellationToken ct)
    {
        if (sentEditRevisions.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _sidecar.UpdateAsync(
            repo,
            doc =>
            {
                var existing = doc?.Edits ?? [];
                if (existing.Count == 0)
                {
                    return (null, false);
                }

                var remaining = existing
                    .Where(e =>
                        !sentEditRevisions.TryGetValue(e.DocPath, out var sentRevision)
                        || !string.Equals(e.RevisionId, sentRevision, StringComparison.Ordinal))
                    .ToArray();

                return remaining.Length == existing.Count
                    ? (null, false)
                    : (new QueuedDocEditsDocument(remaining), true);
            },
            ct);
    }

    public void Dispose() => _sidecar.Dispose();
}

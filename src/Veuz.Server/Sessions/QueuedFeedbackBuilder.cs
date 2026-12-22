using System.Text;
using Veuz.Server.Docs;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Sessions;

/// <summary>Summary of unsent Stage 1 comments and raw ADR edits surfaced to the UI.</summary>
internal sealed record QueuedChangesSummary(
    int CommentsCount,
    int EditsCount,
    IReadOnlyList<string> QueuedEditPaths);

/// <summary>Snapshot of unsent Stage 1 comments and ADR edits batched into a Live Send turn.</summary>
internal sealed record QueuedFeedbackBatch(
    string Payload,
    string SummaryLabel,
    IReadOnlyList<string> CommentMessageIds,
    IReadOnlyDictionary<string, string> EditRevisions);

/// <summary>
/// Cohesive facade over Stage 1's external comment and edit queues, narrowing the seam injected
/// into <see cref="SessionEndpoints"/> and <see cref="AgentRunners.AgentRunnerEndpoints"/>.
/// </summary>
internal sealed class Stage1FeedbackQueue(
    DocCommentStore commentStore,
    DocEditQueueStore editQueueStore)
{
    public async Task<QueuedChangesSummary> GetSummaryAsync(TargetRepo repo, CancellationToken ct)
    {
        var unsentComments = await commentStore.ListUnsentOpenCommentsAsync(repo, ct);
        var queuedEdits = await editQueueStore.ListAsync(repo, ct);
        var editPaths = queuedEdits.Select(e => e.DocPath).ToArray();
        return new QueuedChangesSummary(unsentComments.Count, editPaths.Length, editPaths);
    }

    public async Task<QueuedFeedbackBatch?> SnapshotBatchAsync(TargetRepo repo, CancellationToken ct)
    {
        var unsentComments = await commentStore.ListUnsentOpenCommentsAsync(repo, ct);
        var queuedEdits = await editQueueStore.ListAsync(repo, ct);
        return QueuedFeedbackBuilder.Build(unsentComments, queuedEdits);
    }

    public async Task MarkBatchSentAsync(TargetRepo repo, QueuedFeedbackBatch batch, CancellationToken ct)
    {
        await commentStore.MarkMessagesSentAsync(repo, batch.CommentMessageIds, ct);
        await editQueueStore.ClearMatchingRevisionsAsync(repo, batch.EditRevisions, ct);
    }
}

/// <summary>
/// Composes queued Stage 1 inline ADR comments and raw edit diffs into a structured context
/// block for the active Agent Runner without touching any files in the Target Repo.
/// </summary>
internal static class QueuedFeedbackBuilder
{
    public static QueuedFeedbackBatch? Build(
        IReadOnlyList<QueuedDocComment> comments,
        IReadOnlyList<QueuedDocEdit> edits)
    {
        if (comments.Count == 0 && edits.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("## Queued Stage 1 Feedback");
        builder.AppendLine("Address the inline ADR/GLOSSARY comments and raw document edits below.");

        if (comments.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Inline ADR Comments");
            foreach (var comment in comments)
            {
                builder.Append("- **").Append(comment.DocPath).Append("**");
                if (!string.IsNullOrWhiteSpace(comment.HeadingPath))
                {
                    builder.Append(" (").Append(comment.HeadingPath).Append(')');
                }

                builder.Append(": ").AppendLine(comment.Body);
                if (!string.IsNullOrWhiteSpace(comment.BlockExcerpt))
                {
                    builder.Append("  Anchored block: ").AppendLine(FormatInlineCodeSpan(comment.BlockExcerpt));
                }
            }
        }

        if (edits.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Queued ADR Edits");
            foreach (var edit in edits)
            {
                var diffBody = edit.Diff.TrimEnd();
                var fence = ComputeFence(diffBody);
                builder.Append("#### ").AppendLine(edit.DocPath);
                builder.Append(fence).AppendLine("diff");
                builder.AppendLine(diffBody);
                builder.AppendLine(fence);
            }
        }

        var summary = FormatSummary(comments.Count, edits.Count);
        var messageIds = comments.Select(c => c.MessageId).ToArray();
        var editRevisions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var edit in edits)
        {
            editRevisions[edit.DocPath] = edit.RevisionId;
        }

        return new QueuedFeedbackBatch(builder.ToString().TrimEnd(), summary, messageIds, editRevisions);
    }

    public static string FormatSummary(int commentsCount, int editsCount)
    {
        var commentWord = commentsCount == 1 ? "comment" : "comments";
        var editWord = editsCount == 1 ? "edit" : "edits";
        return $"{commentsCount} {commentWord} · {editsCount} {editWord}";
    }

    private static string ComputeFence(string content)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var ch in content)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > longestRun)
                {
                    longestRun = currentRun;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        return new string('`', Math.Max(3, longestRun + 1));
    }

    private static string FormatInlineCodeSpan(string value)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var ch in value)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > longestRun)
                {
                    longestRun = currentRun;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        var delimiter = new string('`', longestRun + 1);
        var needsPadding = value.StartsWith('`') || value.EndsWith('`');
        return needsPadding ? $"{delimiter} {value} {delimiter}" : $"{delimiter}{value}{delimiter}";
    }
}

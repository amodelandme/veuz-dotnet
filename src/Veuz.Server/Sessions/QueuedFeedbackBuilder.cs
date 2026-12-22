using System.Text;
using Veuz.Server.Docs;

namespace Veuz.Server.Sessions;

/// <summary>Snapshot of unsent Stage 1 comments and ADR edits batched into a Live Send turn.</summary>
internal sealed record QueuedFeedbackBatch(
    string Payload,
    string SummaryLabel,
    IReadOnlyList<string> CommentMessageIds,
    IReadOnlyList<string> EditDocPaths);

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
                    builder.Append("  Anchored block: `").Append(comment.BlockExcerpt).AppendLine("`");
                }
            }
        }

        if (edits.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Queued ADR Edits");
            foreach (var edit in edits)
            {
                builder.Append("#### ").AppendLine(edit.DocPath);
                builder.AppendLine("```diff");
                builder.AppendLine(edit.Diff.TrimEnd());
                builder.AppendLine("```");
            }
        }

        var summary = FormatSummary(comments.Count, edits.Count);
        var messageIds = comments.Select(c => c.MessageId).ToArray();
        var editPaths = edits.Select(e => e.DocPath).Distinct(StringComparer.Ordinal).ToArray();
        return new QueuedFeedbackBatch(builder.ToString().TrimEnd(), summary, messageIds, editPaths);
    }

    public static string FormatSummary(int commentsCount, int editsCount)
    {
        var commentWord = commentsCount == 1 ? "comment" : "comments";
        var editWord = editsCount == 1 ? "edit" : "edits";
        return $"{commentsCount} {commentWord} · {editsCount} {editWord}";
    }
}

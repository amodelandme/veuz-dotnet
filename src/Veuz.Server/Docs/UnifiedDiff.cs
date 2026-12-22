using System.Text;

namespace Veuz.Server.Docs;

/// <summary>
/// Generates standard unified diffs in memory without writing temporary files into the Target Repo.
/// </summary>
internal static class UnifiedDiff
{
    private const int ContextLines = 3;

    public static string ForNewFile(string relativePath, string content)
    {
        var lines = SplitLines(content);
        if (lines.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.AppendLine("--- /dev/null");
        builder.Append("+++ b/").AppendLine(relativePath);
        builder.Append("@@ -0,0 +1,").Append(lines.Count).AppendLine(" @@");
        foreach (var line in lines)
        {
            builder.Append('+').AppendLine(line);
        }

        return builder.ToString();
    }

    public static string Create(string relativePath, string original, string modified)
    {
        if (string.Equals(original, modified, StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var oldLines = SplitLines(original);
        var newLines = SplitLines(modified);
        var ops = ComputeEditScript(oldLines, newLines);

        if (!ops.Any(op => op.Kind != EditKind.Equal))
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        builder.Append("--- a/").AppendLine(relativePath);
        builder.Append("+++ b/").AppendLine(relativePath);

        var hunks = BuildHunks(ops);
        foreach (var (start, end) in hunks)
        {
            var oldStart = ops[start].OldLine;
            var newStart = ops[start].NewLine;
            var oldCount = 0;
            var newCount = 0;
            for (var i = start; i <= end; i++)
            {
                if (ops[i].Kind is EditKind.Equal or EditKind.Delete)
                {
                    oldCount++;
                }

                if (ops[i].Kind is EditKind.Equal or EditKind.Insert)
                {
                    newCount++;
                }
            }

            builder.Append("@@ -")
                .Append(oldCount == 0 ? oldStart - 1 : oldStart)
                .Append(',')
                .Append(oldCount)
                .Append(" +")
                .Append(newCount == 0 ? newStart - 1 : newStart)
                .Append(',')
                .Append(newCount)
                .AppendLine(" @@");

            for (var i = start; i <= end; i++)
            {
                var op = ops[i];
                var prefix = op.Kind switch
                {
                    EditKind.Equal => ' ',
                    EditKind.Delete => '-',
                    EditKind.Insert => '+',
                    _ => ' ',
                };
                builder.Append(prefix).AppendLine(op.Text);
            }
        }

        return builder.ToString();
    }

    private static List<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var lines = normalized.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static List<EditOp> ComputeEditScript(List<string> oldLines, List<string> newLines)
    {
        // Trim shared prefix and suffix to keep the LCS table small for typical ADR edits.
        var prefix = 0;
        while (prefix < oldLines.Count && prefix < newLines.Count && oldLines[prefix] == newLines[prefix])
        {
            prefix++;
        }

        var oldEnd = oldLines.Count;
        var newEnd = newLines.Count;
        while (oldEnd > prefix && newEnd > prefix && oldLines[oldEnd - 1] == newLines[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }

        var ops = new List<EditOp>(oldLines.Count + newLines.Count);
        for (var i = 0; i < prefix; i++)
        {
            ops.Add(new EditOp(EditKind.Equal, oldLines[i], i + 1, i + 1));
        }

        var midOld = oldEnd - prefix;
        var midNew = newEnd - prefix;

        // Guard against huge quadratic DP tables on giant generated docs.
        if ((long)midOld * midNew > 400_000)
        {
            for (var i = 0; i < midOld; i++)
            {
                ops.Add(new EditOp(EditKind.Delete, oldLines[prefix + i], prefix + i + 1, prefix + 1));
            }

            for (var j = 0; j < midNew; j++)
            {
                ops.Add(new EditOp(EditKind.Insert, newLines[prefix + j], oldEnd + 1, prefix + j + 1));
            }
        }
        else
        {
            var dp = new int[midOld + 1, midNew + 1];
            for (var i = midOld - 1; i >= 0; i--)
            {
                for (var j = midNew - 1; j >= 0; j--)
                {
                    dp[i, j] = oldLines[prefix + i] == newLines[prefix + j]
                        ? dp[i + 1, j + 1] + 1
                        : Math.Max(dp[i + 1, j], dp[i, j + 1]);
                }
            }

            int oi = 0, ni = 0;
            while (oi < midOld && ni < midNew)
            {
                if (oldLines[prefix + oi] == newLines[prefix + ni])
                {
                    ops.Add(new EditOp(EditKind.Equal, oldLines[prefix + oi], prefix + oi + 1, prefix + ni + 1));
                    oi++;
                    ni++;
                }
                else if (dp[oi + 1, ni] >= dp[oi, ni + 1])
                {
                    ops.Add(new EditOp(EditKind.Delete, oldLines[prefix + oi], prefix + oi + 1, prefix + ni + 1));
                    oi++;
                }
                else
                {
                    ops.Add(new EditOp(EditKind.Insert, newLines[prefix + ni], prefix + oi + 1, prefix + ni + 1));
                    ni++;
                }
            }

            while (oi < midOld)
            {
                ops.Add(new EditOp(EditKind.Delete, oldLines[prefix + oi], prefix + oi + 1, prefix + ni + 1));
                oi++;
            }

            while (ni < midNew)
            {
                ops.Add(new EditOp(EditKind.Insert, newLines[prefix + ni], prefix + oi + 1, prefix + ni + 1));
                ni++;
            }
        }

        for (var k = 0; k < oldLines.Count - oldEnd; k++)
        {
            ops.Add(new EditOp(EditKind.Equal, oldLines[oldEnd + k], oldEnd + k + 1, newEnd + k + 1));
        }

        return ops;
    }

    private static List<(int Start, int End)> BuildHunks(List<EditOp> ops)
    {
        var hunks = new List<(int Start, int End)>();
        var i = 0;
        while (i < ops.Count)
        {
            if (ops[i].Kind == EditKind.Equal)
            {
                i++;
                continue;
            }

            var start = Math.Max(0, i - ContextLines);
            var end = i;
            while (end < ops.Count)
            {
                if (ops[end].Kind != EditKind.Equal)
                {
                    end++;
                    continue;
                }

                var nextChange = end;
                while (nextChange < ops.Count && ops[nextChange].Kind == EditKind.Equal && nextChange - end <= ContextLines * 2)
                {
                    nextChange++;
                }

                if (nextChange < ops.Count && ops[nextChange].Kind != EditKind.Equal)
                {
                    end = nextChange + 1;
                }
                else
                {
                    break;
                }
            }

            var hunkEnd = Math.Min(ops.Count - 1, end - 1 + ContextLines);
            hunks.Add((start, hunkEnd));
            i = hunkEnd + 1;
        }

        return hunks;
    }

    private enum EditKind
    {
        Equal,
        Delete,
        Insert,
    }

    private readonly record struct EditOp(EditKind Kind, string Text, int OldLine, int NewLine);
}

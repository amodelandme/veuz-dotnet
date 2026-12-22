using System.Text;
using System.Text.RegularExpressions;

namespace Veuz.Server.GitHub;

/// <summary>
/// Pure Markdown helpers for counting acceptance-criteria task checkboxes and extracting concise
/// plain-text excerpts from GitHub issue bodies.
/// </summary>
internal static partial class GitHubMarkdownSummary
{
    private const int DefaultMaxExcerptLength = 220;

    [GeneratedRegex(@"^\s*[-*+]\s+\[(?<state>[ xX])\]\s+.+$")]
    private static partial Regex TaskCheckboxRegex();

    [GeneratedRegex(@"^\s*#{1,6}\s+(?<heading>.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\[(?<text>[^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*{1,2}([^*]+)\*{1,2}|_{1,2}([^_]+)_{1,2}")]
    private static partial Regex EmphasisRegex();

    public static GitHubAcceptanceCriteriaSummary CountAcceptanceCriteria(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return new GitHubAcceptanceCriteriaSummary(0, 0);
        }

        var total = 0;
        var completed = 0;
        var inFence = false;

        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (IsFenceLine(line))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            var match = TaskCheckboxRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            total++;
            var state = match.Groups["state"].Value;
            if (string.Equals(state, "x", StringComparison.OrdinalIgnoreCase))
            {
                completed++;
            }
        }

        return new GitHubAcceptanceCriteriaSummary(total, completed);
    }

    public static string ExtractExcerpt(string? markdown, int maxLength = DefaultMaxExcerptLength)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var inFence = false;
        var skippingSection = false;
        var paragraph = new StringBuilder();

        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (IsFenceLine(line))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence)
            {
                continue;
            }

            var headingMatch = HeadingRegex().Match(line);
            if (headingMatch.Success)
            {
                if (paragraph.Length > 0)
                {
                    break;
                }

                var headingText = headingMatch.Groups["heading"].Value.Trim();
                skippingSection = IsBoilerplateHeading(headingText);
                continue;
            }

            if (skippingSection)
            {
                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                if (paragraph.Length > 0)
                {
                    break;
                }

                continue;
            }

            if (TaskCheckboxRegex().IsMatch(line) || trimmed.StartsWith('>'))
            {
                if (paragraph.Length > 0)
                {
                    break;
                }

                continue;
            }

            if (paragraph.Length > 0)
            {
                paragraph.Append(' ');
            }

            paragraph.Append(StripInlineMarkdown(trimmed));
            if (paragraph.Length >= maxLength)
            {
                break;
            }
        }

        var result = CollapseWhitespace(paragraph.ToString());
        return result.Length <= maxLength ? result : $"{result[..maxLength].TrimEnd()}…";
    }

    private static bool IsFenceLine(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal);
    }

    private static bool IsBoilerplateHeading(string heading) =>
        string.Equals(heading, "Parent", StringComparison.OrdinalIgnoreCase)
        || string.Equals(heading, "Blocked by", StringComparison.OrdinalIgnoreCase)
        || string.Equals(heading, "Acceptance criteria", StringComparison.OrdinalIgnoreCase);

    private static string StripInlineMarkdown(string text)
    {
        var cleaned = MarkdownLinkRegex().Replace(text, "${text}");
        cleaned = InlineCodeRegex().Replace(cleaned, "$1");
        cleaned = EmphasisRegex().Replace(cleaned, match =>
            match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value);
        return cleaned;
    }

    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var lastWasSpace = false;
        foreach (var ch in text.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!lastWasSpace)
                {
                    builder.Append(' ');
                    lastWasSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                lastWasSpace = false;
            }
        }

        return builder.ToString();
    }
}

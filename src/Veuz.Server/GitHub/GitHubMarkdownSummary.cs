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

    [GeneratedRegex(@"^\s*[-*+]\s+\[(?<state>[ xX])\]\s+(?<text>.+)$")]
    private static partial Regex TaskCheckboxRegex();

    [GeneratedRegex(@"^\s*(?<level>#{1,6})\s+(?<heading>.+?)\s*#*\s*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"\[(?<text>[^\]]+)\]\([^)]+\)")]
    private static partial Regex MarkdownLinkRegex();

    [GeneratedRegex(@"`([^`]+)`")]
    private static partial Regex InlineCodeRegex();

    [GeneratedRegex(@"\*{1,2}([^*]+)\*{1,2}|_{1,2}([^_]+)_{1,2}")]
    private static partial Regex EmphasisRegex();

    public static IReadOnlyList<TicketCriterion> ExtractCriteria(string markdown)
    {
        var lines = ExtractSection(markdown, "acceptance criteria") ?? EnumerateUnfencedLines(markdown);
        return lines.Select(line => TaskCheckboxRegex().Match(line))
            .Where(match => match.Success)
            .Select(match => new TicketCriterion(
                match.Groups["text"].Value.Trim(),
                match.Groups["state"].Value != " "))
            .ToArray();
    }

    public static string ExtractPublicSeam(string markdown)
    {
        // The standard to-tickets template describes the boundary under "What to build".
        var section = ExtractSection(markdown, "public seam / boundary", "public seam", "boundary", "public seam/boundary")
            ?? ExtractSection(markdown, "what to build");
        return section is null ? ExtractExcerpt(markdown) : string.Join('\n', section).Trim();
    }

    private static IEnumerable<string>? ExtractSection(string markdown, params string[] names)
    {
        List<string>? section = null;
        var depth = 0;
        foreach (var line in EnumerateUnfencedLines(markdown))
        {
            var heading = HeadingRegex().Match(line);
            if (heading.Success)
            {
                var level = heading.Groups["level"].Length;
                if (section is not null && level <= depth) break;
                if (section is null && names.Contains(heading.Groups["heading"].Value.Trim(), StringComparer.OrdinalIgnoreCase))
                {
                    section = [];
                    depth = level;
                    continue;
                }
            }
            section?.Add(line);
        }

        return section;
    }

    public static string ExtractExcerpt(string? markdown, int maxLength = DefaultMaxExcerptLength)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var skippingSection = false;
        var paragraph = new StringBuilder();

        foreach (var line in EnumerateUnfencedLines(markdown))
        {
            var headingMatch = HeadingRegex().Match(line);
            if (headingMatch.Success)
            {
                if (paragraph.Length > 0)
                {
                    break;
                }

                skippingSection = IsBoilerplateHeading(headingMatch.Groups["heading"].Value.Trim());
                continue;
            }

            if (skippingSection)
            {
                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.Length == 0 || TaskCheckboxRegex().IsMatch(line) || trimmed.StartsWith('>'))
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

    private static IEnumerable<string> EnumerateUnfencedLines(string markdown)
    {
        var inFence = false;
        foreach (var rawLine in markdown.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("~~~", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (!inFence)
            {
                yield return line;
            }
        }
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

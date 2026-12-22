using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Veuz.Server.Sessions;

/// <summary>
/// Typed reference to a selectable Stage 2–5 artifact (ticket, diagnostic, boundary violation,
/// Call Graph symbol, or review finding) attached to a prompt as a context chip.
/// </summary>
public sealed record AgentContextReference(
    string Kind,
    string Id,
    string Label,
    string? Summary = null,
    string? SourceLocation = null);

/// <summary>
/// Validates and serializes <see cref="AgentContextReference"/> payloads into structured context
/// blocks for the active Agent Runner without mutating any Target Repo files.
/// </summary>
internal static class AgentContextChipBuilder
{
    private const int MaxFieldLength = 240;
    private const int MaxSummaryLength = 4000;

    private static readonly HashSet<string> AllowedKinds = new(StringComparer.Ordinal)
    {
        "ticket",
        "diagnostic",
        "boundary-violation",
        "call-graph-symbol",
        "review-finding",
    };

    public static bool TryNormalize(
        AgentContextReference? raw,
        out AgentContextReference? normalized,
        [NotNullWhen(false)] out string? error)
    {
        if (raw is null)
        {
            normalized = null;
            error = null;
            return true;
        }

        var kind = raw.Kind?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(kind) || !AllowedKinds.Contains(kind))
        {
            normalized = null;
            error = "Context chip kind must be one of: ticket, diagnostic, boundary-violation, call-graph-symbol, or review-finding.";
            return false;
        }

        if (!TryNormalizeSingleLine(raw.Id, out var id))
        {
            normalized = null;
            error = "Context chip id is required and must not contain control characters.";
            return false;
        }

        if (!TryNormalizeSingleLine(raw.Label, out var label))
        {
            normalized = null;
            error = "Context chip label is required and must not contain control characters.";
            return false;
        }

        string? sourceLocation = null;
        if (!string.IsNullOrWhiteSpace(raw.SourceLocation))
        {
            if (!TryNormalizeSingleLine(raw.SourceLocation, out var cleanLocation))
            {
                normalized = null;
                error = "Context chip sourceLocation must not contain control characters.";
                return false;
            }

            sourceLocation = cleanLocation;
        }

        var summary = string.IsNullOrWhiteSpace(raw.Summary)
            ? string.Empty
            : Truncate(raw.Summary.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Trim(), MaxSummaryLength);

        normalized = new AgentContextReference(kind, id, label, summary, sourceLocation);
        error = null;
        return true;
    }

    public static string BuildPayload(AgentContextReference context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## Selected Context");
        builder.AppendLine("The user attached the following Stage artifact as context for this request:");
        builder.Append("- **Kind:** ").AppendLine(FormatInlineCode(context.Kind));
        builder.Append("- **ID:** ").AppendLine(FormatInlineCode(context.Id));
        builder.Append("- **Label:** ").AppendLine(FormatInlineCode(context.Label));

        if (!string.IsNullOrWhiteSpace(context.SourceLocation))
        {
            builder.Append("- **Location:** ").AppendLine(FormatInlineCode(context.SourceLocation));
        }

        if (!string.IsNullOrWhiteSpace(context.Summary))
        {
            builder.AppendLine("- **Summary:**");
            foreach (var line in context.Summary.Split('\n'))
            {
                builder.Append("  ").AppendLine(line);
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static bool TryNormalizeSingleLine(string? value, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            normalized = string.Empty;
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsControl))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = Truncate(trimmed, MaxFieldLength);
        return true;
    }

    private static string Truncate(string value, int maxLength) =>
        value.Length <= maxLength ? value : $"{value[..maxLength]}...";

    private static string FormatInlineCode(string value)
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

using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Veuz.Server.Sessions;

/// <summary>Canonical Stage 2–5 artifact kinds attachable as a context chip.</summary>
public enum AgentContextKind
{
    Ticket,
    Diagnostic,
    BoundaryViolation,
    CallGraphSymbol,
    ReviewFinding,
}

public static class AgentContextKinds
{
    private static readonly (AgentContextKind Kind, string WireName)[] Mappings =
    [
        (AgentContextKind.Ticket, "ticket"),
        (AgentContextKind.Diagnostic, "diagnostic"),
        (AgentContextKind.BoundaryViolation, "boundary-violation"),
        (AgentContextKind.CallGraphSymbol, "call-graph-symbol"),
        (AgentContextKind.ReviewFinding, "review-finding"),
    ];

    public static string WireNamesDisplay { get; } = string.Join(", ", Mappings.Select(m => m.WireName));

    public static bool TryParse(string? value, out AgentContextKind kind)
    {
        var normalized = value?.Trim();
        if (!string.IsNullOrEmpty(normalized))
        {
            foreach (var mapping in Mappings)
            {
                if (string.Equals(normalized, mapping.WireName, StringComparison.OrdinalIgnoreCase))
                {
                    kind = mapping.Kind;
                    return true;
                }
            }
        }

        kind = default;
        return false;
    }

    public static string ToWireName(this AgentContextKind kind) => kind switch
    {
        AgentContextKind.Ticket => "ticket",
        AgentContextKind.Diagnostic => "diagnostic",
        AgentContextKind.BoundaryViolation => "boundary-violation",
        AgentContextKind.CallGraphSymbol => "call-graph-symbol",
        AgentContextKind.ReviewFinding => "review-finding",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported context chip kind."),
    };
}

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

        if (!AgentContextKinds.TryParse(raw.Kind, out var parsedKind))
        {
            normalized = null;
            error = $"Context chip kind must be one of: {AgentContextKinds.WireNamesDisplay}.";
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

        normalized = new AgentContextReference(parsedKind.ToWireName(), id, label, summary, sourceLocation);
        error = null;
        return true;
    }

    public static string BuildPayload(AgentContextReference context)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## Selected Context");
        builder.AppendLine("The user attached the following Stage artifact as context for this request:");
        builder.Append("- **Kind:** ").AppendLine(MarkdownPromptFormatting.FormatInlineCodeSpan(context.Kind));
        builder.Append("- **ID:** ").AppendLine(MarkdownPromptFormatting.FormatInlineCodeSpan(context.Id));
        builder.Append("- **Label:** ").AppendLine(MarkdownPromptFormatting.FormatInlineCodeSpan(context.Label));

        if (!string.IsNullOrWhiteSpace(context.SourceLocation))
        {
            builder.Append("- **Location:** ").AppendLine(MarkdownPromptFormatting.FormatInlineCodeSpan(context.SourceLocation));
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
}

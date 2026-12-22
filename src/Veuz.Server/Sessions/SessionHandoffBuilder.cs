using System.Text;

namespace Veuz.Server.Sessions;

/// <summary>Synthesized context handoff payload injected when runner or model changes mid-Session.</summary>
public sealed record SessionHandoff(RunnerModelRef From, string Payload);

/// <summary>
/// Builds a structured handoff payload from <c>veuz-dotnet</c>'s canonical Session transcript
/// whenever the active Agent Runner or model changes (ADR-0006).
/// </summary>
internal static class SessionHandoffBuilder
{
    private const int MaxRecentTurns = 12;
    private const int MaxTurnChars = 600;

    public static bool HasPendingSwitch(
        SessionMetadata session,
        IReadOnlyList<TranscriptEntry> priorEntries,
        string? selectedRunner,
        string? selectedModel)
    {
        if (priorEntries.Count == 0 || string.IsNullOrWhiteSpace(selectedRunner))
        {
            return false;
        }

        var previous = ResolveLastInvoked(session, priorEntries);
        return IsDifferent(previous.Runner, previous.Model, selectedRunner, selectedModel);
    }

    public static SessionHandoff? BuildIfSwitched(
        SessionMetadata session,
        IReadOnlyList<TranscriptEntry> priorEntries,
        string nextRunner,
        string? nextModel)
    {
        if (priorEntries.Count == 0)
        {
            return null;
        }

        var previous = ResolveLastInvoked(session, priorEntries);
        if (!IsDifferent(previous.Runner, previous.Model, nextRunner, nextModel))
        {
            return null;
        }

        var builder = new StringBuilder();
        builder.AppendLine("## Session Context Handoff");
        builder.Append("Switching Agent Runner: ")
            .Append(FormatRunnerModel(previous.Runner, previous.Model))
            .Append(" -> ")
            .Append(FormatRunnerModel(nextRunner, nextModel))
            .AppendLine(".");
        builder.AppendLine("Preserve settled decisions and continue the Session seamlessly from the recent turns below.");

        var settledItems = new List<string>();
        if (session.SettledDecisions is { Count: > 0 })
        {
            settledItems.AddRange(session.SettledDecisions);
        }

        foreach (var entry in priorEntries)
        {
            if (string.Equals(entry.Role, "assistant", StringComparison.Ordinal)
                && string.Equals(entry.Status, "settled", StringComparison.Ordinal)
                && !entry.IsError
                && !string.IsNullOrWhiteSpace(entry.Text))
            {
                var summary = Truncate(entry.Text, MaxTurnChars);
                if (!settledItems.Contains(summary, StringComparer.Ordinal))
                {
                    settledItems.Add(summary);
                }
            }
        }

        if (settledItems.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("### Settled Decisions");
            foreach (var decision in settledItems)
            {
                builder.Append("- ").AppendLine(decision);
            }
        }

        builder.AppendLine();
        builder.AppendLine("### Recent Turns");
        var startIndex = Math.Max(0, priorEntries.Count - MaxRecentTurns);
        for (var i = startIndex; i < priorEntries.Count; i++)
        {
            var entry = priorEntries[i];
            builder.Append("- **")
                .Append(entry.Role)
                .Append("** (")
                .Append(FormatRunnerModel(entry.Runner, entry.Model))
                .Append(')')
                .Append(entry.IsError ? " [ERROR]: " : ": ")
                .AppendLine(Truncate(entry.Text, MaxTurnChars));

            if (entry.ContextReference is { } contextRef)
            {
                builder.Append("  Context: [")
                    .Append(contextRef.Kind)
                    .Append("] ")
                    .Append(contextRef.Label);
                if (!string.IsNullOrWhiteSpace(contextRef.SourceLocation))
                {
                    builder.Append(" (").Append(contextRef.SourceLocation).Append(')');
                }

                builder.AppendLine();
            }

            if (entry.ChangedFiles is { Count: > 0 })
            {
                builder.Append("  Changed files: ").AppendLine(string.Join(", ", entry.ChangedFiles));
            }
        }

        return new SessionHandoff(previous, builder.ToString().TrimEnd());
    }

    private static RunnerModelRef ResolveLastInvoked(
        SessionMetadata session,
        IReadOnlyList<TranscriptEntry> priorEntries)
    {
        if (!string.IsNullOrWhiteSpace(session.LastInvokedRunner))
        {
            return new RunnerModelRef(session.LastInvokedRunner, session.LastInvokedModel);
        }

        var last = priorEntries[^1];
        return new RunnerModelRef(last.Runner, last.Model);
    }

    private static bool IsDifferent(string prevRunner, string? prevModel, string nextRunner, string? nextModel) =>
        !string.Equals(prevRunner, nextRunner, StringComparison.OrdinalIgnoreCase)
        || !string.Equals(NormalizeModel(prevModel), NormalizeModel(nextModel), StringComparison.Ordinal);

    private static string? NormalizeModel(string? model) =>
        string.IsNullOrWhiteSpace(model) ? null : model.Trim();

    private static string FormatRunnerModel(string runner, string? model) =>
        string.IsNullOrWhiteSpace(model)
            ? $"`{runner}` (default model)"
            : $"`{runner}` (model: `{model.Trim()}`)";

    private static string Truncate(string text, int maxChars)
    {
        var singleLine = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Replace('\n', ' ')
            .Trim();
        return singleLine.Length <= maxChars
            ? singleLine
            : $"{singleLine[..maxChars]}...";
    }
}

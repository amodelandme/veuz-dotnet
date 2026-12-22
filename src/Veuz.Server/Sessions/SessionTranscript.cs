namespace Veuz.Server.Sessions;

/// <summary>Compact record of a tool invocation executed during an Agent Runner turn.</summary>
public sealed record TranscriptToolCall(string ToolName, string? Summary = null);

/// <summary>Identifies a specific Agent Runner and optional model choice.</summary>
public sealed record RunnerModelRef(string Runner, string? Model = null);

/// <summary>
/// A single canonical turn stored in <c>transcript.json</c> outside the Target Repo
/// (ADR-0004, ADR-0006).
/// </summary>
public sealed record TranscriptEntry(
    string Id,
    string Role,
    string Runner,
    string? Model,
    string Text,
    DateTimeOffset CreatedAt,
    string? Thinking = null,
    IReadOnlyList<TranscriptToolCall>? ToolCalls = null,
    IReadOnlyList<string>? ChangedFiles = null,
    IReadOnlyList<string>? SkillIds = null,
    RunnerModelRef? HandoffFrom = null,
    bool IsError = false,
    string? Status = null,
    string? QueuedFeedbackSummary = null,
    AgentContextReference? ContextReference = null);

/// <summary>Persisted wrapper for a Session's canonical transcript.</summary>
public sealed record SessionTranscriptDocument(IReadOnlyList<TranscriptEntry> Entries);

internal enum TranscriptStatusUpdateOutcome
{
    Updated,
    NotFound,
    NotEligible,
}

internal sealed record TranscriptStatusUpdateResult(
    TranscriptStatusUpdateOutcome Outcome,
    IReadOnlyList<TranscriptEntry>? Transcript = null)
{
    public static TranscriptStatusUpdateResult Updated(IReadOnlyList<TranscriptEntry> transcript) =>
        new(TranscriptStatusUpdateOutcome.Updated, transcript);

    public static TranscriptStatusUpdateResult NotFound() =>
        new(TranscriptStatusUpdateOutcome.NotFound);

    public static TranscriptStatusUpdateResult NotEligible() =>
        new(TranscriptStatusUpdateOutcome.NotEligible);
}

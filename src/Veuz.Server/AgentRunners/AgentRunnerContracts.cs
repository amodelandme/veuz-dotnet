using Veuz.Server.TargetRepos;

namespace Veuz.Server.AgentRunners;

/// <summary>Supported external coding-agent CLIs (ADR-0003).</summary>
public enum AgentRunnerId
{
    Codex,
    Gemini,
}

public static class AgentRunnerIds
{
    public static bool TryParse(string? value, out AgentRunnerId id)
    {
        if (string.Equals(value?.Trim(), "codex", StringComparison.OrdinalIgnoreCase))
        {
            id = AgentRunnerId.Codex;
            return true;
        }

        if (string.Equals(value?.Trim(), "gemini", StringComparison.OrdinalIgnoreCase))
        {
            id = AgentRunnerId.Gemini;
            return true;
        }

        id = default;
        return false;
    }

    public static string ToWireName(this AgentRunnerId id) => id switch
    {
        AgentRunnerId.Codex => "codex",
        AgentRunnerId.Gemini => "gemini",
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, "Unsupported Agent Runner."),
    };
}

/// <summary>Structured SSE event kinds emitted by an <see cref="IAgentRunner"/>.</summary>
public enum AgentRunnerEventKind
{
    Status,
    Text,
    Thinking,
    ToolCall,
    FileChange,
    Error,
    Completed,
}

public static class AgentRunnerEventKinds
{
    public static string ToWireName(this AgentRunnerEventKind kind) => kind switch
    {
        AgentRunnerEventKind.Status => "status",
        AgentRunnerEventKind.Text => "text",
        AgentRunnerEventKind.Thinking => "thinking",
        AgentRunnerEventKind.ToolCall => "tool_call",
        AgentRunnerEventKind.FileChange => "file_change",
        AgentRunnerEventKind.Error => "error",
        AgentRunnerEventKind.Completed => "completed",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported Agent Runner event kind."),
    };
}

/// <summary>
/// A structured event streamed from an <see cref="IAgentRunner"/> over SSE to the browser.
/// </summary>
public sealed record AgentRunnerEvent(
    AgentRunnerEventKind Kind,
    string? Text = null,
    string? ToolName = null,
    string? RawPayload = null,
    IReadOnlyList<string>? ChangedFiles = null,
    int? ExitCode = null,
    bool IsError = false);

/// <summary>
/// A bundled workflow Skill resolved strictly from <c>veuz-dotnet</c>'s own directory
/// and injected at runtime without copying files into the Target Repo (ADR-0005).
/// </summary>
public sealed record BundledSkill(string Id, string Instructions);

/// <summary>
/// Server-configured stdio MCP server definition injected into the active Agent Runner at runtime
/// (ADR-0005, ADR-0007).
/// </summary>
public sealed record McpServerConfig
{
    public string Name { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public IReadOnlyList<string> Args { get; init; } = [];
    public IReadOnlyDictionary<string, string> Env { get; init; } = new Dictionary<string, string>();
}

/// <summary>Input for a single Agent Runner turn against the active Target Repo.</summary>
public sealed record AgentTurnRequest(
    AgentRunnerId Runner,
    string Prompt,
    TargetRepo TargetRepo,
    string SessionDirectory,
    string? Model = null,
    IReadOnlyList<BundledSkill>? Skills = null,
    IReadOnlyList<McpServerConfig>? McpServers = null,
    string? ContextHandoff = null,
    string? QueuedFeedback = null,
    string? ContextChip = null);

/// <summary>Adapter boundary wrapping an external coding-agent CLI (ADR-0003).</summary>
public interface IAgentRunner
{
    AgentRunnerId Id { get; }

    IAsyncEnumerable<AgentRunnerEvent> RunTurnAsync(AgentTurnRequest request, CancellationToken ct);
}

/// <summary>
/// Describes an external CLI process launch. Arguments are always passed individually
/// (mirroring <see cref="System.Diagnostics.ProcessStartInfo.ArgumentList"/>), never via a shell.
/// </summary>
public sealed record CliProcessInvocation(
    string Executable,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string?> EnvironmentVariables,
    string? StandardInput = null);

/// <summary>Running external CLI process handle.</summary>
public interface ICliProcessHandle : IAsyncDisposable
{
    IAsyncEnumerable<string> ReadStandardOutputLinesAsync(CancellationToken ct);
    Task<string> ReadStandardErrorAsync(CancellationToken ct);
    Task<int> WaitForExitAsync(CancellationToken ct);
}

/// <summary>
/// Narrow process-spawning seam substituted in tests to run <c>codex</c> and <c>gemini</c>
/// adapters deterministically offline.
/// </summary>
public interface ICliProcessRunner
{
    ICliProcessHandle Start(CliProcessInvocation invocation);
}

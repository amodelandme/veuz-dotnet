using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Veuz.Server.AgentRunners;

/// <summary>
/// Wraps <c>gemini -p &lt;prompt&gt; --output-format stream-json</c> behind <see cref="IAgentRunner"/>.
/// Injects bundled Skills via stdin and MCP server config via <c>GEMINI_CLI_SYSTEM_SETTINGS_PATH</c>
/// pointing to a temporary file inside the external Session directory (ADR-0003, ADR-0005).
/// </summary>
internal sealed class GeminiAgentRunner(ICliProcessRunner processRunner) : IAgentRunner
{
    private const string SystemSettingsEnvVar = "GEMINI_CLI_SYSTEM_SETTINGS_PATH";

    public AgentRunnerId Id => AgentRunnerId.Gemini;

    public async IAsyncEnumerable<AgentRunnerEvent> RunTurnAsync(
        AgentTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var stagedSettings = await RuntimeInjection.StageGeminiSettingsAsync(
            request.SessionDirectory,
            request.McpServers,
            ct);

        var arguments = new List<string> { "-p", request.Prompt, "--output-format", "stream-json" };
        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            arguments.Add("--model");
            arguments.Add(request.Model.Trim());
        }

        var env = new Dictionary<string, string?>();
        if (stagedSettings is not null)
        {
            env[SystemSettingsEnvVar] = stagedSettings.FilePath;
        }

        var invocation = new CliProcessInvocation(
            Executable: "gemini",
            Arguments: arguments,
            WorkingDirectory: request.TargetRepo.RootPath,
            EnvironmentVariables: env,
            StandardInput: RuntimeInjection.ComposeContextAndSkills(
                request.ContextHandoff,
                request.Skills,
                request.QueuedFeedback,
                request.ContextChip));

        await foreach (var agentEvent in AgentRunnerStreamLoop.RunAsync(processRunner, invocation, MapEvent, ct))
        {
            yield return agentEvent;
        }
    }

    private static AgentRunnerEvent? MapEvent(string jsonLine)
    {
        using var doc = AgentRunnerStreamLoop.TryParseJson(jsonLine);
        if (doc is null)
        {
            return new AgentRunnerEvent(AgentRunnerEventKind.Status, Text: jsonLine, RawPayload: jsonLine);
        }

        var root = doc.RootElement;
        var type = AgentRunnerStreamLoop.TryGetString(root, "type");
        if (type is null)
        {
            return null;
        }

        return type switch
        {
            "init" => new AgentRunnerEvent(
                AgentRunnerEventKind.Status,
                Text: AgentRunnerStreamLoop.TryGetString(root, "session_id") is { } sessionId
                    ? $"Runner started ({sessionId})"
                    : "Runner started",
                RawPayload: jsonLine),
            "message" => MapMessageEvent(root, jsonLine),
            "tool_use" or "tool_result" => new AgentRunnerEvent(
                AgentRunnerEventKind.ToolCall,
                Text: AgentRunnerStreamLoop.TryGetString(root, "output"),
                ToolName: AgentRunnerStreamLoop.TryGetString(root, "tool_name") ?? type,
                RawPayload: jsonLine),
            "error" => new AgentRunnerEvent(
                AgentRunnerEventKind.Error,
                Text: AgentRunnerStreamLoop.ExtractErrorMessage(root),
                RawPayload: jsonLine,
                IsError: true),
            "result" => MapResultEvent(root, jsonLine),
            _ => new AgentRunnerEvent(AgentRunnerEventKind.Status, Text: type, RawPayload: jsonLine),
        };
    }

    private static AgentRunnerEvent? MapMessageEvent(JsonElement root, string rawPayload)
    {
        var role = AgentRunnerStreamLoop.TryGetString(root, "role");
        if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var content = AgentRunnerStreamLoop.TryGetString(root, "content");
        return string.IsNullOrEmpty(content)
            ? null
            : new AgentRunnerEvent(AgentRunnerEventKind.Text, Text: content, RawPayload: rawPayload);
    }

    private static AgentRunnerEvent MapResultEvent(JsonElement root, string rawPayload)
    {
        var status = AgentRunnerStreamLoop.TryGetString(root, "status");
        return string.Equals(status, "error", StringComparison.OrdinalIgnoreCase)
            ? new AgentRunnerEvent(
                AgentRunnerEventKind.Error,
                Text: AgentRunnerStreamLoop.ExtractErrorMessage(root, fallback: "Turn failed."),
                RawPayload: rawPayload,
                IsError: true)
            : new AgentRunnerEvent(AgentRunnerEventKind.Completed, RawPayload: rawPayload);
    }
}

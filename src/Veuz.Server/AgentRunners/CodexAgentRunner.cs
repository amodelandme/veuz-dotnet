using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Veuz.Server.AgentRunners;

/// <summary>
/// Wraps <c>codex exec --json --ephemeral</c> behind <see cref="IAgentRunner"/>.
/// Injects bundled Skills via stdin and MCP server config via <c>-c</c> overrides so no
/// files are ever written into the Target Repo (ADR-0003, ADR-0005).
/// </summary>
internal sealed class CodexAgentRunner(ICliProcessRunner processRunner) : IAgentRunner
{
    public AgentRunnerId Id => AgentRunnerId.Codex;

    public async IAsyncEnumerable<AgentRunnerEvent> RunTurnAsync(
        AgentTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var arguments = new List<string> { "exec", "--json", "--ephemeral" };
        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            arguments.Add("--model");
            arguments.Add(request.Model.Trim());
        }

        arguments.AddRange(RuntimeInjection.BuildCodexMcpOverrides(request.McpServers));
        arguments.Add("-");

        var invocation = new CliProcessInvocation(
            Executable: "codex",
            Arguments: arguments,
            WorkingDirectory: request.TargetRepo.RootPath,
            EnvironmentVariables: new Dictionary<string, string?>(),
            StandardInput: RuntimeInjection.ComposePromptWithContext(
                request.Prompt,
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
            "thread.started" => new AgentRunnerEvent(
                AgentRunnerEventKind.Status,
                Text: AgentRunnerStreamLoop.TryGetString(root, "thread_id") is { } threadId
                    ? $"Runner started ({threadId})"
                    : "Runner started",
                RawPayload: jsonLine),
            "turn.started" => new AgentRunnerEvent(AgentRunnerEventKind.Status, Text: "Turn started", RawPayload: jsonLine),
            "turn.completed" => new AgentRunnerEvent(AgentRunnerEventKind.Completed, RawPayload: jsonLine),
            "turn.failed" or "error" => new AgentRunnerEvent(
                AgentRunnerEventKind.Error,
                Text: AgentRunnerStreamLoop.ExtractErrorMessage(root),
                RawPayload: jsonLine,
                IsError: true),
            "item.completed" => MapItemEvent(root, jsonLine),
            "item.started" or "item.updated" => null,
            _ => new AgentRunnerEvent(AgentRunnerEventKind.Status, Text: type, RawPayload: jsonLine),
        };
    }

    private static AgentRunnerEvent? MapItemEvent(JsonElement root, string rawPayload)
    {
        if (!root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var itemType = AgentRunnerStreamLoop.TryGetString(item, "type");
        var text = AgentRunnerStreamLoop.TryGetString(item, "text");

        return itemType switch
        {
            "agent_message" => new AgentRunnerEvent(AgentRunnerEventKind.Text, Text: text, RawPayload: rawPayload),
            "reasoning" => new AgentRunnerEvent(AgentRunnerEventKind.Thinking, Text: text, RawPayload: rawPayload),
            "command_execution" or "mcp_tool_call" or "web_search" => new AgentRunnerEvent(
                AgentRunnerEventKind.ToolCall,
                Text: AgentRunnerStreamLoop.TryGetString(item, "command") ?? text,
                ToolName: itemType,
                RawPayload: rawPayload),
            "file_change" => new AgentRunnerEvent(
                AgentRunnerEventKind.FileChange,
                ChangedFiles: ExtractChangedFiles(item),
                RawPayload: rawPayload),
            _ => new AgentRunnerEvent(AgentRunnerEventKind.ToolCall, ToolName: itemType, Text: text, RawPayload: rawPayload),
        };
    }

    private static IReadOnlyList<string> ExtractChangedFiles(JsonElement item)
    {
        if (!item.TryGetProperty("changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var entry in changes.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.Object
                && AgentRunnerStreamLoop.TryGetString(entry, "path") is { } path)
            {
                result.Add(path);
            }
        }

        return result;
    }
}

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
            StandardInput: RuntimeInjection.ComposePromptWithSkills(request.Prompt, request.Skills));

        await using var process = processRunner.Start(invocation);
        var sawError = false;

        await foreach (var line in process.ReadStandardOutputLinesAsync(ct))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var mapped = MapEvent(line);
            if (mapped is null)
            {
                continue;
            }

            if (mapped.IsError)
            {
                sawError = true;
            }

            // Defer final `completed` until we know the process exit code and stderr.
            if (mapped.Kind == "completed")
            {
                continue;
            }

            yield return mapped;
        }

        var stderr = await process.ReadStandardErrorAsync(ct);
        var exitCode = await process.WaitForExitAsync(ct);
        if (exitCode != 0 && !sawError)
        {
            var message = string.IsNullOrWhiteSpace(stderr)
                ? $"codex exited with code {exitCode}."
                : stderr.Trim();
            yield return new AgentRunnerEvent("error", Text: message, ExitCode: exitCode, IsError: true);
            sawError = true;
        }

        yield return new AgentRunnerEvent("completed", ExitCode: exitCode, IsError: sawError || exitCode != 0);
    }

    private static AgentRunnerEvent? MapEvent(string jsonLine)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonLine);
        }
        catch (JsonException)
        {
            return new AgentRunnerEvent("status", Text: jsonLine, RawPayload: jsonLine);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("type", out var typeElement) || typeElement.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            var type = typeElement.GetString();
            return type switch
            {
                "thread.started" => new AgentRunnerEvent(
                    "status",
                    Text: root.TryGetProperty("thread_id", out var tid) ? $"Session started ({tid.GetString()})" : "Session started",
                    RawPayload: jsonLine),
                "turn.started" => new AgentRunnerEvent("status", Text: "Turn started", RawPayload: jsonLine),
                "turn.completed" => new AgentRunnerEvent("completed", RawPayload: jsonLine),
                "turn.failed" or "error" => new AgentRunnerEvent(
                    "error",
                    Text: ExtractErrorMessage(root),
                    RawPayload: jsonLine,
                    IsError: true),
                "item.started" or "item.updated" or "item.completed" => MapItemEvent(root, jsonLine),
                _ => new AgentRunnerEvent("status", Text: type, RawPayload: jsonLine),
            };
        }
    }

    private static AgentRunnerEvent? MapItemEvent(JsonElement root, string rawPayload)
    {
        if (!root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var itemType = item.TryGetProperty("type", out var t) ? t.GetString() : null;
        var text = item.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String
            ? txt.GetString()
            : null;

        return itemType switch
        {
            "agent_message" => new AgentRunnerEvent("text", Text: text, RawPayload: rawPayload),
            "reasoning" => new AgentRunnerEvent("thinking", Text: text, RawPayload: rawPayload),
            "command_execution" or "mcp_tool_call" or "web_search" => new AgentRunnerEvent(
                "tool_call",
                Text: item.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.String
                    ? cmd.GetString()
                    : text,
                ToolName: itemType,
                RawPayload: rawPayload),
            "file_change" => new AgentRunnerEvent(
                "file_change",
                ChangedFiles: ExtractChangedFiles(item),
                RawPayload: rawPayload),
            _ => new AgentRunnerEvent("tool_call", ToolName: itemType, Text: text, RawPayload: rawPayload),
        };
    }

    private static IReadOnlyList<string> ExtractChangedFiles(JsonElement item)
    {
        if (!item.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<string>();
        foreach (var entry in files.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { } path)
            {
                result.Add(path);
            }
            else if (entry.ValueKind == JsonValueKind.Object
                     && entry.TryGetProperty("path", out var pathEl)
                     && pathEl.ValueKind == JsonValueKind.String
                     && pathEl.GetString() is { } objectPath)
            {
                result.Add(objectPath);
            }
        }

        return result;
    }

    private static string ExtractErrorMessage(JsonElement root)
    {
        if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
        {
            return msg.GetString() ?? "Agent Runner reported an error.";
        }

        if (root.TryGetProperty("error", out var err))
        {
            if (err.ValueKind == JsonValueKind.String)
            {
                return err.GetString() ?? "Agent Runner reported an error.";
            }

            if (err.ValueKind == JsonValueKind.Object
                && err.TryGetProperty("message", out var nested)
                && nested.ValueKind == JsonValueKind.String)
            {
                return nested.GetString() ?? "Agent Runner reported an error.";
            }
        }

        return "Agent Runner reported an error.";
    }
}

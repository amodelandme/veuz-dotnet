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
            StandardInput: RuntimeInjection.FormatSkillsBlock(request.Skills));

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
                ? $"gemini exited with code {exitCode}."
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
                "init" => new AgentRunnerEvent(
                    "status",
                    Text: root.TryGetProperty("session_id", out var sid) ? $"Session started ({sid.GetString()})" : "Session started",
                    RawPayload: jsonLine),
                "message" => MapMessageEvent(root, jsonLine),
                "tool_use" or "tool_result" => new AgentRunnerEvent(
                    "tool_call",
                    Text: TryGetString(root, "output"),
                    ToolName: TryGetString(root, "tool_name") ?? type,
                    RawPayload: jsonLine),
                "error" => new AgentRunnerEvent(
                    "error",
                    Text: TryGetString(root, "message") ?? "Agent Runner reported an error.",
                    RawPayload: jsonLine,
                    IsError: true),
                "result" => MapResultEvent(root, jsonLine),
                _ => new AgentRunnerEvent("status", Text: type, RawPayload: jsonLine),
            };
        }
    }

    private static AgentRunnerEvent? MapMessageEvent(JsonElement root, string rawPayload)
    {
        var role = TryGetString(root, "role");
        if (string.Equals(role, "user", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var content = TryGetString(root, "content");
        return string.IsNullOrEmpty(content)
            ? null
            : new AgentRunnerEvent("text", Text: content, RawPayload: rawPayload);
    }

    private static AgentRunnerEvent MapResultEvent(JsonElement root, string rawPayload)
    {
        var status = TryGetString(root, "status");
        var isError = string.Equals(status, "error", StringComparison.OrdinalIgnoreCase);
        return isError
            ? new AgentRunnerEvent("error", Text: TryGetString(root, "error") ?? "Turn failed.", RawPayload: rawPayload, IsError: true)
            : new AgentRunnerEvent("completed", RawPayload: rawPayload);
    }

    private static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
}

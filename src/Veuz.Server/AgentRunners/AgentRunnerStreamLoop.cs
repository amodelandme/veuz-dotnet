using System.Runtime.CompilerServices;
using System.Text.Json;
using Veuz.Server.Cli;

namespace Veuz.Server.AgentRunners;

/// <summary>
/// Shared process-streaming loop and JSON helpers used by both <see cref="CodexAgentRunner"/>
/// and <see cref="GeminiAgentRunner"/>.
/// </summary>
internal static class AgentRunnerStreamLoop
{
    public static async IAsyncEnumerable<AgentRunnerEvent> RunAsync(
        ICliProcessRunner processRunner,
        CliProcessInvocation invocation,
        Func<string, AgentRunnerEvent?> mapLine,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using var process = processRunner.Start(invocation);

        await foreach (var line in process.ReadStandardOutputLinesAsync(ct))
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var mapped = mapLine(line);
            if (mapped is null || mapped.Kind == AgentRunnerEventKind.Completed)
            {
                // Defer final `completed` until we know the process exit code and stderr.
                continue;
            }

            yield return mapped;
        }

        var stderr = await process.ReadStandardErrorAsync(ct);
        var exitCode = await process.WaitForExitAsync(ct);
        if (exitCode != 0)
        {
            var message = string.IsNullOrWhiteSpace(stderr)
                ? $"{invocation.Executable} exited with code {exitCode}."
                : stderr.Trim();
            yield return new AgentRunnerEvent(
                AgentRunnerEventKind.Error,
                Text: message,
                ExitCode: exitCode,
                IsError: true);
        }

        yield return new AgentRunnerEvent(
            AgentRunnerEventKind.Completed,
            ExitCode: exitCode,
            IsError: exitCode != 0);
    }

    public static JsonDocument? TryParseJson(string jsonLine)
    {
        try
        {
            return JsonDocument.Parse(jsonLine);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? TryGetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    public static string ExtractErrorMessage(JsonElement root, string fallback = "Agent Runner reported an error.")
    {
        if (TryGetString(root, "message") is { } message)
        {
            return message;
        }

        if (root.TryGetProperty("error", out var error))
        {
            if (error.ValueKind == JsonValueKind.String && error.GetString() is { } text)
            {
                return text;
            }

            if (error.ValueKind == JsonValueKind.Object && TryGetString(error, "message") is { } nested)
            {
                return nested;
            }
        }

        return fallback;
    }
}

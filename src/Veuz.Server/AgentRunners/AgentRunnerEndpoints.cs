using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Veuz.Server.Hosting;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.AgentRunners;

internal static class AgentRunnerEndpoints
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new LowercaseEventKindConverter() },
    };

    public static IEndpointRouteBuilder MapAgentRunnerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/agent/runs");

        group.MapPost("/stream", async (
            StartAgentRunRequest request,
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            BundledSkillCatalog skillCatalog,
            IEnumerable<IAgentRunner> runners,
            IOptions<VeuzOptions> options,
            CancellationToken ct) =>
        {
            if (targetRepoContext.Current is not { } repo)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "No Target Repo is open.",
                    detail: "Open or clone a git repository before running an Agent Runner.");
            }

            if (!AgentRunnerIds.TryParse(request.Runner, out var runnerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Unsupported Agent Runner.",
                    detail: "Specify 'codex' or 'gemini' as the runner.");
            }

            if (string.IsNullOrWhiteSpace(request.Prompt))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Prompt is required.",
                    detail: "Provide a non-empty prompt to send to the Agent Runner.");
            }

            var model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
            if (model is not null && (model.StartsWith('-') || model.Any(char.IsControl)))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid model identifier.",
                    detail: "Model names must not start with '-' or contain control characters.");
            }

            var mcpServers = options.Value.McpServers;
            foreach (var server in mcpServers)
            {
                if (!RuntimeInjection.TryValidateMcpServer(server, out var mcpError))
                {
                    return Results.Problem(
                        statusCode: StatusCodes.Status500InternalServerError,
                        title: "Invalid MCP server configuration.",
                        detail: mcpError);
                }
            }

            var skillResult = await skillCatalog.LoadAsync(request.SkillIds, ct);
            if (!skillResult.Success)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid bundled skill.",
                    detail: skillResult.Error);
            }

            var runner = runners.FirstOrDefault(r => r.Id == runnerId);
            if (runner is null)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status501NotImplemented,
                    title: "Agent Runner is not available.",
                    detail: $"No adapter is registered for '{runnerId.ToWireName()}'.");
            }

            var turnRequest = new AgentTurnRequest(
                Runner: runnerId,
                Prompt: request.Prompt.Trim(),
                TargetRepo: repo,
                SessionDirectory: sessionStore.GetSessionDirectory(repo),
                Model: model,
                Skills: skillResult.Skills,
                McpServers: mcpServers);

            return new SseAgentRunResult(runner, turnRequest);
        });

        return app;
    }

    private sealed class SseAgentRunResult(IAgentRunner runner, AgentTurnRequest turnRequest) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var ct = httpContext.RequestAborted;
            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-cache";
            httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            try
            {
                await foreach (var agentEvent in runner.RunTurnAsync(turnRequest, ct))
                {
                    await WriteEventAsync(httpContext.Response, agentEvent, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Client disconnected or canceled the SSE stream; the runner already terminated the CLI process.
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                if (!ct.IsCancellationRequested)
                {
                    await WriteEventAsync(
                        httpContext.Response,
                        new AgentRunnerEvent(AgentRunnerEventKind.Error, Text: ex.Message, IsError: true),
                        ct);
                    await WriteEventAsync(
                        httpContext.Response,
                        new AgentRunnerEvent(AgentRunnerEventKind.Completed, ExitCode: -1, IsError: true),
                        ct);
                }
            }
        }

        private static async Task WriteEventAsync(
            HttpResponse response,
            AgentRunnerEvent agentEvent,
            CancellationToken ct)
        {
            var eventName = agentEvent.Kind.ToWireName();
            var payload = JsonSerializer.Serialize(agentEvent, SseJsonOptions);
            await response.WriteAsync($"event: {eventName}\ndata: {payload}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }
    }

    private sealed class LowercaseEventKindConverter : JsonConverter<AgentRunnerEventKind>
    {
        public override AgentRunnerEventKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("AgentRunnerEventKind is write-only on the SSE stream.");

        public override void Write(Utf8JsonWriter writer, AgentRunnerEventKind value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToWireName());
    }
}

internal sealed record StartAgentRunRequest(
    string? Runner,
    string? Prompt,
    string? Model = null,
    IReadOnlyList<string>? SkillIds = null);

using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Options;
using Veuz.Server.Analysis;
using Veuz.Server.Hosting;
using Veuz.Server.Sessions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.AgentRunners;

internal static class AgentRunnerEndpoints
{
    private const string DefaultQueuedFeedbackPrompt =
        "Please address the queued inline ADR comments and document edits.";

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
            HttpContext http,
            GitClient git,
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            Stage1FeedbackQueue feedbackQueue,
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

            QueuedFeedbackBatch? queuedBatch = null;
            if (request.IncludeQueuedChanges)
            {
                queuedBatch = await feedbackQueue.SnapshotBatchAsync(repo, ct);
            }

            var prompt = string.IsNullOrWhiteSpace(request.Prompt)
                ? (queuedBatch is not null ? DefaultQueuedFeedbackPrompt : null)
                : request.Prompt.Trim();

            if (string.IsNullOrWhiteSpace(prompt))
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

            var mcpServers = options.Value.McpServers.ToList();
            if ((await RoslynAnalyzer.ProjectsAsync(repo, git, ct)).Count > 0)
            {
                var name = "roslyn";
                while (mcpServers.Any(s => s.Name == name)) name = "veuz-" + name;
                mcpServers.Add(new McpServerConfig
                {
                    Name = name,
                    HttpUrl = $"http://127.0.0.1:{http.Connection.LocalPort}{RoslynMcp.Path}/{repo.OpenId}",
                });
            }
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

            if (!AgentContextChipBuilder.TryNormalize(request.Context, out var normalizedContext, out var contextError))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid context chip.",
                    detail: contextError);
            }

            var contextChipPayload = normalizedContext is null
                ? null
                : AgentContextChipBuilder.BuildPayload(normalizedContext);

            var runnerName = runnerId.ToWireName();
            var session = await sessionStore.LoadSessionAsync(repo, ct);
            var priorTranscript = await sessionStore.LoadTranscriptAsync(repo, ct);
            var handoff = SessionHandoffBuilder.BuildIfSwitched(session, priorTranscript, runnerName, model);

            var userEntry = new TranscriptEntry(
                Id: Guid.NewGuid().ToString("N"),
                Role: "user",
                Runner: runnerName,
                Model: model,
                Text: prompt,
                CreatedAt: DateTimeOffset.UtcNow,
                SkillIds: request.SkillIds is { Count: > 0 } ? [.. request.SkillIds] : null,
                HandoffFrom: handoff?.From,
                QueuedFeedbackSummary: queuedBatch?.SummaryLabel,
                ContextReference: normalizedContext);

            await sessionStore.AppendTranscriptEntryAsync(repo, userEntry, ct);

            var turnRequest = new AgentTurnRequest(
                Runner: runnerId,
                Prompt: prompt,
                TargetRepo: repo,
                SessionDirectory: sessionStore.GetSessionDirectory(repo),
                Model: model,
                Skills: skillResult.Skills,
                McpServers: mcpServers,
                ContextHandoff: handoff?.Payload,
                QueuedFeedback: queuedBatch?.Payload,
                ContextChip: contextChipPayload);

            return new SseAgentRunResult(
                runner,
                turnRequest,
                sessionStore,
                feedbackQueue,
                targetRepoContext,
                handoff,
                queuedBatch,
                normalizedContext);
        });

        return app;
    }

    private sealed class SseAgentRunResult(
        IAgentRunner runner,
        AgentTurnRequest turnRequest,
        SessionStore sessionStore,
        Stage1FeedbackQueue feedbackQueue,
        TargetRepoContext targetRepoContext,
        SessionHandoff? handoff,
        QueuedFeedbackBatch? queuedBatch,
        AgentContextReference? contextReference) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var ct = httpContext.RequestAborted;
            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-cache";
            httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            var textBuilder = new StringBuilder();
            var thinkingBuilder = new StringBuilder();
            var toolCalls = new List<TranscriptToolCall>();
            var changedFiles = new HashSet<string>(StringComparer.Ordinal);
            var isError = false;
            var hasContent = false;
            var completedSuccessfully = false;

            try
            {
                if (handoff is not null)
                {
                    await WriteEventAsync(
                        httpContext.Response,
                        new AgentRunnerEvent(
                            AgentRunnerEventKind.Status,
                            Text: $"Context handoff injected ({handoff.From.Runner} -> {turnRequest.Runner.ToWireName()})"),
                        ct);
                }

                if (queuedBatch is not null)
                {
                    await WriteEventAsync(
                        httpContext.Response,
                        new AgentRunnerEvent(
                            AgentRunnerEventKind.Status,
                            Text: $"Batched {queuedBatch.SummaryLabel}"),
                        ct);
                }

                if (contextReference is not null)
                {
                    await WriteEventAsync(
                        httpContext.Response,
                        new AgentRunnerEvent(
                            AgentRunnerEventKind.Status,
                            Text: $"Context attached: {contextReference.Label}"),
                        ct);
                }

                await foreach (var agentEvent in runner.RunTurnAsync(turnRequest, ct))
                {
                    switch (agentEvent.Kind)
                    {
                        case AgentRunnerEventKind.Text when !string.IsNullOrEmpty(agentEvent.Text):
                            textBuilder.Append(agentEvent.Text);
                            hasContent = true;
                            break;
                        case AgentRunnerEventKind.Thinking when !string.IsNullOrEmpty(agentEvent.Text):
                            if (thinkingBuilder.Length > 0)
                            {
                                thinkingBuilder.AppendLine();
                            }

                            thinkingBuilder.Append(agentEvent.Text);
                            hasContent = true;
                            break;
                        case AgentRunnerEventKind.ToolCall when !string.IsNullOrWhiteSpace(agentEvent.ToolName):
                            toolCalls.Add(new TranscriptToolCall(agentEvent.ToolName, agentEvent.Text));
                            hasContent = true;
                            break;
                        case AgentRunnerEventKind.FileChange when agentEvent.ChangedFiles is { Count: > 0 }:
                            foreach (var file in agentEvent.ChangedFiles)
                            {
                                changedFiles.Add(file);
                            }

                            hasContent = true;
                            break;
                        case AgentRunnerEventKind.Error:
                            isError = true;
                            if (!string.IsNullOrEmpty(agentEvent.Text))
                            {
                                if (textBuilder.Length > 0)
                                {
                                    textBuilder.AppendLine();
                                }

                                textBuilder.Append(agentEvent.Text);
                            }

                            hasContent = true;
                            break;
                        case AgentRunnerEventKind.Completed when !agentEvent.IsError && (agentEvent.ExitCode is null or 0):
                            completedSuccessfully = true;
                            break;
                    }

                    await WriteEventAsync(httpContext.Response, agentEvent, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Client disconnected or canceled the SSE stream; the runner already terminated the CLI process.
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                isError = true;
                hasContent = true;
                textBuilder.Append(ex.Message);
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
            finally
            {
                // Deliberately use CancellationToken.None so partial assistant turns and completed
                // handoff/queue state still persist cleanly if the browser aborts the SSE stream.
                if (hasContent)
                {
                    var assistantEntry = new TranscriptEntry(
                        Id: Guid.NewGuid().ToString("N"),
                        Role: "assistant",
                        Runner: turnRequest.Runner.ToWireName(),
                        Model: turnRequest.Model,
                        Text: textBuilder.ToString(),
                        CreatedAt: DateTimeOffset.UtcNow,
                        Thinking: thinkingBuilder.Length > 0 ? thinkingBuilder.ToString() : null,
                        ToolCalls: toolCalls.Count > 0 ? toolCalls : null,
                        ChangedFiles: changedFiles.Count > 0 ? [.. changedFiles] : null,
                        IsError: isError,
                        Status: isError ? null : "active");

                    await sessionStore.AppendTranscriptEntryAsync(
                        turnRequest.TargetRepo,
                        assistantEntry,
                        CancellationToken.None);
                }

                // Only consume the pending handoff once the turn delivered output or completed.
                if (completedSuccessfully || (hasContent && !isError))
                {
                    var updatedSession = await sessionStore.RecordTurnInvocationAsync(
                        turnRequest.TargetRepo,
                        turnRequest.Runner.ToWireName(),
                        turnRequest.Model,
                        CancellationToken.None);
                    targetRepoContext.TryUpdateSession(turnRequest.TargetRepo, updatedSession);
                }

                // Preserve queued comments & edits if the user stops/aborts a turn mid-stream.
                if (queuedBatch is not null && completedSuccessfully && !ct.IsCancellationRequested)
                {
                    await feedbackQueue.MarkBatchSentAsync(
                        turnRequest.TargetRepo,
                        queuedBatch,
                        CancellationToken.None);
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
    IReadOnlyList<string>? SkillIds = null,
    bool IncludeQueuedChanges = false,
    AgentContextReference? Context = null);

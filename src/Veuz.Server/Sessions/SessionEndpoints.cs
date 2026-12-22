using Veuz.Server.AgentRunners;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Sessions;

internal static class SessionEndpoints
{
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/session");

        group.MapGet("/", async (
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            Stage1FeedbackQueue feedbackQueue,
            CancellationToken ct) =>
        {
            if (targetRepoContext.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            var session = await sessionStore.LoadSessionAsync(repo, ct);
            return await BuildResponseAsync(repo, session, sessionStore, feedbackQueue, transcriptOverride: null, ct);
        });

        group.MapPut("/runner", async (
            SwitchRunnerRequest request,
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            Stage1FeedbackQueue feedbackQueue,
            CancellationToken ct) =>
        {
            if (targetRepoContext.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (!AgentRunnerIds.TryParse(request.Runner, out var runnerId))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Unsupported Agent Runner.",
                    detail: "Specify 'codex' or 'gemini' as the runner.");
            }

            var model = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model.Trim();
            if (model is not null && (model.StartsWith('-') || model.Any(char.IsControl)))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid model identifier.",
                    detail: "Model names must not start with '-' or contain control characters.");
            }

            var updated = await sessionStore.UpdateRunnerSelectionAsync(repo, runnerId.ToWireName(), model, ct);
            targetRepoContext.TryUpdateSession(repo, updated);
            return await BuildResponseAsync(repo, updated, sessionStore, feedbackQueue, transcriptOverride: null, ct);
        });

        group.MapPost("/decisions", async (
            AddDecisionRequest request,
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            Stage1FeedbackQueue feedbackQueue,
            CancellationToken ct) =>
        {
            if (targetRepoContext.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (string.IsNullOrWhiteSpace(request.Text))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Decision text is required.",
                    detail: "Provide a concise summary of the settled decision.");
            }

            var updated = await sessionStore.AddSettledDecisionAsync(repo, request.Text.Trim(), ct);
            targetRepoContext.TryUpdateSession(repo, updated);
            return await BuildResponseAsync(repo, updated, sessionStore, feedbackQueue, transcriptOverride: null, ct);
        });

        group.MapPatch("/transcript/{entryId}", async (
            string entryId,
            UpdateTranscriptStatusRequest request,
            TargetRepoContext targetRepoContext,
            SessionStore sessionStore,
            Stage1FeedbackQueue feedbackQueue,
            CancellationToken ct) =>
        {
            if (targetRepoContext.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            var status = request.Status?.Trim().ToLowerInvariant();
            if (status is not ("active" or "settled"))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid transcript status.",
                    detail: "Status must be 'active' or 'settled'.");
            }

            var updateResult = await sessionStore.UpdateTranscriptEntryStatusAsync(repo, entryId, status, ct);
            if (updateResult.Outcome == TranscriptStatusUpdateOutcome.NotFound)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Transcript entry not found.",
                    detail: $"No transcript entry with id '{entryId}' exists in this Session.");
            }

            if (updateResult.Outcome == TranscriptStatusUpdateOutcome.NotEligible)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Transcript entry cannot be settled.",
                    detail: "Only non-error assistant turns can be marked active or settled.");
            }

            var session = await sessionStore.LoadSessionAsync(repo, ct);
            return await BuildResponseAsync(repo, session, sessionStore, feedbackQueue, updateResult.Transcript, ct);
        });

        return app;
    }

    private static async Task<IResult> BuildResponseAsync(
        TargetRepo repo,
        SessionMetadata session,
        SessionStore sessionStore,
        Stage1FeedbackQueue feedbackQueue,
        IReadOnlyList<TranscriptEntry>? transcriptOverride,
        CancellationToken ct)
    {
        var transcript = transcriptOverride ?? await sessionStore.LoadTranscriptAsync(repo, ct);
        var queuedChanges = await feedbackQueue.GetSummaryAsync(repo, ct);
        return Results.Ok(ToResponse(repo, session, transcript, queuedChanges));
    }

    private static SessionStateResponse ToResponse(
        TargetRepo repo,
        SessionMetadata session,
        IReadOnlyList<TranscriptEntry> transcript,
        QueuedChangesSummary queuedChanges)
    {
        var activeRunner = string.IsNullOrWhiteSpace(session.ActiveRunner) ? "codex" : session.ActiveRunner;
        var pendingHandoff = SessionHandoffBuilder.HasPendingSwitch(
            session,
            transcript,
            activeRunner,
            session.ActiveModel);
        var onboarding = TargetRepoOnboarding.Inspect(repo);

        return new SessionStateResponse(
            SessionId: session.SessionId,
            RepoName: repo.Name,
            RepoRootPath: repo.RootPath,
            ActiveStageId: session.ActiveStageId,
            ActiveRunner: activeRunner,
            ActiveModel: session.ActiveModel,
            LastInvokedRunner: session.LastInvokedRunner,
            LastInvokedModel: session.LastInvokedModel,
            PendingHandoff: pendingHandoff,
            SettledDecisions: session.SettledDecisions ?? [],
            Transcript: transcript,
            Onboarding: onboarding,
            QueuedChanges: queuedChanges);
    }

    private static IResult NoTargetRepo() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "No Target Repo is open.",
            detail: "Open or clone a git repository before inspecting a Session.");
}

internal sealed record SwitchRunnerRequest(string? Runner, string? Model = null);

internal sealed record AddDecisionRequest(string? Text);

internal sealed record UpdateTranscriptStatusRequest(string? Status);

internal sealed record SessionStateResponse(
    string SessionId,
    string RepoName,
    string RepoRootPath,
    string ActiveStageId,
    string ActiveRunner,
    string? ActiveModel,
    string? LastInvokedRunner,
    string? LastInvokedModel,
    bool PendingHandoff,
    IReadOnlyList<string> SettledDecisions,
    IReadOnlyList<TranscriptEntry> Transcript,
    OnboardingStatus Onboarding,
    QueuedChangesSummary QueuedChanges);

using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

internal static class GitHubEndpoints
{
    public static IEndpointRouteBuilder MapGitHubEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/review", FinalReview.LoadAsync);
        app.MapPost("/api/review/pr", PullRequests.PublishAsync);
        var group = app.MapGroup("/api/github");

        group.MapGet("/board", async (
            int? leadIssue,
            bool? liveWork,
            GitClient git,
            TargetRepoContext context,
            IGitHubIssuesClient githubClient,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "No Target Repo is open.",
                    detail: "Open or clone a git repository before loading GitHub Issues.");
            }

            if (leadIssue is <= 0)
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Invalid Lead Issue number.",
                    detail: "The leadIssue query parameter must be a positive integer.");
            }

            var result = await githubClient.GetBoardAsync(repo, leadIssue, ct);
            if (!result.IsSuccess)
            {
                return MapGitHubError(result.Error!);
            }

            var board = result.Board!;
            if (liveWork == true)
            {
                board = board with { Worktrees = await git.ListWorktreesAsync(repo, ct) };
            }

            return Results.Ok(board);
        });

        group.MapGet("/triage", async (string? label, string? cursor, TargetRepoContext context,
            IGitHubIssuesClient githubClient, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return Results.Problem(statusCode: 404, title: "No Target Repo is open.");
            }
            if (label is not null && !TriageUpdate.IsCanonical(label))
            {
                return Results.Problem(statusCode: 400, title: "Invalid triage label.");
            }

            var (page, error) = await githubClient.GetTriageAsync(repo, label, cursor, ct);
            return error is null ? Results.Ok(page) : MapGitHubError(error);
        });

        group.MapPut("/triage/{number:int}", async (int number, TriageUpdate update, TargetRepoContext context,
            IGitHubIssuesClient githubClient, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return Results.Problem(statusCode: 404, title: "No Target Repo is open.");
            }
            if (number <= 0 || !TriageUpdate.IsCanonical(update.Label) || string.IsNullOrWhiteSpace(update.Repository))
            {
                return Results.Problem(statusCode: 400, title: "Invalid issue or triage label.");
            }

            var error = await githubClient.SetTriageAsync(repo, number, update, ct);
            return error is null ? Results.NoContent() : MapGitHubError(error);
        });

        return app;
    }

    internal static IResult MapGitHubError(GitHubCliError error)
    {
        var statusCode = error.Kind switch
        {
            GitHubCliErrorKind.IssueNotFound => StatusCodes.Status404NotFound,
            GitHubCliErrorKind.GhNotInstalled => StatusCodes.Status503ServiceUnavailable,
            GitHubCliErrorKind.NotAuthenticated => StatusCodes.Status502BadGateway,
            GitHubCliErrorKind.NotGitHubRepository => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status502BadGateway,
        };

        return Results.Problem(
            statusCode: statusCode,
            title: error.Title,
            detail: error.Detail);
    }
}

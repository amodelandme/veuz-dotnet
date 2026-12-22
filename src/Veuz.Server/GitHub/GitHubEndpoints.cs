using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

internal static class GitHubEndpoints
{
    public static IEndpointRouteBuilder MapGitHubEndpoints(this IEndpointRouteBuilder app)
    {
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

        return app;
    }

    private static IResult MapGitHubError(GitHubCliError error)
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

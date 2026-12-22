namespace Veuz.Server.TargetRepos;

internal static class TargetRepoEndpoints
{
    public static IEndpointRouteBuilder MapTargetRepoEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/target-repo");

        group.MapGet("/", (TargetRepoContext context) =>
            context.Current is { } repo
                ? Results.Ok(new TargetRepoResponse(repo.Name, repo.RootPath))
                : NoTargetRepo());

        group.MapGet("/files", async (string path, TargetRepoContext context, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (!repo.TryResolvePath(path, out var fullPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status400BadRequest,
                    title: "Path is outside the Target Repo.",
                    detail: "File paths must resolve inside the Target Repo root.");
            }

            if (!File.Exists(fullPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "File not found in the Target Repo.");
            }

            var content = await File.ReadAllTextAsync(fullPath, ct);
            return Results.Ok(new RepoFileResponse(repo.ToRelativePath(fullPath), content));
        });

        return app;
    }

    private static IResult NoTargetRepo() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "No Target Repo is open.",
            detail: "veuz-dotnet was launched outside a git repository.");
}

internal sealed record TargetRepoResponse(string Name, string RootPath);

internal sealed record RepoFileResponse(string Path, string Content);

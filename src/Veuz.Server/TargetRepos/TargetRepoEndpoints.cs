using Veuz.Server.Docs;
using Veuz.Server.FileSystem;
using Veuz.Server.Sessions;

namespace Veuz.Server.TargetRepos;

internal static class TargetRepoEndpoints
{
    public static IEndpointRouteBuilder MapTargetRepoEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/target-repo");

        group.MapGet("/", (TargetRepoContext context) =>
        {
            var snapshot = context.GetSnapshot();
            return snapshot.Repo is { } repo
                ? Results.Ok(ToResponse(repo, snapshot.Session))
                : NoTargetRepo();
        });

        group.MapPost("/open", async (
            OpenTargetRepoRequest request,
            TargetRepoContext context,
            SessionStore sessionStore,
            DocWatchService watchService,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest("Repository path is required.", "Enter a local directory inside a git repository.");
            }

            var trimmedPath = request.Path.Trim();
            if (!Directory.Exists(trimmedPath))
            {
                return BadRequest(
                    "Directory not found.",
                    $"'{trimmedPath}' does not exist or is not a directory.");
            }

            var repo = TargetRepo.Discover(trimmedPath);
            if (repo is null)
            {
                return BadRequest(
                    "Not a git repository.",
                    $"'{trimmedPath}' is not inside a git repository.");
            }

            return await ActivateRepoAsync(repo, context, sessionStore, watchService, ct);
        });

        group.MapPost("/clone", async (
            CloneTargetRepoRequest request,
            TargetRepoContext context,
            SessionStore sessionStore,
            DocWatchService watchService,
            GitClient gitClient,
            CancellationToken ct) =>
        {
            if (!GitClient.IsSafeRepositoryUrl(request.Url))
            {
                return BadRequest(
                    "Invalid repository URL.",
                    "Provide a valid git repository URL or path without leading dashes or control characters.");
            }

            if (string.IsNullOrWhiteSpace(request.DestinationPath))
            {
                return BadRequest(
                    "Destination path is required.",
                    "Enter the local directory where the repository should be cloned.");
            }

            var destinationPath = PathContainment.Canonicalize(request.DestinationPath.Trim());
            if (File.Exists(destinationPath))
            {
                return BadRequest(
                    "Destination path is a file.",
                    $"'{destinationPath}' already exists as a file.");
            }

            if (Directory.Exists(destinationPath) && Directory.EnumerateFileSystemEntries(destinationPath).Any())
            {
                return BadRequest(
                    "Destination directory is not empty.",
                    $"'{destinationPath}' already exists and contains files.");
            }

            var parentDir = Path.GetDirectoryName(destinationPath);
            var createdParentDir = false;
            if (!string.IsNullOrEmpty(parentDir) && !Directory.Exists(parentDir))
            {
                Directory.CreateDirectory(parentDir);
                createdParentDir = true;
            }

            var result = await gitClient.CloneAsync(request.Url.Trim(), destinationPath, ct);
            if (!result.Success)
            {
                if (createdParentDir)
                {
                    TryDeleteIfEmpty(parentDir!);
                }

                var detail = string.IsNullOrWhiteSpace(result.StdErr)
                    ? "git clone exited with a non-zero status code."
                    : result.StdErr.Trim();
                return BadRequest("Failed to clone repository.", detail);
            }

            var repo = TargetRepo.Discover(destinationPath);
            if (repo is null)
            {
                return BadRequest(
                    "Cloned directory is not a valid git repository.",
                    $"'{destinationPath}' does not contain a .git directory.");
            }

            return await ActivateRepoAsync(repo, context, sessionStore, watchService, ct);
        });

        group.MapGet("/files", async (string path, TargetRepoContext context, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (!repo.TryResolvePath(path, out var fullPath))
            {
                return BadRequest(
                    "Path is outside the Target Repo.",
                    "File paths must resolve inside the Target Repo root.");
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

    private static async Task<IResult> ActivateRepoAsync(
        TargetRepo repo,
        TargetRepoContext context,
        SessionStore sessionStore,
        DocWatchService watchService,
        CancellationToken ct)
    {
        var session = await sessionStore.OpenOrCreateAsync(repo, ct);
        context.Switch(repo, session);
        watchService.EnsureWatching(repo);
        return Results.Ok(ToResponse(repo, session));
    }

    private static void TryDeleteIfEmpty(string directoryPath)
    {
        try
        {
            if (Directory.Exists(directoryPath) && !Directory.EnumerateFileSystemEntries(directoryPath).Any())
            {
                Directory.Delete(directoryPath);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup of newly created parent directory.
        }
    }

    private static TargetRepoResponse ToResponse(TargetRepo repo, SessionMetadata? session) =>
        new(
            repo.Name,
            repo.RootPath,
            session is null
                ? null
                : new SessionSummaryResponse(
                    session.SessionId,
                    session.ActiveStageId,
                    session.CreatedAt,
                    session.UpdatedAt));

    private static IResult BadRequest(string title, string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            detail: detail);

    private static IResult NoTargetRepo() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "No Target Repo is open.",
            detail: "veuz-dotnet was launched outside a git repository.");
}

internal sealed record OpenTargetRepoRequest(string? Path);

internal sealed record CloneTargetRepoRequest(string? Url, string? DestinationPath);

internal sealed record TargetRepoResponse(string Name, string RootPath, SessionSummaryResponse? Session);

internal sealed record SessionSummaryResponse(
    string SessionId,
    string ActiveStageId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record RepoFileResponse(string Path, string Content);

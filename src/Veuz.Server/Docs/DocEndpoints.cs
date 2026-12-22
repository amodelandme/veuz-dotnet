using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

internal static class DocEndpoints
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapDocEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/docs");

        group.MapGet("/", (TargetRepoContext context) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            var documents = TargetRepoDocs.ListDocuments(repo);
            return Results.Ok(new DocListResponse(documents));
        });

        group.MapGet("/content", async (string path, TargetRepoContext context, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (!TargetRepoDocs.TryResolveAllowedDoc(repo, path, out var fullPath, out var relativePath))
            {
                return BadRequest(
                    "Invalid document path.",
                    "Document paths must resolve to GLOSSARY.md or a Markdown file inside docs/ or Docs/.");
            }

            if (!File.Exists(fullPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Document not found.",
                    detail: $"'{relativePath}' does not exist in the Target Repo.");
            }

            var content = await File.ReadAllTextAsync(fullPath, ct);
            return Results.Ok(new DocContentResponse(relativePath, content));
        });

        group.MapPut("/content", async (SaveDocRequest request, TargetRepoContext context, CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest("Document path is required.", "Provide the relative path of the document to save.");
            }

            if (request.Content is null)
            {
                return BadRequest("Document content is required.", "Provide the Markdown text to write.");
            }

            if (!TargetRepoDocs.TryResolveAllowedDoc(repo, request.Path, out var fullPath, out var relativePath))
            {
                return BadRequest(
                    "Invalid document path.",
                    "Only GLOSSARY.md and Markdown files inside docs/ or Docs/ can be edited here.");
            }

            await WriteAtomicUtf8Async(fullPath, request.Content, ct);
            return Results.Ok(new SaveDocResponse(relativePath, request.Content, DateTimeOffset.UtcNow));
        });

        group.MapGet("/diff", async (
            string path,
            TargetRepoContext context,
            GitClient gitClient,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (!TargetRepoDocs.TryResolveAllowedDoc(repo, path, out var fullPath, out var relativePath))
            {
                return BadRequest(
                    "Invalid document path.",
                    "Document paths must resolve to GLOSSARY.md or a Markdown file inside docs/ or Docs/.");
            }

            var diffResponse = await ComputeGitDiffAsync(repo, gitClient, fullPath, relativePath, ct);
            return Results.Ok(diffResponse);
        });

        group.MapPost("/diff", async (
            DraftDiffRequest request,
            TargetRepoContext context,
            GitClient gitClient,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest("Document path is required.", "Provide the relative path of the document to diff.");
            }

            if (!TargetRepoDocs.TryResolveAllowedDoc(repo, request.Path, out var fullPath, out var relativePath))
            {
                return BadRequest(
                    "Invalid document path.",
                    "Document paths must resolve to GLOSSARY.md or a Markdown file inside docs/ or Docs/.");
            }

            if (request.Content is not null)
            {
                var diskContent = File.Exists(fullPath)
                    ? await File.ReadAllTextAsync(fullPath, ct)
                    : string.Empty;
                if (!string.Equals(diskContent, request.Content, StringComparison.Ordinal))
                {
                    var unsavedDiff = UnifiedDiff.Create(relativePath, diskContent, request.Content);
                    return Results.Ok(new DocDiffResponse(relativePath, unsavedDiff, "unsaved"));
                }
            }

            var diffResponse = await ComputeGitDiffAsync(repo, gitClient, fullPath, relativePath, ct);
            return Results.Ok(diffResponse);
        });

        group.MapGet("/events", (TargetRepoContext context, DocWatchService watchService) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            return new DocEventsSseResult(watchService, repo);
        });

        return app;
    }

    private static async Task<DocDiffResponse> ComputeGitDiffAsync(
        TargetRepo repo,
        GitClient gitClient,
        string fullPath,
        string relativePath,
        CancellationToken ct)
    {
        var isTracked = await gitClient.IsTrackedAsync(repo.RootPath, relativePath, ct);
        if (!isTracked)
        {
            if (!File.Exists(fullPath))
            {
                return new DocDiffResponse(relativePath, string.Empty, "clean");
            }

            var content = await File.ReadAllTextAsync(fullPath, ct);
            var addedDiff = UnifiedDiff.ForNewFile(relativePath, content);
            return new DocDiffResponse(
                relativePath,
                addedDiff,
                string.IsNullOrEmpty(addedDiff) ? "clean" : "untracked");
        }

        var hasHead = await gitClient.HasHeadCommitAsync(repo.RootPath, ct);
        var gitDiff = await gitClient.DiffFileAsync(repo.RootPath, relativePath, againstHead: hasHead, ct);
        if (!gitDiff.Success || string.IsNullOrWhiteSpace(gitDiff.StdOut))
        {
            return new DocDiffResponse(relativePath, string.Empty, "clean");
        }

        return new DocDiffResponse(relativePath, gitDiff.StdOut, "git");
    }

    private sealed class DocEventsSseResult(DocWatchService watchService, TargetRepo repo) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var ct = httpContext.RequestAborted;
            httpContext.Response.StatusCode = StatusCodes.Status200OK;
            httpContext.Response.ContentType = "text/event-stream; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-cache";
            httpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

            using var subscription = watchService.Subscribe(repo);

            try
            {
                await WriteEventAsync(httpContext.Response, "connected", new { repo = repo.Name }, ct);
                await foreach (var changed in subscription.Reader.ReadAllAsync(ct))
                {
                    await WriteEventAsync(httpContext.Response, "doc_changed", changed, ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Client disconnected from the doc watch SSE stream.
            }
        }

        private static async Task WriteEventAsync<T>(HttpResponse response, string eventName, T payload, CancellationToken ct)
        {
            var json = JsonSerializer.Serialize(payload, SseJsonOptions);
            await response.WriteAsync($"event: {eventName}\ndata: {json}\n\n", ct);
            await response.Body.FlushAsync(ct);
        }
    }

    private static async Task WriteAtomicUtf8Async(string destinationPath, string content, CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(destinationPath)!;
        Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(destinationPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch (IOException)
            {
                // Best effort temp cleanup.
            }

            throw;
        }
    }

    private static IResult BadRequest(string title, string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            detail: detail);

    private static IResult NoTargetRepo() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "No Target Repo is open.",
            detail: "Open or clone a git repository before viewing or editing documents.");
}

internal sealed record DocListResponse(IReadOnlyList<DocSummary> Documents);

internal sealed record DocContentResponse(string Path, string Content);

internal sealed record SaveDocRequest(string? Path, string? Content);

internal sealed record SaveDocResponse(string Path, string Content, DateTimeOffset UpdatedAt);

internal sealed record DraftDiffRequest(string? Path, string? Content);

internal sealed record DocDiffResponse(string Path, string Diff, string Source);

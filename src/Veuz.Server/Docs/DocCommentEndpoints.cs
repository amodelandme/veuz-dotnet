using Veuz.Server.TargetRepos;

namespace Veuz.Server.Docs;

internal static class DocCommentEndpoints
{
    public static IEndpointRouteBuilder MapDocCommentEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/docs/comments");

        group.MapGet("/", async (
            string? path,
            TargetRepoContext context,
            DocCommentStore commentStore,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            string? resolvedRelativePath = null;
            if (!string.IsNullOrWhiteSpace(path))
            {
                if (!TargetRepoDocs.TryResolveAllowedDoc(repo, path, out _, out resolvedRelativePath))
                {
                    return BadRequest(
                        "Invalid document path.",
                        "Document paths must resolve to GLOSSARY.md or a Markdown file inside docs/ or Docs/.");
                }
            }

            var threads = await commentStore.ListAsync(repo, resolvedRelativePath, ct);
            return Results.Ok(new DocCommentListResponse(threads));
        });

        group.MapPost("/", async (
            CreateDocCommentRequest request,
            TargetRepoContext context,
            DocCommentStore commentStore,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (string.IsNullOrWhiteSpace(request.Path))
            {
                return BadRequest("Document path is required.", "Provide the relative path of the document to comment on.");
            }

            if (!TargetRepoDocs.TryResolveAllowedDoc(repo, request.Path, out var fullPath, out var relativePath))
            {
                return BadRequest(
                    "Invalid document path.",
                    "Comments can only be anchored to GLOSSARY.md or Markdown files inside docs/ or Docs/.");
            }

            if (!File.Exists(fullPath))
            {
                return Results.Problem(
                    statusCode: StatusCodes.Status404NotFound,
                    title: "Document not found.",
                    detail: $"'{relativePath}' does not exist in the Target Repo.");
            }

            if (string.IsNullOrWhiteSpace(request.BlockId))
            {
                return BadRequest("Block identifier is required.", "Specify the Markdown block to anchor this comment to.");
            }

            if (string.IsNullOrWhiteSpace(request.Body))
            {
                return BadRequest("Comment text is required.", "Provide a non-empty comment body.");
            }

            var created = await commentStore.CreateAsync(
                repo,
                relativePath,
                request.BlockId,
                request.HeadingPath,
                request.BlockExcerpt,
                request.Body,
                ct);

            return Results.Created($"/api/docs/comments/{created.Id}", created);
        });

        group.MapPost("/{threadId}/replies", async (
            string threadId,
            AddDocCommentReplyRequest request,
            TargetRepoContext context,
            DocCommentStore commentStore,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            if (string.IsNullOrWhiteSpace(request.Body))
            {
                return BadRequest("Reply text is required.", "Provide a non-empty reply body.");
            }

            var author = string.IsNullOrWhiteSpace(request.Author) ? "user" : request.Author.Trim().ToLowerInvariant();
            if (author is not ("user" or "agent"))
            {
                return BadRequest("Invalid comment author.", "Author must be 'user' or 'agent'.");
            }

            var updated = await commentStore.AddReplyAsync(repo, threadId, request.Body, author, ct);
            if (updated is null)
            {
                return ThreadNotFound(threadId);
            }

            return Results.Ok(updated);
        });

        group.MapPatch("/{threadId}", async (
            string threadId,
            UpdateDocCommentStatusRequest request,
            TargetRepoContext context,
            DocCommentStore commentStore,
            CancellationToken ct) =>
        {
            if (context.Current is not { } repo)
            {
                return NoTargetRepo();
            }

            var status = request.Status?.Trim().ToLowerInvariant();
            if (status is not ("open" or "resolved"))
            {
                return BadRequest("Invalid comment status.", "Status must be 'open' or 'resolved'.");
            }

            var updated = await commentStore.UpdateStatusAsync(repo, threadId, status, ct);
            if (updated is null)
            {
                return ThreadNotFound(threadId);
            }

            return Results.Ok(updated);
        });

        return app;
    }

    private static IResult BadRequest(string title, string detail) =>
        Results.Problem(
            statusCode: StatusCodes.Status400BadRequest,
            title: title,
            detail: detail);

    private static IResult ThreadNotFound(string threadId) =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "Comment thread not found.",
            detail: $"No comment thread with id '{threadId}' exists in this Session.");

    private static IResult NoTargetRepo() =>
        Results.Problem(
            statusCode: StatusCodes.Status404NotFound,
            title: "No Target Repo is open.",
            detail: "Open or clone a git repository before managing document comments.");
}

internal sealed record DocCommentListResponse(IReadOnlyList<DocCommentThread> Threads);

internal sealed record CreateDocCommentRequest(
    string? Path,
    string? BlockId,
    string? Body,
    string? HeadingPath = null,
    string? BlockExcerpt = null);

internal sealed record AddDocCommentReplyRequest(string? Body, string? Author = null);

internal sealed record UpdateDocCommentStatusRequest(string? Status);

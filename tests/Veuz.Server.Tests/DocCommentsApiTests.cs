using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class DocCommentsApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("doc-comments");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Creates_replies_resolves_reopens_and_persists_inline_comment_threads_externally_without_dirtying_target_repo()
    {
        const string adrContent = "# ADR-0001: Auth\n\n## Decision\n\nUse HS256 for signing tokens.\n";
        _repo.WriteFile("docs/adr/0001-auth.md", adrContent);
        _repo.WriteFile("GLOSSARY.md", "# Glossary\n\n**Target Repo**: Local git repo.\n");
        _repo.CommitAll("seed docs");

        var sharedDataDir = Path.Combine(_repo.OutsideDirectory, "shared-veuz-data");
        string threadId;

        await using (var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: new Dictionary<string, string?> { ["Veuz:DataDirectory"] = sharedDataDir }))
        {
            using var client = factory.CreateClient();

            // Create a block-anchored comment on an ADR.
            var createResponse = await client.PostAsJsonAsync(
                "/api/docs/comments",
                new
                {
                    path = "docs/adr/0001-auth.md",
                    blockId = "decision:b1",
                    headingPath = "Decision",
                    blockExcerpt = "Use HS256 for signing tokens.",
                    body = "Should we enforce RS256 instead of HS256?",
                },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            var created = await createResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            threadId = created.GetProperty("id").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(threadId));
            Assert.Equal("docs/adr/0001-auth.md", created.GetProperty("docPath").GetString());
            Assert.Equal("decision:b1", created.GetProperty("blockId").GetString());
            Assert.Equal("open", created.GetProperty("status").GetString());
            var initialMessages = created.GetProperty("messages").EnumerateArray().ToArray();
            var firstMessage = Assert.Single(initialMessages);
            Assert.Equal("user", firstMessage.GetProperty("author").GetString());
            Assert.Equal("Should we enforce RS256 instead of HS256?", firstMessage.GetProperty("body").GetString());

            // Reply to the existing thread.
            var replyResponse = await client.PostAsJsonAsync(
                $"/api/docs/comments/{threadId}/replies",
                new { body = "Agreed — RS256 simplifies cross-service verification." },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, replyResponse.StatusCode);
            var replied = await replyResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Equal(2, replied.GetProperty("messages").GetArrayLength());

            // Resolve the thread.
            var resolveResponse = await client.PatchAsJsonAsync(
                $"/api/docs/comments/{threadId}",
                new { status = "resolved" },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, resolveResponse.StatusCode);
            var resolved = await resolveResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Equal("resolved", resolved.GetProperty("status").GetString());

            // Also create an open comment on GLOSSARY.md.
            var glossaryComment = await client.PostAsJsonAsync(
                "/api/docs/comments",
                new
                {
                    path = "GLOSSARY.md",
                    blockId = "glossary:b1",
                    headingPath = "Glossary",
                    blockExcerpt = "**Target Repo**: Local git repo.",
                    body = "Clarify bare repos are not supported.",
                },
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.Created, glossaryComment.StatusCode);
        }

        // Reload server from the same external Session data directory and verify persistence + reopen.
        await using (var reloaded = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: new Dictionary<string, string?> { ["Veuz:DataDirectory"] = sharedDataDir }))
        {
            using var client = reloaded.CreateClient();

            var adrComments = await client.GetFromJsonAsync<JsonElement>(
                "/api/docs/comments?path=docs/adr/0001-auth.md",
                TestContext.Current.CancellationToken);
            var adrThread = Assert.Single(adrComments.GetProperty("threads").EnumerateArray());
            Assert.Equal(threadId, adrThread.GetProperty("id").GetString());
            Assert.Equal("resolved", adrThread.GetProperty("status").GetString());
            Assert.Equal(2, adrThread.GetProperty("messages").GetArrayLength());

            // Reopen the thread.
            var reopenResponse = await client.PatchAsJsonAsync(
                $"/api/docs/comments/{threadId}",
                new { status = "open" },
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, reopenResponse.StatusCode);
            var reopened = await reopenResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            Assert.Equal("open", reopened.GetProperty("status").GetString());

            // Listing without a path filter returns threads across all docs in the Session.
            var allComments = await client.GetFromJsonAsync<JsonElement>(
                "/api/docs/comments",
                TestContext.Current.CancellationToken);
            Assert.Equal(2, allComments.GetProperty("threads").GetArrayLength());
        }

        // Target Repo must remain completely clean — zero comment markers or sidecars inside the repo.
        Assert.Empty(_repo.GetStatusPorcelain().Trim());
        Assert.Equal(
            adrContent,
            await File.ReadAllTextAsync(Path.Combine(_repo.RootPath, "docs/adr/0001-auth.md"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rejects_path_traversal_non_doc_paths_and_invalid_comment_requests()
    {
        _repo.WriteFile("docs/adr/0001-auth.md", "# Auth\n");
        _repo.WriteFile("src/Program.cs", "Console.WriteLine();");
        _repo.WriteOutsideFile("secret.md", "# Secret\n");

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var traversalList = await client.GetAsync("/api/docs/comments?path=../secret.md", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, traversalList.StatusCode);

        var traversalCreate = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "../secret.md", blockId = "b1", body = "Trying to escape" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, traversalCreate.StatusCode);

        var nonDocCreate = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "src/Program.cs", blockId = "b1", body = "Not a doc" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, nonDocCreate.StatusCode);

        var missingDocCreate = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "docs/adr/9999-missing.md", blockId = "b1", body = "Missing file" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, missingDocCreate.StatusCode);

        var blankBodyCreate = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "docs/adr/0001-auth.md", blockId = "b1", body = "   " },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, blankBodyCreate.StatusCode);

        var unknownThreadReply = await client.PostAsJsonAsync(
            "/api/docs/comments/nonexistent/replies",
            new { body = "Hello?" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, unknownThreadReply.StatusCode);

        var invalidStatus = await client.PatchAsJsonAsync(
            "/api/docs/comments/nonexistent",
            new { status = "archived" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, invalidStatus.StatusCode);
    }
}

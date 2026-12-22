using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class DocsApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("docs-workbench");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Lists_glossary_and_markdown_documents_under_docs_or_Docs_and_skips_escaping_symlinks()
    {
        _repo.WriteFile("GLOSSARY.md", "# Glossary\n");
        _repo.WriteFile("docs/adr/0001-initial.md", "# ADR 1\n");
        _repo.WriteFile("Docs/adr/0002-second.md", "# ADR 2\n");
        _repo.WriteFile("docs/notes.txt", "ignored");
        _repo.WriteFile("README.md", "# Root readme not in doc list");

        var outsideSecret = _repo.WriteOutsideFile("secret.md", "# Secret");
        var symlinkPath = Path.Combine(_repo.RootPath, "docs", "adr", "9999-escape.md");
        File.CreateSymbolicLink(symlinkPath, outsideSecret);

        // In-repo symlink pointing outside docs/ must also be excluded from listing.
        var inRepoReadmeSymlink = Path.Combine(_repo.RootPath, "docs", "adr", "9998-readme.md");
        File.CreateSymbolicLink(inRepoReadmeSymlink, Path.Combine(_repo.RootPath, "README.md"));

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var response = await client.GetFromJsonAsync<JsonElement>("/api/docs", TestContext.Current.CancellationToken);
        var docs = response.GetProperty("documents").EnumerateArray().ToArray();

        var paths = docs.Select(d => d.GetProperty("path").GetString()).ToArray();
        Assert.Contains("GLOSSARY.md", paths);
        Assert.Contains("docs/adr/0001-initial.md", paths);
        Assert.Contains("Docs/adr/0002-second.md", paths);
        Assert.DoesNotContain("docs/adr/9999-escape.md", paths);
        Assert.DoesNotContain("docs/adr/9998-readme.md", paths);
        Assert.DoesNotContain("docs/notes.txt", paths);
        Assert.DoesNotContain("README.md", paths);
        Assert.Equal("glossary", docs[0].GetProperty("kind").GetString());
        Assert.Equal("GLOSSARY.md", docs[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task Reads_and_safely_writes_doc_content_while_blocking_path_traversal_and_non_doc_writes()
    {
        _repo.WriteFile("docs/adr/0001-initial.md", "# Initial\n\nOriginal text.\n");
        _repo.WriteFile("src/App.cs", "class App {}");
        _repo.WriteOutsideFile("outside.md", "top secret");

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var read = await client.GetFromJsonAsync<JsonElement>(
            "/api/docs/content?path=docs/adr/0001-initial.md",
            TestContext.Current.CancellationToken);
        Assert.Equal("# Initial\n\nOriginal text.\n", read.GetProperty("content").GetString());

        var traversalRead = await client.GetAsync(
            "/api/docs/content?path=../outside.md",
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, traversalRead.StatusCode);

        var save = await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-initial.md", content = "# Initial\n\nUpdated text.\n" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Equal(
            "# Initial\n\nUpdated text.\n",
            await File.ReadAllTextAsync(Path.Combine(_repo.RootPath, "docs/adr/0001-initial.md"), TestContext.Current.CancellationToken));

        var traversalWrite = await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "../outside.md", content = "pwned" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, traversalWrite.StatusCode);
        Assert.Equal(
            "top secret",
            await File.ReadAllTextAsync(Path.Combine(_repo.OutsideDirectory, "outside.md"), TestContext.Current.CancellationToken));

        var nonDocWrite = await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "src/App.cs", content = "// overwritten" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, nonDocWrite.StatusCode);
        Assert.Equal(
            "class App {}",
            await File.ReadAllTextAsync(Path.Combine(_repo.RootPath, "src/App.cs"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Generates_git_diff_after_save_untracked_diff_for_new_doc_and_unsaved_diff_for_draft()
    {
        _repo.WriteFile("docs/adr/0001-auth.md", "# Auth\n\nUse HS256.\n");
        _repo.WriteFile("docs/adr/0003-crlf.md", "# CRLF\r\n\r\nBody.\r\n");
        _repo.CommitAll("initial commit");
        _repo.WriteFile("docs/adr/0002-new.md", "# New ADR\n\nFresh content.\n");

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        // Clean tracked file has no diff.
        var cleanDiff = await client.GetFromJsonAsync<JsonElement>(
            "/api/docs/diff?path=docs/adr/0001-auth.md",
            TestContext.Current.CancellationToken);
        Assert.Equal("clean", cleanDiff.GetProperty("source").GetString());
        Assert.Empty(cleanDiff.GetProperty("diff").GetString()!);

        // Line-ending-only (CRLF vs LF) draft differences fall through instead of returning empty "unsaved".
        var crlfResponse = await client.PostAsJsonAsync(
            "/api/docs/diff",
            new { path = "docs/adr/0003-crlf.md", content = "# CRLF\n\nBody.\n" },
            TestContext.Current.CancellationToken);
        var crlfDiff = await crlfResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("clean", crlfDiff.GetProperty("source").GetString());

        // Unsaved draft diff compares against disk content without writing to the repo.
        var unsavedResponse = await client.PostAsJsonAsync(
            "/api/docs/diff",
            new { path = "docs/adr/0001-auth.md", content = "# Auth\n\nUse RS256.\n" },
            TestContext.Current.CancellationToken);
        var unsaved = await unsavedResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("unsaved", unsaved.GetProperty("source").GetString());
        Assert.Contains("-Use HS256.", unsaved.GetProperty("diff").GetString());
        Assert.Contains("+Use RS256.", unsaved.GetProperty("diff").GetString());
        Assert.Contains("Use HS256.", await File.ReadAllTextAsync(Path.Combine(_repo.RootPath, "docs/adr/0001-auth.md"), TestContext.Current.CancellationToken));

        // Saving updates the file and makes GET /api/docs/diff return a real git diff.
        var save = await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# Auth\n\nUse RS256.\n" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);

        var gitDiff = await client.GetFromJsonAsync<JsonElement>(
            "/api/docs/diff?path=docs/adr/0001-auth.md",
            TestContext.Current.CancellationToken);
        Assert.Equal("git", gitDiff.GetProperty("source").GetString());
        Assert.Contains("-Use HS256.", gitDiff.GetProperty("diff").GetString());
        Assert.Contains("+Use RS256.", gitDiff.GetProperty("diff").GetString());

        // Untracked file produces a unified diff with added lines.
        var untrackedDiff = await client.GetFromJsonAsync<JsonElement>(
            "/api/docs/diff?path=docs/adr/0002-new.md",
            TestContext.Current.CancellationToken);
        Assert.Equal("untracked", untrackedDiff.GetProperty("source").GetString());
        Assert.Contains("+# New ADR", untrackedDiff.GetProperty("diff").GetString());

        // Path traversal is blocked on diff endpoints too.
        var traversalDiff = await client.GetAsync("/api/docs/diff?path=../outside.md", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, traversalDiff.StatusCode);
    }

    [Fact]
    public async Task External_doc_edit_streams_doc_changed_SSE_event()
    {
        _repo.WriteFile("GLOSSARY.md", "# Glossary\n");

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cts.CancelAfter(TimeSpan.FromSeconds(5));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/docs/events");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var reader = new StreamReader(stream);

        // Wait until watcher is armed before mutating disk.
        var connected = await ReadNextSseEventAsync(reader, cts.Token);
        Assert.Equal("connected", connected.EventName);

        // Simulate an external editor modifying GLOSSARY.md.
        _repo.WriteFile("GLOSSARY.md", "# Glossary\n\nUpdated externally.\n");

        var changed = await ReadNextSseEventAsync(reader, cts.Token);
        Assert.Equal("doc_changed", changed.EventName);
        Assert.Equal("GLOSSARY.md", changed.Data.GetProperty("path").GetString());
    }

    private static async Task<SseMessage> ReadNextSseEventAsync(StreamReader reader, CancellationToken ct)
    {
        string? eventName = null;
        var dataLines = new List<string>();
        while (true)
        {
            var line = await reader.ReadLineAsync(ct);
            if (line is null)
            {
                throw new EndOfStreamException("SSE stream ended before expected event arrived.");
            }

            if (line.Length == 0)
            {
                if (dataLines.Count > 0)
                {
                    using var doc = JsonDocument.Parse(string.Join('\n', dataLines));
                    return new SseMessage(eventName ?? "message", doc.RootElement.Clone());
                }

                eventName = null;
                continue;
            }

            if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                eventName = line["event:".Length..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                dataLines.Add(line["data:".Length..].Trim());
            }
        }
    }
}

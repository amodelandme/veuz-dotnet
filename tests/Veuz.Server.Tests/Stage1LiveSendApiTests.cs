using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.AgentRunners;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class Stage1LiveSendApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("stage1-live-send");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Tracks_queued_comments_and_raw_edits_batches_them_in_Live_Send_and_clears_queue_on_success()
    {
        _repo.WriteFile("docs/adr/0001-auth.md", "# ADR-0001: Auth\n\nUse HS256.\n");
        _repo.CommitAll("seed adr");

        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"item.completed","item":{"id":"i1","type":"reasoning","text":"Reviewing queued ADR feedback"}}""",
                """{"type":"item.completed","item":{"id":"i2","type":"command_execution","command":"git diff docs/adr/0001-auth.md"}}""",
                """{"type":"item.completed","item":{"id":"i3","type":"file_change","changes":[{"path":"docs/adr/0001-auth.md","kind":"update"}]}}""",
                """{"type":"item.completed","item":{"id":"i4","type":"agent_message","text":"Updated ADR-0001 to enforce RS256 and key rotation."}}""",
                """{"type":"turn.completed"}""",
            ],
            onStart: inv => invocations.Add(inv));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        // 1. Add two inline comments on the ADR.
        var c1 = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new
            {
                path = "docs/adr/0001-auth.md",
                blockId = "root:b1",
                headingPath = "ADR-0001: Auth",
                blockExcerpt = "Use HS256.",
                body = "Switch to RS256 for asymmetric verification.",
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, c1.StatusCode);

        var c2 = await client.PostAsJsonAsync(
            "/api/docs/comments",
            new
            {
                path = "docs/adr/0001-auth.md",
                blockId = "root:b1",
                headingPath = "ADR-0001: Auth",
                blockExcerpt = "Use HS256.",
                body = "Mention 30-day key rotation.",
            },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Created, c2.StatusCode);

        // 2. Save a raw ADR edit.
        var saveEdit = await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# ADR-0001: Auth\n\nUse RS256 with JWKS.\n" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, saveEdit.StatusCode);

        // 3. Session state reports 2 queued comments and 1 queued edit.
        var beforeSend = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var queuedBefore = beforeSend.GetProperty("queuedChanges");
        Assert.Equal(2, queuedBefore.GetProperty("commentsCount").GetInt32());
        Assert.Equal(1, queuedBefore.GetProperty("editsCount").GetInt32());
        Assert.Contains(
            "docs/adr/0001-auth.md",
            queuedBefore.GetProperty("queuedEditPaths").EnumerateArray().Select(e => e.GetString()));

        // 4. Live Send batches user prompt + queued comments + queued edits to the Agent Runner.
        using var streamResponse = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "codex",
                prompt = "Apply my feedback and summarize what changed.",
                includeQueuedChanges = true,
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, streamResponse.StatusCode);
        Assert.Equal("text/event-stream", streamResponse.Content.Headers.ContentType?.MediaType);

        var events = await SseEventReader.ReadAllAsync(streamResponse, TestContext.Current.CancellationToken);
        Assert.Contains(events, e => e.EventName == "thinking" && e.Data.GetProperty("text").GetString() == "Reviewing queued ADR feedback");
        Assert.Contains(events, e => e.EventName == "tool_call" && e.Data.GetProperty("toolName").GetString() == "command_execution");
        Assert.Contains(events, e => e.EventName == "file_change" && e.Data.GetProperty("changedFiles")[0].GetString() == "docs/adr/0001-auth.md");
        Assert.Contains(events, e => e.EventName == "text" && e.Data.GetProperty("text").GetString()!.Contains("RS256"));
        Assert.Equal("completed", events[^1].EventName);

        // Verify the Agent Runner received the prompt plus both queued comments and the raw edit diff.
        var invocation = Assert.Single(invocations);
        Assert.NotNull(invocation.StandardInput);
        Assert.Contains("Queued Stage 1 Feedback", invocation.StandardInput);
        Assert.Contains("Switch to RS256 for asymmetric verification.", invocation.StandardInput);
        Assert.Contains("Mention 30-day key rotation.", invocation.StandardInput);
        Assert.Contains("-Use HS256.", invocation.StandardInput);
        Assert.Contains("+Use RS256 with JWKS.", invocation.StandardInput);
        Assert.Contains("Apply my feedback and summarize what changed.", invocation.StandardInput);

        // 5. After Live Send completes, queued counts reset to zero and transcript records the turn.
        var afterSend = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var queuedAfter = afterSend.GetProperty("queuedChanges");
        Assert.Equal(0, queuedAfter.GetProperty("commentsCount").GetInt32());
        Assert.Equal(0, queuedAfter.GetProperty("editsCount").GetInt32());

        var transcript = afterSend.GetProperty("transcript").EnumerateArray().ToArray();
        Assert.Equal(2, transcript.Length);
        Assert.Equal("2 comments · 1 edit", transcript[0].GetProperty("queuedFeedbackSummary").GetString());
        Assert.Equal("active", transcript[1].GetProperty("status").GetString());

        // 6. User can mark the assistant Q&A turn as Settled and reopen it.
        var assistantEntryId = transcript[1].GetProperty("id").GetString()!;
        var settleResponse = await client.PatchAsJsonAsync(
            $"/api/session/transcript/{assistantEntryId}",
            new { status = "settled" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, settleResponse.StatusCode);

        var settledSession = await settleResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var updatedAssistant = settledSession.GetProperty("transcript").EnumerateArray().Last();
        Assert.Equal("settled", updatedAssistant.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Preserves_queued_comments_and_edits_if_Live_Send_fails_before_delivering_output()
    {
        _repo.WriteFile("docs/adr/0001-auth.md", "# ADR-0001\n\nDraft.\n");
        _repo.CommitAll("seed");

        var fakeCli = new FakeCliProcessRunner(
            stdoutLines: [],
            onStart: _ => throw new InvalidOperationException("CLI unavailable."));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "docs/adr/0001-auth.md", blockId = "b1", body = "Keep this comment if send fails." },
            TestContext.Current.CancellationToken);

        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# ADR-0001\n\nUpdated draft.\n" },
            TestContext.Current.CancellationToken);

        using var failed = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Process feedback", includeQueuedChanges = true },
            TestContext.Current.CancellationToken);
        _ = await SseEventReader.ReadAllAsync(failed, TestContext.Current.CancellationToken);

        var afterFail = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var queued = afterFail.GetProperty("queuedChanges");
        Assert.Equal(1, queued.GetProperty("commentsCount").GetInt32());
        Assert.Equal(1, queued.GetProperty("editsCount").GetInt32());
    }

    private VeuzServerFactory CreateFactory(FakeCliProcessRunner fakeCli) =>
        new(
            _repo.RootPath,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.AgentRunners;
using Veuz.Server.Cli;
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

    [Fact]
    public async Task Accumulates_multiple_raw_saves_from_baseline_drops_reverts_and_preserves_mid_stream_edits()
    {
        const string original = "# ADR-0001\n\nLine A.\n\n```csharp\nvar x = 1;\n```\n";
        _repo.WriteFile("docs/adr/0001-auth.md", original);
        _repo.CommitAll("seed");

        var invocations = new List<CliProcessInvocation>();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var turnStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fakeCli = new FakeCliProcessRunner(
            onStart: inv =>
            {
                invocations.Add(inv);
                turnStarted.TrySetResult();
            },
            lineStreamFactory: ct => StreamAfterGateAsync(gate.Task, ct));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        // Save edit #1, then edit #2 on the same ADR before Live Send.
        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# ADR-0001\n\nLine A updated.\n\n```csharp\nvar x = 1;\n```\n" },
            TestContext.Current.CancellationToken);
        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# ADR-0001\n\nLine A updated.\n\n```csharp\nvar x = 2;\n```\n" },
            TestContext.Current.CancellationToken);

        // Save and revert on a second ADR -> must drop out of the queue completely.
        _repo.WriteFile("docs/adr/0002-cache.md", "# Cache\n\nRedis.\n");
        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0002-cache.md", content = "# Cache\n\nMemory.\n" },
            TestContext.Current.CancellationToken);
        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0002-cache.md", content = "# Cache\n\nRedis.\n" },
            TestContext.Current.CancellationToken);

        var beforeSend = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        Assert.Equal(1, beforeSend.GetProperty("queuedChanges").GetProperty("editsCount").GetInt32());

        // Start Live Send (paused on gate) and save a NEW edit to 0001-auth.md mid-stream.
        var streamTask = client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Review edits", includeQueuedChanges = true },
            TestContext.Current.CancellationToken);

        await turnStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // New edit saved WHILE Live Send is streaming.
        await client.PutAsJsonAsync(
            "/api/docs/content",
            new { path = "docs/adr/0001-auth.md", content = "# ADR-0001\n\nLine A updated.\n\n```csharp\nvar x = 3;\n```\n" },
            TestContext.Current.CancellationToken);

        gate.SetResult();
        using var streamResponse = await streamTask;
        _ = await SseEventReader.ReadAllAsync(streamResponse, TestContext.Current.CancellationToken);

        // Batched diff must contain BOTH edit #1 and edit #2 cumulatively, fenced safely around ```csharp.
        var stdin = Assert.Single(invocations).StandardInput!;
        Assert.Contains("-Line A.", stdin);
        Assert.Contains("+Line A updated.", stdin);
        Assert.Contains("-var x = 1;", stdin);
        Assert.Contains("+var x = 2;", stdin);
        Assert.Contains("````diff", stdin);

        // The mid-stream edit (var x = 3) must STILL be queued!
        var afterSend = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        Assert.Equal(1, afterSend.GetProperty("queuedChanges").GetProperty("editsCount").GetInt32());
    }

    [Fact]
    public async Task Preserves_queued_feedback_when_Live_Send_is_canceled_mid_thought()
    {
        _repo.WriteFile("docs/adr/0001-auth.md", "# ADR-0001\n\nUse HS256.\n");
        _repo.CommitAll("seed");

        var thinkingEmitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCli = new FakeCliProcessRunner(
            lineStreamFactory: ct => EmitThinkingThenHangAsync(thinkingEmitted, ct));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        await client.PostAsJsonAsync(
            "/api/docs/comments",
            new { path = "docs/adr/0001-auth.md", blockId = "b1", body = "Keep me if canceled." },
            TestContext.Current.CancellationToken);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/agent/runs/stream")
        {
            Content = JsonContent.Create(new
            {
                runner = "codex",
                prompt = "Analyze comment",
                includeQueuedChanges = true,
            }),
        };

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);

            await thinkingEmitted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await cts.CancelAsync();
            _ = await reader.ReadLineAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            // Expected cancellation while streaming.
        }

        // Wait briefly for server finally block to finish persisting, then confirm comment is still queued.
        var afterCancel = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        Assert.Equal(1, afterCancel.GetProperty("queuedChanges").GetProperty("commentsCount").GetInt32());
    }

    private static async IAsyncEnumerable<string> StreamAfterGateAsync(
        Task gate,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        yield return """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Reviewed."}}""";
        yield return """{"type":"turn.completed"}""";
    }

    private static async IAsyncEnumerable<string> EmitThinkingThenHangAsync(
        TaskCompletionSource thinkingEmitted,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return """{"type":"item.completed","item":{"id":"i1","type":"reasoning","text":"Still thinking..."}}""";
        thinkingEmitted.TrySetResult();
        await Task.Delay(Timeout.InfiniteTimeSpan, ct);
    }

    [Fact]
    public async Task Settled_assistant_turn_flows_into_runner_handoff_and_settling_user_turn_is_rejected()
    {
        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Adopt RS256 with 30-day key rotation."}}""",
                """{"type":"turn.completed"}""",
            ],
            onStart: inv => invocations.Add(inv));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using (var first = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Pick signing algorithm" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(first, TestContext.Current.CancellationToken);
        }

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var entries = session.GetProperty("transcript").EnumerateArray().ToArray();
        var userId = entries[0].GetProperty("id").GetString()!;
        var assistantId = entries[1].GetProperty("id").GetString()!;

        // Settling a user turn must be rejected with 400 Bad Request.
        var userSettle = await client.PatchAsJsonAsync(
            $"/api/session/transcript/{userId}",
            new { status = "settled" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, userSettle.StatusCode);

        // Settling the assistant turn succeeds and flows into ### Settled Decisions on runner switch.
        var assistantSettle = await client.PatchAsJsonAsync(
            $"/api/session/transcript/{assistantId}",
            new { status = "settled" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, assistantSettle.StatusCode);

        using (var second = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "gemini", prompt = "Draft ADR" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(second, TestContext.Current.CancellationToken);
        }

        Assert.Contains("### Settled Decisions", invocations[1].StandardInput);
        Assert.Contains("Adopt RS256 with 30-day key rotation.", invocations[1].StandardInput);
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

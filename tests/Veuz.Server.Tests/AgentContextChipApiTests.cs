using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.AgentRunners;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class AgentContextChipApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("context-chip");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Codex_turn_serializes_context_chip_into_stdin_persists_it_in_transcript_and_keeps_Target_Repo_clean()
    {
        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Guard payload for null before calling Verify."}}""",
                """{"type":"turn.completed"}""",
            ],
            onStart: inv => invocations.Add(inv));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "codex",
                prompt = "Explain why this diagnostic fires and suggest a fix.",
                context = new
                {
                    kind = "diagnostic",
                    id = "CS8602",
                    label = "CS8602: Dereference of a possibly null reference",
                    summary = "Possible null reference argument for parameter 'payload' in Verify(payload).",
                    sourceLocation = "src/Auth/TokenVerifier.cs:42",
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        var events = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);
        Assert.Contains(events, e => e.EventName == "status" && e.Data.GetProperty("text").GetString()!.Contains("CS8602"));
        Assert.Contains(events, e => e.EventName == "text" && e.Data.GetProperty("text").GetString()!.Contains("Guard payload"));
        Assert.Equal("completed", events[^1].EventName);

        var invocation = Assert.Single(invocations);
        Assert.NotNull(invocation.StandardInput);
        Assert.Contains("## Selected Context", invocation.StandardInput);
        Assert.Contains("diagnostic", invocation.StandardInput);
        Assert.Contains("CS8602", invocation.StandardInput);
        Assert.Contains("CS8602: Dereference of a possibly null reference", invocation.StandardInput);
        Assert.Contains("src/Auth/TokenVerifier.cs:42", invocation.StandardInput);
        Assert.Contains("Possible null reference argument for parameter 'payload' in Verify(payload).", invocation.StandardInput);
        Assert.Contains("Explain why this diagnostic fires and suggest a fix.", invocation.StandardInput);

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var transcript = session.GetProperty("transcript").EnumerateArray().ToArray();
        Assert.Equal(2, transcript.Length);

        var persistedChip = transcript[0].GetProperty("contextReference");
        Assert.Equal("diagnostic", persistedChip.GetProperty("kind").GetString());
        Assert.Equal("CS8602", persistedChip.GetProperty("id").GetString());
        Assert.Equal("CS8602: Dereference of a possibly null reference", persistedChip.GetProperty("label").GetString());
        Assert.Equal("src/Auth/TokenVerifier.cs:42", persistedChip.GetProperty("sourceLocation").GetString());

        Assert.Empty(_repo.GetStatusPorcelain().Trim());
    }

    [Fact]
    public async Task Gemini_turn_receives_context_chip_in_stdin_and_subsequent_runner_handoff_preserves_context_reference()
    {
        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"message","role":"assistant","content":"Reviewed ticket #12."}""",
                """{"type":"result","status":"success"}""",
            ],
            onStart: inv => invocations.Add(inv));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using (var first = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "gemini",
                model = "gemini-2.5-pro",
                prompt = "Walk through the public seam for this ticket.",
                context = new
                {
                    kind = "ticket",
                    id = "12",
                    label = "Ticket #12: Posting Service",
                    summary = "Public Seam: POST /api/auth/token",
                },
            },
            TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            _ = await SseEventReader.ReadAllAsync(first, TestContext.Current.CancellationToken);
        }

        Assert.Single(invocations);
        Assert.Equal("gemini", invocations[0].Executable);
        Assert.NotNull(invocations[0].StandardInput);
        Assert.Contains("Ticket #12: Posting Service", invocations[0].StandardInput);
        Assert.Contains("Public Seam: POST /api/auth/token", invocations[0].StandardInput);

        // Switch runner to codex and send a follow-up turn; handoff should mention the prior context chip.
        var switchResponse = await client.PutAsJsonAsync(
            "/api/session/runner",
            new { runner = "codex", model = "o3" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, switchResponse.StatusCode);

        using (var second = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "codex",
                model = "o3",
                prompt = "Now draft the integration test.",
            },
            TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            _ = await SseEventReader.ReadAllAsync(second, TestContext.Current.CancellationToken);
        }

        Assert.Equal(2, invocations.Count);
        Assert.Contains("Session Context Handoff", invocations[1].StandardInput);
        Assert.Contains("Ticket #12: Posting Service", invocations[1].StandardInput);
    }

    [Theory]
    [InlineData("unknown-kind", "12", "Ticket #12")]
    [InlineData("ticket", "", "Ticket #12")]
    [InlineData("ticket", "12", "   ")]
    public async Task Invalid_context_chip_returns_BadRequest_before_starting_stream(
        string kind,
        string id,
        string label)
    {
        var fakeCli = new FakeCliProcessRunner(stdoutLines: []);
        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "codex",
                prompt = "Check this item",
                context = new
                {
                    kind,
                    id,
                    label,
                    summary = "Some details",
                },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Empty(fakeCli.Invocations);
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

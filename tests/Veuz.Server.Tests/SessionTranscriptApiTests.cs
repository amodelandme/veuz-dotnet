using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.AgentRunners;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class SessionTranscriptApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("session-workbench");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Persists_canonical_transcript_externally_and_survives_server_restart()
    {
        var fakeCli = new FakeCliProcessRunner(stdoutLines:
        [
            """{"type":"item.completed","item":{"id":"i1","type":"reasoning","text":"Checking repo"}}""",
            """{"type":"item.completed","item":{"id":"i2","type":"agent_message","text":"We should use PostgreSQL."}}""",
            """{"type":"turn.completed"}""",
        ]);

        var sharedDataDir = Path.Combine(_repo.OutsideDirectory, "shared-veuz-data");

        await using (var factory = CreateFactory(fakeCli, sharedDataDir))
        {
            using var client = factory.CreateClient();
            using var response = await client.PostAsJsonAsync(
                "/api/agent/runs/stream",
                new { runner = "codex", prompt = "Which database should we pick?", model = "o3" },
                TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            _ = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);
        }

        // Simulate a fresh server reload reading from the same external data directory.
        await using (var reloadedFactory = CreateFactory(fakeCli, sharedDataDir))
        {
            using var client = reloadedFactory.CreateClient();
            var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);

            Assert.Equal("codex", session.GetProperty("activeRunner").GetString());
            Assert.Equal("o3", session.GetProperty("activeModel").GetString());

            var transcript = session.GetProperty("transcript").EnumerateArray().ToArray();
            Assert.Equal(2, transcript.Length);

            Assert.Equal("user", transcript[0].GetProperty("role").GetString());
            Assert.Equal("Which database should we pick?", transcript[0].GetProperty("text").GetString());
            Assert.Equal("codex", transcript[0].GetProperty("runner").GetString());

            Assert.Equal("assistant", transcript[1].GetProperty("role").GetString());
            Assert.Equal("We should use PostgreSQL.", transcript[1].GetProperty("text").GetString());
            Assert.Equal("Checking repo", transcript[1].GetProperty("thinking").GetString());
        }

        Assert.Empty(_repo.GetStatusPorcelain().Trim());
    }

    [Fact]
    public async Task Switching_runner_and_model_mid_Session_injects_structured_handoff_payload_on_next_turn()
    {
        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Settled on JWT with RS256."}}""",
                """{"type":"turn.completed"}""",
            ],
            onStart: inv => invocations.Add(inv));

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        // Turn 1: Codex
        using (var first = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Design auth signing", model = "o3" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(first, TestContext.Current.CancellationToken);
        }

        // First turn has no handoff block.
        Assert.DoesNotContain("Session Context Handoff", invocations[0].StandardInput);

        // Record a settled decision.
        var decisionResponse = await client.PostAsJsonAsync(
            "/api/session/decisions",
            new { text = "Enforce RS256 signing keys rotated every 30 days." },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, decisionResponse.StatusCode);

        // User switches runner & model in the UI before sending the next prompt.
        var switchResponse = await client.PutAsJsonAsync(
            "/api/session/runner",
            new { runner = "gemini", model = "gemini-2.5-pro" },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, switchResponse.StatusCode);
        var switchedSession = await switchResponse.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.True(switchedSession.GetProperty("pendingHandoff").GetBoolean());
        Assert.Equal("gemini", switchedSession.GetProperty("activeRunner").GetString());
        Assert.Equal("gemini-2.5-pro", switchedSession.GetProperty("activeModel").GetString());

        // Turn 2: Gemini receives the structured handoff via stdin.
        using (var second = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "gemini", prompt = "Write the ADR section", model = "gemini-2.5-pro" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(second, TestContext.Current.CancellationToken);
        }

        Assert.Equal("gemini", invocations[1].Executable);
        var handoffInput = invocations[1].StandardInput!;
        Assert.Contains("Session Context Handoff", handoffInput);
        Assert.Contains("codex", handoffInput);
        Assert.Contains("gemini", handoffInput);
        Assert.Contains("Enforce RS256 signing keys rotated every 30 days.", handoffInput);
        Assert.Contains("Design auth signing", handoffInput);
        Assert.Contains("Settled on JWT with RS256.", handoffInput);

        // After the handoff turn completes, pendingHandoff resets to false.
        var afterSecond = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        Assert.False(afterSecond.GetProperty("pendingHandoff").GetBoolean());

        // Verify the user turn persisted the handoffFrom metadata.
        var transcript = afterSecond.GetProperty("transcript").EnumerateArray().ToArray();
        Assert.Equal("codex", transcript[2].GetProperty("handoffFrom").GetProperty("runner").GetString());
    }

    [Fact]
    public async Task Failed_switched_turn_preserves_pending_handoff_until_retry_succeeds()
    {
        var shouldFail = false;
        var invocations = new List<CliProcessInvocation>();
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Codex reply."}}""",
                """{"type":"turn.completed"}""",
            ],
            onStart: inv =>
            {
                invocations.Add(inv);
                if (shouldFail)
                {
                    throw new InvalidOperationException("CLI failed to launch.");
                }
            });

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        using (var first = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Initial decision", model = "o3" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(first, TestContext.Current.CancellationToken);
        }

        await client.PutAsJsonAsync(
            "/api/session/runner",
            new { runner = "gemini", model = "gemini-2.5-pro" },
            TestContext.Current.CancellationToken);

        // First attempt on Gemini fails before delivering output.
        shouldFail = true;
        using (var failed = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "gemini", prompt = "Continue work", model = "gemini-2.5-pro" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(failed, TestContext.Current.CancellationToken);
        }

        var between = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        Assert.True(between.GetProperty("pendingHandoff").GetBoolean());

        // Retry succeeds and still receives the handoff payload.
        shouldFail = false;
        using (var retry = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "gemini", prompt = "Retry continue", model = "gemini-2.5-pro" },
            TestContext.Current.CancellationToken))
        {
            _ = await SseEventReader.ReadAllAsync(retry, TestContext.Current.CancellationToken);
        }

        Assert.Contains("Session Context Handoff", invocations[^1].StandardInput);
        Assert.Contains("Initial decision", invocations[^1].StandardInput);
    }

    [Fact]
    public async Task Detects_greenfield_repo_and_injects_bundled_onboarding_skill_when_requested()
    {
        var fakeCli = new FakeCliProcessRunner(stdoutLines:
        [
            """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"Let's start onboarding."}}""",
            """{"type":"turn.completed"}""",
        ]);

        await using var factory = CreateFactory(fakeCli);
        using var client = factory.CreateClient();

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var onboarding = session.GetProperty("onboarding");
        Assert.True(onboarding.GetProperty("isGreenfield").GetBoolean());
        Assert.False(onboarding.GetProperty("hasAgentsMd").GetBoolean());
        Assert.False(onboarding.GetProperty("hasClaudeMd").GetBoolean());

        using var run = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Onboard this repository", skillIds = new[] { "onboarding" } },
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, run.StatusCode);
        _ = await SseEventReader.ReadAllAsync(run, TestContext.Current.CancellationToken);

        var invocation = Assert.Single(fakeCli.Invocations);
        Assert.Contains("### Skill: onboarding", invocation.StandardInput);
        Assert.Contains("AGENTS.md", invocation.StandardInput);
    }

    [Fact]
    public async Task Existing_AGENTS_md_or_CLAUDE_md_marks_repo_non_greenfield_and_reports_in_place_docs()
    {
        _repo.WriteFile("CLAUDE.md", "# Repo guidance\n");
        _repo.WriteFile("GLOSSARY.md", "# Terms\n");
        _repo.WriteFile("Docs/adr/0001-start.md", "# ADR\n");

        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        var onboarding = session.GetProperty("onboarding");
        Assert.False(onboarding.GetProperty("isGreenfield").GetBoolean());
        Assert.False(onboarding.GetProperty("hasAgentsMd").GetBoolean());
        Assert.True(onboarding.GetProperty("hasClaudeMd").GetBoolean());
        Assert.True(onboarding.GetProperty("hasGlossaryMd").GetBoolean());
        Assert.Equal("Docs", onboarding.GetProperty("docsDirectory").GetString());
    }

    private VeuzServerFactory CreateFactory(FakeCliProcessRunner fakeCli, string? dataDir = null)
    {
        var extraSettings = dataDir is null
            ? null
            : new Dictionary<string, string?> { ["Veuz:DataDirectory"] = dataDir };
        return new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: extraSettings,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
    }
}

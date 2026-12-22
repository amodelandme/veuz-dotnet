using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.AgentRunners;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class AgentRunnerStreamApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("agent-workbench");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Starting_a_turn_without_an_open_Target_Repo_returns_NotFound()
    {
        var notARepo = Directory.CreateDirectory(Path.Combine(_repo.OutsideDirectory, "plain-dir"));
        await using var factory = new VeuzServerFactory(notARepo.FullName);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Hello" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Starting_a_turn_with_an_unsupported_runner_returns_BadRequest()
    {
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "unknown-cli", prompt = "Hello" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("runner", problem.GetProperty("title").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Starting_a_turn_with_a_blank_prompt_returns_BadRequest()
    {
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "   " },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Codex_turn_streams_structured_SSE_events_and_injects_skills_and_MCP_without_Target_Repo_clutter()
    {
        var skillsDir = CreateTempSkill("dotnet-tdd", "Follow red-green-refactor strictly.");
        var fakeCli = new FakeCliProcessRunner(stdoutLines:
        [
            """{"type":"thread.started","thread_id":"thr-1"}""",
            """{"type":"item.completed","item":{"id":"i1","type":"reasoning","text":"Checking solution layout"}}""",
            """{"type":"item.started","item":{"id":"i2","type":"command_execution","command":"dotnet test"}}""",
            """{"type":"item.completed","item":{"id":"i2","type":"command_execution","command":"dotnet test","exit_code":0}}""",
            """{"type":"item.completed","item":{"id":"i3","type":"file_change","changes":[{"path":"src/App.cs","kind":"update"}]}}""",
            """{"type":"item.started","item":{"id":"i4","type":"agent_message","text":"All tests pass."}}""",
            """{"type":"item.completed","item":{"id":"i4","type":"agent_message","text":"All tests pass."}}""",
            """{"type":"turn.completed"}""",
        ]);

        var settings = new Dictionary<string, string?>
        {
            ["Veuz:SkillsDirectory"] = skillsDir,
            ["Veuz:McpServers:0:Name"] = "roslyn",
            ["Veuz:McpServers:0:Command"] = "veuz-dotnet",
            ["Veuz:McpServers:0:Args:0"] = "--mcp",
        };

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: settings,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Run tests and report", model = "o3", skillIds = new[] { "dotnet-tdd" } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        var events = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);

        Assert.Contains(events, e => e.EventName == "status" && e.Data.GetProperty("text").GetString()!.Contains("thr-1"));
        Assert.Contains(events, e => e.EventName == "thinking" && e.Data.GetProperty("text").GetString() == "Checking solution layout");
        Assert.Single(events, e => e.EventName == "tool_call" && e.Data.GetProperty("toolName").GetString() == "command_execution");
        Assert.Contains(events, e => e.EventName == "file_change" && e.Data.GetProperty("changedFiles")[0].GetString() == "src/App.cs");
        var textEvent = Assert.Single(events, e => e.EventName == "text");
        Assert.Equal("All tests pass.", textEvent.Data.GetProperty("text").GetString());
        Assert.Equal("completed", events[^1].EventName);
        Assert.Equal(0, events[^1].Data.GetProperty("exitCode").GetInt32());

        var invocation = Assert.Single(fakeCli.Invocations);
        Assert.Equal("codex", invocation.Executable);
        Assert.Equal(_repo.RootPath, invocation.WorkingDirectory);
        Assert.Equal(
            [
                "exec",
                "--json",
                "--ephemeral",
                "--model",
                "o3",
                "-c",
                "mcp_servers.roslyn.command=\"veuz-dotnet\"",
                "-c",
                "mcp_servers.roslyn.args=[\"--mcp\"]",
                "-",
            ],
            invocation.Arguments);
        Assert.Contains("Follow red-green-refactor strictly.", invocation.StandardInput);
        Assert.Contains("Run tests and report", invocation.StandardInput);
        Assert.True(fakeCli.WasDisposed);

        AssertTargetRepoIsClean();
    }

    [Fact]
    public async Task Gemini_turn_streams_SSE_events_and_stages_runtime_MCP_settings_outside_Target_Repo()
    {
        var skillsDir = CreateTempSkill("grill-with-docs", "Ask one focused question at a time.");
        string? observedSettingsPath = null;
        string? observedSettingsJson = null;

        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"init","session_id":"gem-42","model":"gemini-2.5-pro"}""",
                """{"type":"message","role":"assistant","content":"Checking repo structure. "}""",
                """{"type":"tool_use","tool_name":"mcp_roslyn_get_diagnostics","parameters":{"scope":"diff"}}""",
                """{"type":"tool_result","tool_name":"mcp_roslyn_get_diagnostics","status":"success","output":"0 errors"}""",
                """{"type":"message","role":"assistant","content":"No diagnostics found."}""",
                """{"type":"result","status":"success"}""",
            ],
            onStart: invocation =>
            {
                if (invocation.EnvironmentVariables.TryGetValue("GEMINI_CLI_SYSTEM_SETTINGS_PATH", out var path)
                    && path is not null)
                {
                    observedSettingsPath = path;
                    observedSettingsJson = File.ReadAllText(path);
                }
            });

        var settings = new Dictionary<string, string?>
        {
            ["Veuz:SkillsDirectory"] = skillsDir,
            ["Veuz:McpServers:0:Name"] = "roslyn",
            ["Veuz:McpServers:0:Command"] = "veuz-dotnet",
            ["Veuz:McpServers:0:Args:0"] = "--mcp",
            ["Veuz:McpServers:0:Env:VEUZ_MODE"] = "analysis",
        };

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: settings,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new
            {
                runner = "gemini",
                prompt = "Analyze architecture boundaries",
                model = "gemini-2.5-pro",
                skillIds = new[] { "grill-with-docs" },
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        var events = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);

        Assert.Contains(events, e => e.EventName == "status" && e.Data.GetProperty("text").GetString()!.Contains("gem-42"));
        Assert.Contains(events, e => e.EventName == "text" && e.Data.GetProperty("text").GetString() == "Checking repo structure. ");
        Assert.Contains(events, e => e.EventName == "tool_call" && e.Data.GetProperty("toolName").GetString() == "mcp_roslyn_get_diagnostics");
        Assert.Contains(events, e => e.EventName == "text" && e.Data.GetProperty("text").GetString() == "No diagnostics found.");
        Assert.Equal("completed", events[^1].EventName);
        Assert.Equal(0, events[^1].Data.GetProperty("exitCode").GetInt32());

        var invocation = Assert.Single(fakeCli.Invocations);
        Assert.Equal("gemini", invocation.Executable);
        Assert.Equal(_repo.RootPath, invocation.WorkingDirectory);
        Assert.Equal(
            ["-p", "Analyze architecture boundaries", "--output-format", "stream-json", "--model", "gemini-2.5-pro"],
            invocation.Arguments);
        Assert.Contains("Ask one focused question at a time.", invocation.StandardInput);
        Assert.True(fakeCli.WasDisposed);

        Assert.NotNull(observedSettingsPath);
        Assert.StartsWith(factory.DataDirectory, observedSettingsPath, StringComparison.Ordinal);
        Assert.False(File.Exists(observedSettingsPath), "Runtime MCP settings file should be cleaned up after the turn.");

        using var settingsDoc = JsonDocument.Parse(observedSettingsJson!);
        var roslyn = settingsDoc.RootElement.GetProperty("mcpServers").GetProperty("roslyn");
        Assert.Equal("veuz-dotnet", roslyn.GetProperty("command").GetString());
        Assert.Equal("--mcp", roslyn.GetProperty("args")[0].GetString());
        Assert.Equal("analysis", roslyn.GetProperty("env").GetProperty("VEUZ_MODE").GetString());

        AssertTargetRepoIsClean();
    }

    [Fact]
    public async Task Starting_a_turn_with_a_path_traversal_skill_id_returns_BadRequest()
    {
        var skillsDir = CreateTempSkill("valid-skill", "Instructions.");
        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: new Dictionary<string, string?> { ["Veuz:SkillsDirectory"] = skillsDir });
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Hi", skillIds = new[] { "../secret" } },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Non_zero_exit_code_emits_error_and_completed_SSE_events_with_stderr()
    {
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines: ["""{"type":"turn.started"}"""],
            stderr: "Authentication expired",
            exitCode: 1);

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Do work" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var events = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);

        var errorEvent = Assert.Single(events, e => e.EventName == "error");
        Assert.Equal("Authentication expired", errorEvent.Data.GetProperty("text").GetString());
        Assert.True(errorEvent.Data.GetProperty("isError").GetBoolean());

        Assert.Equal("completed", events[^1].EventName);
        Assert.Equal(1, events[^1].Data.GetProperty("exitCode").GetInt32());
        Assert.True(events[^1].Data.GetProperty("isError").GetBoolean());
        Assert.True(fakeCli.WasDisposed);
    }

    [Fact]
    public async Task Canceling_the_SSE_stream_cancels_the_CLI_disposes_it_and_cleans_up_staged_Gemini_settings()
    {
        string? observedSettingsPath = null;
        var firstEventWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var fakeCli = new FakeCliProcessRunner(
            onStart: invocation =>
            {
                if (invocation.EnvironmentVariables.TryGetValue("GEMINI_CLI_SYSTEM_SETTINGS_PATH", out var path))
                {
                    observedSettingsPath = path;
                }
            },
            lineStreamFactory: CreateHangingStream);

        async IAsyncEnumerable<string> CreateHangingStream([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            yield return """{"type":"message","role":"assistant","content":"working..."}""";
            firstEventWritten.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        var settings = new Dictionary<string, string?>
        {
            ["Veuz:McpServers:0:Name"] = "roslyn",
            ["Veuz:McpServers:0:Command"] = "veuz-dotnet",
        };

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: settings,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/agent/runs/stream")
        {
            Content = JsonContent.Create(new { runner = "gemini", prompt = "Long running task" }),
        };

        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            await firstEventWritten.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);
            var firstLine = await reader.ReadLineAsync(cts.Token);
            Assert.Equal("event: text", firstLine);

            // Simulates browser AbortController.abort() closing the SSE stream mid-turn.
            await cts.CancelAsync();
        }

        // Give the server pipeline a brief moment to unwind disposal after abort.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while ((!fakeCli.WasDisposed || (observedSettingsPath is not null && File.Exists(observedSettingsPath)))
               && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(fakeCli.WasCanceled);
        Assert.True(fakeCli.WasDisposed);
        Assert.NotNull(observedSettingsPath);
        Assert.False(File.Exists(observedSettingsPath));
        AssertTargetRepoIsClean();
    }

    [Fact]
    public async Task Canceling_a_Codex_SSE_stream_cancels_and_disposes_the_CLI_process()
    {
        var firstEventWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fakeCli = new FakeCliProcessRunner(lineStreamFactory: CreateHangingStream);

        async IAsyncEnumerable<string> CreateHangingStream([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            yield return """{"type":"item.completed","item":{"id":"i1","type":"agent_message","text":"working..."}}""";
            firstEventWritten.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/agent/runs/stream")
        {
            Content = JsonContent.Create(new { runner = "codex", prompt = "Long task" }),
        };

        using (var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token))
        {
            await firstEventWritten.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
            using var reader = new StreamReader(stream);
            Assert.Equal("event: text", await reader.ReadLineAsync(cts.Token));
            await cts.CancelAsync();
        }

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!fakeCli.WasDisposed && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.True(fakeCli.WasCanceled);
        Assert.True(fakeCli.WasDisposed);
        AssertTargetRepoIsClean();
    }

    [Fact]
    public async Task Gemini_structured_error_result_object_surfaces_its_message_and_stderr_on_non_zero_exit()
    {
        var fakeCli = new FakeCliProcessRunner(
            stdoutLines:
            [
                """{"type":"result","status":"error","error":{"type":"AuthError","message":"Token revoked"}}""",
            ],
            stderr: "CLI exited unexpectedly",
            exitCode: 2);

        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            configureServices: services =>
            {
                services.RemoveAll<ICliProcessRunner>();
                services.AddSingleton<ICliProcessRunner>(fakeCli);
            });
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "gemini", prompt = "Check" },
            TestContext.Current.CancellationToken);

        var events = await SseEventReader.ReadAllAsync(response, TestContext.Current.CancellationToken);
        Assert.Contains(events, e => e.EventName == "error" && e.Data.GetProperty("text").GetString() == "Token revoked");
        Assert.Contains(events, e => e.EventName == "error" && e.Data.GetProperty("text").GetString() == "CLI exited unexpectedly");
        Assert.Equal(2, events[^1].Data.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public async Task Invalid_MCP_server_name_with_trailing_newline_fails_before_SSE_stream_starts()
    {
        await using var factory = new VeuzServerFactory(
            _repo.RootPath,
            extraSettings: new Dictionary<string, string?>
            {
                ["Veuz:McpServers:0:Name"] = "roslyn\n",
                ["Veuz:McpServers:0:Command"] = "veuz-dotnet",
            });
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Hello" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Starting_a_turn_with_a_flag_like_model_returns_BadRequest()
    {
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/agent/runs/stream",
            new { runner = "codex", prompt = "Hello", model = "--danger-full-access" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private string CreateTempSkill(string skillId, string body)
    {
        var skillsRoot = Path.Combine(_repo.OutsideDirectory, "bundled-skills");
        var skillDir = Path.Combine(skillsRoot, skillId);
        Directory.CreateDirectory(skillDir);
        File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), body);
        return skillsRoot;
    }

    private void AssertTargetRepoIsClean()
    {
        var entries = Directory.EnumerateFileSystemEntries(_repo.RootPath)
            .Select(Path.GetFileName)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();
        Assert.DoesNotContain(".agents", entries);
        Assert.DoesNotContain(".codex", entries);
        Assert.DoesNotContain(".gemini", entries);
        Assert.DoesNotContain(".veuz-dotnet", entries);
        Assert.Empty(_repo.GetStatusPorcelain().Trim());
    }
}

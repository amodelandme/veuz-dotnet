using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class RoslynMcpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Injected_server_exposes_structured_Roslyn_results()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Remove="Data/**" /><ProjectReference Include="Data/Data.csproj" /></ItemGroup>
            </Project>
            """);
        repo.WriteFile("Tiny.slnx", """<Solution><Project Path="Tiny.csproj" /><Project Path="Data/Data.csproj" /></Solution>""");
        repo.WriteFile("Data/Data.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        repo.WriteFile("Data/Store.cs", "namespace Data { public static class Store { public static void Save() {} } }");
        repo.WriteFile("Old.cs", "class Old { MissingType old; }");
        repo.CommitAll("Baseline");
        repo.WriteFile("New.cs", """
            namespace App {
                public class Parent { public Parent(int i) {} }
                public class Caller : Parent {
                    public Caller() : base(42) {}
                    public void Run() { Data.Store.Save(); }
                    private void Forgotten() { int value = "oops"; }
                }
            }
            """);
        var cli = new RunnerSpy();
        await using var factory = new VeuzServerFactory(repo.RootPath,
            configureServices: services => services.AddSingleton<ICliProcessRunner>(cli));
        factory.UseKestrel();
        factory.StartServer();
        var addresses = factory.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!;
        using var client = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            BaseAddress = new Uri(Assert.Single(addresses.Addresses)),
        };
        await RunAsync(client, "codex");
        Assert.Equal(client.BaseAddress.Port, new Uri(cli.Url!).Port);
        await using var mcp = await McpClient.CreateAsync(
            new HttpClientTransport(new() { Endpoint = new Uri(cli.Url!) }, client), cancellationToken: Ct);
        var tools = await mcp.ListToolsAsync(cancellationToken: Ct);
        Assert.Contains(tools, t => t.Name == "diagnostics");
        var diagnostics = await Call("diagnostics");
        var findings = diagnostics.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "CS0029");
        Assert.DoesNotContain(findings, f => f.GetProperty("code").GetString() == "CS0246");

        Assert.Contains(tools, t => t.Name == "unused_symbols");
        var unused = await Call("unused_symbols");
        Assert.Contains("Forgotten", unused.ToString());
        Assert.DoesNotContain("CS0029", unused.ToString());

        Assert.Contains(tools, t => t.Name == "call_graph");
        var graph = await Call("call_graph", new() { ["symbol"] = "App.Caller.Run()" });
        Assert.Equal(0, graph.GetProperty("incomingCoupling").GetInt32());
        Assert.Equal(1, graph.GetProperty("outgoingCoupling").GetInt32());
        Assert.Equal("Data.Store.Save()", graph.GetProperty("outgoing")[0].GetProperty("callee").GetString());
        var reverse = await Call("call_graph", new() { ["symbol"] = "Data.Store.Save()" });
        Assert.Equal(1, reverse.GetProperty("incomingCoupling").GetInt32());

        var constructor = await Call("call_graph", new() { ["symbol"] = "App.Parent.Parent(int)" });
        Assert.Equal(1, constructor.GetProperty("incomingCoupling").GetInt32());

        Assert.Contains(tools, t => t.Name == "boundary_violations");
        var checks = await Call("boundary_violations", new()
        {
            ["rules"] = new[]
            {
                new { id = "no-data", kind = "namespace", from = "App", to = "Data" },
                new { id = "no-project", kind = "project", from = "Tiny", to = "Data" },
                new { id = "reverse", kind = "namespace", from = "Data", to = "App" },
            },
        });
        var violations = checks.GetProperty("violations").EnumerateArray().ToArray();
        Assert.NotEmpty(violations);
        Assert.Equal(["no-data", "no-project"], violations.Select(v => v.GetProperty("ruleId").GetString()).Distinct().Order());
        Assert.Contains(violations, v => v.GetProperty("sourceLocation").GetString()!.StartsWith("New.cs:5:", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.GetProperty("sourceLocation").GetString() == "Tiny.csproj");
        using var saved = await client.PutAsJsonAsync("/api/analysis/rules", new[]
        {
            new { id = "saved", scope = "namespace", from = "App", to = "Data", action = "forbid" },
        }, Ct);
        saved.EnsureSuccessStatusCode();
        var configured = await Call("boundary_violations");
        Assert.Equal("saved", configured.GetProperty("violations")[0].GetProperty("ruleId").GetString());
        var invalid = await mcp.CallToolAsync("boundary_violations",
            new Dictionary<string, object?> { ["rules"] = Array.Empty<object>() }, cancellationToken: Ct);
        Assert.True(invalid.IsError);

        using var next = TempGitRepo.Create();
        WriteProject(next);
        using var opened = await client.PostAsJsonAsync("/api/target-repo/open", new { path = next.RootPath }, Ct);
        opened.EnsureSuccessStatusCode();
        using var stale = await client.PostAsJsonAsync(cli.Url, new { jsonrpc = "2.0", id = 1, method = "tools/list" }, Ct);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, stale.StatusCode);

        async Task<JsonElement> Call(string name, Dictionary<string, object?>? args = null)
        {
            var result = await mcp.CallToolAsync(name, args, cancellationToken: Ct);
            Assert.False(result.IsError == true, JsonSerializer.Serialize(result.Content));
            return result.StructuredContent!.Value;
        }
    }

    [Theory]
    [InlineData("codex")]
    [InlineData("gemini")]
    public async Task Runners_receive_loopback_MCP_only_for_CSharp_repos(string runner)
    {
        using var repo = TempGitRepo.Create();
        var cli = new RunnerSpy();
        await using var factory = new VeuzServerFactory(repo.RootPath,
            configureServices: services => services.AddSingleton<ICliProcessRunner>(cli));
        using var client = factory.CreateClient();
        await RunAsync(client, runner);
        Assert.Null(cli.Url);

        WriteProject(repo);
        var before = repo.GetStatusPorcelain();
        await RunAsync(client, runner);
        Assert.StartsWith("http://127.0.0.1", cli.Url);
        Assert.Equal(before, repo.GetStatusPorcelain());
        Assert.False(File.Exists(cli.SettingsPath));
    }

    private static void WriteProject(TempGitRepo repo)
    {
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
    }

    private static async Task RunAsync(HttpClient client, string runner)
    {
        using var response = await client.PostAsJsonAsync("/api/agent/runs/stream", new { runner, prompt = "Inspect" }, Ct);
        response.EnsureSuccessStatusCode();
    }

    private sealed class RunnerSpy : ICliProcessRunner
    {
        public string? Url { get; private set; }
        public string? SettingsPath { get; private set; }

        public ICliProcessHandle Start(CliProcessInvocation invocation)
        {
            if (invocation.Executable == "dotnet") return new ProcessCliRunner().Start(invocation);
            const string prefix = "mcp_servers.roslyn.url=";
            if (invocation.Executable == "codex")
            {
                var arg = invocation.Arguments.SingleOrDefault(a => a.StartsWith(prefix, StringComparison.Ordinal));
                Url = arg is null ? null : JsonSerializer.Deserialize<string>(arg[prefix.Length..]);
            }
            else if (invocation.EnvironmentVariables.TryGetValue("GEMINI_CLI_SYSTEM_SETTINGS_PATH", out var path))
            {
                SettingsPath = path;
                using var settings = JsonDocument.Parse(File.ReadAllText(path!));
                Url = settings.RootElement.GetProperty("mcpServers").GetProperty("roslyn").GetProperty("httpUrl").GetString();
            }
            return new FakeCliProcessRunner().Start(invocation);
        }
    }
}

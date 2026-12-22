using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class AnalysisApiTests
{
    [Fact]
    public async Task Non_dotnet_repo_reports_not_applicable()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("app.js", "export default 42;");
        var events = await AnalyzeAsync(repo);
        Assert.Equal("notApplicable", events[^1].Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Roslyn_reports_only_changed_lines_and_new_files_after_loading()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AnalysisLevel>latest-all</AnalysisLevel>
              </PropertyGroup>
            </Project>
            """);
        const string baseline = "class Existing { MissingType old; }\n";
        repo.WriteFile("Sample.cs", baseline);
        repo.CommitAll("Existing error");
        repo.WriteFile("Sample.cs", baseline + "class Changed { int Value => \"wrong\"; }\n");
        repo.WriteFile("New.cs", "public class NewClass { private void Forgotten() { int unused = 1; } }");

        var events = await AnalyzeAsync(repo);
        Assert.Equal("loading", events[0].Data.GetProperty("status").GetString());
        Assert.Equal("ready", events[^1].Data.GetProperty("status").GetString());
        var findings = events[^1].Data.GetProperty("findings").EnumerateArray().ToArray();
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "CS0029"
            && f.GetProperty("sourceLocation").GetString() == "Sample.cs:2:30");
        Assert.DoesNotContain(findings, f => f.GetProperty("code").GetString() == "CS0246");
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "CS0219");
        Assert.Contains(findings, f => f.GetProperty("category").GetString() == "unused"
            && f.GetProperty("message").GetString()!.Contains("Forgotten"));
        Assert.Contains(findings, f => f.GetProperty("category").GetString() == "analyzer");
    }

    [Fact]
    public async Task Reopening_analysis_picks_up_new_changes_in_the_same_repo()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        var initial = await ReadEventsAsync(client);
        Assert.Empty(initial[^1].Data.GetProperty("findings").EnumerateArray());
        repo.WriteFile("Added.cs", "class Added { MissingType value; }");
        var refreshed = await ReadEventsAsync(client);
        Assert.Contains(refreshed[^1].Data.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("code").GetString() == "CS0246");
    }

    private static async Task<IReadOnlyList<SseMessage>> AnalyzeAsync(TempGitRepo repo)
    {
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        return await ReadEventsAsync(client);
    }

    private static async Task<IReadOnlyList<SseMessage>> ReadEventsAsync(HttpClient client)
    {
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.GetAsync("/api/analysis/events", HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return await SseEventReader.ReadAllAsync(response, ct);
    }
}

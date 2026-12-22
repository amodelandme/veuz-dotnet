using System.Net.Http.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class AnalysisApiTests
{
    [Fact]
    public async Task Inspects_distinct_callers_and_dependencies_even_outside_the_diff()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Tiny.slnx", """<Solution><Project Path="Tiny.csproj" /></Solution>""");
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        repo.WriteFile("Caller.cs", "class Caller { void Start() => Domain.Service.Run(); }");
        repo.CommitAll("Existing caller");
        repo.WriteFile("Service.cs", """
            namespace Domain {
                public class Service {
                    public static void Run() {
                        int unused = 42;
                        Storage.Db.Save();
                        Storage.Db.Save();
                        Validate();
                        void Helper() {}
                    }
                    public static void Optional(Storage.Db? db) {
                        db?.Flush();
                    }
                    static void Validate() {}
                }
            }
            namespace Storage { public class Db { public void Flush() {} public static void Save() {} } }
            """);
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        var rules = new[] { new { id = "DOMAIN01", scope = "namespace", from = "Domain", to = "Storage", action = "forbid" } };
        using var response = await client.PutAsJsonAsync("/api/analysis/rules", rules, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var update = (await ReadEventsAsync(client))[^1].Data;
        var finding = Assert.Single(update.GetProperty("findings").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "CS0219");
        var symbols = update.GetProperty("symbols");
        var run = symbols.GetProperty(finding.GetProperty("symbolId").GetString()!);
        Assert.Equal("Domain.Service.Run()", run.GetProperty("label").GetString());
        var caller = Assert.Single(run.GetProperty("incoming").EnumerateArray());
        Assert.Equal("Caller.Start()", symbols.GetProperty(caller.GetProperty("id").GetString()!).GetProperty("label").GetString());
        Assert.Equal(2, run.GetProperty("outgoing").GetArrayLength());
        Assert.Equal(0.333, run.GetProperty("stability").GetDouble(), 3);
        Assert.Contains("-            int unused = 42;", finding.GetProperty("suggestedFix").GetString());
        var edge = Assert.Single(run.GetProperty("outgoing").EnumerateArray(),
            edge => edge.GetProperty("ruleId").GetString() == "DOMAIN01");
        var save = symbols.GetProperty(edge.GetProperty("id").GetString()!);
        Assert.Equal("Storage.Db.Save()", save.GetProperty("label").GetString());
        Assert.Equal("DOMAIN01", Assert.Single(save.GetProperty("incoming").EnumerateArray()).GetProperty("ruleId").GetString());
        var violations = update.GetProperty("findings").EnumerateArray()
            .Where(item => item.GetProperty("category").GetString() == "architecture"
                && (item.GetProperty("message").GetString()!.EndsWith("(Save).", StringComparison.Ordinal)
                    || item.GetProperty("message").GetString()!.EndsWith("(Flush).", StringComparison.Ordinal)))
            .OrderBy(item => int.Parse(item.GetProperty("sourceLocation").GetString()!.Split(':')[1])).ToArray();
        Assert.Equal(3, violations.Length);
        Assert.Contains("+            port?.Flush();", violations[2].GetProperty("suggestedFix").GetString());
        var unused = Assert.Single(update.GetProperty("findings").EnumerateArray(),
            item => item.GetProperty("code").GetString() == "CS8321");
        Assert.Contains("-            void Helper()", unused.GetProperty("suggestedFix").GetString());
        Assert.Equal("DOMAIN01", violations[0].GetProperty("code").GetString());
        Assert.Equal(finding.GetProperty("symbolId").GetString(), violations[0].GetProperty("symbolId").GetString());
        Assert.Contains("+            port.Save();", violations[0].GetProperty("suggestedFix").GetString());
    }

    [Fact]
    public async Task Boundaries_detect_external_namespaces_on_changed_lines()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            </Project>
            """);
        repo.WriteFile("Page.cs", "namespace Ui; class Page { bool Read() => System.IO.File.Exists(null); }");
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        var rules = new[] { new { id = "IO", scope = "namespace", from = "Ui", to = "System.IO", action = "forbid" } };
        using var response = await client.PutAsJsonAsync("/api/analysis/rules", rules, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var result = (await ReadEventsAsync(client))[^1].Data;
        Assert.Contains(result.GetProperty("findings").EnumerateArray(),
            f => f.GetProperty("code").GetString() == "IO" && f.GetProperty("changed").GetBoolean());
    }

    [Fact]
    public async Task Boundaries_resolve_project_references_and_namespace_aliases_on_a_clean_tree()
    {
        using var repo = TempGitRepo.Create();
        const string project = """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
            """;
        repo.WriteFile("Data/Data.csproj", project + "</Project>");
        repo.WriteFile("App/App.csproj", project + """
            <ItemGroup><ProjectReference Include="../Data/Data.csproj" /></ItemGroup></Project>
            """);
        repo.WriteFile("Data/Types.cs", "namespace Storage.Sql { public class Row {} }");
        repo.WriteFile("App/App.cs", """
            using Db = Storage.Sql;
            namespace Ui { class Page : Db.Row {} }
            namespace Services { class Handler : Db.Row {} }
            """);
        repo.CommitAll("Baseline");
        await using var factory = new VeuzServerFactory(repo.RootPath);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        var rules = new[]
        {
            new { id = "P1", scope = "project", from = "App", to = "Data", action = "forbid" },
            new { id = "N1", scope = "namespace", from = "Ui", to = "Storage", action = "forbid" },
            new { id = "N2", scope = "namespace", from = "Services", to = "Storage", action = "allow" },
            new { id = "N3", scope = "namespace", from = "Ui", to = "Contracts", action = "allow" },
        };
        using var response = await client.PutAsJsonAsync("/api/analysis/rules", rules, ct);
        response.EnsureSuccessStatusCode();
        var result = (await ReadEventsAsync(client))[^1].Data;
        Assert.Equal(4, result.GetProperty("rules").GetArrayLength());
        var violations = result.GetProperty("findings").EnumerateArray().ToArray();
        Assert.All(violations, f => Assert.Equal("architecture", f.GetProperty("category").GetString()));
        Assert.Equal(["N1", "P1", "P1"], violations.Select(f => f.GetProperty("code").GetString()));
        Assert.Contains("+namespace Ui { class Page : IRow {} }", violations[0].GetProperty("suggestedFix").GetString());
        Assert.Equal("App/App.cs:2:32", violations[0].GetProperty("sourceLocation").GetString());

        using var allow = await client.PutAsJsonAsync("/api/analysis/rules", rules.Skip(2), ct);
        allow.EnsureSuccessStatusCode();
        var restricted = (await ReadEventsAsync(client))[^1].Data;
        var violation = Assert.Single(restricted.GetProperty("findings").EnumerateArray());
        Assert.Equal("N3", violation.GetProperty("code").GetString());

        using var compliant = await client.PutAsJsonAsync("/api/analysis/rules", rules.Skip(2).Take(1), ct);
        compliant.EnsureSuccessStatusCode();
        var clean = (await ReadEventsAsync(client))[^1].Data;
        Assert.Equal("ready", clean.GetProperty("status").GetString());
        Assert.Empty(clean.GetProperty("findings").EnumerateArray());
        Assert.Empty(Directory.EnumerateFiles(repo.RootPath, "boundaries.json", SearchOption.AllDirectories));
        Assert.Single(Directory.EnumerateFiles(factory.DataDirectory, "boundaries.json", SearchOption.AllDirectories));
    }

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
        File.AppendAllText(Path.Combine(repo.RootPath, ".git", "config"), "[color]\n    ui = always\n");
        repo.WriteFile("Sample.cs", baseline + "class Changed { int Value => \"wrong\"; }\n");
        repo.WriteFile("New.cs", "public class NewClass { private void Forgotten() { int unused = 1; } }");

        var events = await AnalyzeAsync(repo);
        Assert.Equal("loading", events[0].Data.GetProperty("status").GetString());
        Assert.Equal("ready", events[^1].Data.GetProperty("status").GetString());
        var findings = events[^1].Data.GetProperty("findings").EnumerateArray().ToArray();
        Assert.All(findings, f => Assert.False(string.IsNullOrWhiteSpace(f.GetProperty("id").GetString())));
        Assert.Contains(findings, f => f.GetProperty("code").GetString() == "CS0029"
            && f.GetProperty("severity").GetString() == "error"
            && f.GetProperty("category").GetString() == "compiler"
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

    [Fact]
    public async Task Failed_project_load_does_not_report_a_clean_diff()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Broken.csproj", """<Project Sdk="Missing.Veuz.Sdk" />""");
        var events = await AnalyzeAsync(repo);
        Assert.Equal("error", events[^1].Data.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Rejects_linked_sources_outside_the_target_repo()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteOutsideFile("Shared.cs", "class Shared {}");
        repo.WriteFile("Tiny.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><Compile Include="../Shared.cs" /></ItemGroup>
            </Project>
            """);
        var events = await AnalyzeAsync(repo);
        Assert.Equal("error", events[^1].Data.GetProperty("status").GetString());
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

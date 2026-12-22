using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class FinalReviewApiTests
{
    [Fact]
    public async Task Review_maps_issue_tasks_to_recorded_test_results_and_real_commits()
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("Migrations/old.sql", "-- previous");
        repo.CommitAll("Earlier migration (#42)");
        repo.CreateBranch("base");
        repo.WriteFile("Migrations/001.sql", "create table users(id int);");
        repo.CommitAll("Add schema");
        repo.WriteFile("Login.cs", "// login");
        repo.CommitAll("""
            Add sign in (#42)

            Test: #42 passed AuthTests.SignIn | Sign in
            Review: Check timeout handling
            Risk: Deploy schema first
            """);
        var fake = new FakeCliProcessRunner(responder: call => new([call.Arguments.Last().Contains("subIssuesSummary")
            ? """{"data":{"repository":{"nameWithOwner":"acme/app","issues":{"nodes":[]}}}}"""
            : """
              {"data":{"repository":{"nameWithOwner":"acme/app","defaultBranchRef":{"name":"base"},"issue":{"number":42,"title":"Login","body":"## Acceptance criteria\n### Login\n- [ ] Added later\n- [ ] Sign in\n- [x] Sign out","subIssues":{"nodes":[]}}}}}
              """]));
        await using var factory = new VeuzServerFactory(repo.RootPath,
            configureServices: services => services.AddSingleton<ICliProcessRunner>(fake));
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        var review = await client.GetFromJsonAsync<JsonElement>("/api/review?leadIssue=42", ct);
        var rows = review.GetProperty("criteria");
        Assert.Equal("Sign in", rows[1].GetProperty("text").GetString());
        var evidence = rows[1].GetProperty("tests")[0];
        Assert.Equal("AuthTests.SignIn", evidence.GetProperty("name").GetString());
        Assert.Equal("passed", evidence.GetProperty("status").GetString());
        Assert.Equal(review.GetProperty("head").GetString(), evidence.GetProperty("sha").GetString());
        Assert.Empty(rows[0].GetProperty("tests").EnumerateArray());
        Assert.Contains("Deploy schema first", review.GetProperty("risks").ToString());
        Assert.Contains("Migrations/001.sql", review.GetProperty("risks").ToString());
        Assert.DoesNotContain("old.sql", review.GetProperty("risks").ToString());
        Assert.Contains("Check timeout handling", review.GetProperty("findings").ToString());
        Assert.Contains("Sign out", review.GetProperty("body").GetString());
    }

    [Theory]
    [InlineData(false, "create", "created")]
    [InlineData(true, "edit", "updated")]
    public async Task Publishes_exact_preview_for_current_branch(bool exists, string command, string status)
    {
        using var repo = TempGitRepo.Create();
        repo.WriteFile("sample.txt", "done");
        repo.CommitAll("Sign in");
        const string url = "https://github.com/acme/app/pull/7";
        const string body = "## Login\n--flag 'quotes' $(ignored)";
        var fake = new FakeCliProcessRunner(responder: call => call.Arguments switch
        {
            ["repo", "view", ..] => new(["acme/app"]),
            ["api", ..] => new([repo.Head]),
            ["pr", "list", ..] => new([exists ? """[{"number":7,"isCrossRepository":false}]""" : "[]"]),
            ["pr", "create" or "edit", ..] => new([url]),
            _ => throw new InvalidOperationException(),
        });
        await using var factory = new VeuzServerFactory(repo.RootPath,
            configureServices: services => services.AddSingleton<ICliProcessRunner>(fake));
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", ct);
        var request = new { sessionId = session.GetProperty("sessionId").GetString(), repository = "acme/app",
            head = repo.Head, branch = repo.Branch, title = "Login", body };
        using var response = await client.PostAsJsonAsync("/api/review/pr", request, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal(url, result.GetProperty("url").GetString());
        Assert.Equal(status, result.GetProperty("status").GetString());
        var publish = fake.Invocations.Last();
        Assert.Equal("gh", publish.Executable);
        Assert.Equal(repo.RootPath, publish.WorkingDirectory);
        Assert.Equal(["pr", command], publish.Arguments.Take(2));
        Assert.Contains(exists ? "7" : repo.Branch, publish.Arguments);
        Assert.Contains("--body-file", publish.Arguments);
        Assert.Equal(body, publish.StandardInput);

        repo.WriteFile("sample.txt", "updated");
        repo.CommitAll("Later changes");
        using var stale = await client.PostAsJsonAsync("/api/review/pr", request, ct);
        Assert.Equal(System.Net.HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Single(fake.Invocations, c => c.Arguments[1] == command);
    }
}

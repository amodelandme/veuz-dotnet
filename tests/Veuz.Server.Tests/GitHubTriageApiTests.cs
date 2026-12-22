using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Veuz.Server.Cli;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class GitHubTriageApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("github-triage");

    public void Dispose() => _repo.Dispose();

    [Theory]
    [InlineData("needs-triage")]
    [InlineData("needs-info")]
    [InlineData("ready-for-agent")]
    [InlineData("ready-for-human")]
    [InlineData("wontfix")]
    public async Task Lists_open_issues_by_triage_label_with_markdown_and_repository(string label)
    {
        var cli = new FakeCliProcessRunner(["""
            {"data":{"repository":{"nameWithOwner":"acme/app","issues":{
              "nodes":[{"number":42,"title":"Crash","body":"**Steps**","labels":{"nodes":[{"name":"needs-info"}]}}],
              "pageInfo":{"hasNextPage":true,"endCursor":"next"}
            }}}}
            """.Replace("needs-info", label, StringComparison.Ordinal)]);
        await using var factory = CreateFactory(cli);
        using var client = factory.CreateClient();
        var result = await client.GetFromJsonAsync<JsonElement>($"/api/github/triage?label={label}", TestContext.Current.CancellationToken);
        Assert.Equal("acme/app", result.GetProperty("repository").GetString());
        Assert.Equal("next", result.GetProperty("nextCursor").GetString());
        var issue = Assert.Single(result.GetProperty("issues").EnumerateArray());
        Assert.Equal("**Steps**", issue.GetProperty("body").GetString());
        Assert.Equal(label, issue.GetProperty("labels")[0].GetString());
        var call = Assert.Single(cli.Invocations);
        Assert.Equal("gh", call.Executable);
        Assert.Equal(_repo.RootPath, call.WorkingDirectory);
        Assert.Contains($"label[]={label}", call.Arguments);
        Assert.Contains(call.Arguments, arg => arg.Contains("states:OPEN") && arg.Contains("labels:$label"));
    }

    [Fact]
    public async Task Swaps_only_existing_triage_labels_and_preserves_other_labels()
    {
        var cli = new FakeCliProcessRunner(responder: call => call.Arguments[0] == "api"
            ? new FakeCliResponse(["""
                {"data":{"repository":{"nameWithOwner":"acme/app","issue":{"labels":{
                  "nodes":[{"name":"needs-info"},{"name":"bug"},{"name":"needs-triage"}]
                }}}}}
                """])
            : new FakeCliResponse(["https://github.com/acme/app/issues/42"]));
        await using var factory = CreateFactory(cli);
        using var client = factory.CreateClient();
        using var response = await client.PutAsJsonAsync("/api/github/triage/42",
            new { label = "ready-for-agent", repository = "acme/app" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(2, cli.Invocations.Count);
        Assert.Contains("number=42", cli.Invocations[0].Arguments);
        var edit = cli.Invocations[1];
        Assert.Equal("gh", edit.Executable);
        Assert.Equal(_repo.RootPath, edit.WorkingDirectory);
        Assert.Equal(["issue", "edit", "42", "--repo", "acme/app", "--add-label", "ready-for-agent",
            "--remove-label", "needs-info,needs-triage"], edit.Arguments);
    }

    [Fact]
    public async Task Rejects_non_triage_labels_before_calling_gh()
    {
        var cli = new FakeCliProcessRunner();
        await using var factory = CreateFactory(cli);
        using var client = factory.CreateClient();
        using var response = await client.PutAsJsonAsync("/api/github/triage/42",
            new { label = "bug", repository = "acme/app" }, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(cli.Invocations);
    }

    private VeuzServerFactory CreateFactory(ICliProcessRunner fakeCli) =>
        new(_repo.RootPath, configureServices: services =>
        {
            services.RemoveAll<ICliProcessRunner>();
            services.AddSingleton(fakeCli);
        });
}

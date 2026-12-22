using System.Net;
using System.Net.Http.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class TargetRepoApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create("acme-billing");

    public void Dispose() => _repo.Dispose();

    [Fact]
    public async Task Launching_inside_a_git_repo_exposes_it_as_the_Target_Repo()
    {
        await using var factory = new VeuzServerFactory(_repo.RootPath);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/target-repo", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<TargetRepoBody>(TestContext.Current.CancellationToken);
        Assert.Equal("acme-billing", body!.Name);
        Assert.Equal(_repo.RootPath, body.RootPath);
    }

    [Fact]
    public async Task Launching_from_a_subdirectory_opens_the_enclosing_repo_root()
    {
        _repo.WriteFile("src/App/Program.cs", "// app");
        await using var factory = new VeuzServerFactory(Path.Combine(_repo.RootPath, "src", "App"));
        using var client = factory.CreateClient();

        var body = await client.GetFromJsonAsync<TargetRepoBody>("/api/target-repo", TestContext.Current.CancellationToken);

        Assert.Equal("acme-billing", body!.Name);
        Assert.Equal(_repo.RootPath, body.RootPath);
    }

    [Fact]
    public async Task Launching_outside_a_git_repo_reports_no_Target_Repo()
    {
        var notARepo = Directory.CreateDirectory(Path.Combine(_repo.OutsideDirectory, "plain-folder"));
        await using var factory = new VeuzServerFactory(notARepo.FullName);
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/target-repo", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Launching_with_a_nonexistent_path_inside_a_repo_reports_no_Target_Repo()
    {
        await using var factory = new VeuzServerFactory(Path.Combine(_repo.RootPath, "does-not-exist"));
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/target-repo", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private sealed record TargetRepoBody(string Name, string RootPath);
}

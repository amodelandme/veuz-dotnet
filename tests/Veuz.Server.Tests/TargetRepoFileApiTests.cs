using System.Net;
using System.Net.Http.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class TargetRepoFileApiTests : IDisposable
{
    private readonly TempGitRepo _repo = TempGitRepo.Create();
    private readonly VeuzServerFactory _factory;
    private readonly HttpClient _client;

    public TargetRepoFileApiTests()
    {
        _factory = new VeuzServerFactory(_repo.RootPath);
        _client = _factory.CreateClient();
    }

    public void Dispose()
    {
        _client.Dispose();
        _factory.Dispose();
        _repo.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private Task<HttpResponseMessage> GetFile(string path) =>
        _client.GetAsync($"/api/target-repo/files?path={Uri.EscapeDataString(path)}", Ct);

    [Fact]
    public async Task Reads_a_file_inside_the_Target_Repo()
    {
        _repo.WriteFile("docs/adr/0001-example.md", "# Example ADR");

        var response = await GetFile("docs/adr/0001-example.md");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RepoFileBody>(Ct);
        Assert.Equal("docs/adr/0001-example.md", body!.Path);
        Assert.Equal("# Example ADR", body.Content);
    }

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("docs/../../secret.txt")]
    [InlineData("..")]
    public async Task Rejects_relative_paths_that_escape_the_Target_Repo(string escapingPath)
    {
        _repo.WriteOutsideFile("secret.txt", "TOP SECRET");

        var response = await GetFile(escapingPath);

        await AssertRejectedAsTraversal(response);
    }

    [Fact]
    public async Task Rejects_absolute_paths_outside_the_Target_Repo()
    {
        var outside = _repo.WriteOutsideFile("secret.txt", "TOP SECRET");

        var response = await GetFile(outside);

        await AssertRejectedAsTraversal(response);
    }

    [Fact]
    public async Task Rejects_sibling_directories_that_share_the_root_name_prefix()
    {
        // "/tmp/x/sample-repo-evil" starts with "/tmp/x/sample-repo" as a string; it must
        // still be treated as outside.
        var sibling = Path.Combine(_repo.OutsideDirectory, Path.GetFileName(_repo.RootPath) + "-evil");
        Directory.CreateDirectory(sibling);
        File.WriteAllText(Path.Combine(sibling, "secret.txt"), "TOP SECRET");

        var response = await GetFile($"../{Path.GetFileName(sibling)}/secret.txt");

        await AssertRejectedAsTraversal(response);
    }

    [Fact]
    public async Task Rejects_symlinks_inside_the_repo_that_point_outside_it()
    {
        var outside = _repo.WriteOutsideFile("secret.txt", "TOP SECRET");
        var outsideDir = Directory.CreateDirectory(Path.Combine(_repo.OutsideDirectory, "elsewhere"));
        File.WriteAllText(Path.Combine(outsideDir.FullName, "secret.txt"), "TOP SECRET");
        File.CreateSymbolicLink(Path.Combine(_repo.RootPath, "link-to-secret.txt"), outside);
        Directory.CreateSymbolicLink(Path.Combine(_repo.RootPath, "linked-dir"), outsideDir.FullName);

        await AssertRejectedAsTraversal(await GetFile("link-to-secret.txt"));
        await AssertRejectedAsTraversal(await GetFile("linked-dir/secret.txt"));
    }

    [Fact]
    public async Task Rejects_circular_symlinks_instead_of_failing_with_500()
    {
        var linkA = Path.Combine(_repo.RootPath, "loop-a.txt");
        var linkB = Path.Combine(_repo.RootPath, "loop-b.txt");
        File.CreateSymbolicLink(linkA, linkB);
        File.CreateSymbolicLink(linkB, linkA);

        var response = await GetFile("loop-a.txt");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Returns_404_for_a_missing_file_inside_the_Target_Repo()
    {
        var response = await GetFile("does/not/exist.md");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task AssertRejectedAsTraversal(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain("TOP SECRET", body);
        Assert.Contains("outside the Target Repo", body);
    }

    private sealed record RepoFileBody(string Path, string Content);
}

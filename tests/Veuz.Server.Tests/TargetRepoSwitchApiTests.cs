using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Veuz.Server.Tests.Fixtures;

namespace Veuz.Server.Tests;

public sealed class TargetRepoSwitchApiTests : IDisposable
{
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), "veuz-tests-data", Guid.NewGuid().ToString("N"));
    private readonly List<TempGitRepo> _repos = [];

    public void Dispose()
    {
        foreach (var repo in _repos)
        {
            repo.Dispose();
        }

        if (Directory.Exists(_dataDir))
        {
            try
            {
                Directory.Delete(_dataDir, recursive: true);
            }
            catch (IOException)
            {
                // Best effort cleanup.
            }
        }
    }

    private TempGitRepo CreateRepo(string name)
    {
        var repo = TempGitRepo.Create(name);
        _repos.Add(repo);
        return repo;
    }

    private VeuzServerFactory CreateFactory(string targetPath) =>
        new(targetPath, new Dictionary<string, string?>
        {
            ["Veuz:DataDirectory"] = _dataDir,
        });

    [Fact]
    public async Task Opening_a_local_git_repo_switches_active_repo_and_persists_session_externally()
    {
        var emptyDir = Directory.CreateDirectory(Path.Combine(_dataDir, "not-a-repo"));
        var targetRepo = CreateRepo("billing-service");
        await using var factory = CreateFactory(emptyDir.FullName);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        var initial = await client.GetAsync("/api/target-repo", ct);
        Assert.Equal(HttpStatusCode.NotFound, initial.StatusCode);

        var openResponse = await client.PostAsJsonAsync("/api/target-repo/open", new { path = targetRepo.RootPath }, ct);
        Assert.Equal(HttpStatusCode.OK, openResponse.StatusCode);

        var opened = await openResponse.Content.ReadFromJsonAsync<TargetRepoBody>(ct);
        Assert.NotNull(opened);
        Assert.Equal("billing-service", opened.Name);
        Assert.Equal(targetRepo.RootPath, opened.RootPath);
        Assert.NotNull(opened.Session);
        Assert.False(string.IsNullOrWhiteSpace(opened.Session.SessionId));

        var current = await client.GetFromJsonAsync<TargetRepoBody>("/api/target-repo", ct);
        Assert.Equal(targetRepo.RootPath, current!.RootPath);
        Assert.Equal(opened.Session.SessionId, current.Session!.SessionId);

        // Zero Target Repo clutter: no untracked files or .gitignore changes.
        Assert.Equal(string.Empty, GetGitStatusPorcelain(targetRepo.RootPath));

        // Session file lives inside the external data directory.
        var sessionFiles = Directory.GetFiles(_dataDir, "session.json", SearchOption.AllDirectories);
        Assert.Single(sessionFiles);
        Assert.DoesNotContain(targetRepo.RootPath, sessionFiles[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reopening_the_same_Target_Repo_reloads_its_persisted_session()
    {
        var targetRepo = CreateRepo("orders-api");
        var ct = TestContext.Current.CancellationToken;

        string firstSessionId;
        await using (var factory1 = CreateFactory(targetRepo.RootPath))
        using (var client1 = factory1.CreateClient())
        {
            var first = await client1.GetFromJsonAsync<TargetRepoBody>("/api/target-repo", ct);
            Assert.NotNull(first?.Session);
            firstSessionId = first.Session.SessionId;
        }

        await using (var factory2 = CreateFactory(targetRepo.RootPath))
        using (var client2 = factory2.CreateClient())
        {
            var second = await client2.GetFromJsonAsync<TargetRepoBody>("/api/target-repo", ct);
            Assert.NotNull(second?.Session);
            Assert.Equal(firstSessionId, second.Session.SessionId);
        }

        Assert.Equal(string.Empty, GetGitStatusPorcelain(targetRepo.RootPath));
    }

    [Fact]
    public async Task Opening_a_non_git_or_missing_directory_returns_validation_error()
    {
        var plainDir = Directory.CreateDirectory(Path.Combine(_dataDir, "plain-folder"));
        await using var factory = CreateFactory(plainDir.FullName);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        var nonGit = await client.PostAsJsonAsync("/api/target-repo/open", new { path = plainDir.FullName }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, nonGit.StatusCode);
        Assert.Equal("application/problem+json", nonGit.Content.Headers.ContentType?.MediaType);

        var missing = await client.PostAsJsonAsync("/api/target-repo/open", new { path = Path.Combine(_dataDir, "does-not-exist") }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("application/problem+json", missing.Content.Headers.ContentType?.MediaType);

        var empty = await client.PostAsJsonAsync("/api/target-repo/open", new { path = "   " }, ct);
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
    }

    [Fact]
    public async Task Cloning_a_git_repo_switches_active_repo_and_creates_external_session()
    {
        var originRepo = CreateRepo("origin-repo");
        originRepo.WriteFile("README.md", "# Origin");
        RunGit(originRepo.RootPath, "config", "user.email", "test@example.com");
        RunGit(originRepo.RootPath, "config", "user.name", "Test User");
        RunGit(originRepo.RootPath, "add", "README.md");
        RunGit(originRepo.RootPath, "commit", "--quiet", "-m", "Initial commit");

        var startDir = Directory.CreateDirectory(Path.Combine(_dataDir, "start-empty"));
        var cloneParent = Path.Combine(Path.GetTempPath(), "veuz-tests-clones", Guid.NewGuid().ToString("N"));
        var cloneDest = Path.Combine(cloneParent, "cloned-repo");

        try
        {
            await using var factory = CreateFactory(startDir.FullName);
            using var client = factory.CreateClient();
            var ct = TestContext.Current.CancellationToken;

            var response = await client.PostAsJsonAsync(
                "/api/target-repo/clone",
                new { url = originRepo.RootPath, destinationPath = cloneDest },
                ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var cloned = await response.Content.ReadFromJsonAsync<TargetRepoBody>(ct);
            Assert.NotNull(cloned);
            Assert.Equal("cloned-repo", cloned.Name);
            Assert.Equal(cloneDest, cloned.RootPath);
            Assert.NotNull(cloned.Session);
            Assert.True(File.Exists(Path.Combine(cloneDest, "README.md")));
            Assert.Equal(string.Empty, GetGitStatusPorcelain(cloneDest));

            var current = await client.GetFromJsonAsync<TargetRepoBody>("/api/target-repo", ct);
            Assert.Equal(cloneDest, current!.RootPath);
            Assert.Equal(cloned.Session.SessionId, current.Session!.SessionId);

            var sessionFiles = Directory.GetFiles(_dataDir, "session.json", SearchOption.AllDirectories);
            Assert.Single(sessionFiles);
            Assert.DoesNotContain(cloneDest, sessionFiles[0], StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(cloneParent))
            {
                try
                {
                    Directory.Delete(cloneParent, recursive: true);
                }
                catch (IOException)
                {
                    // Best effort cleanup.
                }
            }
        }
    }

    [Fact]
    public async Task Cloning_rejects_option_injection_and_existing_nonempty_destination()
    {
        var startDir = Directory.CreateDirectory(Path.Combine(_dataDir, "start-empty-2"));
        var existingDest = Directory.CreateDirectory(Path.Combine(_dataDir, "existing-dest"));
        File.WriteAllText(Path.Combine(existingDest.FullName, "keep.txt"), "data");

        await using var factory = CreateFactory(startDir.FullName);
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        var injection = await client.PostAsJsonAsync(
            "/api/target-repo/clone",
            new { url = "--upload-pack=echo", destinationPath = Path.Combine(_dataDir, "evil") },
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, injection.StatusCode);

        var occupied = await client.PostAsJsonAsync(
            "/api/target-repo/clone",
            new { url = "https://example.com/org/repo.git", destinationPath = existingDest.FullName },
            ct);
        Assert.Equal(HttpStatusCode.BadRequest, occupied.StatusCode);
    }

    private static string GetGitStatusPorcelain(string repoRoot) =>
        RunGit(repoRoot, "status", "--porcelain").Trim();

    private static string RunGit(string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {stderr}");
        }

        return stdout;
    }

    private sealed record TargetRepoBody(string Name, string RootPath, SessionBody? Session);

    private sealed record SessionBody(
        string SessionId,
        string ActiveStageId,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);
}

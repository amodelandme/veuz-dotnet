using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Veuz.Server.TargetRepos;

/// <summary>Result of a <c>git</c> CLI invocation.</summary>
public sealed record GitCommandResult(bool Success, int ExitCode, string StdOut, string StdErr);

/// <summary>
/// Safe wrapper around the <c>git</c> CLI. Every argument is passed via
/// <see cref="ProcessStartInfo.ArgumentList"/> (never shell string interpolation) and
/// honors <see cref="CancellationToken"/>.
/// </summary>
public sealed class GitClient
{
    public async Task<GitCommandResult> CloneAsync(string repositoryUrl, string destinationPath, CancellationToken ct)
    {
        // Security: pass `--` before positional arguments so neither URL nor destination
        // can ever be interpreted as a git flag (e.g., `--upload-pack=...`).
        return await RunAsync(["clone", "--", repositoryUrl, destinationPath], workingDirectory: null, ct);
    }

    public async Task<GitCommandResult> DiffFileAsync(string repoRoot, string relativePath, bool againstHead, CancellationToken ct)
    {
        string[] args = againstHead
            ? ["diff", "HEAD", "--", relativePath]
            : ["diff", "--", relativePath];
        return await RunAsync(args, repoRoot, ct);
    }

    public async Task<bool> HasHeadCommitAsync(string repoRoot, CancellationToken ct)
    {
        var result = await RunAsync(["rev-parse", "--verify", "HEAD"], repoRoot, ct);
        return result.Success;
    }

    public async Task<bool> IsTrackedAsync(string repoRoot, string relativePath, CancellationToken ct)
    {
        var result = await RunAsync(["ls-files", "--error-unmatch", "--", relativePath], repoRoot, ct);
        return result.Success;
    }

    public static bool IsSafeRepositoryUrl([NotNullWhen(true)] string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var trimmed = url.Trim();
        if (trimmed.StartsWith('-') || trimmed.Any(char.IsControl))
        {
            return false;
        }

        return true;
    }

    internal async Task<IReadOnlyList<GitWorktree>?> ListWorktreesAsync(TargetRepo repo, CancellationToken ct = default)
    {
        var result = await RunAsync(["worktree", "list", "--porcelain", "-z"], repo.RootPath, ct);
        return result.Success ? GitWorktree.Parse(result.StdOut, repo.RootPath) : null;
    }

    internal Task<string[]> ListFilesAsync(string root, string pattern, bool includeTracked, CancellationToken ct)
    {
        string[] args = includeTracked
            ? ["ls-files", "-z", "--others", "--cached", "--exclude-standard", "--", pattern]
            : ["ls-files", "-z", "--others", "--exclude-standard", "--", pattern];
        return ReadPathsAsync(root, args, ct);
    }

    internal Task<string[]> ChangedFilesAsync(string root, string pattern, CancellationToken ct) =>
        ReadPathsAsync(root, ["diff", "--no-renames", "--name-only", "-z", "HEAD", "--", pattern], ct);

    internal async Task<string> ZeroContextDiffAsync(string root, string path, CancellationToken ct)
    {
        var result = await RunAsync(["--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv",
            "--no-color", "--no-renames", "--inter-hunk-context=0", "-U0", "HEAD", "--", path], root, ct);
        return result.Success ? result.StdOut : throw new IOException(result.StdErr);
    }

    internal async Task<string> BranchAsync(TargetRepo repo, CancellationToken ct) =>
        (await ReviewOutputAsync(repo, ["branch", "--show-current"], ct)).Trim();

    internal async Task<string?> ReviewBaseAsync(TargetRepo repo, string? branch, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(branch)) return null;
        foreach (var reference in new[] { $"refs/remotes/origin/{branch}", $"refs/heads/{branch}" })
        {
            var result = await RunAsync(["show-ref", "--verify", "--hash", reference], repo.RootPath, ct);
            if (result.Success) return result.StdOut.Trim();
        }
        return null;
    }

    internal async Task<string> ReviewOutputAsync(TargetRepo repo, string[] args, CancellationToken ct)
    {
        var result = await RunAsync(args, repo.RootPath, ct);
        return result.Success ? result.StdOut : throw new IOException(result.StdErr);
    }

    private static async Task<string[]> ReadPathsAsync(string root, string[] args, CancellationToken ct)
    {
        var result = await RunAsync(args, root, ct);
        if (!result.Success) throw new IOException(result.StdErr);
        return result.StdOut.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<GitCommandResult> RunAsync(
        IReadOnlyList<string> arguments,
        string? workingDirectory,
        CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo("git")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start git process.");

        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            return new GitCommandResult(process.ExitCode == 0, process.ExitCode, stdout, stderr);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Process already exited.
        }
    }
}

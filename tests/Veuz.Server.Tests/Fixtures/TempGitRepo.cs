using System.Diagnostics;

namespace Veuz.Server.Tests.Fixtures;

/// <summary>
/// A real, throwaway git repository on disk. Created with the real <c>git</c> CLI so
/// tests exercise the same repository layout users have.
/// </summary>
public sealed class TempGitRepo : IDisposable
{
    private readonly string _parentDirectory;

    private TempGitRepo(string parentDirectory, string rootPath)
    {
        _parentDirectory = parentDirectory;
        RootPath = rootPath;
    }

    /// <summary>Absolute path of the repository root.</summary>
    public string RootPath { get; }

    /// <summary>
    /// Directory that contains the repo. Tests use it to place files that sit
    /// <em>outside</em> the Target Repo (path-traversal targets).
    /// </summary>
    public string OutsideDirectory => _parentDirectory;

    public static TempGitRepo Create(string name = "sample-repo")
    {
        var parent = Path.Combine(Path.GetTempPath(), "veuz-tests", Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, name);
        Directory.CreateDirectory(root);
        RunGit(root, "init", "--quiet");
        return new TempGitRepo(parent, root);
    }

    public string WriteFile(string relativePath, string content)
    {
        var fullPath = Path.Combine(RootPath, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public string WriteOutsideFile(string fileName, string content)
    {
        var fullPath = Path.Combine(_parentDirectory, fileName);
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void CreateBranch(string name) => RunGit(RootPath, "branch", name);
    public string Head => RunGitOutput(RootPath, "rev-parse", "HEAD").Trim();
    public string Branch => RunGitOutput(RootPath, "branch", "--show-current").Trim();

    public string GetStatusPorcelain() => RunGitOutput(RootPath, "status", "--porcelain");

    public void CommitAll(string message)
    {
        RunGit(RootPath, "config", "user.email", "test@example.com");
        RunGit(RootPath, "config", "user.name", "Test User");
        RunGit(RootPath, "add", "-A");
        RunGit(RootPath, "commit", "--quiet", "-m", message);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_parentDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: temp dirs are cleaned by the OS eventually.
        }
    }

    private static void RunGit(string workingDirectory, params string[] arguments) =>
        _ = RunGitOutput(workingDirectory, arguments);

    private static string RunGitOutput(string workingDirectory, params string[] arguments)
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
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        var stdout = stdoutTask.GetAwaiter().GetResult();
        var stderr = stderrTask.GetAwaiter().GetResult();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {stderr}");
        }

        return stdout;
    }
}

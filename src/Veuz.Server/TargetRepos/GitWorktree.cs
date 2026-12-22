using System.Text.RegularExpressions;

namespace Veuz.Server.TargetRepos;

/// <summary>Display metadata only. Linked worktrees may be outside the Target Repo.</summary>
public sealed partial record GitWorktree(string Path, string? Branch, bool Active, int? IssueNumber)
{
    // Match a complete issue token, e.g. feature/123-title, issue-123 or fix/#123.
    [GeneratedRegex(@"(?:^|/)(?:issue[-/])?#?([1-9][0-9]*)(?:[-_/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex IssueToken();

    internal static IReadOnlyList<GitWorktree> Parse(string porcelain, string root)
    {
        const string branchPrefix = "branch refs/heads/";
        var worktrees = new List<GitWorktree>();
        foreach (var record in porcelain.Split("\0\0", StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = record.Split('\0');
            if (!fields[0].StartsWith("worktree ", StringComparison.Ordinal) || fields.Contains("bare"))
            {
                continue;
            }

            var path = fields[0]["worktree ".Length..];
            var branch = fields.FirstOrDefault(f => f.StartsWith(branchPrefix, StringComparison.Ordinal))
                ?[branchPrefix.Length..];
            var active = string.Equals(path, root.Replace('\\', '/'),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            var token = IssueToken().Match(branch ?? "").Groups[1].Value;
            worktrees.Add(new(path, branch, active, int.TryParse(token, out var number) ? number : null));
        }

        return worktrees;
    }
}

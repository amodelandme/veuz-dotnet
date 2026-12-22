using System.Text.RegularExpressions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed partial class AnalysisDiff(TargetRepo repo, GitClient git)
{
    private readonly Dictionary<string, List<(int Start, int End)>> _ranges = new();

    public async Task<string[]> FilesAsync(CancellationToken ct, params string[] args)
    {
        var output = await GitAsync(args, ct);
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    public async Task LoadAsync(CancellationToken ct)
    {
        var hasHead = await git.HasHeadCommitAsync(repo.RootPath, ct);
        var newFiles = hasHead
            ? await FilesAsync(ct, "ls-files", "-z", "--others", "--exclude-standard", "--", "*.cs")
            : await FilesAsync(ct, "ls-files", "-z", "--others", "--cached", "--exclude-standard", "--", "*.cs");
        foreach (var file in newFiles)
            _ranges[file] = [(1, int.MaxValue)];

        if (!hasHead) return;
        var paths = await FilesAsync(ct, "diff", "--no-renames", "--name-only", "-z", "HEAD", "--", "*.cs");
        foreach (var path in paths)
        {
            if (!repo.TryResolvePath(path, out var fullPath) || !File.Exists(fullPath)) continue;
            var patch = await GitAsync(["--literal-pathspecs", "diff", "--no-ext-diff", "--no-textconv",
                "--no-renames", "-U0", "HEAD", "--", path], ct);
            var ranges = _ranges[path] = [];
            foreach (Match match in Hunk().Matches(patch))
            {
                var first = int.Parse(match.Groups[1].Value);
                var count = match.Groups[2].Success ? int.Parse(match.Groups[2].Value) : 1;
                if (count > 0) ranges.Add((first, first + count - 1));
            }
        }
    }

    public bool HasChanges(string path) => _ranges.ContainsKey(path);
    public bool Includes(string path, int line) =>
        _ranges.TryGetValue(path, out var ranges) && ranges.Any(r => line >= r.Start && line <= r.End);

    private async Task<string> GitAsync(string[] args, CancellationToken ct)
    {
        var result = await GitClient.RunAsync(args, repo.RootPath, ct);
        return result.Success ? result.StdOut : throw new IOException(result.StdErr);
    }

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", RegexOptions.Multiline)]
    private static partial Regex Hunk();
}

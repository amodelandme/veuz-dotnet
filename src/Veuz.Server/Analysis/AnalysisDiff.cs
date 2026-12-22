using System.Text.RegularExpressions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.Analysis;

internal sealed partial class AnalysisDiff(TargetRepo repo, GitClient git)
{
    private readonly Dictionary<string, List<(int Start, int End)>> _ranges = new();

    public async Task LoadAsync(CancellationToken ct)
    {
        var hasHead = await git.HasHeadCommitAsync(repo.RootPath, ct);
        var newFiles = await git.ListFilesAsync(repo.RootPath, "*.cs", includeTracked: !hasHead, ct);
        foreach (var file in newFiles)
            _ranges[file] = [(1, int.MaxValue)];

        if (!hasHead) return;
        var paths = await git.ChangedFilesAsync(repo.RootPath, "*.cs", ct);
        foreach (var path in paths)
        {
            if (!repo.TryResolvePath(path, out var fullPath) || !File.Exists(fullPath)) continue;
            var patch = await git.ZeroContextDiffAsync(repo.RootPath, path, ct);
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

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", RegexOptions.Multiline)]
    private static partial Regex Hunk();
}

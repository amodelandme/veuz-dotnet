using System.Text;
using System.Text.RegularExpressions;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

internal static partial class FinalReview
{
    private sealed record TestEvidence(string Name, string Status, string Sha);
    private sealed record Criterion(string Id, string Text, IReadOnlyList<TestEvidence> Tests)
    {
        public bool Verified => Tests.Count > 0 && Tests.All(t => t.Status == "passed");
    }

    [GeneratedRegex(@"^Test: (#\d+) (passed|failed|skipped) (.+?) \| (.+)$")]
    private static partial Regex TestLine();

    [GeneratedRegex(@"#\d+\b")]
    private static partial Regex IssueReference();

    public static async Task<IResult> LoadAsync(int? leadIssue, TargetRepoContext context,
        IGitHubIssuesClient github, GitClient git, CancellationToken ct)
    {
        var snapshot = context.GetSnapshot();
        if (snapshot.Repo is not { } repo) return Results.Problem("No Target Repo is open.", statusCode: 404);
        if (leadIssue is <= 0) return Results.Problem("Enter a positive Lead Issue number.", statusCode: 400);
        var result = await github.GetBoardAsync(repo, leadIssue, ct);
        if (result.Board is not { } board) return GitHubEndpoints.MapGitHubError(result.Error!);
        if (board.LeadIssue is not { } lead)
            return Results.Problem("Enter a Lead Issue number to review.", statusCode: 404);
        if (!await git.HasHeadCommitAsync(repo.RootPath, ct))
            return Results.Problem("Commit changes before reviewing this branch.", statusCode: 409);

        var branch = await git.BranchAsync(repo, ct);
        var head = (await git.ReviewOutputAsync(repo, ["rev-parse", "HEAD"], ct)).Trim();
        var baseline = await git.ReviewBaseAsync(repo, board.DefaultBranch, ct);
        var range = baseline is null || baseline == head ? head : $"{baseline}..{head}";
        var history = (await git.ReviewOutputAsync(repo, ["log", "-100", "-z", "--format=%H%x00%B", range, "--"], ct)).Split('\0');
        var numbers = board.Issues.Select(issue => $"#{issue.Number}").ToHashSet();
        var commits = new List<string>();
        var tests = new Dictionary<(string Issue, string Text, string Name), TestEvidence>();
        var risks = new List<string>();
        var findings = new List<string>();
        for (var i = 0; i + 1 < history.Length; i += 2)
        {
            var message = history[i + 1];
            if (!IssueReference().Matches(message).Any(m => numbers.Contains(m.Value))) continue;
            var sha = history[i];
            commits.Add(sha);
            foreach (var line in message.Split('\n', StringSplitOptions.TrimEntries))
            {
                var match = TestLine().Match(line);
                if (match.Success)
                {
                    // git log is newest first. Keep only the latest result for each named test.
                    var name = match.Groups[3].Value;
                    tests.TryAdd((match.Groups[1].Value, match.Groups[4].Value, name), new(name, match.Groups[2].Value, sha));
                }
                if (line.StartsWith("Risk: ", StringComparison.Ordinal)) risks.Add(line[6..]);
                if (line.StartsWith("Review: ", StringComparison.Ordinal)) findings.Add(line[8..]);
            }
        }
        var paths = baseline is not null && baseline != head
            ? await git.ReviewOutputAsync(repo, ["diff", "--name-only", "-z", $"{baseline}...{head}", "--"], ct)
            : commits.Count == 0 ? string.Empty
            : await git.ReviewOutputAsync(repo, ["show", "--format=", "--name-only", "-z", .. commits, "--"], ct);
        risks.AddRange(paths.Split('\0').Where(p => p.Contains("migration", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)).Distinct().Select(p => $"Review schema change in {p}"));

        var criteria = Tasks(board.Issues.First()).ToArray();
        if (criteria.Length == 0) criteria = board.Issues.Skip(1).SelectMany(Tasks).ToArray();
        foreach (var row in criteria.Where(c => !c.Verified))
            findings.Add($"{row.Id} · {(row.Tests.Count == 0 ? "No recorded tests" : "Tests failed or skipped")}");
        if (criteria.Length == 0) findings.Add("No acceptance criteria found. Check the issue task list.");

        var body = new StringBuilder($"## {lead.Title}\n\nRefs #{lead.Number}\n\n## Spec-to-Code Traceability\n");
        foreach (var row in criteria)
        {
            body.AppendLine($"- [{(row.Verified ? "x" : " ")}] {row.Id} {row.Text}");
            foreach (var test in row.Tests) body.AppendLine($"  - {test.Name} · {test.Status} · {test.Sha}");
        }
        body.AppendLine("\n## Key Risks & Migrations");
        foreach (var risk in risks.DefaultIfEmpty("No risks recorded.")) body.AppendLine($"- {risk}");
        body.AppendLine("\n## Code Review");
        foreach (var finding in findings.DefaultIfEmpty("No findings recorded.")) body.AppendLine($"- {finding}");
        return Results.Ok(new
        {
            snapshot.Session!.SessionId, board.Repository, branch, head, lead.Number, lead.Title,
            criteria, risks, findings, body = body.ToString(),
        });

        IEnumerable<Criterion> Tasks((int Number, string Body) issue) =>
            GitHubMarkdownSummary.ExtractCriteria(issue.Body).Select((criterion, index) =>
            {
                var text = criterion.Text;
                var id = $"#{issue.Number} AC{index + 1}";
                return new Criterion(id, text, tests.Where(t => t.Key.Issue == $"#{issue.Number}" && t.Key.Text == text).Select(t => t.Value).ToArray());
            });
    }
}

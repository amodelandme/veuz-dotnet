using System.Text.Json;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

public sealed record TriageIssue(int Number, string Title, string Body, IReadOnlyList<string> Labels);
public sealed record TriagePage(string Repository, IReadOnlyList<TriageIssue> Issues, string? NextCursor);

public sealed record TriageUpdate(string Repository, string Label)
{
    internal static bool IsCanonical(string? label) =>
        label is "needs-triage" or "needs-info" or "ready-for-agent" or "ready-for-human" or "wontfix";
}

internal sealed partial class GitHubIssuesClient
{
    private const string TriageQuery = """
        query($owner:String!, $name:String!, $label:[String!], $cursor:String) {
          repository(owner:$owner, name:$name) {
            nameWithOwner
            issues(first:30, after:$cursor, states:OPEN, labels:$label, orderBy:{field:UPDATED_AT, direction:DESC}) {
              pageInfo { hasNextPage endCursor }
              nodes { number title body labels(first:100) { nodes { name } } }
            }
          }
        }
        """;

    public async Task<(TriagePage? Page, GitHubCliError? Error)> GetTriageAsync(
        TargetRepo repo, string? label, string? cursor, CancellationToken ct)
    {
        List<string> args = [];
        if (label is not null)
        {
            args.AddRange(["-f", $"label[]={label}"]);
        }
        if (cursor is not null)
        {
            args.AddRange(["-f", $"cursor={cursor}"]);
        }

        var (document, error) = await RunGraphQlAsync(repo, TriageQuery, args, ct);
        using var response = document;
        if (error is not null)
        {
            return (null, error);
        }

        var lookup = ResolveRepository(response!.RootElement);
        if (lookup.Error is not null)
        {
            return (null, lookup.Error);
        }

        if (!lookup.Element.TryGetProperty("issues", out var issues) || issues.ValueKind != JsonValueKind.Object)
        {
            return (null, new GitHubCliError(GitHubCliErrorKind.CommandFailed,
                "Unable to load Triage.", "GitHub returned no issue list."));
        }

        var items = EnumerateNodesArray(issues).Select(node => new TriageIssue(
            GetOptionalInt(node, "number"),
            GetOptionalString(node, "title") ?? "",
            GetOptionalString(node, "body") ?? "",
            ParseLabels(node))).ToArray();
        var (more, next) = ParsePageInfo(issues);
        return (new TriagePage(lookup.RepositoryName, items, more ? next : null), null);
    }

    public async Task<GitHubCliError?> SetTriageAsync(
        TargetRepo repo, int number, TriageUpdate update, CancellationToken ct)
    {
        // Read current labels at edit time. Never accept a list of labels to remove from the browser.
        const string query = """
            query($owner:String!, $name:String!, $number:Int!) {
              repository(owner:$owner, name:$name) {
                nameWithOwner
                issue(number:$number) { labels(first:100) { nodes { name } } }
              }
            }
            """;
        var (document, error) = await RunGraphQlAsync(repo, query, ["-F", $"number={number}"], ct);
        using var response = document;
        if (error is not null)
        {
            return error;
        }

        var lookup = ResolveRepository(response!.RootElement);
        if (lookup.Error is not null)
        {
            return lookup.Error;
        }
        if (lookup.RepositoryName != update.Repository)
        {
            return new GitHubCliError(GitHubCliErrorKind.CommandFailed,
                "Target Repo changed.", "Refresh Triage before editing this issue.");
        }
        if (!lookup.Element.TryGetProperty("issue", out var issue) || issue.ValueKind != JsonValueKind.Object)
        {
            return new GitHubCliError(GitHubCliErrorKind.IssueNotFound, "Issue not found.", $"Check issue #{number}.");
        }

        var remove = ParseLabels(issue).Where(label => label != update.Label && TriageUpdate.IsCanonical(label));
        List<string> args = ["issue", "edit", number.ToString(), "--repo", lookup.RepositoryName,
            "--add-label", update.Label];
        var previous = string.Join(",", remove);
        if (previous.Length > 0)
        {
            args.AddRange(["--remove-label", previous]);
        }

        var (_, editError) = await RunGhAsync(repo, args, ct);
        return editError;
    }
}

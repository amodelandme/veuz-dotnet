using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Veuz.Server.Cli;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

/// <summary>Live GitHub Issues adapter for Stage 2's Lead Issue banner and 4-column Kanban board.</summary>
public interface IGitHubIssuesClient
{
    Task<GitHubCliError?> SetTriageAsync(TargetRepo repo, int number, TriageUpdate update, CancellationToken ct);
    Task<GitHubBoardResult> GetBoardAsync(TargetRepo repo, int? leadIssueNumber, CancellationToken ct);
    Task<(TriagePage? Page, GitHubCliError? Error)> GetTriageAsync(TargetRepo repo, string? label, string? cursor, CancellationToken ct);
}

/// <summary>
/// Queries GitHub Issues, sub-issues, and native blocking dependencies via the <c>gh</c> CLI
/// executed through <see cref="ICliProcessRunner"/> (structured <c>ArgumentList</c>, never shell interpolation).
/// </summary>
internal sealed partial class GitHubIssuesClient(ICliProcessRunner processRunner) : IGitHubIssuesClient
{
    private const int MaxDiscoveryPages = 5;
    private const int MaxSubIssuePages = 10;

    private static readonly IReadOnlyDictionary<string, string?> GhEnvironment =
        new Dictionary<string, string?>
        {
            ["GH_PROMPT_DISABLED"] = "1",
            ["NO_COLOR"] = "1",
        };

    private const string LeadDiscoveryQuery = """
        query($owner:String!, $name:String!, $cursor:String) {
          repository(owner:$owner, name:$name) {
            nameWithOwner
            issues(first:100, after:$cursor, states:OPEN, orderBy:{field:UPDATED_AT, direction:DESC}) {
              pageInfo {
                hasNextPage
                endCursor
              }
              nodes {
                number
                title
                state
                url
                subIssuesSummary {
                  total
                  completed
                }
              }
            }
          }
        }
        """;

    private const string LeadBoardQuery = """
        query($owner:String!, $name:String!, $number:Int!, $cursor:String) {
          repository(owner:$owner, name:$name) {
            nameWithOwner
            defaultBranchRef { name }
            issue(number:$number) {
              number
              title
              body
              state
              url
              labels(first:20) {
                nodes {
                  name
                }
              }
              subIssues(first:100, after:$cursor) {
                totalCount
                pageInfo {
                  hasNextPage
                  endCursor
                }
                nodes {
                  number
                  title
                  body
                  state
                  url
                  labels(first:20) {
                    nodes {
                      name
                    }
                  }
                  assignees(first:10) {
                    nodes {
                      login
                    }
                  }
                  blockedBy(first:50) {
                    nodes {
                      number
                      title
                      state
                      url
                    }
                  }
                }
              }
            }
          }
        }
        """;

    public async Task<GitHubBoardResult> GetBoardAsync(TargetRepo repo, int? leadIssueNumber, CancellationToken ct)
    {
        var discovery = await DiscoverLeadCandidatesAsync(repo, ct);
        if (discovery.Error is not null)
        {
            return GitHubBoardResult.Failure(discovery.Error);
        }

        var repoName = discovery.RepositoryName!;
        var leadCandidates = discovery.Candidates!;
        var selectedLeadNumber = leadIssueNumber ?? leadCandidates.FirstOrDefault()?.Number;

        if (selectedLeadNumber is null)
        {
            return GitHubBoardResult.Success(new GitHubBoardResponse(
                Repository: repoName,
                LeadIssue: null,
                LeadCandidates: leadCandidates,
                Columns: new GitHubKanbanColumns([], [], [], [])));
        }

        var subIssues = new List<ParsedSubIssue>();
        ParsedLeadIssue? leadIssue = null;
        string? defaultBranch = null;
        string? cursor = null;

        for (var page = 0; page < MaxSubIssuePages; page++)
        {
            List<string> extraArgs = ["-F", $"number={selectedLeadNumber.Value}"];
            if (cursor is not null)
            {
                extraArgs.Add("-f");
                extraArgs.Add($"cursor={cursor}");
            }

            var boardResponse = await RunGraphQlAsync(repo, LeadBoardQuery, extraArgs, ct);
            if (boardResponse.Error is not null)
            {
                var error = boardResponse.Error.Kind == GitHubCliErrorKind.IssueNotFound
                    ? boardResponse.Error with { Title = $"Lead Issue #{selectedLeadNumber.Value} not found." }
                    : boardResponse.Error;
                return GitHubBoardResult.Failure(error);
            }

            using var boardDoc = boardResponse.Document!;
            var repoLookup = ResolveRepository(boardDoc.RootElement);
            if (repoLookup.Error is not null)
            {
                return GitHubBoardResult.Failure(repoLookup.Error);
            }

            repoName = repoLookup.RepositoryName;
            if (!repoLookup.Element.TryGetProperty("issue", out var issueElement)
                || issueElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return GitHubBoardResult.Failure(new GitHubCliError(
                    GitHubCliErrorKind.IssueNotFound,
                    $"Lead Issue #{selectedLeadNumber.Value} not found.",
                    $"Issue #{selectedLeadNumber.Value} does not exist in {repoName}."));
            }

            if (repoLookup.Element.TryGetProperty("defaultBranchRef", out var branch) && branch.ValueKind == JsonValueKind.Object)
                defaultBranch = GetOptionalString(branch, "name");
            leadIssue ??= ParseLeadIssue(issueElement);
            var (pageNodes, hasNextPage, endCursor) = ParseSubIssuesPage(issueElement);
            subIssues.AddRange(pageNodes);

            if (!hasNextPage || string.IsNullOrWhiteSpace(endCursor))
            {
                break;
            }

            cursor = endCursor;
        }

        return GitHubBoardResult.Success(GitHubBoardBuilder.Build(repoName, leadIssue!, leadCandidates, subIssues)
            with { DefaultBranch = defaultBranch });
    }

    private async Task<LeadDiscoveryResult> DiscoverLeadCandidatesAsync(TargetRepo repo, CancellationToken ct)
    {
        var candidates = new List<GitHubLeadCandidate>();
        string? repoName = null;
        string? cursor = null;

        for (var page = 0; page < MaxDiscoveryPages; page++)
        {
            IReadOnlyList<string> extraArgs = cursor is null ? [] : ["-f", $"cursor={cursor}"];
            var response = await RunGraphQlAsync(repo, LeadDiscoveryQuery, extraArgs, ct);
            if (response.Error is not null)
            {
                return new LeadDiscoveryResult(null, null, response.Error);
            }

            using var doc = response.Document!;
            var repoLookup = ResolveRepository(doc.RootElement);
            if (repoLookup.Error is not null)
            {
                return new LeadDiscoveryResult(null, null, repoLookup.Error);
            }

            repoName = repoLookup.RepositoryName;
            var (pageCandidates, hasNextPage, endCursor) = ParseLeadCandidatesPage(repoLookup.Element);
            candidates.AddRange(pageCandidates);

            if (!hasNextPage || string.IsNullOrWhiteSpace(endCursor))
            {
                break;
            }

            cursor = endCursor;
        }

        return new LeadDiscoveryResult(repoName ?? "unknown", candidates, null);
    }

    private async Task<(JsonDocument? Document, GitHubCliError? Error)> RunGraphQlAsync(
        TargetRepo repo,
        string query,
        IReadOnlyList<string> extraArgs,
        CancellationToken ct)
    {
        List<string> arguments =
        [
            "api",
            "graphql",
            "-F", "owner={owner}",
            "-F", "name={repo}",
        ];
        arguments.AddRange(extraArgs);
        arguments.Add("-f");
        arguments.Add($"query={query}");

        var (stdout, error) = await RunGhAsync(repo, arguments, ct);
        if (error is not null)
        {
            return (null, error);
        }

        if (string.IsNullOrWhiteSpace(stdout))
        {
            return (null, new GitHubCliError(
                GitHubCliErrorKind.CommandFailed,
                "GitHub CLI returned an empty response.",
                "Expected JSON output from 'gh api graphql' but stdout was empty."));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(stdout);
        }
        catch (JsonException ex)
        {
            return (null, new GitHubCliError(
                GitHubCliErrorKind.CommandFailed,
                "Failed to parse GitHub CLI JSON output.",
                ex.Message));
        }

        if (TryExtractGraphQlError(document.RootElement, out var graphQlError))
        {
            document.Dispose();
            return (null, graphQlError);
        }

        return (document, null);
    }

    private async Task<(string? Output, GitHubCliError? Error)> RunGhAsync(
        TargetRepo repo, IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var invocation = new CliProcessInvocation(
            Executable: "gh",
            Arguments: arguments,
            WorkingDirectory: repo.RootPath,
            EnvironmentVariables: GhEnvironment);

        ICliProcessHandle handle;
        try
        {
            handle = processRunner.Start(invocation);
        }
        catch (Win32Exception ex)
        {
            return (null, new GitHubCliError(
                GitHubCliErrorKind.GhNotInstalled,
                "GitHub CLI (gh) is not available.",
                $"Unable to start 'gh': {ex.Message} Install GitHub CLI and authenticate with 'gh auth login'."));
        }

        await using (handle)
        {
            var stdoutBuilder = new StringBuilder();
            await foreach (var line in handle.ReadStandardOutputLinesAsync(ct))
            {
                stdoutBuilder.AppendLine(line);
            }

            var stderr = (await handle.ReadStandardErrorAsync(ct)).Trim();
            var exitCode = await handle.WaitForExitAsync(ct);
            var stdout = stdoutBuilder.ToString().Trim();

            if (exitCode != 0)
            {
                return (null, ClassifyCliFailure(stderr, stdout, exitCode));
            }

            return (stdout, null);
        }
    }

    private static GitHubCliError ClassifyCliFailure(string stderr, string stdout, int exitCode)
    {
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        var detail = string.IsNullOrWhiteSpace(combined)
            ? $"gh exited with status code {exitCode}."
            : combined;

        if (ContainsAny(combined, "not logged into", "gh auth login", "bad credentials", "authentication", "http 401", "requires authentication"))
        {
            return new GitHubCliError(GitHubCliErrorKind.NotAuthenticated, "GitHub CLI is not authenticated.", detail);
        }

        if (ContainsAny(combined, "not a git repository", "none of the git remotes", "no git remotes", "could not resolve to a repository", "could not determine base repository"))
        {
            return new GitHubCliError(GitHubCliErrorKind.NotGitHubRepository, "Target Repo is not connected to a GitHub repository.", detail);
        }

        if (ContainsAny(combined, "could not resolve to an issue", "not_found", "http 404"))
        {
            return new GitHubCliError(GitHubCliErrorKind.IssueNotFound, "GitHub issue not found.", detail);
        }

        return new GitHubCliError(GitHubCliErrorKind.CommandFailed, "GitHub CLI query failed.", detail);
    }

    private static bool TryExtractGraphQlError(JsonElement root, out GitHubCliError? error)
    {
        if (!root.TryGetProperty("errors", out var errorsElement)
            || errorsElement.ValueKind != JsonValueKind.Array
            || errorsElement.GetArrayLength() == 0)
        {
            error = null;
            return false;
        }

        if (TryGetRepositoryNode(root, out var repoElement)
            && ((repoElement.TryGetProperty("issue", out var issueElement) && issueElement.ValueKind == JsonValueKind.Object)
                || (repoElement.TryGetProperty("issues", out var issuesElement) && issuesElement.ValueKind == JsonValueKind.Object)))
        {
            error = null;
            return false;
        }

        var messages = new List<string>();
        var isNotFound = false;

        foreach (var item in errorsElement.EnumerateArray())
        {
            if (string.Equals(GetOptionalString(item, "type"), "NOT_FOUND", StringComparison.OrdinalIgnoreCase))
            {
                isNotFound = true;
            }

            var message = GetOptionalString(item, "message");
            if (!string.IsNullOrWhiteSpace(message))
            {
                messages.Add(message);
            }
        }

        var detail = messages.Count > 0 ? string.Join(" ", messages) : "GitHub GraphQL API returned errors.";
        error = isNotFound
            ? new GitHubCliError(GitHubCliErrorKind.IssueNotFound, "GitHub resource not found.", detail)
            : new GitHubCliError(GitHubCliErrorKind.CommandFailed, "GitHub GraphQL query failed.", detail);
        return true;
    }

    private static RepositoryLookup ResolveRepository(JsonElement root)
    {
        if (TryGetRepositoryNode(root, out var repoElement))
        {
            var repoName = GetOptionalString(repoElement, "nameWithOwner") ?? "unknown";
            return new RepositoryLookup(repoElement, repoName, null);
        }

        return new RepositoryLookup(
            default,
            string.Empty,
            new GitHubCliError(
                GitHubCliErrorKind.NotGitHubRepository,
                "Target Repo is not connected to a GitHub repository.",
                "GitHub did not return repository metadata for the current Target Repo."));
    }

    private static bool TryGetRepositoryNode(JsonElement root, out JsonElement repoElement)
    {
        if (root.TryGetProperty("data", out var dataElement)
            && dataElement.ValueKind == JsonValueKind.Object
            && dataElement.TryGetProperty("repository", out repoElement)
            && repoElement.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        repoElement = default;
        return false;
    }

    private static (List<GitHubLeadCandidate> Candidates, bool HasNextPage, string? EndCursor) ParseLeadCandidatesPage(
        JsonElement repoElement)
    {
        var candidates = new List<GitHubLeadCandidate>();
        if (!repoElement.TryGetProperty("issues", out var issuesElement) || issuesElement.ValueKind != JsonValueKind.Object)
        {
            return (candidates, false, null);
        }

        foreach (var node in EnumerateNodesArray(issuesElement))
        {
            var total = 0;
            var completed = 0;
            if (node.TryGetProperty("subIssuesSummary", out var summary) && summary.ValueKind == JsonValueKind.Object)
            {
                total = GetOptionalInt(summary, "total");
                completed = GetOptionalInt(summary, "completed");
            }

            if (total <= 0)
            {
                continue;
            }

            candidates.Add(new GitHubLeadCandidate(
                Number: GetOptionalInt(node, "number"),
                Title: GetOptionalString(node, "title") ?? string.Empty,
                State: GitHubIssueStateExtensions.Parse(GetOptionalString(node, "state")).ToWireName(),
                Url: GetOptionalString(node, "url"),
                TotalSubIssues: total,
                CompletedSubIssues: completed));
        }

        var (hasNextPage, endCursor) = ParsePageInfo(issuesElement);
        return (candidates, hasNextPage, endCursor);
    }

    private static ParsedLeadIssue ParseLeadIssue(JsonElement issueElement)
    {
        var totalSubIssues = 0;
        if (issueElement.TryGetProperty("subIssues", out var subIssuesElement)
            && subIssuesElement.ValueKind == JsonValueKind.Object)
        {
            totalSubIssues = GetOptionalInt(subIssuesElement, "totalCount");
        }

        return new ParsedLeadIssue(
            Number: GetOptionalInt(issueElement, "number"),
            Title: GetOptionalString(issueElement, "title") ?? string.Empty,
            State: GitHubIssueStateExtensions.Parse(GetOptionalString(issueElement, "state")),
            Url: GetOptionalString(issueElement, "url"),
            Body: GetOptionalString(issueElement, "body") ?? string.Empty,
            Labels: ParseLabels(issueElement),
            TotalCount: totalSubIssues);
    }

    private static (List<ParsedSubIssue> Nodes, bool HasNextPage, string? EndCursor) ParseSubIssuesPage(
        JsonElement issueElement)
    {
        var nodes = new List<ParsedSubIssue>();
        if (!issueElement.TryGetProperty("subIssues", out var subIssuesElement)
            || subIssuesElement.ValueKind != JsonValueKind.Object)
        {
            return (nodes, false, null);
        }

        foreach (var node in EnumerateNodesArray(subIssuesElement))
        {
            var assignees = EnumerateConnectionNodes(node, "assignees")
                .Select(a => GetOptionalString(a, "login"))
                .Where(login => !string.IsNullOrWhiteSpace(login))
                .Select(login => login!)
                .ToArray();

            var blockers = EnumerateConnectionNodes(node, "blockedBy")
                .Select(b => new ParsedBlocker(
                    Number: GetOptionalInt(b, "number"),
                    Title: GetOptionalString(b, "title") ?? string.Empty,
                    State: GitHubIssueStateExtensions.Parse(GetOptionalString(b, "state")),
                    Url: GetOptionalString(b, "url")))
                .Where(b => b.Number > 0)
                .ToArray();

            nodes.Add(new ParsedSubIssue(
                Number: GetOptionalInt(node, "number"),
                Title: GetOptionalString(node, "title") ?? string.Empty,
                State: GitHubIssueStateExtensions.Parse(GetOptionalString(node, "state")),
                Url: GetOptionalString(node, "url"),
                Body: GetOptionalString(node, "body") ?? string.Empty,
                Labels: ParseLabels(node),
                Assignees: assignees,
                Blockers: blockers));
        }

        var (hasNextPage, endCursor) = ParsePageInfo(subIssuesElement);
        return (nodes, hasNextPage, endCursor);
    }

    private static (bool HasNextPage, string? EndCursor) ParsePageInfo(JsonElement connection)
    {
        if (!connection.TryGetProperty("pageInfo", out var pageInfo) || pageInfo.ValueKind != JsonValueKind.Object)
        {
            return (false, null);
        }

        var hasNextPage = pageInfo.TryGetProperty("hasNextPage", out var hasNextProp)
            && hasNextProp.ValueKind == JsonValueKind.True;
        return (hasNextPage, GetOptionalString(pageInfo, "endCursor"));
    }

    private static IReadOnlyList<string> ParseLabels(JsonElement issueElement) =>
        EnumerateConnectionNodes(issueElement, "labels")
            .Select(labelNode => GetOptionalString(labelNode, "name"))
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name!)
            .ToArray();

    private static IEnumerable<JsonElement> EnumerateConnectionNodes(JsonElement parent, string propertyName) =>
        parent.TryGetProperty(propertyName, out var connection) && connection.ValueKind == JsonValueKind.Object
            ? EnumerateNodesArray(connection)
            : [];

    private static IEnumerable<JsonElement> EnumerateNodesArray(JsonElement connection) =>
        connection.TryGetProperty("nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array
            ? nodes.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object).ToArray()
            : [];

    private static string? GetOptionalString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static int GetOptionalInt(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var value)
            ? value
            : 0;

    private static bool ContainsAny(string haystack, params string[] needles) =>
        needles.Any(needle => haystack.Contains(needle, StringComparison.OrdinalIgnoreCase));

    private sealed record RepositoryLookup(JsonElement Element, string RepositoryName, GitHubCliError? Error);
    private sealed record LeadDiscoveryResult(string? RepositoryName, IReadOnlyList<GitHubLeadCandidate>? Candidates, GitHubCliError? Error);
}

using System.ComponentModel;
using System.Text;
using System.Text.Json;
using Veuz.Server.AgentRunners;
using Veuz.Server.TargetRepos;

namespace Veuz.Server.GitHub;

/// <summary>Live GitHub Issues adapter for Stage 2's Lead Issue banner and 4-column Kanban board.</summary>
public interface IGitHubIssuesClient
{
    Task<GitHubBoardResult> GetBoardAsync(TargetRepo repo, int? leadIssueNumber, CancellationToken ct);
}

/// <summary>
/// Queries GitHub Issues, sub-issues, and native blocking dependencies via the <c>gh</c> CLI
/// executed through <see cref="ICliProcessRunner"/> (structured <c>ArgumentList</c>, never shell interpolation).
/// </summary>
internal sealed class GitHubIssuesClient(ICliProcessRunner processRunner) : IGitHubIssuesClient
{
    private const int MaxSubIssuePages = 10;

    private static readonly IReadOnlyDictionary<string, string?> GhEnvironment =
        new Dictionary<string, string?>
        {
            ["GH_PROMPT_DISABLED"] = "1",
            ["NO_COLOR"] = "1",
        };

    private static readonly HashSet<string> InProgressLabelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "in-progress",
        "in progress",
        "status:in-progress",
        "wip",
    };

    private const string LeadDiscoveryQuery = """
        query($owner:String!, $name:String!) {
          repository(owner:$owner, name:$name) {
            nameWithOwner
            url
            issues(first:50, states:OPEN, orderBy:{field:UPDATED_AT, direction:DESC}) {
              nodes {
                number
                title
                state
                url
                subIssuesSummary {
                  total
                  completed
                  percentCompleted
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
            url
            issue(number:$number) {
              number
              title
              body
              state
              url
              labels(first:20) {
                nodes {
                  name
                  color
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
                      color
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
        var discovery = await RunGraphQlAsync(repo, LeadDiscoveryQuery, extraArgs: [], ct);
        if (discovery.Error is not null)
        {
            return GitHubBoardResult.Failure(discovery.Error);
        }

        using var discoveryDoc = discovery.Document!;
        if (!TryGetRepositoryElement(discoveryDoc.RootElement, out var repoElement, out var repoName, out var repoUrl, out var repoError))
        {
            return GitHubBoardResult.Failure(repoError!);
        }

        var leadCandidates = ParseLeadCandidates(repoElement);
        var selectedLeadNumber = leadIssueNumber ?? leadCandidates.FirstOrDefault()?.Number;

        if (selectedLeadNumber is null)
        {
            return GitHubBoardResult.Success(new GitHubBoardResponse(
                Repository: repoName,
                RepositoryUrl: repoUrl,
                LeadIssue: null,
                LeadCandidates: leadCandidates,
                Columns: new GitHubKanbanColumns([], [], [], [])));
        }

        var subIssues = new List<ParsedSubIssue>();
        ParsedLeadIssue? leadIssue = null;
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
            if (!TryGetRepositoryElement(boardDoc.RootElement, out var boardRepoElement, out var resolvedRepoName, out var resolvedRepoUrl, out var boardRepoError))
            {
                return GitHubBoardResult.Failure(boardRepoError!);
            }

            repoName = resolvedRepoName;
            repoUrl = resolvedRepoUrl ?? repoUrl;

            if (!boardRepoElement.TryGetProperty("issue", out var issueElement)
                || issueElement.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                return GitHubBoardResult.Failure(new GitHubCliError(
                    GitHubCliErrorKind.IssueNotFound,
                    $"Lead Issue #{selectedLeadNumber.Value} not found.",
                    $"Issue #{selectedLeadNumber.Value} does not exist in {repoName}."));
            }

            leadIssue ??= ParseLeadIssue(issueElement);
            var (pageNodes, hasNextPage, endCursor) = ParseSubIssuesPage(issueElement);
            subIssues.AddRange(pageNodes);

            if (!hasNextPage || string.IsNullOrWhiteSpace(endCursor))
            {
                break;
            }

            cursor = endCursor;
        }

        var board = BuildBoardResponse(repoName, repoUrl, leadIssue!, leadCandidates, subIssues);
        return GitHubBoardResult.Success(board);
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
    }

    private static GitHubCliError ClassifyCliFailure(string stderr, string stdout, int exitCode)
    {
        var combined = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        var detail = string.IsNullOrWhiteSpace(combined)
            ? $"gh exited with status code {exitCode}."
            : combined;

        if (ContainsAny(combined, "not logged into", "gh auth login", "bad credentials", "authentication", "http 401", "requires authentication"))
        {
            return new GitHubCliError(
                GitHubCliErrorKind.NotAuthenticated,
                "GitHub CLI is not authenticated.",
                detail);
        }

        if (ContainsAny(combined, "not a git repository", "none of the git remotes", "no git remotes", "could not resolve to a repository", "could not determine base repository"))
        {
            return new GitHubCliError(
                GitHubCliErrorKind.NotGitHubRepository,
                "Target Repo is not connected to a GitHub repository.",
                detail);
        }

        if (ContainsAny(combined, "could not resolve to an issue", "not_found", "http 404"))
        {
            return new GitHubCliError(
                GitHubCliErrorKind.IssueNotFound,
                "GitHub issue not found.",
                detail);
        }

        return new GitHubCliError(
            GitHubCliErrorKind.CommandFailed,
            "GitHub CLI query failed.",
            detail);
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

        var messages = new List<string>();
        var isNotFound = false;

        foreach (var item in errorsElement.EnumerateArray())
        {
            var type = GetOptionalString(item, "type");
            if (string.Equals(type, "NOT_FOUND", StringComparison.OrdinalIgnoreCase))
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

        // If partial data was returned with a valid repository and issue node, ignore non-fatal warnings;
        // otherwise surface the GraphQL error.
        if (root.TryGetProperty("data", out var dataElement)
            && dataElement.ValueKind == JsonValueKind.Object
            && dataElement.TryGetProperty("repository", out var repoElement)
            && repoElement.ValueKind == JsonValueKind.Object)
        {
            if (repoElement.TryGetProperty("issue", out var issueElement)
                && issueElement.ValueKind == JsonValueKind.Object)
            {
                error = null;
                return false;
            }

            if (repoElement.TryGetProperty("issues", out var issuesElement)
                && issuesElement.ValueKind == JsonValueKind.Object)
            {
                error = null;
                return false;
            }
        }

        error = isNotFound
            ? new GitHubCliError(GitHubCliErrorKind.IssueNotFound, "GitHub resource not found.", detail)
            : new GitHubCliError(GitHubCliErrorKind.CommandFailed, "GitHub GraphQL query failed.", detail);
        return true;
    }

    private static bool TryGetRepositoryElement(
        JsonElement root,
        out JsonElement repoElement,
        out string repoName,
        out string? repoUrl,
        out GitHubCliError? error)
    {
        if (root.TryGetProperty("data", out var dataElement)
            && dataElement.ValueKind == JsonValueKind.Object
            && dataElement.TryGetProperty("repository", out repoElement)
            && repoElement.ValueKind == JsonValueKind.Object)
        {
            repoName = GetOptionalString(repoElement, "nameWithOwner") ?? "unknown";
            repoUrl = GetOptionalString(repoElement, "url");
            error = null;
            return true;
        }

        repoElement = default;
        repoName = string.Empty;
        repoUrl = null;
        error = new GitHubCliError(
            GitHubCliErrorKind.NotGitHubRepository,
            "Target Repo is not connected to a GitHub repository.",
            "GitHub did not return repository metadata for the current Target Repo.");
        return false;
    }

    private static IReadOnlyList<GitHubLeadCandidate> ParseLeadCandidates(JsonElement repoElement)
    {
        var candidates = new List<GitHubLeadCandidate>();
        foreach (var node in EnumerateConnectionNodes(repoElement, "issues"))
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
                State: NormalizeState(GetOptionalString(node, "state")),
                Url: GetOptionalString(node, "url"),
                TotalSubIssues: total,
                CompletedSubIssues: completed));
        }

        return candidates;
    }

    private static ParsedLeadIssue ParseLeadIssue(JsonElement issueElement)
    {
        var body = GetOptionalString(issueElement, "body");
        var totalSubIssues = 0;
        if (issueElement.TryGetProperty("subIssues", out var subIssuesElement)
            && subIssuesElement.ValueKind == JsonValueKind.Object)
        {
            totalSubIssues = GetOptionalInt(subIssuesElement, "totalCount");
        }

        return new ParsedLeadIssue(
            Number: GetOptionalInt(issueElement, "number"),
            Title: GetOptionalString(issueElement, "title") ?? string.Empty,
            State: NormalizeState(GetOptionalString(issueElement, "state")),
            Url: GetOptionalString(issueElement, "url"),
            Body: body ?? string.Empty,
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
            var assignees = new List<string>();
            foreach (var assigneeNode in EnumerateConnectionNodes(node, "assignees"))
            {
                var login = GetOptionalString(assigneeNode, "login");
                if (!string.IsNullOrWhiteSpace(login))
                {
                    assignees.Add(login);
                }
            }

            var blockers = new List<GitHubBlockerRef>();
            foreach (var blockerNode in EnumerateConnectionNodes(node, "blockedBy"))
            {
                var blockerNumber = GetOptionalInt(blockerNode, "number");
                if (blockerNumber <= 0)
                {
                    continue;
                }

                blockers.Add(new GitHubBlockerRef(
                    Number: blockerNumber,
                    Title: GetOptionalString(blockerNode, "title") ?? string.Empty,
                    State: NormalizeState(GetOptionalString(blockerNode, "state")),
                    Url: GetOptionalString(blockerNode, "url")));
            }

            blockers.Sort((a, b) => a.Number.CompareTo(b.Number));

            nodes.Add(new ParsedSubIssue(
                Number: GetOptionalInt(node, "number"),
                Title: GetOptionalString(node, "title") ?? string.Empty,
                State: NormalizeState(GetOptionalString(node, "state")),
                Url: GetOptionalString(node, "url"),
                Body: GetOptionalString(node, "body") ?? string.Empty,
                Labels: ParseLabels(node),
                Assignees: assignees,
                Blockers: blockers));
        }

        var hasNextPage = false;
        string? endCursor = null;
        if (subIssuesElement.TryGetProperty("pageInfo", out var pageInfo) && pageInfo.ValueKind == JsonValueKind.Object)
        {
            hasNextPage = pageInfo.TryGetProperty("hasNextPage", out var hasNextProp)
                && hasNextProp.ValueKind == JsonValueKind.True;
            endCursor = GetOptionalString(pageInfo, "endCursor");
        }

        return (nodes, hasNextPage, endCursor);
    }

    private static GitHubBoardResponse BuildBoardResponse(
        string repoName,
        string? repoUrl,
        ParsedLeadIssue leadIssue,
        IReadOnlyList<GitHubLeadCandidate> leadCandidates,
        IReadOnlyList<ParsedSubIssue> parsedSubIssues)
    {
        var ready = new List<GitHubKanbanTicket>();
        var blocked = new List<GitHubKanbanTicket>();
        var inProgress = new List<GitHubKanbanTicket>();
        var done = new List<GitHubKanbanTicket>();

        var aggregatedCriteriaTotal = 0;
        var aggregatedCriteriaCompleted = 0;

        foreach (var sub in parsedSubIssues)
        {
            var openBlockers = sub.Blockers
                .Where(b => string.Equals(b.State, "open", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            var criteria = GitHubMarkdownSummary.CountAcceptanceCriteria(sub.Body);
            aggregatedCriteriaTotal += criteria.Total;
            aggregatedCriteriaCompleted += criteria.Completed;

            var column = ClassifyColumn(sub.State, openBlockers, sub.Assignees, sub.Labels);
            var ticket = new GitHubKanbanTicket(
                Number: sub.Number,
                Title: sub.Title,
                State: sub.State,
                Column: column,
                Url: sub.Url,
                Excerpt: GitHubMarkdownSummary.ExtractExcerpt(sub.Body),
                Labels: sub.Labels,
                Assignees: sub.Assignees,
                OpenBlockers: openBlockers,
                AllBlockers: sub.Blockers,
                AcceptanceCriteria: criteria);

            switch (column)
            {
                case "done":
                    done.Add(ticket);
                    break;
                case "blocked":
                    blocked.Add(ticket);
                    break;
                case "in-progress":
                    inProgress.Add(ticket);
                    break;
                default:
                    ready.Add(ticket);
                    break;
            }
        }

        var leadOwnCriteria = GitHubMarkdownSummary.CountAcceptanceCriteria(leadIssue.Body);
        var effectiveLeadCriteria = leadOwnCriteria.Total > 0
            ? leadOwnCriteria
            : new GitHubAcceptanceCriteriaSummary(aggregatedCriteriaTotal, aggregatedCriteriaCompleted);

        var totalSubIssues = Math.Max(leadIssue.TotalCount, parsedSubIssues.Count);
        var completedSubIssues = done.Count;

        var leadSummary = new GitHubLeadIssueSummary(
            Number: leadIssue.Number,
            Title: leadIssue.Title,
            State: leadIssue.State,
            Url: leadIssue.Url,
            Excerpt: GitHubMarkdownSummary.ExtractExcerpt(leadIssue.Body, maxLength: 280),
            Labels: leadIssue.Labels,
            TotalSubIssues: totalSubIssues,
            CompletedSubIssues: completedSubIssues,
            AcceptanceCriteria: effectiveLeadCriteria);

        var effectiveCandidates = EnsureLeadInCandidates(leadCandidates, leadSummary);

        return new GitHubBoardResponse(
            Repository: repoName,
            RepositoryUrl: repoUrl,
            LeadIssue: leadSummary,
            LeadCandidates: effectiveCandidates,
            Columns: new GitHubKanbanColumns(ready, blocked, inProgress, done));
    }

    private static IReadOnlyList<GitHubLeadCandidate> EnsureLeadInCandidates(
        IReadOnlyList<GitHubLeadCandidate> discovered,
        GitHubLeadIssueSummary activeLead)
    {
        if (discovered.Any(c => c.Number == activeLead.Number))
        {
            return discovered;
        }

        return
        [
            new GitHubLeadCandidate(
                activeLead.Number,
                activeLead.Title,
                activeLead.State,
                activeLead.Url,
                activeLead.TotalSubIssues,
                activeLead.CompletedSubIssues),
            .. discovered,
        ];
    }

    private static string ClassifyColumn(
        string state,
        IReadOnlyList<GitHubBlockerRef> openBlockers,
        IReadOnlyList<string> assignees,
        IReadOnlyList<GitHubIssueLabel> labels)
    {
        if (string.Equals(state, "closed", StringComparison.OrdinalIgnoreCase))
        {
            return "done";
        }

        if (openBlockers.Count > 0)
        {
            return "blocked";
        }

        if (assignees.Count > 0 || labels.Any(l => InProgressLabelNames.Contains(l.Name.Trim())))
        {
            return "in-progress";
        }

        return "ready";
    }

    private static IReadOnlyList<GitHubIssueLabel> ParseLabels(JsonElement issueElement)
    {
        var labels = new List<GitHubIssueLabel>();
        foreach (var labelNode in EnumerateConnectionNodes(issueElement, "labels"))
        {
            var name = GetOptionalString(labelNode, "name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                labels.Add(new GitHubIssueLabel(name, GetOptionalString(labelNode, "color")));
            }
        }

        return labels;
    }

    private static IEnumerable<JsonElement> EnumerateConnectionNodes(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out var connection) || connection.ValueKind != JsonValueKind.Object)
        {
            return [];
        }

        return EnumerateNodesArray(connection);
    }

    private static IEnumerable<JsonElement> EnumerateNodesArray(JsonElement connection)
    {
        if (!connection.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return nodes.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Object).ToArray();
    }

    private static string NormalizeState(string? state) =>
        string.Equals(state, "CLOSED", StringComparison.OrdinalIgnoreCase) ? "closed" : "open";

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

    private sealed record ParsedLeadIssue(
        int Number,
        string Title,
        string State,
        string? Url,
        string Body,
        IReadOnlyList<GitHubIssueLabel> Labels,
        int TotalCount);

    private sealed record ParsedSubIssue(
        int Number,
        string Title,
        string State,
        string? Url,
        string Body,
        IReadOnlyList<GitHubIssueLabel> Labels,
        IReadOnlyList<string> Assignees,
        IReadOnlyList<GitHubBlockerRef> Blockers);
}

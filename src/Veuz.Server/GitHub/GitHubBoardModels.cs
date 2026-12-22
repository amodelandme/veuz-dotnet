namespace Veuz.Server.GitHub;

/// <summary>GitHub issue label metadata.</summary>
public sealed record GitHubIssueLabel(string Name, string? Color = null);

/// <summary>A native GitHub blocking dependency reference for a sub-issue.</summary>
public sealed record GitHubBlockerRef(int Number, string Title, string State, string? Url = null);

/// <summary>Task-list acceptance criteria counts extracted from an issue body (or aggregated across sub-issues).</summary>
public sealed record GitHubAcceptanceCriteriaSummary(int Total, int Completed);

/// <summary>Summary of an open GitHub issue that owns sub-issues and can serve as Stage 2's Lead Issue.</summary>
public sealed record GitHubLeadCandidate(
    int Number,
    string Title,
    string State,
    string? Url,
    int TotalSubIssues,
    int CompletedSubIssues);

/// <summary>Lead Issue banner details displayed at the top of Stage 2.</summary>
public sealed record GitHubLeadIssueSummary(
    int Number,
    string Title,
    string State,
    string? Url,
    string Excerpt,
    IReadOnlyList<GitHubIssueLabel> Labels,
    int TotalSubIssues,
    int CompletedSubIssues,
    GitHubAcceptanceCriteriaSummary AcceptanceCriteria);

/// <summary>A single sub-issue ticket rendered in Stage 2's 4-column Kanban board.</summary>
public sealed record GitHubKanbanTicket(
    int Number,
    string Title,
    string State,
    string Column,
    string? Url,
    string Excerpt,
    IReadOnlyList<GitHubIssueLabel> Labels,
    IReadOnlyList<string> Assignees,
    IReadOnlyList<GitHubBlockerRef> OpenBlockers,
    IReadOnlyList<GitHubBlockerRef> AllBlockers,
    GitHubAcceptanceCriteriaSummary AcceptanceCriteria);

/// <summary>Four canonical Stage 2 Kanban columns computed from sub-issue state and open blockers.</summary>
public sealed record GitHubKanbanColumns(
    IReadOnlyList<GitHubKanbanTicket> Ready,
    IReadOnlyList<GitHubKanbanTicket> Blocked,
    IReadOnlyList<GitHubKanbanTicket> InProgress,
    IReadOnlyList<GitHubKanbanTicket> Done);

/// <summary>Response contract for <c>GET /api/github/board</c>.</summary>
public sealed record GitHubBoardResponse(
    string Repository,
    string? RepositoryUrl,
    GitHubLeadIssueSummary? LeadIssue,
    IReadOnlyList<GitHubLeadCandidate> LeadCandidates,
    GitHubKanbanColumns Columns);

/// <summary>Structured failure classification when invoking <c>gh</c> against a Target Repo.</summary>
public enum GitHubCliErrorKind
{
    GhNotInstalled,
    NotAuthenticated,
    NotGitHubRepository,
    IssueNotFound,
    CommandFailed,
}

/// <summary>Expected failure payload returned by <see cref="IGitHubIssuesClient"/>.</summary>
public sealed record GitHubCliError(GitHubCliErrorKind Kind, string Title, string Detail);

/// <summary>Result union for fetching Stage 2's GitHub Kanban board.</summary>
public sealed record GitHubBoardResult(GitHubBoardResponse? Board, GitHubCliError? Error)
{
    public bool IsSuccess => Board is not null && Error is null;

    public static GitHubBoardResult Success(GitHubBoardResponse board) => new(board, null);
    public static GitHubBoardResult Failure(GitHubCliError error) => new(null, error);
}

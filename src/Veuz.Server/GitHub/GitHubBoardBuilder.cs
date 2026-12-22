namespace Veuz.Server.GitHub;

internal sealed record ParsedLeadIssue(
    int Number,
    string Title,
    GitHubIssueState State,
    string? Url,
    string Body,
    IReadOnlyList<string> Labels,
    int TotalCount);

internal sealed record ParsedBlocker(
    int Number,
    string Title,
    GitHubIssueState State,
    string? Url);

internal sealed record ParsedSubIssue(
    int Number,
    string Title,
    GitHubIssueState State,
    string? Url,
    string Body,
    IReadOnlyList<string> Labels,
    IReadOnlyList<string> Assignees,
    IReadOnlyList<ParsedBlocker> Blockers);

/// <summary>
/// Pure domain projection that computes Stage 2's Lead Issue banner summary and 4-column Kanban
/// categorization (<c>Ready (Frontier)</c>, <c>Blocked</c>, <c>In Progress</c>, <c>Done</c>)
/// from parsed GitHub issues and native blocking dependencies.
/// </summary>
internal static class GitHubBoardBuilder
{
    private static readonly HashSet<string> InProgressLabelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "in-progress",
        "in progress",
        "status:in-progress",
        "wip",
    };

    public static GitHubBoardResponse Build(
        string repoName,
        ParsedLeadIssue leadIssue,
        IReadOnlyList<GitHubLeadCandidate> leadCandidates,
        IReadOnlyList<ParsedSubIssue> parsedSubIssues)
    {
        var ready = new List<GitHubKanbanTicket>();
        var blocked = new List<GitHubKanbanTicket>();
        var inProgress = new List<GitHubKanbanTicket>();
        var done = new List<GitHubKanbanTicket>();

        // Issue numbers are repository-local. Match GitHub URLs before projecting graph edges.
        var subIssueUrls = parsedSubIssues.Select(sub => sub.Url).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var aggregatedCriteriaTotal = 0;
        var aggregatedCriteriaCompleted = 0;

        foreach (var sub in parsedSubIssues)
        {
            // Closed (Done) tickets are never blocked, even if a referenced blocker issue remained open.
            IReadOnlyList<GitHubBlockerRef> openBlockers = sub.State == GitHubIssueState.Closed
                ? []
                : sub.Blockers
                    .Where(b => b.State == GitHubIssueState.Open)
                    .OrderBy(b => b.Number)
                    .Select(b => new GitHubBlockerRef(b.Number, b.Title, b.State.ToWireName(), b.Url))
                    .ToArray();

            var items = GitHubMarkdownSummary.ExtractCriteria(sub.Body);
            var criteria = Summarize(items);
            aggregatedCriteriaTotal += criteria.Total;
            aggregatedCriteriaCompleted += criteria.Completed;

            var column = ClassifyColumn(sub.State, openBlockers, sub.Labels);
            var ticket = new GitHubKanbanTicket(
                Number: sub.Number,
                Title: sub.Title,
                State: sub.State.ToWireName(),
                Column: column.ToWireName(),
                Url: sub.Url,
                Excerpt: GitHubMarkdownSummary.ExtractExcerpt(sub.Body),
                Labels: sub.Labels,
                Assignees: sub.Assignees,
                OpenBlockers: openBlockers,
                DependencyNumbers: sub.Blockers
                    .Where(b => b.Url is null || subIssueUrls.Contains(b.Url))
                    .Select(b => b.Number)
                    .Distinct()
                    .ToArray(),
                PublicSeam: GitHubMarkdownSummary.ExtractPublicSeam(sub.Body),
                Criteria: items,
                AcceptanceCriteria: criteria);

            switch (column)
            {
                case GitHubKanbanColumn.Done:
                    done.Add(ticket);
                    break;
                case GitHubKanbanColumn.Blocked:
                    blocked.Add(ticket);
                    break;
                case GitHubKanbanColumn.InProgress:
                    inProgress.Add(ticket);
                    break;
                case GitHubKanbanColumn.Ready:
                    ready.Add(ticket);
                    break;
            }
        }

        var leadOwnCriteria = Summarize(GitHubMarkdownSummary.ExtractCriteria(leadIssue.Body));
        var effectiveLeadCriteria = leadOwnCriteria.Total > 0
            ? leadOwnCriteria
            : new GitHubAcceptanceCriteriaSummary(aggregatedCriteriaTotal, aggregatedCriteriaCompleted);

        var totalSubIssues = Math.Max(leadIssue.TotalCount, parsedSubIssues.Count);
        var leadSummary = new GitHubLeadIssueSummary(
            Number: leadIssue.Number,
            Title: leadIssue.Title,
            State: leadIssue.State.ToWireName(),
            Url: leadIssue.Url,
            Excerpt: GitHubMarkdownSummary.ExtractExcerpt(leadIssue.Body, maxLength: 280),
            Labels: leadIssue.Labels,
            TotalSubIssues: totalSubIssues,
            CompletedSubIssues: done.Count,
            AcceptanceCriteria: effectiveLeadCriteria);

        return new GitHubBoardResponse(
            Repository: repoName,
            LeadIssue: leadSummary,
            LeadCandidates: EnsureLeadInCandidates(leadCandidates, leadSummary),
            Columns: new GitHubKanbanColumns(ready, blocked, inProgress, done))
        {
            Issues = [(leadIssue.Number, leadIssue.Body), .. parsedSubIssues.Select(s => (s.Number, s.Body))],
        };
    }

    private static GitHubAcceptanceCriteriaSummary Summarize(IReadOnlyList<TicketCriterion> items) =>
        new(items.Count, items.Count(item => item.Completed));

    private static GitHubKanbanColumn ClassifyColumn(
        GitHubIssueState state,
        IReadOnlyList<GitHubBlockerRef> openBlockers,
        IReadOnlyList<string> labels)
    {
        if (state == GitHubIssueState.Closed)
        {
            return GitHubKanbanColumn.Done;
        }

        if (openBlockers.Count > 0)
        {
            return GitHubKanbanColumn.Blocked;
        }

        // Open, unblocked sub-issues stay in Ready (Frontier) even when pre-assigned (matching
        // mockup 02), moving to In Progress when explicitly marked in-progress/wip.
        if (labels.Any(label => InProgressLabelNames.Contains(label.Trim())))
        {
            return GitHubKanbanColumn.InProgress;
        }

        return GitHubKanbanColumn.Ready;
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
}

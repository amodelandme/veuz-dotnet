import { useId } from 'react';
import { isSafeExternalUrl, type GitHubLeadIssueSummary } from './ticketsApi';

interface LeadIssueBannerProps {
  leadIssue: GitHubLeadIssueSummary;
}

/**
 * Displays the active Lead Issue epic/spec summary, completion progress bar, and acceptance
 * criteria counts at the top of Stage 2.
 */
export function LeadIssueBanner({ leadIssue }: LeadIssueBannerProps) {
  const headingId = useId();
  const maxSubIssues = Math.max(leadIssue.totalSubIssues, 1);
  const progressValue = Math.min(leadIssue.completedSubIssues, maxSubIssues);

  return (
    <section className="panel lead-banner" aria-labelledby={headingId}>
      <div className="lead-banner__top">
        <h2 id={headingId} className="lead-banner__title">
          {isSafeExternalUrl(leadIssue.url) ? (
            <a
              className="lead-banner__link"
              href={leadIssue.url}
              target="_blank"
              rel="noopener noreferrer"
            >
              Lead Issue #{leadIssue.number}: {leadIssue.title}
            </a>
          ) : (
            <>
              Lead Issue #{leadIssue.number}: {leadIssue.title}
            </>
          )}
        </h2>
        <div className="lead-banner__badges">
          <span className="badge badge--accent">EPIC</span>
          {leadIssue.labels.slice(0, 3).map((label) => (
            <span key={label.name} className="badge">
              {label.name}
            </span>
          ))}
          <span className="badge lead-banner__sync-badge">
            <span className="lead-banner__sync-dot" aria-hidden="true" />
            GitHub Sync
          </span>
        </div>
      </div>

      <div className="lead-banner__metrics">
        <span className="lead-banner__subcount">
          {leadIssue.completedSubIssues} / {leadIssue.totalSubIssues} sub-tickets done
        </span>
        <span className="lead-banner__criteria">
          {leadIssue.acceptanceCriteria.total} Acceptance Criteria ·{' '}
          {leadIssue.acceptanceCriteria.completed} Verified
        </span>
      </div>

      <progress
        className="lead-banner__progress"
        value={progressValue}
        max={maxSubIssues}
        aria-label="Sub-tickets completion progress"
      />

      {leadIssue.excerpt ? <p className="lead-banner__excerpt">{leadIssue.excerpt}</p> : null}
    </section>
  );
}

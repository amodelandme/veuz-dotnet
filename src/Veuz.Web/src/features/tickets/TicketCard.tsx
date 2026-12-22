import type { GitHubKanbanTicket } from './ticketsApi';

interface TicketCardProps {
  ticket: GitHubKanbanTicket;
  isSelected: boolean;
  onSelect: (ticket: GitHubKanbanTicket) => void;
}

function formatCriteriaLabel(total: number, completed: number): string {
  if (completed > 0) {
    return `${completed}/${total} criteria`;
  }
  return `${total} ${total === 1 ? 'criterion' : 'criteria'}`;
}

/**
 * Interactive Kanban ticket card. Clicking attaches the ticket as a context chip in the
 * universal bottom prompt bar without nesting interactive elements.
 */
export function TicketCard({ ticket, isSelected, onSelect }: TicketCardProps) {
  const showBlockers = ticket.column === 'blocked' && ticket.openBlockers.length > 0;
  const hasCriteria = ticket.acceptanceCriteria.total > 0;
  const hasAssignees = ticket.assignees.length > 0;
  const hasFooter = hasCriteria || hasAssignees;

  return (
    <article className={`ticket-card${isSelected ? ' ticket-card--selected' : ''}`}>
      <button
        type="button"
        className="ticket-card__button"
        aria-pressed={isSelected}
        onClick={() => onSelect(ticket)}
      >
        <div className="ticket-card__header">
          <span className="ticket-card__number">#{ticket.number}</span>
          <span className="ticket-card__title">{ticket.title}</span>
        </div>

        {showBlockers ? (
          <div className="ticket-card__blockers">
            <span className="ticket-card__blocker-badge">
              Blocked by {ticket.openBlockers.map((b) => `#${b.number}`).join(', ')}
            </span>
          </div>
        ) : null}

        {ticket.labels.length > 0 ? (
          <div className="ticket-card__labels">
            {ticket.labels.slice(0, 3).map((label) => (
              <span key={label} className="ticket-card__label">
                {label}
              </span>
            ))}
          </div>
        ) : null}

        {ticket.excerpt ? <p className="ticket-card__excerpt">{ticket.excerpt}</p> : null}

        {hasFooter ? (
          <div className="ticket-card__footer">
            {hasCriteria ? (
              <span className="ticket-card__meta">
                {formatCriteriaLabel(
                  ticket.acceptanceCriteria.total,
                  ticket.acceptanceCriteria.completed,
                )}
              </span>
            ) : null}
            {hasAssignees ? (
              <span className="ticket-card__meta">
                Assignee: {ticket.assignees.join(', ')}
              </span>
            ) : null}
          </div>
        ) : null}
      </button>
    </article>
  );
}

import { useId } from 'react';
import { TicketCard } from './TicketCard';
import { KANBAN_COLUMNS, type GitHubKanbanColumns, type GitHubKanbanTicket } from './ticketsApi';

interface KanbanBoardProps {
  columns: GitHubKanbanColumns;
  selectedTicketId: string | null;
  onSelectTicket: (ticket: GitHubKanbanTicket) => void;
}

/** Renders Stage 2's 4-column Kanban board (Ready (Frontier), Blocked, In Progress, Done). */
export function KanbanBoard({ columns, selectedTicketId, onSelectTicket }: KanbanBoardProps) {
  const baseId = useId();

  return (
    <div className="kanban-board">
      {KANBAN_COLUMNS.map((config) => {
        const tickets = columns[config.key];
        const headingId = `${baseId}-${config.key}`;

        return (
          <section
            key={config.key}
            className={`panel kanban-column kanban-column--${config.id}`}
            aria-labelledby={headingId}
          >
            <header className="kanban-column__header">
              <h3 id={headingId} className="kanban-column__title">
                {config.title}
              </h3>
              <span className="kanban-column__count">{tickets.length}</span>
            </header>

            <div className="kanban-column__body">
              {tickets.length === 0 ? (
                <p className="kanban-column__empty">{config.emptyMessage}</p>
              ) : (
                tickets.map((ticket) => (
                  <TicketCard
                    key={ticket.number}
                    ticket={ticket}
                    isSelected={selectedTicketId === String(ticket.number)}
                    onSelect={onSelectTicket}
                  />
                ))
              )}
            </div>
          </section>
        );
      })}
    </div>
  );
}

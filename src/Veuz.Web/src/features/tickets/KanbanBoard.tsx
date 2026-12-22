import { useId } from 'react';
import { TicketCard } from './TicketCard';
import type { GitHubKanbanColumns, GitHubKanbanTicket } from './ticketsApi';

interface KanbanBoardProps {
  columns: GitHubKanbanColumns;
  selectedTicketId: string | null;
  onSelectTicket: (ticket: GitHubKanbanTicket) => void;
}

interface ColumnConfig {
  key: keyof GitHubKanbanColumns;
  title: string;
  modifier: string;
  emptyMessage: string;
}

const COLUMN_CONFIGS: readonly ColumnConfig[] = [
  {
    key: 'ready',
    title: 'Ready (Frontier)',
    modifier: 'ready',
    emptyMessage: 'No unblocked tickets ready on the frontier.',
  },
  {
    key: 'blocked',
    title: 'Blocked',
    modifier: 'blocked',
    emptyMessage: 'No blocked tickets.',
  },
  {
    key: 'inProgress',
    title: 'In Progress',
    modifier: 'in-progress',
    emptyMessage: 'No active tickets.',
  },
  {
    key: 'done',
    title: 'Done',
    modifier: 'done',
    emptyMessage: '0 tickets completed.',
  },
];

/** Renders Stage 2's 4-column Kanban board (Ready (Frontier), Blocked, In Progress, Done). */
export function KanbanBoard({ columns, selectedTicketId, onSelectTicket }: KanbanBoardProps) {
  const baseId = useId();

  return (
    <div className="kanban-board">
      {COLUMN_CONFIGS.map((config) => {
        const tickets = columns[config.key];
        const headingId = `${baseId}-${config.key}`;

        return (
          <section
            key={config.key}
            className={`panel kanban-column kanban-column--${config.modifier}`}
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

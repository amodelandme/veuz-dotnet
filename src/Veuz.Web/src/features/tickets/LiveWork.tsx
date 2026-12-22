import { useState } from 'react';
import type { AgentContextReference } from '../session';
import { TicketGraph } from './TicketGraph';
import {
  COLUMN_TITLE_BY_ID,
  KANBAN_COLUMNS,
  ticketToContextReference,
  type GitHubBoardResponse,
  type GitHubKanbanTicket,
  type GitWorktree,
} from './ticketsApi';
import './liveWork.css';

interface LiveWorkProps {
  board: GitHubBoardResponse;
  selectedTicketId: string | null;
  onSelectContext: (context: AgentContextReference) => void;
}

const filters = [
  { id: 'all', title: 'All' },
  { id: 'tracer', title: 'Tracer Bullet' },
  ...KANBAN_COLUMNS,
];

export function LiveWork({ board, selectedTicketId, onSelectContext }: LiveWorkProps) {
  const [search, setSearch] = useState('');
  const [filter, setFilter] = useState('all');
  const [inspectedId, setInspectedId] = useState(selectedTicketId);
  const tickets = KANBAN_COLUMNS.flatMap(({ key }) => board.columns[key]);
  const inspected = tickets.find(ticket => String(ticket.number) === inspectedId);
  const query = search.trim().toLowerCase();
  const visible = tickets.filter(ticket => {
    const matches = filter === 'all' || filter === ticket.column ||
      (filter === 'tracer' && ticket.labels.some(label => /^tracer[- ]bullet$/i.test(label)));
    return matches && `#${ticket.number} ${ticket.title} ${ticket.publicSeam}`.toLowerCase().includes(query);
  });

  function select(ticket: GitHubKanbanTicket) {
    setInspectedId(String(ticket.number));
    const context = ticketToContextReference(ticket, board.repository);
    const checklist = ticket.criteria.map(item => `- [${item.completed ? 'x' : ' '}] ${item.text}`);
    onSelectContext({
      ...context,
      summary: [
        `Public Seam / Boundary: ${ticket.publicSeam || 'Unspecified'}`,
        'Acceptance Criteria:',
        ...checklist,
        context.summary,
      ].join('\n'),
    });
  }

  return (
    <div className="live-work">
      <section aria-label="Tracer-Bullet Ticket Graph" className="panel live-graph">
        <div className="live-tools">
          <h2>Tracer-Bullet Ticket Graph</h2>
          <input
            type="search"
            aria-label="Search tickets"
            placeholder="Search tickets"
            value={search}
            onChange={event => setSearch(event.target.value)}
          />
          <div role="group" aria-label="Filter tickets">
            {filters.map(({ id, title }) => (
              <button
                key={id}
                type="button"
                className="button button--compact"
                aria-pressed={filter === id}
                onClick={() => setFilter(id)}
              >{title}</button>
            ))}
          </div>
        </div>
        <TicketGraph tickets={visible} selected={inspected?.number} onSelect={select} />
      </section>
      <aside className="panel live-inspector" aria-label="Ticket Inspector">
        <h2>Ticket Inspector</h2>
        {inspected ? (
          <TicketInspector ticket={inspected} worktrees={board.worktrees ?? []} onAsk={() => select(inspected)} />
        ) : <p>Select a ticket to inspect its details.</p>}
      </aside>
    </div>
  );
}

function TicketInspector({ ticket, worktrees, onAsk }: {
  ticket: GitHubKanbanTicket;
  worktrees: GitWorktree[];
  onAsk: () => void;
}) {
  const matches = worktrees.filter(tree => tree.issueNumber === ticket.number);
  const active = worktrees.find(tree => tree.active);
  return (
    <>
      <h3>#{ticket.number} {ticket.title}</h3>
      <span className={`live-status live-status--${ticket.column}`}>{COLUMN_TITLE_BY_ID.get(ticket.column)}</span>
      {ticket.openBlockers.length > 0 && (
        <p>Blocked by {ticket.openBlockers.map(b => `#${b.number}`).join(', ')}</p>
      )}
      <section>
        <h3>Public Seam / Boundary</h3>
        <p>{ticket.publicSeam || 'No boundary specified.'}</p>
      </section>
      <section>
        <h3>Acceptance Criteria</h3>
        {ticket.criteria.length === 0 && <p>No criteria listed.</p>}
        {ticket.criteria.map((item, index) => (
          <label key={index}><input type="checkbox" checked={item.completed} disabled />{item.text}</label>
        ))}
      </section>
      <section>
        <h3>Branch / Worktree</h3>
        {!matches.length && <p>No branch matched #{ticket.number}.</p>}
        {worktrees.filter(tree => tree === active || matches.includes(tree)).map(tree => (
          <p key={tree.path}>
            {tree.active && <span>Active checkout · </span>}
            <code>{tree.branch ?? 'Detached HEAD'}</code><br />
            <code>{tree.path}</code>
          </p>
        ))}
      </section>
      <button type="button" className="button button--primary" onClick={onAsk}>Ask Agent</button>
    </>
  );
}

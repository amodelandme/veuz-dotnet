import { useMemo } from 'react';
import { COLUMN_TITLE_BY_ID, type GitHubKanbanTicket } from './ticketsApi';

const width = 184;
const height = 128;
const stride = width + 64;
const pitch = height + 28;

interface Position {
  ticket: GitHubKanbanTicket;
  left: number;
  top: number;
}

// Each frontier sits one column to the right of its last visible dependency.
function layout(tickets: GitHubKanbanTicket[]) {
  const remaining = new Map(tickets.map(ticket => [ticket.number, ticket]));
  const dependents = new Map<number, GitHubKanbanTicket[]>();
  const counts = new Map<number, number>();
  for (const ticket of tickets) {
    const dependencies = ticket.dependencyNumbers.filter(id => remaining.has(id));
    counts.set(ticket.number, dependencies.length);
    for (const id of dependencies) {
      const targets = dependents.get(id) ?? [];
      targets.push(ticket);
      dependents.set(id, targets);
    }
  }

  const columns: GitHubKanbanTicket[][] = [];
  let frontier = tickets.filter(ticket => counts.get(ticket.number) === 0);
  while (frontier.length) {
    columns.push(frontier);
    const next: GitHubKanbanTicket[] = [];
    for (const ticket of frontier) {
      remaining.delete(ticket.number);
      for (const target of dependents.get(ticket.number) ?? []) {
        const count = counts.get(target.number)! - 1;
        counts.set(target.number, count);
        if (!count) next.push(target);
      }
    }
    frontier = next;
  }
  // Keep cyclic data inspectable without looping indefinitely.
  if (remaining.size) columns.push(Array.from(remaining.values()));

  const rows = Math.max(0, ...columns.map(column => column.length));
  const nodes = new Map<number, Position>();
  columns.forEach((column, x) => {
    column.forEach((ticket, y) => nodes.set(ticket.number, {
      ticket,
      left: x * stride,
      top: 24 + ((rows - column.length) / 2 + y) * pitch,
    }));
  });
  const positions = Array.from(nodes.values());
  let lanes = 0;
  const edges = positions.flatMap(to => to.ticket.dependencyNumbers.flatMap(id => {
    const from = nodes.get(id);
    if (!from) return [];
    const lane = to.left - from.left > stride ? ++lanes : 0;
    return [{ from, to, lane }];
  }));
  const padding = lanes * 8;
  for (const node of positions) node.top += padding;
  return { positions, edges, canvasWidth: columns.length * stride - 64, canvasHeight: rows * pitch + 24 + padding };
}

function connector(from: Position, to: Position, lane: number) {
  const x = from.left + width;
  const y = from.top + height / 2;
  const end = to.left;
  const target = to.top + height / 2;
  // Route long dependencies above intervening cards.
  if (lane) {
    const offset = 10 + (lane % 6) * 4;
    return `M${x} ${y} h${offset} V${lane * 8} H${end - offset} V${target} H${end}`;
  }
  return `M${x} ${y} C${x + 36} ${y} ${end - 36} ${target} ${end} ${target}`;
}

interface GraphProps {
  tickets: GitHubKanbanTicket[];
  selected: number | undefined;
  onSelect: (ticket: GitHubKanbanTicket) => void;
}

export function TicketGraph({ tickets, selected, onSelect }: GraphProps) {
  const { positions, edges, canvasWidth, canvasHeight } = useMemo(() => layout(tickets), [tickets]);
  if (!tickets.length) return <p className="live-empty">No tickets match these filters.</p>;
  return (
    <div className="ticket-scroll">
      <div style={{ position: 'relative', width: canvasWidth, height: canvasHeight }}>
        <svg width={canvasWidth} height={canvasHeight} aria-label="Blocking dependencies">
          <defs>
            <marker id="arrow" markerWidth="7" markerHeight="8" refX="7" refY="4" orient="auto">
              <path d="M0 0 L7 4 L0 8" fill="var(--color-text-muted)" />
            </marker>
          </defs>
          {edges.map(({ from, to, lane }) => (
            <path
              key={`${from.ticket.number}-${to.ticket.number}`}
              role="img"
              aria-label={`#${from.ticket.number} blocks #${to.ticket.number}`}
              d={connector(from, to, lane)}
              stroke={selected === from.ticket.number || selected === to.ticket.number
                ? 'var(--color-accent)' : 'var(--color-text-faint)'}
              fill="none"
              markerEnd="url(#arrow)"
            />
          ))}
        </svg>
        {positions.map(({ ticket, top, left }) => (
          <button
            type="button"
            key={ticket.number}
            className="panel live-node"
            style={{ top, left, width, height }}
            aria-pressed={selected === ticket.number}
            onClick={() => onSelect(ticket)}
          >
            <span>Ticket #{ticket.number}</span>
            <strong>{ticket.title}</strong>
            <TicketStatus ticket={ticket} />
            <small>{ticket.excerpt}</small>
          </button>
        ))}
      </div>
    </div>
  );
}

export function TicketStatus({ ticket }: { ticket: GitHubKanbanTicket }) {
  return (
    <span className={`live-status live-status--${ticket.column}`}>
      {COLUMN_TITLE_BY_ID.get(ticket.column)}
    </span>
  );
}

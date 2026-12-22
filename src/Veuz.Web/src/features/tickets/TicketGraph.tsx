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
  const columns: GitHubKanbanTicket[][] = [];
  while (remaining.size) {
    const frontier = Array.from(remaining.values()).filter(
      ticket => !ticket.dependencyNumbers.some(number => remaining.has(number)),
    );
    if (!frontier.length) {
      // Keep malformed cyclic data inspectable without looping indefinitely.
      columns.push(Array.from(remaining.values()));
      break;
    }
    columns.push(frontier);
    for (const ticket of frontier) remaining.delete(ticket.number);
  }

  const rows = Math.max(...columns.map(column => column.length));
  const nodes = new Map<number, Position>();
  columns.forEach((column, x) => {
    column.forEach((ticket, y) => nodes.set(ticket.number, {
      ticket,
      left: x * stride,
      top: 24 + ((rows - column.length) / 2 + y) * pitch,
    }));
  });
  return { nodes, canvasWidth: columns.length * stride - 64, canvasHeight: rows * pitch + 24 };
}

function connector(from: Position, to: Position) {
  const x = from.left + width;
  const y = from.top + height / 2;
  const end = to.left;
  const target = to.top + height / 2;
  // Route long dependencies above intervening cards.
  if (end - x > 64) {
    return `M${x} ${y} h20 V10 H${end - 20} V${target} H${end}`;
  }
  return `M${x} ${y} C${x + 36} ${y} ${end - 36} ${target} ${end} ${target}`;
}

interface GraphProps {
  tickets: GitHubKanbanTicket[];
  selected: number | undefined;
  onSelect: (ticket: GitHubKanbanTicket) => void;
}

export function TicketGraph({ tickets, selected, onSelect }: GraphProps) {
  if (!tickets.length) return <p className="live-empty">No tickets match these filters.</p>;
  const { nodes, canvasWidth, canvasHeight } = layout(tickets);
  const positions = Array.from(nodes.values());
  return (
    <div className="ticket-scroll">
      <div style={{ position: 'relative', width: canvasWidth, height: canvasHeight }}>
        <svg width={canvasWidth} height={canvasHeight} aria-label="Blocking dependencies">
          <defs>
            <marker id="arrow" markerWidth="7" markerHeight="8" refX="7" refY="4" orient="auto">
              <path d="M0 0 L7 4 L0 8" fill="var(--color-text-muted)" />
            </marker>
          </defs>
          {positions.map(to => to.ticket.dependencyNumbers.map(number => {
            const from = nodes.get(number);
            return from && (
              <path
                key={number}
                role="img"
                aria-label={`#${number} blocks #${to.ticket.number}`}
                d={connector(from, to)}
                stroke={selected === number || selected === to.ticket.number
                  ? 'var(--color-accent)' : 'var(--color-text-faint)'}
                fill="none"
                markerEnd="url(#arrow)"
              />
            );
          }))}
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
            <span className={`live-status live-status--${ticket.column}`}>
              {COLUMN_TITLE_BY_ID.get(ticket.column)}
            </span>
            <small>{ticket.excerpt}</small>
          </button>
        ))}
      </div>
    </div>
  );
}

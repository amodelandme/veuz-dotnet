import type { AgentContextKind, AgentContextReference } from './sessionApi';

const KIND_LABELS: Record<AgentContextKind, string> = {
  ticket: 'Ticket',
  diagnostic: 'Diagnostic',
  'boundary-violation': 'Boundary',
  'call-graph-symbol': 'Symbol',
  'review-finding': 'Finding',
};

interface ContextChipProps {
  context: AgentContextReference;
  onRemove?: () => void;
  compact?: boolean;
}

/** Displays a typed Stage 2–5 artifact chip with an optional remove action. */
export function ContextChip({ context, onRemove, compact = false }: ContextChipProps) {
  const kindLabel = KIND_LABELS[context.kind] ?? context.kind;

  return (
    <span className={`context-chip${compact ? ' context-chip--compact' : ''}`} title={context.summary || context.label}>
      <span className="context-chip__kind">{kindLabel}</span>
      <span className="context-chip__label">{context.label}</span>
      {context.sourceLocation ? (
        <code className="context-chip__location">{context.sourceLocation}</code>
      ) : null}
      {onRemove ? (
        <button
          type="button"
          className="context-chip__remove"
          aria-label={`Remove context ${context.label}`}
          onClick={onRemove}
        >
          ×
        </button>
      ) : null}
    </span>
  );
}

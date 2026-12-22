import { useEffect, useState } from 'react';
import { SafeMarkdown } from '../docs/SafeMarkdown';
import type { AgentContextReference } from '../session';
import { fetchTriage, TRIAGE_LABELS, updateTriage, type TriageLabel, type TriagePage } from './ticketsApi';

interface TriageProps {
  selectedTicketId: string | null;
  onSelectContext: (context: AgentContextReference | null) => void;
}

export function TriageView({ selectedTicketId, onSelectContext }: TriageProps) {
  const [filter, setFilter] = useState('needs-triage');
  const [cursors, setCursors] = useState<string[]>([]);
  const [page, setPage] = useState<TriagePage | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [expanded, setExpanded] = useState<number | null>(null);

  const [label, setLabel] = useState<TriageLabel>();
  const [saving, setSaving] = useState(false);

  async function applyLabel(repository: string, number: number) {
    if (!label) return;
    setSaving(true);
    setError(null);
    try {
      await updateTriage(repository, number, label);
      setCursors([]);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'Failed to update triage label.');
    } finally {
      setSaving(false);
    }
  }

  useEffect(() => {
    const controller = new AbortController();
    setPage(null);
    setError(null);
    setExpanded(null);
    fetchTriage(filter, cursors.at(-1) ?? '', controller.signal)
      .then(data => {
        if (!controller.signal.aborted) setPage(data);
      })
      .catch((err: unknown) => {
        if (!controller.signal.aborted) setError(err instanceof Error ? err.message : 'Failed to load issues.');
      });
    return () => controller.abort();
  }, [filter, cursors]);

  const next = page?.nextCursor;
  return (
    <>
      <div className="stage2-toolbar">
        <div className="stage2-toolbar__meta">
          {page && <span className="badge">GitHub: {page.repository}</span>}
          <label className="stage2-lead-picker">
            Filter by label
            <select className="stage2-lead-picker__select" disabled={saving} value={filter} onChange={event => {
              setFilter(event.target.value);
              setCursors([]);
            }}>
              <option value="">All open issues</option>
              {TRIAGE_LABELS.map(label => <option key={label}>{label}</option>)}
            </select>
          </label>
        </div>
        <button className="button button--compact" disabled={saving} onClick={() => setCursors([])}>Refresh</button>
      </div>
      {error && <p role="alert" className="stage2-status__error">{error}</p>}
      {!page && !error && <p role="status">Loading open issues…</p>}
      {page?.issues.length === 0 && <p role="status">No open issues match this filter.</p>}
      {page?.issues.map(issue => {
        const id = String(issue.number);
        const open = expanded === issue.number;
        const attached = selectedTicketId === id;
        return (
          <article className="panel triage-issue" key={id}>
            <button className="triage-title" disabled={saving} aria-expanded={open} aria-pressed={attached}
              onClick={() => {
                setLabel(undefined);
                setExpanded(open ? null : issue.number);
                onSelectContext(open && attached ? null : {
                  kind: 'ticket', id, label: `#${id}: ${issue.title}`,
                  summary: issue.body.slice(0, 4000), sourceLocation: `${page.repository}#${id}`,
                });
              }}>
              <span>#{id} {issue.title}</span>
              {issue.labels.map(label => <span className="badge" key={label}>{label}</span>)}
            </button>
            {open && (
              <div className="triage-detail">
                <div className="stage2-toolbar__actions">
                  <label className="stage2-lead-picker">
                    Triage label
                    <select className="stage2-lead-picker__select" disabled={saving}
                      value={label ?? ''} onChange={event =>
                        setLabel(TRIAGE_LABELS.find(name => name === event.target.value))
                      }>
                      <option value="" disabled>Choose a label</option>
                      {TRIAGE_LABELS.map(name => <option key={name}>{name}</option>)}
                    </select>
                  </label>
                  <button className="button button--compact" disabled={!label || saving}
                    onClick={() => applyLabel(page.repository, issue.number)}>
                    {saving ? 'Applying…' : 'Apply label'}
                  </button>
                </div>
                <SafeMarkdown content={issue.body || 'No description provided.'} />
              </div>
            )}
          </article>
        );
      })}
      <div className="stage2-toolbar__actions">
        {cursors.length > 0 && <button className="button button--compact"
          disabled={saving} onClick={() => setCursors(cursors.slice(0, -1))}>Previous</button>}
        {next && <button className="button button--compact"
          disabled={saving} onClick={() => setCursors([...cursors, next])}>Next</button>}
      </div>
    </>
  );
}

import { LiveWork } from './LiveWork';
import { useCallback, useEffect, useId, useState } from 'react';
import type { AgentContextReference } from '../session';
import { TriageView } from './TriageView';
import { KanbanBoard } from './KanbanBoard';
import { LeadIssueBanner } from './LeadIssueBanner';
import {
  fetchGitHubBoard,
  ticketToContextReference,
  type GitHubBoardResponse,
  type GitHubKanbanTicket,
} from './ticketsApi';

interface TicketsStageProps {
  initialLead?: number | null;
  onLeadChange?: (number: number) => void;
  repoKey: string;
  liveWork?: boolean;
  selectedContext: AgentContextReference | null;
  onSelectContext: (context: AgentContextReference | null) => void;
}

/**
 * Stages 2 and 3 share Lead Issue selection, sync and error handling
 * while switching between the Kanban board and Live Work.
 * Keyed by `repoKey` in StageView so switching Target Repos cleanly resets lead selection.
 */
export function TicketsStage({
  initialLead = null,
  onLeadChange,
  liveWork = false,
  repoKey,
  selectedContext,
  onSelectContext,
}: TicketsStageProps) {
  const [triageSelected, setTriage] = useState(false);
  const triage = !liveWork && triageSelected;
  const leadSelectId = useId();
  const [selectedLeadNumber, setSelectedLeadNumber] = useState<number | null>(initialLead);
  const [refreshCounter, setRefreshCounter] = useState(0);
  const [result, setResult] = useState<{
    board: GitHubBoardResponse;
    lead: number | null;
    liveWork: boolean;
  } | null>(null);
  const board = result?.lead === selectedLeadNumber && result.liveWork === liveWork
    ? result.board : null;
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (triage) return;
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    fetchGitHubBoard(selectedLeadNumber, controller.signal, liveWork)
      .then((data) => {
        if (!controller.signal.aborted) {
          setResult({ board: data, lead: selectedLeadNumber, liveWork });
          if (selectedLeadNumber === null && data.leadIssue) onLeadChange?.(data.leadIssue.number);
          setLoading(false);
        }
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted) {
          return;
        }
        setError(err instanceof Error ? err.message : 'Failed to load GitHub Issues board.');
        setLoading(false);
      });

    return () => {
      controller.abort();
    };
  }, [repoKey, selectedLeadNumber, refreshCounter, liveWork, triage, onLeadChange]);

  const selectedTicketId = selectedContext?.kind === 'ticket' ? selectedContext.id : null;

  const handleSelectTicket = useCallback(
    (ticket: GitHubKanbanTicket) => {
      if (selectedTicketId === String(ticket.number)) {
        onSelectContext(null);
        return;
      }
      onSelectContext(ticketToContextReference(ticket, board?.repository));
    },
    [board?.repository, onSelectContext, selectedTicketId],
  );

  const activeLeadNumber = board?.leadIssue?.number ?? selectedLeadNumber;
  const leadCandidates = result?.board.leadCandidates ?? [];

  const views = !liveWork && (
    <div className="stage2-toolbar__actions" role="group" aria-label="Issue view">
      <button className="button button--compact" aria-pressed={!triage} onClick={() => setTriage(false)}>
        Kanban
      </button>
      <button className="button button--compact" aria-pressed={triage} onClick={() => setTriage(true)}>
        Triage
      </button>
    </div>
  );

  if (triage) {
    return (
      <div className="stage2-shell">
        {views}
        <TriageView selectedTicketId={selectedTicketId} onSelectContext={onSelectContext} />
      </div>
    );
  }

  return (
    <div className="stage2-shell">
      {views}
      <div className="stage2-toolbar">
        <div className="stage2-toolbar__meta">
          {board?.repository ? (
            <span className="badge">GitHub: {board.repository}</span>
          ) : null}
          {board?.leadIssue ? (
            <span className="badge">
              1 Lead · {board.leadIssue.totalSubIssues} Sub-tickets
            </span>
          ) : null}
        </div>

        <div className="stage2-toolbar__actions">
          {leadCandidates.length > 1 ? (
            <label className="stage2-lead-picker" htmlFor={leadSelectId}>
              <span className="stage2-lead-picker__label">Lead Issue</span>
              <select
                id={leadSelectId}
                className="stage2-lead-picker__select"
                value={activeLeadNumber ? String(activeLeadNumber) : ''}
                disabled={loading}
                onChange={(event) => {
                  const next = Number(event.target.value);
                  if (Number.isInteger(next) && next > 0) {
                    setSelectedLeadNumber(next);
                    onLeadChange?.(next);
                  }
                }}
              >
                {leadCandidates.map((candidate) => (
                  <option key={candidate.number} value={String(candidate.number)}>
                    #{candidate.number}: {candidate.title}
                  </option>
                ))}
              </select>
            </label>
          ) : null}

          <button
            type="button"
            className="button button--compact"
            disabled={loading}
            onClick={() => setRefreshCounter((prev) => prev + 1)}
          >
            {loading ? 'Syncing…' : 'Refresh'}
          </button>
        </div>
      </div>

      {error ? (
        <div className="panel stage2-status" role="alert">
          <p className="stage2-status__error">{error}</p>
          <button
            type="button"
            className="button button--compact"
            onClick={() => setRefreshCounter((prev) => prev + 1)}
          >
            Retry
          </button>
        </div>
      ) : loading && !board ? (
        <div className="panel stage2-status" role="status">
          Loading GitHub Issues board…
        </div>
      ) : board && !board.leadIssue ? (
        <div className="panel stage2-status">
          <p className="stage2-status__title">No Lead Issue with sub-issues found</p>
          <p className="stage2-status__hint">
            Create a parent GitHub issue with sub-issues in {board.repository} to populate the
            {liveWork ? 'Live Work graph' : 'Stage 2 Kanban board'}.
          </p>
        </div>
      ) : board?.leadIssue && liveWork ? (
        <LiveWork
          key={board.leadIssue.number}
          board={board}
          selectedTicketId={selectedTicketId}
          onSelectContext={onSelectContext}
        />
      ) : board && board.leadIssue ? (
        <>
          <LeadIssueBanner leadIssue={board.leadIssue} />
          <KanbanBoard
            columns={board.columns}
            selectedTicketId={selectedTicketId}
            onSelectTicket={handleSelectTicket}
          />
        </>
      ) : null}
    </div>
  );
}

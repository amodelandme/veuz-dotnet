import { SafeMarkdown } from '../docs';
import { ContextChip } from './ContextChip';
import type { TranscriptEntry } from './sessionApi';
import { TurnTraceAndArtifacts } from './TurnTraceAndArtifacts';
import type { PendingUserTurn, StreamingTurn } from './useSession';

interface TranscriptFeedProps {
  entries: TranscriptEntry[];
  pendingUserTurn: PendingUserTurn | null;
  streamingTurn: StreamingTurn | null;
  loading: boolean;
  hasSession: boolean;
  emptyMessage: string;
  loadingMessage: string;
  showQuestionNumbers?: boolean;
  busy?: boolean;
  onToggleTurnStatus?: (entryId: string, nextStatus: 'active' | 'settled') => void;
}

/**
 * Shared canonical Session transcript feed used by both Stage 1's grilling panel and the
 * Stages 2–5 Agent Drawer so turns, handoffs, context chips, and traces never drift.
 */
export function TranscriptFeed({
  entries,
  pendingUserTurn,
  streamingTurn,
  loading,
  hasSession,
  emptyMessage,
  loadingMessage,
  showQuestionNumbers = false,
  busy = false,
  onToggleTurnStatus,
}: TranscriptFeedProps) {
  if (loading && !hasSession) {
    return <div className="doc-viewer__empty">{loadingMessage}</div>;
  }

  if (hasSession && entries.length === 0 && !pendingUserTurn && !streamingTurn) {
    return <div className="doc-viewer__empty">{emptyMessage}</div>;
  }

  let questionIndex = 0;

  return (
    <>
      {entries.map((entry) => {
        if (entry.role === 'user') {
          questionIndex += 1;
        }
        const currentQuestionNumber = showQuestionNumbers && questionIndex > 0 ? questionIndex : null;
        const isAssistant = entry.role === 'assistant';
        const isSettled = isAssistant && entry.status === 'settled';
        const showStatusControls = Boolean(onToggleTurnStatus) && isAssistant && !entry.isError;

        return (
          <article
            key={entry.id}
            className={`transcript-turn transcript-turn--${entry.role}${
              isSettled ? ' transcript-turn--settled' : ''
            }`}
          >
            {entry.handoffFrom ? (
              <div className="transcript-turn__handoff" role="note">
                Context handed off from <code>{entry.handoffFrom.runner}</code>
                {entry.handoffFrom.model ? ` (${entry.handoffFrom.model})` : ''} to{' '}
                <code>{entry.runner}</code>
                {entry.model ? ` (${entry.model})` : ''}
              </div>
            ) : null}

            <div className="transcript-turn__meta">
              <div className="transcript-turn__meta-left">
                {currentQuestionNumber !== null ? (
                  <span className="badge">Q{currentQuestionNumber}</span>
                ) : null}
                <strong>{isAssistant ? 'Agent' : 'You'}</strong>
                <span className="badge">
                  {entry.runner}
                  {entry.model ? ` · ${entry.model}` : ''}
                </span>
                {entry.skillIds && entry.skillIds.length > 0 ? (
                  <span className="badge badge--accent">{entry.skillIds.join(', ')}</span>
                ) : null}
                {entry.queuedFeedbackSummary ? (
                  <span className="badge badge--warn">Batched: {entry.queuedFeedbackSummary}</span>
                ) : null}
                {entry.contextReference ? <ContextChip context={entry.contextReference} compact /> : null}
                {entry.isError ? <span className="badge badge--danger">Error</span> : null}
              </div>

              {showStatusControls && onToggleTurnStatus ? (
                <div className="transcript-turn__meta-right">
                  <span className={`badge ${isSettled ? 'badge--settled' : 'badge--accent'}`}>
                    {isSettled ? 'Settled' : 'Active'}
                  </span>
                  <button
                    type="button"
                    className="button button--compact"
                    disabled={busy}
                    onClick={() => onToggleTurnStatus(entry.id, isSettled ? 'active' : 'settled')}
                  >
                    {isSettled ? 'Reopen' : 'Mark Settled'}
                  </button>
                </div>
              ) : null}
            </div>

            <div className="transcript-turn__body">
              {isAssistant ? (
                <SafeMarkdown content={entry.text} />
              ) : (
                <p className="transcript-turn__user-text">{entry.text}</p>
              )}
            </div>

            <TurnTraceAndArtifacts
              thinking={entry.thinking ?? null}
              toolCalls={entry.toolCalls ?? null}
              changedFiles={entry.changedFiles ?? null}
            />
          </article>
        );
      })}

      {pendingUserTurn ? (
        <article className="transcript-turn transcript-turn--user">
          <div className="transcript-turn__meta">
            <div className="transcript-turn__meta-left">
              {showQuestionNumbers ? <span className="badge">Q{questionIndex + 1}</span> : null}
              <strong>You</strong>
              <span className="badge">
                {pendingUserTurn.runner}
                {pendingUserTurn.model ? ` · ${pendingUserTurn.model}` : ''}
              </span>
              {pendingUserTurn.queuedFeedbackSummary ? (
                <span className="badge badge--warn">Batched: {pendingUserTurn.queuedFeedbackSummary}</span>
              ) : null}
              {pendingUserTurn.contextReference ? (
                <ContextChip context={pendingUserTurn.contextReference} compact />
              ) : null}
            </div>
          </div>
          <div className="transcript-turn__body">
            <p className="transcript-turn__user-text">{pendingUserTurn.text}</p>
          </div>
        </article>
      ) : null}

      {streamingTurn ? (
        <article className="transcript-turn transcript-turn--assistant transcript-turn--streaming">
          <div className="transcript-turn__meta">
            <div className="transcript-turn__meta-left">
              {showQuestionNumbers ? (
                <span className="badge">Q{questionIndex + (pendingUserTurn ? 1 : 0)}</span>
              ) : null}
              <strong>Agent</strong>
              <span className="badge">
                {streamingTurn.runner}
                {streamingTurn.model ? ` · ${streamingTurn.model}` : ''}
              </span>
              {onToggleTurnStatus ? <span className="badge badge--accent">Active</span> : null}
              {streamingTurn.status ? (
                <span className="transcript-turn__status">{streamingTurn.status}</span>
              ) : null}
            </div>
          </div>

          <div className="transcript-turn__body">
            {streamingTurn.text ? (
              <SafeMarkdown content={streamingTurn.text} />
            ) : (
              <span className="transcript-turn__status">Working…</span>
            )}
          </div>

          <TurnTraceAndArtifacts
            thinking={streamingTurn.thinking || null}
            toolCalls={streamingTurn.toolCalls}
            changedFiles={streamingTurn.changedFiles}
          />
        </article>
      ) : null}
    </>
  );
}

import { useState, type FormEvent } from 'react';
import { OnboardingBanner } from './OnboardingBanner';
import type { SessionState } from './sessionApi';
import { TranscriptFeed } from './TranscriptFeed';
import type { PendingUserTurn, StreamingTurn } from './useSession';

interface SessionTranscriptPanelProps {
  session: SessionState | null;
  loading: boolean;
  error: string | null;
  pendingUserTurn: PendingUserTurn | null;
  streamingTurn: StreamingTurn | null;
  submitting: boolean;
  queuedCommentsCount: number;
  queuedEditsCount: number;
  onLiveSend: (prompt: string) => Promise<boolean>;
  onToggleTurnStatus: (entryId: string, nextStatus: 'active' | 'settled') => void;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

export function formatQueuedSummary(commentsCount: number, editsCount: number): string {
  const commentLabel = commentsCount === 1 ? '1 comment' : `${commentsCount} comments`;
  const editLabel = editsCount === 1 ? '1 edit' : `${editsCount} edits`;
  return `${commentLabel} · ${editLabel}`;
}

export function SessionTranscriptPanel({
  session,
  loading,
  error,
  pendingUserTurn,
  streamingTurn,
  submitting,
  queuedCommentsCount,
  queuedEditsCount,
  onLiveSend,
  onToggleTurnStatus,
  onStartOnboarding,
  onStopTurn,
}: SessionTranscriptPanelProps) {
  const [draft, setDraft] = useState('');
  const isStreaming = streamingTurn !== null;
  const busy = isStreaming || submitting;
  const hasQueuedFeedback = queuedCommentsCount > 0 || queuedEditsCount > 0;
  const canSend = Boolean(session) && !busy && (Boolean(draft.trim()) || hasQueuedFeedback);

  async function handleSubmit(event: FormEvent) {
    event.preventDefault();
    if (!canSend) {
      return;
    }
    const promptToSend = draft.trim();
    const dispatched = await onLiveSend(promptToSend);
    if (dispatched) {
      setDraft('');
    }
  }

  const contextFiles: string[] = [];
  if (session?.onboarding.hasAgentsMd) {
    contextFiles.push('AGENTS.md');
  }
  if (session?.onboarding.hasClaudeMd) {
    contextFiles.push('CLAUDE.md');
  }
  if (session?.onboarding.hasGlossaryMd) {
    contextFiles.push('GLOSSARY.md');
  }
  if (session?.onboarding.docsDirectory) {
    contextFiles.push(`${session.onboarding.docsDirectory}/`);
  }

  return (
    <section className="panel transcript-panel" aria-label="Grilling transcript">
      <div className="transcript-panel__header">
        <div className="transcript-panel__heading-group">
          <span className="transcript-panel__title">Grilling Transcript</span>
          <span className="badge">grill-with-docs</span>
        </div>
        {contextFiles.length > 0 ? (
          <div className="transcript-panel__chips" aria-label="Detected repo files">
            {contextFiles.map((file) => (
              <span key={file} className="badge">
                {file}
              </span>
            ))}
          </div>
        ) : null}
      </div>

      {session ? (
        <OnboardingBanner
          onboarding={session.onboarding}
          busy={busy}
          onStartOnboarding={onStartOnboarding}
        />
      ) : null}

      {session && session.settledDecisions.length > 0 ? (
        <div className="settled-decisions" aria-label="Settled decisions">
          <div className="settled-decisions__header">
            <span className="badge badge--settled">Settled Decisions ({session.settledDecisions.length})</span>
          </div>
          <ul className="settled-decisions__list">
            {session.settledDecisions.map((decision, idx) => (
              <li key={`${decision}-${idx}`} className="settled-decisions__item">
                {decision}
              </li>
            ))}
          </ul>
        </div>
      ) : null}

      {error ? (
        <div className="inline-error" role="alert">
          {error}
        </div>
      ) : null}

      <div className="transcript-panel__list">
        <TranscriptFeed
          entries={session?.transcript ?? []}
          pendingUserTurn={pendingUserTurn}
          streamingTurn={streamingTurn}
          loading={loading}
          hasSession={Boolean(session)}
          loadingMessage="Loading Session transcript…"
          emptyMessage="Start grilling below. Turns, settled decisions, and inline ADR comments are stored externally in your veuz-dotnet Session folder."
          showQuestionNumbers
          busy={busy}
          onToggleTurnStatus={onToggleTurnStatus}
        />
      </div>

      <div className="transcript-panel__footer">
        {hasQueuedFeedback ? (
          <div className="queued-changes-bar" role="status" aria-live="polite">
            <span className="badge badge--warn">
              {formatQueuedSummary(queuedCommentsCount, queuedEditsCount)} queued
            </span>
          </div>
        ) : null}

        <form className="transcript-panel__composer" onSubmit={(event) => void handleSubmit(event)}>
          <label className="sr-only" htmlFor="session-prompt-input">
            Prompt
          </label>
          <textarea
            id="session-prompt-input"
            aria-label="Prompt"
            className="transcript-panel__input"
            rows={2}
            placeholder={
              hasQueuedFeedback
                ? 'Add a note or click Live Send to dispatch queued comments & edits…'
                : 'Send a grilling reply to the active Agent Runner…'
            }
            value={draft}
            disabled={!session || busy}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter' && !event.shiftKey) {
                event.preventDefault();
                void handleSubmit(event);
              }
            }}
          />
          {isStreaming ? (
            <button type="button" className="button" onClick={onStopTurn}>
              Stop
            </button>
          ) : (
            <button type="submit" className="button button--primary" disabled={!canSend}>
              {submitting ? 'Sending…' : 'Live Send'}
            </button>
          )}
        </form>
      </div>
    </section>
  );
}

import { useState, type FormEvent } from 'react';
import { SafeMarkdown } from '../docs';
import { OnboardingBanner } from './OnboardingBanner';
import type { SessionState, TranscriptEntry, TranscriptToolCall } from './sessionApi';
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

function formatTraceSummary(toolCalls?: TranscriptToolCall[] | null): string {
  const toolCount = toolCalls?.length ?? 0;
  if (toolCount > 0) {
    const toolWord = toolCount === 1 ? '1 tool call' : `${toolCount} tool calls`;
    return `Raw Thinking Trace (${toolWord})`;
  }
  return 'Raw Thinking Trace';
}

function TurnTraceAndArtifacts({
  thinking,
  toolCalls,
  changedFiles,
}: Pick<TranscriptEntry, 'thinking' | 'toolCalls' | 'changedFiles'>) {
  const hasTrace = Boolean(thinking) || Boolean(toolCalls && toolCalls.length > 0);
  const hasChangedFiles = Boolean(changedFiles && changedFiles.length > 0);

  if (!hasTrace && !hasChangedFiles) {
    return null;
  }

  return (
    <>
      {hasTrace ? (
        <details className="transcript-turn__trace">
          <summary className="transcript-turn__trace-summary">{formatTraceSummary(toolCalls)}</summary>
          <div className="transcript-turn__trace-content">
            {thinking ? <pre className="transcript-turn__thinking-pre">{thinking}</pre> : null}
            {toolCalls && toolCalls.length > 0 ? (
              <ul className="transcript-turn__tool-list">
                {toolCalls.map((call, index) => (
                  <li key={`${call.toolName}-${index}`} className="transcript-turn__tool-item">
                    <span className="badge">{call.toolName}</span>
                    {call.summary ? <code className="transcript-turn__tool-summary">{call.summary}</code> : null}
                  </li>
                ))}
              </ul>
            ) : null}
          </div>
        </details>
      ) : null}

      {hasChangedFiles ? (
        <div className="transcript-turn__artifacts">
          {changedFiles!.map((file) => (
            <span key={file} className="badge badge--accent">
              {file}
            </span>
          ))}
        </div>
      ) : null}
    </>
  );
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

  let questionIndex = 0;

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
        {loading && !session ? (
          <div className="doc-viewer__empty">Loading Session transcript…</div>
        ) : session && session.transcript.length === 0 && !pendingUserTurn && !streamingTurn ? (
          <div className="doc-viewer__empty">
            Start grilling below. Turns, settled decisions, and inline ADR comments are stored externally in your veuz-dotnet Session folder.
          </div>
        ) : (
          <>
            {session?.transcript.map((entry) => {
              if (entry.role === 'user') {
                questionIndex += 1;
              }
              const currentQuestionNumber = questionIndex > 0 ? questionIndex : null;
              const isAssistant = entry.role === 'assistant';
              const isSettled = isAssistant && entry.status === 'settled';
              const showStatusControls = isAssistant && !entry.isError;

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
                      <strong>{entry.role === 'user' ? 'You' : 'Agent'}</strong>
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
                      {entry.isError ? <span className="badge badge--danger">Error</span> : null}
                    </div>

                    {showStatusControls ? (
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
                    <span className="badge">Q{questionIndex + 1}</span>
                    <strong>You</strong>
                    <span className="badge">
                      {pendingUserTurn.runner}
                      {pendingUserTurn.model ? ` · ${pendingUserTurn.model}` : ''}
                    </span>
                    {pendingUserTurn.queuedFeedbackSummary ? (
                      <span className="badge badge--warn">Batched: {pendingUserTurn.queuedFeedbackSummary}</span>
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
                    <span className="badge">Q{questionIndex + (pendingUserTurn ? 1 : 0)}</span>
                    <strong>Agent</strong>
                    <span className="badge">
                      {streamingTurn.runner}
                      {streamingTurn.model ? ` · ${streamingTurn.model}` : ''}
                    </span>
                    <span className="badge badge--accent">Active</span>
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
        )}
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

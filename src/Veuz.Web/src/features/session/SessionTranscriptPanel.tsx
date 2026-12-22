import { useState, type FormEvent } from 'react';
import { SafeMarkdown } from '../docs';
import { OnboardingBanner } from './OnboardingBanner';
import type { SessionState, TranscriptEntry } from './sessionApi';
import type { StreamingTurn } from './useSession';

interface SessionTranscriptPanelProps {
  session: SessionState | null;
  loading: boolean;
  error: string | null;
  streamingTurn: StreamingTurn | null;
  queuedCommentsCount: number;
  queuedEditsCount: number;
  onLiveSend: (prompt: string) => void;
  onToggleTurnStatus: (entryId: string, nextStatus: 'active' | 'settled') => void;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

function formatQueuedSummary(commentsCount: number, editsCount: number): string {
  const commentLabel = commentsCount === 1 ? '1 comment' : `${commentsCount} comments`;
  const editLabel = editsCount === 1 ? '1 edit' : `${editsCount} edits`;
  return `${commentLabel} · ${editLabel}`;
}

function formatTraceSummary(entry: Pick<TranscriptEntry, 'thinking' | 'toolCalls'>): string {
  const toolCount = entry.toolCalls?.length ?? 0;
  if (toolCount > 0) {
    const toolWord = toolCount === 1 ? '1 tool call' : `${toolCount} tool calls`;
    return `Raw Thinking Trace (${toolWord})`;
  }
  return 'Raw Thinking Trace';
}

export function SessionTranscriptPanel({
  session,
  loading,
  error,
  streamingTurn,
  queuedCommentsCount,
  queuedEditsCount,
  onLiveSend,
  onToggleTurnStatus,
  onStartOnboarding,
  onStopTurn,
}: SessionTranscriptPanelProps) {
  const [draft, setDraft] = useState('');
  const isStreaming = streamingTurn !== null;
  const hasQueuedFeedback = queuedCommentsCount > 0 || queuedEditsCount > 0;
  const canSend = Boolean(session) && !isStreaming && (Boolean(draft.trim()) || hasQueuedFeedback);

  function handleSubmit(event: FormEvent) {
    event.preventDefault();
    if (!canSend) {
      return;
    }
    onLiveSend(draft.trim());
    setDraft('');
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
          busy={isStreaming}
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
        ) : session && session.transcript.length === 0 && !streamingTurn ? (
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
              const hasTrace = Boolean(entry.thinking) || Boolean(entry.toolCalls && entry.toolCalls.length > 0);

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
                          disabled={isStreaming}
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

                  {hasTrace ? (
                    <details className="transcript-turn__trace">
                      <summary className="transcript-turn__trace-summary">
                        {formatTraceSummary(entry)}
                      </summary>
                      <div className="transcript-turn__trace-content">
                        {entry.thinking ? <pre className="transcript-turn__thinking-pre">{entry.thinking}</pre> : null}
                        {entry.toolCalls && entry.toolCalls.length > 0 ? (
                          <ul className="transcript-turn__tool-list">
                            {entry.toolCalls.map((call, index) => (
                              <li key={`${call.toolName}-${index}`} className="transcript-turn__tool-item">
                                <span className="badge">{call.toolName}</span>
                                {call.summary ? (
                                  <code className="transcript-turn__tool-summary">{call.summary}</code>
                                ) : null}
                              </li>
                            ))}
                          </ul>
                        ) : null}
                      </div>
                    </details>
                  ) : null}

                  {entry.changedFiles && entry.changedFiles.length > 0 ? (
                    <div className="transcript-turn__artifacts">
                      {entry.changedFiles.map((file) => (
                        <span key={file} className="badge badge--accent">
                          {file}
                        </span>
                      ))}
                    </div>
                  ) : null}
                </article>
              );
            })}

            {streamingTurn ? (
              <article className="transcript-turn transcript-turn--assistant transcript-turn--streaming">
                <div className="transcript-turn__meta">
                  <div className="transcript-turn__meta-left">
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

                {streamingTurn.thinking || streamingTurn.toolCalls.length > 0 ? (
                  <details className="transcript-turn__trace">
                    <summary className="transcript-turn__trace-summary">
                      {formatTraceSummary(streamingTurn)}
                    </summary>
                    <div className="transcript-turn__trace-content">
                      {streamingTurn.thinking ? (
                        <pre className="transcript-turn__thinking-pre">{streamingTurn.thinking}</pre>
                      ) : null}
                      {streamingTurn.toolCalls.length > 0 ? (
                        <ul className="transcript-turn__tool-list">
                          {streamingTurn.toolCalls.map((call, index) => (
                            <li key={`${call.toolName}-${index}`} className="transcript-turn__tool-item">
                              <span className="badge">{call.toolName}</span>
                              {call.summary ? (
                                <code className="transcript-turn__tool-summary">{call.summary}</code>
                              ) : null}
                            </li>
                          ))}
                        </ul>
                      ) : null}
                    </div>
                  </details>
                ) : null}

                {streamingTurn.changedFiles.length > 0 ? (
                  <div className="transcript-turn__artifacts">
                    {streamingTurn.changedFiles.map((file) => (
                      <span key={file} className="badge badge--accent">
                        {file}
                      </span>
                    ))}
                  </div>
                ) : null}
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

        <form className="transcript-panel__composer" onSubmit={handleSubmit}>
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
            disabled={!session || isStreaming}
            onChange={(event) => setDraft(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'Enter' && !event.shiftKey) {
                event.preventDefault();
                handleSubmit(event);
              }
            }}
          />
          {isStreaming ? (
            <button type="button" className="button" onClick={onStopTurn}>
              Stop
            </button>
          ) : (
            <button type="submit" className="button button--primary" disabled={!canSend}>
              Live Send
            </button>
          )}
        </form>
      </div>
    </section>
  );
}

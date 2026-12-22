import { useState, type FormEvent } from 'react';
import { SafeMarkdown } from '../docs';
import { OnboardingBanner } from './OnboardingBanner';
import type { SessionState } from './sessionApi';
import type { StreamingTurn } from './useSession';

interface SessionTranscriptPanelProps {
  session: SessionState | null;
  loading: boolean;
  error: string | null;
  streamingTurn: StreamingTurn | null;
  onSendPrompt: (prompt: string) => void;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

export function SessionTranscriptPanel({
  session,
  loading,
  error,
  streamingTurn,
  onSendPrompt,
  onStartOnboarding,
  onStopTurn,
}: SessionTranscriptPanelProps) {
  const [draft, setDraft] = useState('');
  const isStreaming = streamingTurn !== null;

  function handleSubmit(event: FormEvent) {
    event.preventDefault();
    const trimmed = draft.trim();
    if (!trimmed || isStreaming) {
      return;
    }
    onSendPrompt(trimmed);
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

  return (
    <section className="panel transcript-panel" aria-label="Session transcript">
      <div className="transcript-panel__header">
        <span className="transcript-panel__title">Session Transcript</span>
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
            Start the conversation below. Turns are stored externally in your veuz-dotnet Session folder.
          </div>
        ) : (
          <>
            {session?.transcript.map((entry) => (
              <article key={entry.id} className={`transcript-turn transcript-turn--${entry.role}`}>
                {entry.handoffFrom ? (
                  <div className="transcript-turn__handoff" role="note">
                    Context handed off from <code>{entry.handoffFrom.runner}</code>
                    {entry.handoffFrom.model ? ` (${entry.handoffFrom.model})` : ''} to{' '}
                    <code>{entry.runner}</code>
                    {entry.model ? ` (${entry.model})` : ''}
                  </div>
                ) : null}
                <div className="transcript-turn__meta">
                  <strong>{entry.role === 'user' ? 'You' : 'Agent'}</strong>
                  <span className="badge">
                    {entry.runner}
                    {entry.model ? ` · ${entry.model}` : ''}
                  </span>
                  {entry.skillIds && entry.skillIds.length > 0 ? (
                    <span className="badge badge--accent">{entry.skillIds.join(', ')}</span>
                  ) : null}
                  {entry.isError ? <span className="badge badge--danger">Error</span> : null}
                </div>
                {entry.thinking ? (
                  <details className="transcript-turn__thinking">
                    <summary>Thinking</summary>
                    <pre>{entry.thinking}</pre>
                  </details>
                ) : null}
                <div className="transcript-turn__body">
                  {entry.role === 'assistant' ? (
                    <SafeMarkdown content={entry.text} />
                  ) : (
                    <p className="transcript-turn__user-text">{entry.text}</p>
                  )}
                </div>
                {(entry.toolCalls && entry.toolCalls.length > 0) ||
                (entry.changedFiles && entry.changedFiles.length > 0) ? (
                  <div className="transcript-turn__artifacts">
                    {entry.toolCalls?.map((call, index) => (
                      <span key={`${call.toolName}-${index}`} className="badge">
                        {call.toolName}
                      </span>
                    ))}
                    {entry.changedFiles?.map((file) => (
                      <span key={file} className="badge badge--accent">
                        {file}
                      </span>
                    ))}
                  </div>
                ) : null}
              </article>
            ))}

            {streamingTurn ? (
              <article className="transcript-turn transcript-turn--assistant transcript-turn--streaming">
                <div className="transcript-turn__meta">
                  <strong>Agent</strong>
                  <span className="badge">
                    {streamingTurn.runner}
                    {streamingTurn.model ? ` · ${streamingTurn.model}` : ''}
                  </span>
                  {streamingTurn.status ? <span className="transcript-turn__status">{streamingTurn.status}</span> : null}
                </div>
                {streamingTurn.thinking ? (
                  <details className="transcript-turn__thinking" open>
                    <summary>Thinking</summary>
                    <pre>{streamingTurn.thinking}</pre>
                  </details>
                ) : null}
                <div className="transcript-turn__body">
                  {streamingTurn.text ? <SafeMarkdown content={streamingTurn.text} /> : <span className="transcript-turn__status">Working…</span>}
                </div>
              </article>
            ) : null}
          </>
        )}
      </div>

      <form className="transcript-panel__composer" onSubmit={handleSubmit}>
        <label className="sr-only" htmlFor="session-prompt-input">
          Prompt
        </label>
        <textarea
          id="session-prompt-input"
          aria-label="Prompt"
          className="transcript-panel__input"
          rows={2}
          placeholder="Send a prompt to the active Agent Runner…"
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
          <button type="submit" className="button button--primary" disabled={!session || !draft.trim()}>
            Send
          </button>
        )}
      </form>
    </section>
  );
}

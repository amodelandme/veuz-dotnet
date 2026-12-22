import {
  useCallback,
  useEffect,
  useId,
  useRef,
  useState,
  type FormEvent,
  type KeyboardEvent as ReactKeyboardEvent,
  type PointerEvent as ReactPointerEvent,
} from 'react';
import { SafeMarkdown } from '../docs';
import { ContextChip } from './ContextChip';
import { RunnerModelSwitch } from './RunnerModelSwitch';
import type { AgentContextReference, AgentRunnerId, SessionState } from './sessionApi';
import { TurnTraceAndArtifacts } from './TurnTraceAndArtifacts';
import type { PendingUserTurn, SendPromptOptions, StreamingTurn } from './useSession';

const DEFAULT_DRAWER_VH = 42;
const MIN_DRAWER_VH = 25;
const MAX_DRAWER_VH = 75;
const KEYBOARD_STEP_VH = 5;

function clampDrawerVh(value: number): number {
  return Math.round(Math.min(MAX_DRAWER_VH, Math.max(MIN_DRAWER_VH, value)));
}

interface AgentDrawerDockProps {
  session: SessionState | null;
  loading: boolean;
  error: string | null;
  pendingUserTurn: PendingUserTurn | null;
  streamingTurn: StreamingTurn | null;
  selectedContext: AgentContextReference | null;
  disableEscapeClose?: boolean;
  onClearContext: () => void;
  onSwitchRunner: (runner: AgentRunnerId, model: string | null) => void;
  onSendPrompt: (prompt: string, options?: SendPromptOptions) => Promise<void>;
  onStopTurn: () => void;
}

/**
 * Universal slim bottom prompt bar and resizable bottom Agent Drawer shared across Stages 2–5.
 * Preserves canonical Session transcript history when dismissed via × or Esc.
 */
export function AgentDrawerDock({
  session,
  loading,
  error,
  pendingUserTurn,
  streamingTurn,
  selectedContext,
  disableEscapeClose = false,
  onClearContext,
  onSwitchRunner,
  onSendPrompt,
  onStopTurn,
}: AgentDrawerDockProps) {
  const idPrefix = useId();
  const drawerId = `${idPrefix}-drawer`;
  const promptInputId = `${idPrefix}-prompt`;

  const [isOpen, setIsOpen] = useState(false);
  const [heightVh, setHeightVh] = useState(DEFAULT_DRAWER_VH);
  const [isDragging, setIsDragging] = useState(false);
  const [draft, setDraft] = useState('');
  const [resizeAnnouncement, setResizeAnnouncement] = useState('');

  const promptInputRef = useRef<HTMLInputElement | null>(null);
  const listRef = useRef<HTMLDivElement | null>(null);
  const dragCleanupRef = useRef<(() => void) | null>(null);

  const isStreaming = streamingTurn !== null;
  const canSend = Boolean(session) && !isStreaming && Boolean(draft.trim());
  const transcriptCount = session?.transcript.length ?? 0;

  const closeDrawer = useCallback(() => {
    setIsOpen(false);
    promptInputRef.current?.focus();
  }, []);

  // Dismiss open Agent Drawer via Esc back to the slim prompt bar without clearing history.
  useEffect(() => {
    if (!isOpen || disableEscapeClose) {
      return;
    }

    function handleKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape' && !event.defaultPrevented) {
        event.preventDefault();
        closeDrawer();
      }
    }

    window.addEventListener('keydown', handleKeyDown);
    return () => {
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [isOpen, disableEscapeClose, closeDrawer]);

  // Clean up any active drag listeners if the dock unmounts mid-drag.
  useEffect(() => {
    return () => {
      dragCleanupRef.current?.();
      dragCleanupRef.current = null;
    };
  }, []);

  // Keep latest streamed output visible as SSE frames arrive.
  useEffect(() => {
    if (isOpen && listRef.current) {
      listRef.current.scrollTop = listRef.current.scrollHeight;
    }
  }, [isOpen, transcriptCount, pendingUserTurn, streamingTurn?.text, streamingTurn?.toolCalls.length]);

  function handleResizePointerDown(event: ReactPointerEvent<HTMLButtonElement>) {
    if (event.button !== 0) {
      return;
    }

    event.preventDefault();
    dragCleanupRef.current?.();

    const startY = event.clientY;
    const startHeightVh = heightVh;
    const pointerId = event.pointerId;
    const handleElement = event.currentTarget;

    try {
      handleElement.setPointerCapture?.(pointerId);
    } catch {
      // Some environments (e.g. synthetic pointer events in tests) do not support pointer capture.
    }

    setIsDragging(true);

    const handlePointerMove = (moveEvent: PointerEvent) => {
      if (moveEvent.pointerId !== pointerId) {
        return;
      }
      const viewportHeight = Math.max(window.innerHeight || 0, 1);
      const deltaVh = ((startY - moveEvent.clientY) / viewportHeight) * 100;
      setHeightVh(clampDrawerVh(startHeightVh + deltaVh));
    };

    const stopDragging = () => {
      setIsDragging(false);
      try {
        if (handleElement.hasPointerCapture?.(pointerId)) {
          handleElement.releasePointerCapture?.(pointerId);
        }
      } catch {
        // Ignore if pointer capture is unavailable.
      }
      window.removeEventListener('pointermove', handlePointerMove);
      window.removeEventListener('pointerup', stopDragging);
      window.removeEventListener('pointercancel', stopDragging);
      dragCleanupRef.current = null;
    };

    window.addEventListener('pointermove', handlePointerMove);
    window.addEventListener('pointerup', stopDragging);
    window.addEventListener('pointercancel', stopDragging);
    dragCleanupRef.current = stopDragging;
  }

  function handleResizeKeyDown(event: ReactKeyboardEvent<HTMLButtonElement>) {
    let nextHeight: number | null = null;
    if (event.key === 'ArrowUp') {
      nextHeight = clampDrawerVh(heightVh + KEYBOARD_STEP_VH);
    } else if (event.key === 'ArrowDown') {
      nextHeight = clampDrawerVh(heightVh - KEYBOARD_STEP_VH);
    } else if (event.key === 'Home') {
      nextHeight = MAX_DRAWER_VH;
    } else if (event.key === 'End') {
      nextHeight = DEFAULT_DRAWER_VH;
    }

    if (nextHeight !== null) {
      event.preventDefault();
      setHeightVh(nextHeight);
      setResizeAnnouncement(`Agent Drawer height ${nextHeight}% of viewport.`);
    }
  }

  function handleSubmit(event: FormEvent) {
    event.preventDefault();
    if (!canSend) {
      return;
    }

    const promptToSend = draft.trim();
    setDraft('');
    setIsOpen(true);
    void onSendPrompt(promptToSend, selectedContext ? { context: selectedContext } : undefined);
  }

  return (
    <div className="agent-dock">
      <div className="sr-only" aria-live="polite">
        {resizeAnnouncement}
      </div>

      {isOpen ? (
        <section
          id={drawerId}
          className="agent-drawer"
          aria-label="Agent Drawer"
          style={{ height: `${heightVh}vh` }}
        >
          <button
            type="button"
            className={`agent-drawer__resize-handle${isDragging ? ' agent-drawer__resize-handle--dragging' : ''}`}
            aria-label="Resize Agent Drawer. Drag or use Up and Down arrow keys."
            onPointerDown={handleResizePointerDown}
            onKeyDown={handleResizeKeyDown}
          >
            <span className="agent-drawer__resize-grip" aria-hidden="true" />
          </button>

          <div className="agent-drawer__header">
            <div className="agent-drawer__heading-group">
              <h2 className="agent-drawer__title">Agent Drawer</h2>
              {isStreaming ? (
                <span className="badge badge--accent">Streaming…</span>
              ) : transcriptCount > 0 ? (
                <span className="badge">
                  {transcriptCount} {transcriptCount === 1 ? 'turn' : 'turns'}
                </span>
              ) : null}
            </div>
            <button
              type="button"
              className="button button--compact agent-drawer__close"
              aria-label="Close Agent Drawer"
              onClick={closeDrawer}
            >
              ×
            </button>
          </div>

          {error ? (
            <div className="inline-error" role="alert">
              {error}
            </div>
          ) : null}

          <div ref={listRef} className="agent-drawer__body">
            {loading && !session ? (
              <div className="doc-viewer__empty">Loading Session history…</div>
            ) : session && session.transcript.length === 0 && !pendingUserTurn && !streamingTurn ? (
              <div className="doc-viewer__empty">
                Ask the active Agent Runner about any selected ticket, diagnostic, symbol, or review finding.
              </div>
            ) : (
              <>
                {session?.transcript.map((entry) => {
                  const isAssistant = entry.role === 'assistant';
                  return (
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
                        <div className="transcript-turn__meta-left">
                          <strong>{isAssistant ? 'Agent' : 'You'}</strong>
                          <span className="badge">
                            {entry.runner}
                            {entry.model ? ` · ${entry.model}` : ''}
                          </span>
                          {entry.contextReference ? (
                            <ContextChip context={entry.contextReference} compact />
                          ) : null}
                          {entry.isError ? <span className="badge badge--danger">Error</span> : null}
                        </div>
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
                        <strong>You</strong>
                        <span className="badge">
                          {pendingUserTurn.runner}
                          {pendingUserTurn.model ? ` · ${pendingUserTurn.model}` : ''}
                        </span>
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
                        <strong>Agent</strong>
                        <span className="badge">
                          {streamingTurn.runner}
                          {streamingTurn.model ? ` · ${streamingTurn.model}` : ''}
                        </span>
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
        </section>
      ) : null}

      <section className="agent-prompt-bar" aria-label="Agent prompt bar">
        {session ? (
          <RunnerModelSwitch
            activeRunner={session.activeRunner}
            activeModel={session.activeModel ?? null}
            pendingHandoff={session.pendingHandoff}
            disabled={isStreaming}
            compact
            onChange={onSwitchRunner}
          />
        ) : null}

        {selectedContext ? (
          <ContextChip context={selectedContext} onRemove={onClearContext} />
        ) : null}

        <form className="agent-prompt-bar__form" onSubmit={handleSubmit}>
          <label className="sr-only" htmlFor={promptInputId}>
            Ask Agent Runner
          </label>
          <input
            ref={promptInputRef}
            id={promptInputId}
            type="text"
            className="agent-prompt-bar__input"
            placeholder={
              selectedContext
                ? `Ask about ${selectedContext.label}…`
                : 'Ask the active Agent Runner…'
            }
            value={draft}
            disabled={!session || isStreaming}
            onChange={(event) => setDraft(event.target.value)}
          />
          {isStreaming ? (
            <button type="button" className="button" onClick={onStopTurn}>
              Stop
            </button>
          ) : (
            <button type="submit" className="button button--primary" disabled={!canSend}>
              Send
            </button>
          )}
        </form>

        <button
          type="button"
          className="button button--compact agent-prompt-bar__toggle"
          aria-label={isOpen ? 'Collapse Agent Drawer' : 'Open Agent Drawer'}
          aria-expanded={isOpen}
          aria-controls={drawerId}
          onClick={() => setIsOpen((prev) => !prev)}
        >
          {isOpen ? 'Hide' : transcriptCount > 0 ? `History (${transcriptCount})` : 'Drawer'}
        </button>
      </section>
    </div>
  );
}

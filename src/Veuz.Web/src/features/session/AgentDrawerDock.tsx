import { useCallback, useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { AgentPromptBar } from './AgentPromptBar';
import type { AgentContextReference, AgentRunnerId, SessionState } from './sessionApi';
import { TranscriptFeed } from './TranscriptFeed';
import { useDrawerResize } from './useDrawerResize';
import type { PendingUserTurn, SendPromptOptions, StreamingTurn } from './useSession';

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
 * Coordinates the Stages 2–5 slim bottom prompt bar and resizable bottom Agent Drawer,
 * preserving canonical Session history across × and Esc dismissals.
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
  const drawerId = `${useId()}-drawer`;
  const [isOpen, setIsOpen] = useState(false);
  const [draft, setDraft] = useState('');

  const promptInputRef = useRef<HTMLInputElement | null>(null);
  const listRef = useRef<HTMLDivElement | null>(null);

  const isStreaming = streamingTurn !== null;
  const transcriptCount = session?.transcript.length ?? 0;

  const { heightVh, isDragging, announcement, handlePointerDown, handleKeyDown } = useDrawerResize(isOpen);

  const closeDrawer = useCallback(() => {
    setIsOpen(false);
    promptInputRef.current?.focus();
  }, []);

  useEffect(() => {
    if (!isOpen || disableEscapeClose) {
      return;
    }

    function handleWindowKeyDown(event: KeyboardEvent) {
      if (event.key === 'Escape' && !event.defaultPrevented) {
        event.preventDefault();
        closeDrawer();
      }
    }

    window.addEventListener('keydown', handleWindowKeyDown);
    return () => {
      window.removeEventListener('keydown', handleWindowKeyDown);
    };
  }, [isOpen, disableEscapeClose, closeDrawer]);

  useEffect(() => {
    if (isOpen && listRef.current) {
      listRef.current.scrollTop = listRef.current.scrollHeight;
    }
  }, [isOpen, transcriptCount, pendingUserTurn, streamingTurn?.text, streamingTurn?.toolCalls.length]);

  function handleSubmit(event: FormEvent) {
    event.preventDefault();
    const promptToSend = draft.trim();
    if (!session || isStreaming || !promptToSend) {
      return;
    }

    setDraft('');
    setIsOpen(true);
    void onSendPrompt(promptToSend, selectedContext ? { context: selectedContext } : undefined);
  }

  return (
    <div className="agent-dock">
      <div className="sr-only" aria-live="polite">
        {announcement}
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
            onPointerDown={handlePointerDown}
            onKeyDown={handleKeyDown}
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
            <TranscriptFeed
              entries={session?.transcript ?? []}
              pendingUserTurn={pendingUserTurn}
              streamingTurn={streamingTurn}
              loading={loading}
              hasSession={Boolean(session)}
              loadingMessage="Loading Session history…"
              emptyMessage="Ask the active Agent Runner about any selected ticket, diagnostic, symbol, or review finding."
            />
          </div>
        </section>
      ) : error ? (
        <div className="inline-error agent-dock__error" role="alert">
          {error}
        </div>
      ) : null}

      <AgentPromptBar
        session={session}
        isStreaming={isStreaming}
        isDrawerOpen={isOpen}
        drawerId={drawerId}
        transcriptCount={transcriptCount}
        selectedContext={selectedContext}
        draft={draft}
        inputRef={promptInputRef}
        onDraftChange={setDraft}
        onClearContext={onClearContext}
        onSwitchRunner={onSwitchRunner}
        onSubmit={handleSubmit}
        onStopTurn={onStopTurn}
        onToggleDrawer={() => setIsOpen((prev) => !prev)}
      />
    </div>
  );
}

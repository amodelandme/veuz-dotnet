import { useId, type FormEvent, type RefObject } from 'react';
import { ContextChip } from './ContextChip';
import { RunnerModelSwitch } from './RunnerModelSwitch';
import type { AgentContextReference, AgentRunnerId, SessionState } from './sessionApi';

interface AgentPromptBarProps {
  session: SessionState | null;
  isStreaming: boolean;
  isDrawerOpen: boolean;
  drawerId: string;
  transcriptCount: number;
  selectedContext: AgentContextReference | null;
  draft: string;
  inputRef: RefObject<HTMLInputElement | null>;
  onDraftChange: (value: string) => void;
  onClearContext: () => void;
  onSwitchRunner: (runner: AgentRunnerId, model: string | null) => void;
  onSubmit: (event: FormEvent) => void;
  onStopTurn: () => void;
  onToggleDrawer: () => void;
}

/** Slim bottom prompt bar rendered across Stages 2–5 with Runner/Model picker and context chip. */
export function AgentPromptBar({
  session,
  isStreaming,
  isDrawerOpen,
  drawerId,
  transcriptCount,
  selectedContext,
  draft,
  inputRef,
  onDraftChange,
  onClearContext,
  onSwitchRunner,
  onSubmit,
  onStopTurn,
  onToggleDrawer,
}: AgentPromptBarProps) {
  const promptInputId = useId();
  const canSend = Boolean(session) && !isStreaming && Boolean(draft.trim());

  return (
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

      {selectedContext ? <ContextChip context={selectedContext} onRemove={onClearContext} /> : null}

      <form className="agent-prompt-bar__form" onSubmit={onSubmit}>
        <label className="sr-only" htmlFor={promptInputId}>
          Ask Agent Runner
        </label>
        <input
          ref={inputRef}
          id={promptInputId}
          type="text"
          className="agent-prompt-bar__input"
          placeholder={
            selectedContext ? `Ask about ${selectedContext.label}…` : 'Ask the active Agent Runner…'
          }
          value={draft}
          disabled={!session || isStreaming}
          onChange={(event) => onDraftChange(event.target.value)}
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
        aria-label={isDrawerOpen ? 'Collapse Agent Drawer' : 'Open Agent Drawer'}
        aria-expanded={isDrawerOpen}
        aria-controls={drawerId}
        onClick={onToggleDrawer}
      >
        {isDrawerOpen ? 'Hide' : transcriptCount > 0 ? `History (${transcriptCount})` : 'Drawer'}
      </button>
    </section>
  );
}

import { useEffect, useRef, useState } from 'react';
import type { AgentRunnerId } from './sessionApi';

const MODEL_SUGGESTIONS: Record<AgentRunnerId, string[]> = {
  codex: ['o3', 'gpt-5', 'gpt-5-codex'],
  gemini: ['gemini-2.5-pro', 'gemini-2.5-flash'],
};

interface RunnerModelSwitchProps {
  activeRunner: AgentRunnerId;
  activeModel: string | null;
  pendingHandoff: boolean;
  disabled?: boolean;
  onChange: (runner: AgentRunnerId, model: string | null) => void;
}

export function RunnerModelSwitch({
  activeRunner,
  activeModel,
  pendingHandoff,
  disabled = false,
  onChange,
}: RunnerModelSwitchProps) {
  const [modelDraft, setModelDraft] = useState(activeModel ?? '');
  const lastCommittedRef = useRef<string | null>(activeModel ?? null);

  useEffect(() => {
    const normalized = activeModel ?? null;
    setModelDraft(normalized ?? '');
    lastCommittedRef.current = normalized;
  }, [activeModel, activeRunner]);

  function handleRunnerChange(nextRunner: AgentRunnerId) {
    lastCommittedRef.current = null;
    onChange(nextRunner, null);
  }

  function commitModel() {
    const normalized = modelDraft.trim() || null;
    if (normalized !== lastCommittedRef.current) {
      lastCommittedRef.current = normalized;
      onChange(activeRunner, normalized);
    }
  }

  return (
    <div className="runner-switch" aria-label="Agent Runner selector">
      {pendingHandoff ? (
        <span className="badge badge--accent" title="A structured context handoff will be injected on the next turn">
          Handoff queued
        </span>
      ) : null}

      <label className="sr-only" htmlFor="runner-select">
        Agent Runner
      </label>
      <select
        id="runner-select"
        aria-label="Agent Runner"
        className="select select--compact"
        value={activeRunner}
        disabled={disabled}
        onChange={(event) => handleRunnerChange(event.target.value as AgentRunnerId)}
      >
        <option value="codex">Codex</option>
        <option value="gemini">Gemini CLI</option>
      </select>

      <label className="sr-only" htmlFor="runner-model-input">
        Model
      </label>
      <input
        id="runner-model-input"
        aria-label="Model"
        className="field__input runner-switch__model"
        list={`model-options-${activeRunner}`}
        placeholder="Default model"
        value={modelDraft}
        disabled={disabled}
        onChange={(event) => setModelDraft(event.target.value)}
        onBlur={commitModel}
        onKeyDown={(event) => {
          if (event.key === 'Enter') {
            commitModel();
          }
        }}
      />
      <datalist id={`model-options-${activeRunner}`}>
        {MODEL_SUGGESTIONS[activeRunner].map((model) => (
          <option key={model} value={model} />
        ))}
      </datalist>
    </div>
  );
}

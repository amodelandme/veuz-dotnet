import { useEffect, useId, useRef, useState } from 'react';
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
  compact?: boolean;
  onChange: (runner: AgentRunnerId, model: string | null) => void;
}

export function RunnerModelSwitch({
  activeRunner,
  activeModel,
  pendingHandoff,
  disabled = false,
  compact = false,
  onChange,
}: RunnerModelSwitchProps) {
  const idPrefix = useId();
  const runnerSelectId = `${idPrefix}-runner`;
  const modelInputId = `${idPrefix}-model`;
  const datalistId = `${idPrefix}-model-options-${activeRunner}`;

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
    <div
      className={`runner-switch${compact ? ' runner-switch--compact' : ''}`}
      aria-label="Agent Runner selector"
    >
      {pendingHandoff ? (
        <span className="badge badge--accent" title="A structured context handoff will be injected on the next turn">
          Handoff queued
        </span>
      ) : null}

      <label className="sr-only" htmlFor={runnerSelectId}>
        Agent Runner
      </label>
      <select
        id={runnerSelectId}
        aria-label="Agent Runner"
        className="select select--compact"
        value={activeRunner}
        disabled={disabled}
        onChange={(event) => handleRunnerChange(event.target.value as AgentRunnerId)}
      >
        <option value="codex">Codex</option>
        <option value="gemini">Gemini CLI</option>
      </select>

      <label className="sr-only" htmlFor={modelInputId}>
        Model
      </label>
      <input
        id={modelInputId}
        aria-label="Model"
        className="field__input runner-switch__model"
        list={datalistId}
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
      <datalist id={datalistId}>
        {MODEL_SUGGESTIONS[activeRunner].map((model) => (
          <option key={model} value={model} />
        ))}
      </datalist>
    </div>
  );
}

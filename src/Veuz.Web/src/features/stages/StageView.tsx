import { DocViewer } from '../docs';
import { SessionTranscriptPanel, type SessionState, type StreamingTurn } from '../session';
import type { Stage } from './stages';

interface StageViewProps {
  stage: Stage;
  repoKey: string | null;
  session: SessionState | null;
  sessionLoading: boolean;
  sessionError: string | null;
  streamingTurn: StreamingTurn | null;
  onSendPrompt: (prompt: string) => void;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

/** Renders the active Stage view; Stage 1 hosts the live transcript and ADR/GLOSSARY viewer. */
export function StageView({
  stage,
  repoKey,
  session,
  sessionLoading,
  sessionError,
  streamingTurn,
  onSendPrompt,
  onStartOnboarding,
  onStopTurn,
}: StageViewProps) {
  if (stage.id === 'grill-and-adr' && repoKey) {
    return (
      <section className="stage-view stage-view--fill" aria-labelledby={`stage-${stage.id}-title`}>
        <div className="stage-view__header">
          <h1 id={`stage-${stage.id}-title`} className="stage-view__title">
            {stage.label}
          </h1>
          <p className="stage-view__summary stage-view__summary--compact">{stage.summary}</p>
        </div>
        <div className="stage1-split">
          <SessionTranscriptPanel
            session={session}
            loading={sessionLoading}
            error={sessionError}
            streamingTurn={streamingTurn}
            onSendPrompt={onSendPrompt}
            onStartOnboarding={onStartOnboarding}
            onStopTurn={onStopTurn}
          />
          <DocViewer repoKey={repoKey} />
        </div>
      </section>
    );
  }

  return (
    <section className="stage-view" aria-labelledby={`stage-${stage.id}-title`}>
      <h1 id={`stage-${stage.id}-title`} className="stage-view__title">
        {stage.label}
      </h1>
      <p className="stage-view__summary">{stage.summary}</p>
      <div className="panel stage-view__placeholder">This Stage’s view is not built yet.</div>
    </section>
  );
}

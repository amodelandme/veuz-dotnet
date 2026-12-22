import type { Stage } from './stages';

/** Placeholder body for a Stage; each Stage's real panels arrive in later tickets. */
export function StageView({ stage }: { stage: Stage }) {
  return (
    <section className="stage-view" aria-labelledby={`stage-${stage.id}-title`}>
      <h1 id={`stage-${stage.id}-title`} className="stage-view__title">
        {stage.label}
      </h1>
      <p className="stage-view__summary">{stage.summary}</p>
      <div className="panel stage-view__placeholder">This Stage’s workspace is not built yet.</div>
    </section>
  );
}

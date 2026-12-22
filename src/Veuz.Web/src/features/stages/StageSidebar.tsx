import { STAGES, type StageId } from './stages';

interface StageSidebarProps {
  activeStageId: StageId;
  onSelectStage: (stageId: StageId) => void;
}

/** Non-linear Stage navigation: every Stage is always enabled. */
export function StageSidebar({ activeStageId, onSelectStage }: StageSidebarProps) {
  return (
    <nav className="stage-sidebar" aria-label="Stages">
      <p className="stage-sidebar__heading">Workflow</p>
      <ol className="stage-sidebar__list">
        {STAGES.map((stage, index) => {
          const isActive = stage.id === activeStageId;
          return (
            <li key={stage.id}>
              <button
                type="button"
                className="stage-sidebar__item"
                aria-current={isActive ? 'page' : undefined}
                onClick={() => onSelectStage(stage.id)}
              >
                <span className="stage-sidebar__number" aria-hidden="true">
                  {index + 1}
                </span>
                <span>{stage.label}</span>
              </button>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}

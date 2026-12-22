import { useState } from 'react';
import { AppHeader } from './features/shell/AppHeader';
import { STAGES, StageSidebar, StageView, type StageId } from './features/stages';
import { useTargetRepo } from './features/target-repo';

export function App() {
  const targetRepo = useTargetRepo();
  const [activeStageId, setActiveStageId] = useState<StageId>(STAGES[0].id);
  const activeStage = STAGES.find((stage) => stage.id === activeStageId) ?? STAGES[0];

  return (
    <div className="app-shell">
      <AppHeader targetRepo={targetRepo} />
      <StageSidebar activeStageId={activeStageId} onSelectStage={setActiveStageId} />
      <main className="app-main">
        <StageView stage={activeStage} />
      </main>
    </div>
  );
}

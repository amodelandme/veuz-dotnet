import { useState } from 'react';
import { AppHeader } from './features/shell/AppHeader';
import { STAGES, StageSidebar, StageView, type StageId } from './features/stages';
import { RepoPicker, useTargetRepo, type TargetRepo } from './features/target-repo';

export function App() {
  const { state: targetRepo, setRepo } = useTargetRepo();
  const [activeStageId, setActiveStageId] = useState<StageId>(STAGES[0].id);
  const [pickerOpen, setPickerOpen] = useState(false);

  const activeStage = STAGES.find((stage) => stage.id === activeStageId) ?? STAGES[0];
  const hasOpenRepo = targetRepo.status === 'ready' && targetRepo.repo !== null;
  const showPicker = pickerOpen || (targetRepo.status === 'ready' && targetRepo.repo === null);

  function handleRepoOpened(repo: TargetRepo) {
    setRepo(repo);
    setPickerOpen(false);
  }

  return (
    <div className="app-shell">
      <AppHeader targetRepo={targetRepo} onSwitchRepo={() => setPickerOpen(true)} />
      <StageSidebar activeStageId={activeStageId} onSelectStage={setActiveStageId} />
      <main className="app-main">
        <StageView stage={activeStage} />
      </main>
      {showPicker ? (
        <RepoPicker
          onRepoOpened={handleRepoOpened}
          {...(hasOpenRepo ? { onClose: () => setPickerOpen(false) } : {})}
        />
      ) : null}
    </div>
  );
}

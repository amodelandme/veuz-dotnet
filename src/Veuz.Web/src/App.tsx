import { useState } from 'react';
import { RunnerModelSwitch, useSession } from './features/session';
import { AppHeader } from './features/shell/AppHeader';
import { STAGES, StageSidebar, StageView, type StageId } from './features/stages';
import { RepoPicker, useTargetRepo, type TargetRepo } from './features/target-repo';

export function App() {
  const { state: targetRepo, setRepo } = useTargetRepo();
  const [activeStageId, setActiveStageId] = useState<StageId>(STAGES[0].id);
  const [pickerOpen, setPickerOpen] = useState(false);

  const activeStage = STAGES.find((stage) => stage.id === activeStageId) ?? STAGES[0];
  const hasOpenRepo = targetRepo.status === 'ready' && targetRepo.repo !== null;
  const repoKey = targetRepo.status === 'ready' && targetRepo.repo ? targetRepo.repo.rootPath : null;
  const showPicker = pickerOpen || (targetRepo.status === 'ready' && targetRepo.repo === null);

  const sessionState = useSession(repoKey);

  function handleRepoOpened(repo: TargetRepo) {
    setRepo(repo);
    setPickerOpen(false);
  }

  return (
    <div className="app-shell">
      <AppHeader
        targetRepo={targetRepo}
        onSwitchRepo={() => setPickerOpen(true)}
        actions={
          sessionState.session ? (
            <RunnerModelSwitch
              activeRunner={sessionState.session.activeRunner}
              activeModel={sessionState.session.activeModel ?? null}
              pendingHandoff={sessionState.session.pendingHandoff}
              disabled={sessionState.isStreaming}
              onChange={(runner, model) => {
                void sessionState.switchRunner(runner, model);
              }}
            />
          ) : null
        }
      />
      <StageSidebar activeStageId={activeStageId} onSelectStage={setActiveStageId} />
      <main className="app-main">
        <StageView
          stage={activeStage}
          repoKey={repoKey}
          session={sessionState.session}
          sessionLoading={sessionState.loading}
          sessionError={sessionState.error}
          pendingUserTurn={sessionState.pendingUserTurn}
          streamingTurn={sessionState.streamingTurn}
          docRefreshToken={sessionState.docRefreshToken}
          commentsRefreshToken={sessionState.commentsRefreshToken}
          onSendPrompt={sessionState.sendPrompt}
          onRefreshSession={sessionState.reloadSession}
          onToggleTurnStatus={sessionState.updateTurnStatus}
          onStartOnboarding={() => {
            void sessionState.startOnboarding();
          }}
          onStopTurn={sessionState.stopTurn}
        />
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

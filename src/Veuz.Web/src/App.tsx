import { useEffect, useState } from 'react';
import {
  AgentDrawerDock,
  RunnerModelSwitch,
  useSession,
  type AgentContextReference,
} from './features/session';
import { AppHeader } from './features/shell/AppHeader';
import { STAGES, StageSidebar, StageView, type StageId } from './features/stages';
import { RepoPicker, useTargetRepo, type TargetRepo } from './features/target-repo';

export function App() {
  const { state: targetRepo, setRepo } = useTargetRepo();
  const [activeStageId, setActiveStageId] = useState<StageId>(STAGES[0].id);
  const [pickerOpen, setPickerOpen] = useState(false);
  const [selectedContext, setSelectedContext] = useState<AgentContextReference | null>(null);

  const activeStage = STAGES.find((stage) => stage.id === activeStageId) ?? STAGES[0];
  const hasOpenRepo = targetRepo.status === 'ready' && targetRepo.repo !== null;
  const repoKey = targetRepo.status === 'ready' && targetRepo.repo ? targetRepo.repo.rootPath : null;
  const showPicker = pickerOpen || (targetRepo.status === 'ready' && targetRepo.repo === null);
  const isStage1 = activeStage.id === 'grill-and-adr';
  const showBottomDock = !isStage1 && hasOpenRepo;

  const sessionState = useSession(repoKey);

  useEffect(() => {
    setSelectedContext(null);
  }, [repoKey]);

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
          isStage1 && sessionState.session ? (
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
      <main className={`app-main${showBottomDock ? ' app-main--docked' : ''}`}>
        <div className={showBottomDock ? 'app-main__content' : 'app-main__stage-direct'}>
          <StageView
            key={repoKey}
            stage={activeStage}
            repoKey={repoKey}
            session={sessionState.session}
            sessionLoading={sessionState.loading}
            sessionError={sessionState.error}
            pendingUserTurn={sessionState.pendingUserTurn}
            streamingTurn={sessionState.streamingTurn}
            docRefreshToken={sessionState.docRefreshToken}
            commentsRefreshToken={sessionState.commentsRefreshToken}
            selectedContext={selectedContext}
            onSelectContext={setSelectedContext}
            onSendPrompt={sessionState.sendPrompt}
            onRefreshSession={sessionState.reloadSession}
            onToggleTurnStatus={sessionState.updateTurnStatus}
            onStartOnboarding={() => {
              void sessionState.startOnboarding();
            }}
            onStopTurn={sessionState.stopTurn}
          />
        </div>
        {showBottomDock ? (
          <AgentDrawerDock
            key={repoKey ?? 'no-repo'}
            session={sessionState.session}
            loading={sessionState.loading}
            error={sessionState.error}
            pendingUserTurn={sessionState.pendingUserTurn}
            streamingTurn={sessionState.streamingTurn}
            selectedContext={selectedContext}
            disableEscapeClose={showPicker}
            onClearContext={() => setSelectedContext(null)}
            onSwitchRunner={(runner, model) => {
              void sessionState.switchRunner(runner, model);
            }}
            onSendPrompt={sessionState.sendPrompt}
            onStopTurn={sessionState.stopTurn}
          />
        ) : null}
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

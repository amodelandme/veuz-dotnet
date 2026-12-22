import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { DocViewer } from '../docs';
import {
  SessionTranscriptPanel,
  type SendPromptOptions,
  type SessionState,
  type StreamingTurn,
} from '../session';
import type { Stage } from './stages';

interface StageViewProps {
  stage: Stage;
  repoKey: string | null;
  session: SessionState | null;
  sessionLoading: boolean;
  sessionError: string | null;
  streamingTurn: StreamingTurn | null;
  docRefreshToken: number;
  onSendPrompt: (prompt: string, options?: SendPromptOptions) => Promise<void>;
  onRefreshSession: () => Promise<SessionState | null>;
  onToggleTurnStatus: (entryId: string, nextStatus: 'active' | 'settled') => Promise<void>;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

/** Renders the active Stage view; Stage 1 hosts the grilling transcript and ADR/GLOSSARY viewer. */
export function StageView({
  stage,
  repoKey,
  session,
  sessionLoading,
  sessionError,
  streamingTurn,
  docRefreshToken,
  onSendPrompt,
  onRefreshSession,
  onToggleTurnStatus,
  onStartOnboarding,
  onStopTurn,
}: StageViewProps) {
  const [dirtyEditPath, setDirtyEditPath] = useState<string | null>(null);
  const flushDirtyRef = useRef<(() => Promise<boolean>) | null>(null);

  useEffect(() => {
    setDirtyEditPath(null);
  }, [repoKey]);

  const queuedCommentsCount = session?.queuedChanges?.commentsCount ?? 0;
  const queuedEditsCount = useMemo(() => {
    const paths = new Set(session?.queuedChanges?.queuedEditPaths ?? []);
    if (dirtyEditPath) {
      paths.add(dirtyEditPath);
    }
    return paths.size;
  }, [session?.queuedChanges?.queuedEditPaths, dirtyEditPath]);

  const handleQueueChanged = useCallback(() => {
    void onRefreshSession().catch(() => {
      // Keep current session badge if transient refresh fails.
    });
  }, [onRefreshSession]);

  const handleLiveSend = useCallback(
    async (prompt: string) => {
      if (flushDirtyRef.current) {
        const saved = await flushDirtyRef.current();
        if (!saved) {
          return;
        }
      }

      const includeQueuedChanges = queuedCommentsCount > 0 || queuedEditsCount > 0;
      await onSendPrompt(prompt, { includeQueuedChanges });
    },
    [onSendPrompt, queuedCommentsCount, queuedEditsCount],
  );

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
            queuedCommentsCount={queuedCommentsCount}
            queuedEditsCount={queuedEditsCount}
            onLiveSend={(prompt) => {
              void handleLiveSend(prompt);
            }}
            onToggleTurnStatus={(entryId, nextStatus) => {
              void onToggleTurnStatus(entryId, nextStatus);
            }}
            onStartOnboarding={onStartOnboarding}
            onStopTurn={onStopTurn}
          />
          <DocViewer
            repoKey={repoKey}
            refreshToken={docRefreshToken}
            onQueueChanged={handleQueueChanged}
            onDirtyPathChange={setDirtyEditPath}
            flushDirtyRef={flushDirtyRef}
          />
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

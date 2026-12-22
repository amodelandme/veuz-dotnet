import { FinalReview } from '../review/FinalReview';
import { CodeAnalysis } from '../analysis/CodeAnalysis';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { DocViewer } from '../docs';
import {
  SessionTranscriptPanel,
  type AgentContextReference,
  type PendingUserTurn,
  type SendPromptOptions,
  type SessionState,
  type StreamingTurn,
} from '../session';
import { formatQueuedSummary } from '../session/SessionTranscriptPanel';
import { TicketsStage } from '../tickets';
import type { Stage } from './stages';

interface StageViewProps {
  stage: Stage;
  repoKey: string | null;
  session: SessionState | null;
  sessionLoading: boolean;
  sessionError: string | null;
  pendingUserTurn: PendingUserTurn | null;
  streamingTurn: StreamingTurn | null;
  docRefreshToken: number;
  commentsRefreshToken: number;
  selectedContext: AgentContextReference | null;
  onSelectContext: (context: AgentContextReference | null) => void;
  onSendPrompt: (prompt: string, options?: SendPromptOptions) => Promise<void>;
  onRefreshSession: () => Promise<SessionState | null>;
  onToggleTurnStatus: (entryId: string, nextStatus: 'active' | 'settled') => Promise<void>;
  onStartOnboarding: () => void;
  onStopTurn: () => void;
}

/** Renders the active Stage view; Stage 1 hosts grilling/docs and Stage 2 hosts GitHub Issues Kanban. */
export function StageView({
  stage,
  repoKey,
  session,
  sessionLoading,
  sessionError,
  pendingUserTurn,
  streamingTurn,
  docRefreshToken,
  commentsRefreshToken,
  selectedContext,
  onSelectContext,
  onSendPrompt,
  onRefreshSession,
  onToggleTurnStatus,
  onStartOnboarding,
  onStopTurn,
}: StageViewProps) {
  const [leadIssue, setLeadIssue] = useState<number | null>(null);
  const [dirtyEditPath, setDirtyEditPath] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const submittingRef = useRef(false);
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
    async (prompt: string): Promise<boolean> => {
      if (submittingRef.current) {
        return false;
      }

      submittingRef.current = true;
      setSubmitting(true);
      try {
        if (flushDirtyRef.current) {
          const saved = await flushDirtyRef.current();
          if (!saved) {
            return false;
          }
        }

        const includeQueuedChanges = queuedCommentsCount > 0 || queuedEditsCount > 0;
        const queuedFeedbackSummary = includeQueuedChanges
          ? formatQueuedSummary(queuedCommentsCount, queuedEditsCount)
          : null;

        // Release submitting lock before awaiting the long-lived SSE stream (isStreaming takes over).
        submittingRef.current = false;
        setSubmitting(false);
        void onSendPrompt(prompt, { includeQueuedChanges, queuedFeedbackSummary });
        return true;
      } finally {
        if (submittingRef.current) {
          submittingRef.current = false;
          setSubmitting(false);
        }
      }
    },
    [onSendPrompt, queuedCommentsCount, queuedEditsCount],
  );

  if (stage.id === 'grill-and-adr' && repoKey) {
    return (
      <section className="stage-view stage-view--fill" aria-labelledby={`stage-${stage.id}-title`}>
        <StageHeader stage={stage} />
        <div className="stage1-split">
          <SessionTranscriptPanel
            session={session}
            loading={sessionLoading}
            error={sessionError}
            pendingUserTurn={pendingUserTurn}
            streamingTurn={streamingTurn}
            submitting={submitting}
            queuedCommentsCount={queuedCommentsCount}
            queuedEditsCount={queuedEditsCount}
            onLiveSend={handleLiveSend}
            onToggleTurnStatus={(entryId, nextStatus) => {
              void onToggleTurnStatus(entryId, nextStatus);
            }}
            onStartOnboarding={onStartOnboarding}
            onStopTurn={onStopTurn}
          />
          <DocViewer
            repoKey={repoKey}
            refreshToken={docRefreshToken}
            commentsRefreshToken={commentsRefreshToken}
            onQueueChanged={handleQueueChanged}
            onDirtyPathChange={setDirtyEditPath}
            flushDirtyRef={flushDirtyRef}
          />
        </div>
      </section>
    );
  }

  if (stage.id === 'final-review' && repoKey) {
    return (
      <section className="stage-view stage-view--fill" aria-labelledby="stage-final-review-title">
        <StageHeader stage={stage} />
        <FinalReview key={repoKey} leadIssue={leadIssue} onSelectContext={onSelectContext} />
      </section>
    );
  }

  if (stage.id === 'code-analysis' && repoKey) {
    return (
      <section className="stage-view stage-view--fill" aria-labelledby="stage-code-analysis-title">
        <StageHeader stage={stage} />
        <CodeAnalysis key={repoKey} selectedContext={selectedContext} onSelectContext={onSelectContext} />
      </section>
    );
  }

  if ((stage.id === 'spec-and-tickets' || stage.id === 'live-work') && repoKey) {
    return (
      <section className="stage-view stage-view--stage2" aria-labelledby={`stage-${stage.id}-title`}>
        <StageHeader stage={stage} />
        <TicketsStage
          initialLead={leadIssue}
          onLeadChange={setLeadIssue}
          liveWork={stage.id === 'live-work'}
          key={repoKey}
          repoKey={repoKey}
          selectedContext={selectedContext}
          onSelectContext={onSelectContext}
        />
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

function StageHeader({ stage }: { stage: Stage }) {
  return (
    <div className="stage-view__header">
      <h1 id={`stage-${stage.id}-title`} className="stage-view__title">
        {stage.label}
      </h1>
      <p className="stage-view__summary stage-view__summary--compact">{stage.summary}</p>
    </div>
  );
}

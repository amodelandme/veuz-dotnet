import { useCallback, useEffect, useRef, useState } from 'react';
import {
  fetchSession,
  streamAgentTurn,
  switchSessionRunner,
  updateTranscriptEntryStatus,
  type AgentRunnerId,
  type SessionState,
  type TranscriptToolCall,
} from './sessionApi';

export interface StreamingTurn {
  runner: AgentRunnerId;
  model: string | null;
  status: string | null;
  text: string;
  thinking: string;
  toolCalls: TranscriptToolCall[];
  changedFiles: string[];
  isError: boolean;
}

export interface SendPromptOptions {
  skillIds?: string[];
  includeQueuedChanges?: boolean;
}

const ONBOARDING_PROMPT =
  'Onboard this Target Repo: inspect any existing docs and project files in place, ask me concise questions about the project and tech stack, and help generate a tailored AGENTS.md.';

export function useSession(repoKey: string | null) {
  const [session, setSession] = useState<SessionState | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [streamingTurn, setStreamingTurn] = useState<StreamingTurn | null>(null);
  const [docRefreshToken, setDocRefreshToken] = useState(0);
  const activeRunRef = useRef<AbortController | null>(null);

  const reloadSession = useCallback(async (signal?: AbortSignal) => {
    const data = await fetchSession(signal);
    setSession(data);
    return data;
  }, []);

  useEffect(() => {
    activeRunRef.current?.abort();
    activeRunRef.current = null;
    setStreamingTurn(null);

    if (!repoKey) {
      setSession(null);
      setError(null);
      setLoading(false);
      return;
    }

    const controller = new AbortController();
    setLoading(true);
    setError(null);
    reloadSession(controller.signal)
      .catch((err: unknown) => {
        if (!controller.signal.aborted) {
          setError(err instanceof Error ? err.message : String(err));
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) {
          setLoading(false);
        }
      });

    return () => {
      controller.abort();
      activeRunRef.current?.abort();
    };
  }, [repoKey, reloadSession]);

  const switchRunner = useCallback(async (runner: AgentRunnerId, model: string | null) => {
    setError(null);
    try {
      const updated = await switchSessionRunner(runner, model);
      setSession(updated);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    }
  }, []);

  const updateTurnStatus = useCallback(async (entryId: string, status: 'active' | 'settled') => {
    setError(null);
    try {
      const updated = await updateTranscriptEntryStatus(entryId, status);
      setSession(updated);
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    }
  }, []);

  const sendPrompt = useCallback(
    async (prompt: string, options?: SendPromptOptions) => {
      const trimmed = prompt.trim();
      const includeQueuedChanges = options?.includeQueuedChanges ?? false;
      if ((!trimmed && !includeQueuedChanges) || !session || activeRunRef.current) {
        return;
      }

      const controller = new AbortController();
      activeRunRef.current = controller;
      setError(null);

      const runner = session.activeRunner;
      const model = session.activeModel ?? null;
      setStreamingTurn({
        runner,
        model,
        status: 'Starting turn…',
        text: '',
        thinking: '',
        toolCalls: [],
        changedFiles: [],
        isError: false,
      });

      let sawFileChange = false;

      try {
        await streamAgentTurn(
          {
            runner,
            prompt: trimmed,
            model,
            ...(options?.skillIds ? { skillIds: options.skillIds } : {}),
            includeQueuedChanges,
          },
          (event) => {
            if (event.kind === 'file_change' && event.changedFiles && event.changedFiles.length > 0) {
              sawFileChange = true;
              setDocRefreshToken((n) => n + 1);
            }

            setStreamingTurn((prev) => {
              if (!prev) {
                return prev;
              }
              switch (event.kind) {
                case 'status':
                  return { ...prev, status: event.text ?? prev.status };
                case 'text':
                  return { ...prev, text: `${prev.text}${event.text ?? ''}` };
                case 'thinking':
                  return {
                    ...prev,
                    thinking: prev.thinking
                      ? `${prev.thinking}\n${event.text ?? ''}`
                      : (event.text ?? ''),
                  };
                case 'tool_call':
                  return event.toolName
                    ? {
                        ...prev,
                        toolCalls: [
                          ...prev.toolCalls,
                          { toolName: event.toolName, summary: event.text ?? null },
                        ],
                      }
                    : prev;
                case 'file_change':
                  return event.changedFiles && event.changedFiles.length > 0
                    ? {
                        ...prev,
                        changedFiles: Array.from(new Set([...prev.changedFiles, ...event.changedFiles])),
                      }
                    : prev;
                case 'error':
                  return {
                    ...prev,
                    isError: true,
                    text: prev.text ? `${prev.text}\n${event.text ?? ''}` : (event.text ?? ''),
                  };
                default:
                  return prev;
              }
            });
          },
          controller.signal,
        );
      } catch (err: unknown) {
        if (!controller.signal.aborted) {
          setError(err instanceof Error ? err.message : String(err));
        }
      } finally {
        if (activeRunRef.current === controller) {
          activeRunRef.current = null;
          setStreamingTurn(null);
          await reloadSession().catch(() => {
            // Preserve current transcript state if reload fails.
          });
          if (sawFileChange || includeQueuedChanges) {
            setDocRefreshToken((n) => n + 1);
          }
        }
      }
    },
    [session, reloadSession],
  );

  const startOnboarding = useCallback(() => {
    return sendPrompt(ONBOARDING_PROMPT, { skillIds: ['onboarding'] });
  }, [sendPrompt]);

  const stopTurn = useCallback(() => {
    activeRunRef.current?.abort();
  }, []);

  return {
    session,
    loading,
    error,
    streamingTurn,
    isStreaming: streamingTurn !== null,
    docRefreshToken,
    reloadSession,
    switchRunner,
    updateTurnStatus,
    sendPrompt,
    startOnboarding,
    stopTurn,
  };
}

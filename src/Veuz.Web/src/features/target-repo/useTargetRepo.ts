import { useEffect, useState } from 'react';
import { fetchTargetRepo, type TargetRepo } from './targetRepoApi';

export type TargetRepoState =
  | { status: 'loading' }
  | { status: 'ready'; repo: TargetRepo | null }
  | { status: 'error'; message: string };

/** Loads the Target Repo once on mount; aborts the request if the component unmounts. */
export function useTargetRepo(): TargetRepoState {
  const [state, setState] = useState<TargetRepoState>({ status: 'loading' });

  useEffect(() => {
    const controller = new AbortController();
    fetchTargetRepo(controller.signal)
      .then((repo) => setState({ status: 'ready', repo }))
      .catch((error: unknown) => {
        if (controller.signal.aborted) {
          return;
        }
        setState({ status: 'error', message: error instanceof Error ? error.message : String(error) });
      });
    return () => controller.abort();
  }, []);

  return state;
}

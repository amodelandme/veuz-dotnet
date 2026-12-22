/** Mirrors the server's `TargetRepoResponse` contract (`GET /api/target-repo`). */
export interface TargetRepo {
  name: string;
  rootPath: string;
}

/**
 * Fetches the open Target Repo. Resolves `null` when the server reports none is open
 * (launched outside a git repository); rejects on any other failure.
 */
export async function fetchTargetRepo(signal?: AbortSignal): Promise<TargetRepo | null> {
  const response = await fetch('/api/target-repo', signal ? { signal } : {});
  if (response.status === 404) {
    return null;
  }
  if (!response.ok) {
    throw new Error(`Failed to load Target Repo (HTTP ${response.status}).`);
  }
  return (await response.json()) as TargetRepo;
}

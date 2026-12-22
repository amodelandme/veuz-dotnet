/** Mirrors the server's `SessionSummaryResponse` contract. */
export interface SessionSummary {
  sessionId: string;
  activeStageId: string;
  createdAt: string;
  updatedAt: string;
}

/** Mirrors the server's `TargetRepoResponse` contract (`GET /api/target-repo`). */
export interface TargetRepo {
  name: string;
  rootPath: string;
  session?: SessionSummary | null;
}

interface ProblemDetails {
  title?: string;
  detail?: string;
}

async function readErrorMessage(response: Response, fallback: string): Promise<string> {
  try {
    const body = (await response.json()) as ProblemDetails;
    if (body.detail) {
      return body.title ? `${body.title} ${body.detail}` : body.detail;
    }
    if (body.title) {
      return body.title;
    }
  } catch {
    // Non-JSON response; fall back to HTTP status message.
  }
  return `${fallback} (HTTP ${response.status}).`;
}

async function postTargetRepo(
  endpoint: string,
  payload: unknown,
  fallbackError: string,
  signal?: AbortSignal,
): Promise<TargetRepo> {
  const response = await fetch(endpoint, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(payload),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, fallbackError));
  }
  return (await response.json()) as TargetRepo;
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

/** Opens an existing local git repository and switches the active Target Repo. */
export function openTargetRepo(path: string, signal?: AbortSignal): Promise<TargetRepo> {
  return postTargetRepo('/api/target-repo/open', { path }, 'Failed to open Target Repo', signal);
}

/** Clones a git repository into `destinationPath` and switches the active Target Repo. */
export function cloneTargetRepo(
  url: string,
  destinationPath: string,
  signal?: AbortSignal,
): Promise<TargetRepo> {
  return postTargetRepo(
    '/api/target-repo/clone',
    { url, destinationPath },
    'Failed to clone repository',
    signal,
  );
}

export interface DocSummary {
  path: string;
  name: string;
  kind: 'glossary' | 'adr' | 'doc' | string;
}

export interface DocContentResponse {
  path: string;
  content: string;
}

export interface SaveDocResponse {
  path: string;
  content: string;
  updatedAt: string;
}

export interface DocDiffResponse {
  path: string;
  diff: string;
  source: 'unsaved' | 'git' | 'untracked' | 'clean' | string;
}

export interface DocChangedEvent {
  path: string;
  changeType: string;
}

export type DocCommentAuthor = 'user' | 'agent';
export type DocCommentStatus = 'open' | 'resolved';

export interface DocCommentMessage {
  id: string;
  author: DocCommentAuthor;
  body: string;
  createdAt: string;
  sentAt?: string | null;
}

export interface DocCommentThread {
  id: string;
  docPath: string;
  blockId: string;
  headingPath?: string | null;
  blockExcerpt?: string | null;
  status: DocCommentStatus;
  messages: DocCommentMessage[];
  createdAt: string;
  updatedAt: string;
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
    // Non-JSON response.
  }
  return `${fallback} (HTTP ${response.status}).`;
}

export async function listDocs(signal?: AbortSignal): Promise<DocSummary[]> {
  const response = await fetch('/api/docs', signal ? { signal } : {});
  if (response.status === 404) {
    return [];
  }
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to list documents'));
  }
  const data = (await response.json()) as { documents: DocSummary[] };
  return data.documents;
}

export async function fetchDocContent(path: string, signal?: AbortSignal): Promise<DocContentResponse> {
  const response = await fetch(`/api/docs/content?path=${encodeURIComponent(path)}`, signal ? { signal } : {});
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to load document'));
  }
  return (await response.json()) as DocContentResponse;
}

export async function saveDocContent(
  path: string,
  content: string,
  signal?: AbortSignal,
): Promise<SaveDocResponse> {
  const response = await fetch('/api/docs/content', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ path, content }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to save document'));
  }
  return (await response.json()) as SaveDocResponse;
}

export async function fetchDocDiff(path: string, signal?: AbortSignal): Promise<DocDiffResponse> {
  const response = await fetch(`/api/docs/diff?path=${encodeURIComponent(path)}`, signal ? { signal } : {});
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to load diff'));
  }
  return (await response.json()) as DocDiffResponse;
}

export async function fetchDraftDiff(
  path: string,
  content: string,
  signal?: AbortSignal,
): Promise<DocDiffResponse> {
  const response = await fetch('/api/docs/diff', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ path, content }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to compute diff'));
  }
  return (await response.json()) as DocDiffResponse;
}

export async function fetchDocComments(
  path?: string,
  signal?: AbortSignal,
): Promise<DocCommentThread[]> {
  const url = path ? `/api/docs/comments?path=${encodeURIComponent(path)}` : '/api/docs/comments';
  const response = await fetch(url, signal ? { signal } : {});
  if (response.status === 404) {
    return [];
  }
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to load comments'));
  }
  const data = (await response.json()) as { threads?: DocCommentThread[] };
  return Array.isArray(data.threads) ? data.threads : [];
}

export async function createDocComment(
  input: {
    path: string;
    blockId: string;
    headingPath?: string;
    blockExcerpt?: string;
    body: string;
  },
  signal?: AbortSignal,
): Promise<DocCommentThread> {
  const response = await fetch('/api/docs/comments', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(input),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to create comment'));
  }
  return (await response.json()) as DocCommentThread;
}

export async function replyToDocComment(
  threadId: string,
  body: string,
  signal?: AbortSignal,
): Promise<DocCommentThread> {
  const response = await fetch(`/api/docs/comments/${encodeURIComponent(threadId)}/replies`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ body }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to reply to comment'));
  }
  return (await response.json()) as DocCommentThread;
}

export async function updateDocCommentStatus(
  threadId: string,
  status: 'open' | 'resolved',
  signal?: AbortSignal,
): Promise<DocCommentThread> {
  const response = await fetch(`/api/docs/comments/${encodeURIComponent(threadId)}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ status }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to update comment status'));
  }
  return (await response.json()) as DocCommentThread;
}

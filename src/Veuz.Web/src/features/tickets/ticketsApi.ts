import { readErrorMessage } from '../../lib/http';
import type { AgentContextReference } from '../session';

export type GitHubKanbanColumnId = 'ready' | 'blocked' | 'in-progress' | 'done';

export interface GitHubBlockerRef {
  number: number;
  title: string;
  state: string;
  url?: string | null;
}

export interface GitHubAcceptanceCriteriaSummary {
  total: number;
  completed: number;
}

export interface GitHubLeadCandidate {
  number: number;
  title: string;
  state: string;
  url?: string | null;
  totalSubIssues: number;
  completedSubIssues: number;
}

export interface GitHubLeadIssueSummary {
  number: number;
  title: string;
  state: string;
  url?: string | null;
  excerpt: string;
  labels: string[];
  totalSubIssues: number;
  completedSubIssues: number;
  acceptanceCriteria: GitHubAcceptanceCriteriaSummary;
}

export interface GitHubKanbanTicket {
  number: number;
  title: string;
  state: string;
  column: GitHubKanbanColumnId;
  url?: string | null;
  excerpt: string;
  labels: string[];
  assignees: string[];
  dependencyNumbers: number[];
  publicSeam: string;
  criteria: { text: string; completed: boolean }[];
  openBlockers: GitHubBlockerRef[];
  acceptanceCriteria: GitHubAcceptanceCriteriaSummary;
}

export interface GitHubKanbanColumns {
  ready: GitHubKanbanTicket[];
  blocked: GitHubKanbanTicket[];
  inProgress: GitHubKanbanTicket[];
  done: GitHubKanbanTicket[];
}

export interface GitWorktree {
  branch: string | null;
  path: string;
  active: boolean;
  issueNumber: number | null;
}

export interface GitHubBoardResponse {
  worktrees?: GitWorktree[] | null;
  repository: string;
  leadIssue: GitHubLeadIssueSummary | null;
  leadCandidates: GitHubLeadCandidate[];
  columns: GitHubKanbanColumns;
}

export interface KanbanColumnMetadata {
  id: GitHubKanbanColumnId;
  key: keyof GitHubKanbanColumns;
  title: string;
  emptyMessage: string;
}

/** Single source of truth for Stage 2's four canonical Kanban columns. */
export const KANBAN_COLUMNS: readonly KanbanColumnMetadata[] = [
  {
    id: 'ready',
    key: 'ready',
    title: 'Ready (Frontier)',
    emptyMessage: 'No unblocked tickets ready on the frontier.',
  },
  {
    id: 'blocked',
    key: 'blocked',
    title: 'Blocked',
    emptyMessage: 'No blocked tickets.',
  },
  {
    id: 'in-progress',
    key: 'inProgress',
    title: 'In Progress',
    emptyMessage: 'No active tickets.',
  },
  {
    id: 'done',
    key: 'done',
    title: 'Done',
    emptyMessage: '0 tickets completed.',
  },
];

export const COLUMN_TITLE_BY_ID: ReadonlyMap<GitHubKanbanColumnId, string> = new Map(
  KANBAN_COLUMNS.map((column) => [column.id, column.title]),
);

export async function fetchGitHubBoard(
  leadIssue?: number | null,
  signal?: AbortSignal,
  liveWork = false,
): Promise<GitHubBoardResponse> {
  const params = new URLSearchParams();
  if (leadIssue) params.set('leadIssue', String(leadIssue));
  if (liveWork) params.set('liveWork', 'true');
  const query = params.size ? `?${params}` : '';
  const response = await fetch(`/api/github/board${query}`, signal ? { signal } : {});
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to load GitHub Issues board'));
  }
  return (await response.json()) as GitHubBoardResponse;
}

/** Validates external GitHub URLs to prevent javascript:/data: href injection. */
export function isSafeExternalUrl(url?: string | null): url is string {
  if (!url) {
    return false;
  }
  try {
    const parsed = new URL(url);
    return parsed.protocol === 'https:' || parsed.protocol === 'http:';
  } catch {
    return false;
  }
}

/** Converts a Stage 2 Kanban ticket into a typed context chip for the universal bottom prompt bar. */
export function ticketToContextReference(
  ticket: GitHubKanbanTicket,
  repository?: string | null,
): AgentContextReference {
  const statusLabel = COLUMN_TITLE_BY_ID.get(ticket.column) ?? ticket.column;
  const summaryParts: string[] = [`Status: ${statusLabel}`];
  if (ticket.column === 'blocked' && ticket.openBlockers.length > 0) {
    summaryParts.push(`Blocked by ${ticket.openBlockers.map((b) => `#${b.number}`).join(', ')}`);
  }
  if (ticket.acceptanceCriteria.total > 0) {
    summaryParts.push(
      `Acceptance Criteria: ${ticket.acceptanceCriteria.completed}/${ticket.acceptanceCriteria.total} verified`,
    );
  }
  if (ticket.excerpt) {
    summaryParts.push(ticket.excerpt);
  }

  return {
    kind: 'ticket',
    id: String(ticket.number),
    label: `#${ticket.number}: ${ticket.title}`,
    summary: summaryParts.join(' · '),
    sourceLocation: repository ? `${repository}#${ticket.number}` : null,
  };
}

export const TRIAGE_LABELS = [
  'needs-triage', 'needs-info', 'ready-for-agent', 'ready-for-human', 'wontfix',
] as const;

export type TriageLabel = (typeof TRIAGE_LABELS)[number];

export interface TriageIssue {
  number: number;
  title: string;
  body: string;
  labels: string[];
}

export interface TriagePage {
  repository: string;
  issues: TriageIssue[];
  nextCursor?: string | null;
}

export async function fetchTriage(label: string, cursor: string, signal: AbortSignal): Promise<TriagePage> {
  const query = new URLSearchParams();
  if (label) query.set('label', label);
  if (cursor) query.set('cursor', cursor);
  const response = await fetch('/api/github/triage' + (query.size ? '?' + query : ''), { signal });
  if (!response.ok) throw new Error(await readErrorMessage(response, 'Failed to load issues'));
  return response.json();
}

export async function updateTriage(repository: string, number: number, label: TriageLabel): Promise<void> {
  const response = await fetch(`/api/github/triage/${number}`, {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ repository, label }),
  });
  if (!response.ok) throw new Error(await readErrorMessage(response, 'Failed to update triage label'));
}

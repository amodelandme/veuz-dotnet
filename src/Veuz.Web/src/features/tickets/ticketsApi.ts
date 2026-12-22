import type { AgentContextReference } from '../session';

export type GitHubKanbanColumnId = 'ready' | 'blocked' | 'in-progress' | 'done';

export interface GitHubIssueLabel {
  name: string;
  color?: string | null;
}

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
  labels: GitHubIssueLabel[];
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
  labels: GitHubIssueLabel[];
  assignees: string[];
  openBlockers: GitHubBlockerRef[];
  allBlockers: GitHubBlockerRef[];
  acceptanceCriteria: GitHubAcceptanceCriteriaSummary;
}

export interface GitHubKanbanColumns {
  ready: GitHubKanbanTicket[];
  blocked: GitHubKanbanTicket[];
  inProgress: GitHubKanbanTicket[];
  done: GitHubKanbanTicket[];
}

export interface GitHubBoardResponse {
  repository: string;
  repositoryUrl?: string | null;
  leadIssue: GitHubLeadIssueSummary | null;
  leadCandidates: GitHubLeadCandidate[];
  columns: GitHubKanbanColumns;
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

export async function fetchGitHubBoard(
  leadIssue?: number | null,
  signal?: AbortSignal,
): Promise<GitHubBoardResponse> {
  const query = leadIssue ? `?leadIssue=${encodeURIComponent(String(leadIssue))}` : '';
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

const COLUMN_STATUS_LABELS: Record<GitHubKanbanColumnId, string> = {
  ready: 'Ready (Frontier)',
  blocked: 'Blocked',
  'in-progress': 'In Progress',
  done: 'Done',
};

/** Converts a Stage 2 Kanban ticket into a typed context chip for the universal bottom prompt bar. */
export function ticketToContextReference(
  ticket: GitHubKanbanTicket,
  repository?: string | null,
): AgentContextReference {
  const summaryParts: string[] = [`Status: ${COLUMN_STATUS_LABELS[ticket.column] ?? ticket.column}`];
  if (ticket.openBlockers.length > 0) {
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

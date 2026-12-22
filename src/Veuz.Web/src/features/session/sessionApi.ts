export type AgentRunnerId = 'codex' | 'gemini';

export type AgentContextKind =
  | 'ticket'
  | 'diagnostic'
  | 'boundary-violation'
  | 'call-graph-symbol'
  | 'review-finding';

export interface AgentContextReference {
  kind: AgentContextKind;
  id: string;
  label: string;
  summary: string;
  sourceLocation?: string | null;
}

export interface TranscriptToolCall {
  toolName: string;
  summary?: string | null;
}

export interface RunnerModelRef {
  runner: string;
  model?: string | null;
}

export interface TranscriptEntry {
  id: string;
  role: 'user' | 'assistant' | string;
  runner: string;
  model?: string | null;
  text: string;
  thinking?: string | null;
  toolCalls?: TranscriptToolCall[] | null;
  changedFiles?: string[] | null;
  skillIds?: string[] | null;
  handoffFrom?: RunnerModelRef | null;
  isError?: boolean;
  status?: 'active' | 'settled' | null;
  queuedFeedbackSummary?: string | null;
  contextReference?: AgentContextReference | null;
  createdAt: string;
}

export interface OnboardingStatus {
  isGreenfield: boolean;
  hasAgentsMd: boolean;
  hasClaudeMd: boolean;
  hasGlossaryMd: boolean;
  docsDirectory?: string | null;
}

export interface QueuedChangesSummary {
  commentsCount: number;
  editsCount: number;
  queuedEditPaths: string[];
}

export interface SessionState {
  sessionId: string;
  repoName: string;
  repoRootPath: string;
  activeStageId: string;
  activeRunner: AgentRunnerId;
  activeModel?: string | null;
  lastInvokedRunner?: string | null;
  lastInvokedModel?: string | null;
  pendingHandoff: boolean;
  settledDecisions: string[];
  transcript: TranscriptEntry[];
  onboarding: OnboardingStatus;
  queuedChanges?: QueuedChangesSummary;
}

export interface AgentStreamEvent {
  kind: 'status' | 'text' | 'thinking' | 'tool_call' | 'file_change' | 'error' | 'completed' | string;
  text?: string | null;
  toolName?: string | null;
  changedFiles?: string[] | null;
  exitCode?: number | null;
  isError?: boolean;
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

export async function fetchSession(signal?: AbortSignal): Promise<SessionState | null> {
  const response = await fetch('/api/session', signal ? { signal } : {});
  if (response.status === 404) {
    return null;
  }
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to load Session'));
  }
  return (await response.json()) as SessionState;
}

export async function switchSessionRunner(
  runner: AgentRunnerId,
  model: string | null,
  signal?: AbortSignal,
): Promise<SessionState> {
  const response = await fetch('/api/session/runner', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ runner, model: model?.trim() || null }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to switch Agent Runner'));
  }
  return (await response.json()) as SessionState;
}

export async function updateTranscriptEntryStatus(
  entryId: string,
  status: 'active' | 'settled',
  signal?: AbortSignal,
): Promise<SessionState> {
  const response = await fetch(`/api/session/transcript/${encodeURIComponent(entryId)}`, {
    method: 'PATCH',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ status }),
    ...(signal ? { signal } : {}),
  });
  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to update turn status'));
  }
  return (await response.json()) as SessionState;
}

export async function streamAgentTurn(
  request: {
    runner: AgentRunnerId;
    prompt: string;
    model?: string | null;
    skillIds?: string[];
    includeQueuedChanges?: boolean;
    context?: AgentContextReference | null;
  },
  onEvent: (event: AgentStreamEvent) => void,
  signal: AbortSignal,
): Promise<void> {
  const response = await fetch('/api/agent/runs/stream', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      runner: request.runner,
      prompt: request.prompt,
      model: request.model?.trim() || null,
      skillIds: request.skillIds ?? [],
      includeQueuedChanges: request.includeQueuedChanges ?? false,
      ...(request.context ? { context: request.context } : {}),
    }),
    signal,
  });

  if (!response.ok) {
    throw new Error(await readErrorMessage(response, 'Failed to run Agent Runner'));
  }

  if (!response.body) {
    return;
  }

  const reader = response.body.getReader();
  const decoder = new TextDecoder();
  let buffer = '';

  const flushBlock = (block: string) => {
    const lines = block.split('\n');
    let eventName = 'message';
    const dataLines: string[] = [];

    for (const line of lines) {
      if (line.startsWith('event:')) {
        eventName = line.slice('event:'.length).trim();
      } else if (line.startsWith('data:')) {
        dataLines.push(line.slice('data:'.length).trim());
      }
    }

    if (dataLines.length === 0) {
      return;
    }

    try {
      const parsed = JSON.parse(dataLines.join('\n')) as Omit<AgentStreamEvent, 'kind'>;
      onEvent({ ...parsed, kind: eventName });
    } catch {
      // Ignore malformed SSE frames.
    }
  };

  while (true) {
    const { done, value } = await reader.read();
    if (done) {
      break;
    }

    buffer += decoder.decode(value, { stream: true }).replace(/\r\n/g, '\n');
    let separatorIndex = buffer.indexOf('\n\n');
    while (separatorIndex !== -1) {
      const block = buffer.slice(0, separatorIndex);
      buffer = buffer.slice(separatorIndex + 2);
      if (block.trim()) {
        flushBlock(block);
      }
      separatorIndex = buffer.indexOf('\n\n');
    }
  }

  if (buffer.trim()) {
    flushBlock(buffer);
  }
}

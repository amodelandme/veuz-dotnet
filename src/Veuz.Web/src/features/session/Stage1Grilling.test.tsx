import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../../App';
import type { DocCommentThread } from '../docs/docsApi';
import type { SessionState } from './sessionApi';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });

function createControlledSseResponse() {
  const encoder = new TextEncoder();
  let streamController: ReadableStreamDefaultController<Uint8Array> | null = null;
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      streamController = controller;
    },
  });
  return {
    response: new Response(body, {
      status: 200,
      headers: { 'Content-Type': 'text/event-stream' },
    }),
    push(frame: string) {
      streamController?.enqueue(encoder.encode(frame));
    },
    close() {
      streamController?.close();
    },
  };
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('Stage 1 structured grilling transcript, queued-changes badge, and Live Send', () => {
  it('renders settled/active Q&A turns with collapsed raw thinking & tool-call drawers and status toggle', async () => {
    let sessionState: SessionState = {
      sessionId: 'sess-grill-1',
      repoName: 'auth-service',
      repoRootPath: '/repos/auth-service',
      activeStageId: 'grill-and-adr',
      activeRunner: 'codex',
      activeModel: 'o3',
      lastInvokedRunner: 'codex',
      lastInvokedModel: 'o3',
      pendingHandoff: false,
      settledDecisions: ['Use PostgreSQL for user credentials.'],
      queuedChanges: { commentsCount: 0, editsCount: 0, queuedEditPaths: [] },
      transcript: [
        {
          id: 'u1',
          role: 'user',
          runner: 'codex',
          model: 'o3',
          text: 'How should we sign JWTs?',
          createdAt: '2026-12-22T00:00:00Z',
        },
        {
          id: 'a1',
          role: 'assistant',
          runner: 'codex',
          model: 'o3',
          text: 'Use RS256 with rotating JWKS keys.',
          thinking: 'Comparing HS256 vs RS256 across services.',
          toolCalls: [{ toolName: 'read_file', summary: 'docs/adr/0001-auth.md' }],
          status: 'settled',
          createdAt: '2026-12-22T00:00:01Z',
        },
        {
          id: 'u2',
          role: 'user',
          runner: 'codex',
          model: 'o3',
          text: 'What if Redis is unavailable during verification?',
          createdAt: '2026-12-22T00:01:00Z',
        },
        {
          id: 'a2',
          role: 'assistant',
          runner: 'codex',
          model: 'o3',
          text: 'Should we fall back to an in-memory JWKS cache?',
          thinking: 'Checking cache TTL trade-offs.',
          toolCalls: [
            { toolName: 'grep_search', summary: 'RedisTokenStore' },
            { toolName: 'command_execution', summary: 'dotnet test' },
          ],
          status: 'active',
          createdAt: '2026-12-22T00:01:02Z',
        },
      ],
      onboarding: {
        isGreenfield: false,
        hasAgentsMd: true,
        hasClaudeMd: false,
        hasGlossaryMd: true,
        docsDirectory: 'docs',
      },
    };

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/target-repo')) {
        return Promise.resolve(jsonResponse({ name: 'auth-service', rootPath: '/repos/auth-service' }));
      }
      if (url.endsWith('/api/docs')) {
        return Promise.resolve(jsonResponse({ documents: [] }));
      }
      if (url.endsWith('/api/session') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(sessionState));
      }
      if (url.endsWith('/api/session/transcript/a2') && init?.method === 'PATCH') {
        sessionState = {
          ...sessionState,
          transcript: sessionState.transcript.map((entry) =>
            entry.id === 'a2' ? { ...entry, status: 'settled' } : entry,
          ),
        };
        return Promise.resolve(jsonResponse(sessionState));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<App />);

    // Both Settled and Active status pills render on structured Q&A turns.
    expect(await screen.findByText('Use RS256 with rotating JWKS keys.')).toBeInTheDocument();
    const transcriptPanel = screen.getByLabelText(/grilling transcript|session transcript/i);
    expect(within(transcriptPanel).getByText(/^settled$/i)).toBeInTheDocument();
    expect(within(transcriptPanel).getByText(/^active$/i)).toBeInTheDocument();

    // Raw thinking + tool-call trace drawer is collapsed by default and expandable on demand.
    const traceSummary = within(transcriptPanel).getByText(/raw thinking.*2 tool calls/i);
    const traceDetails = traceSummary.closest('details');
    expect(traceDetails).not.toBeNull();
    expect(traceDetails).not.toHaveAttribute('open');

    await user.click(traceSummary);
    expect(traceDetails).toHaveAttribute('open');
    expect(within(traceDetails!).getByText('Checking cache TTL trade-offs.')).toBeInTheDocument();
    expect(within(traceDetails!).getByText('grep_search')).toBeInTheDocument();

    // User can mark an active Q&A turn as Settled.
    await user.click(within(transcriptPanel).getByRole('button', { name: /mark settled/i }));
    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/session/transcript/a2',
        expect.objectContaining({
          method: 'PATCH',
          body: JSON.stringify({ status: 'settled' }),
        }),
      );
    });
  });

  it('increments queued-changes badge for comments and raw edits, streams Live Send live, refreshes ADR on file_change, and clears queue', async () => {
    let adrContent = '# ADR-0001: Auth\n\nUse HS256.\n';
    let comments: DocCommentThread[] = [];
    let queuedEdits: string[] = [];
    let transcript: SessionState['transcript'] = [];
    const liveSse = createControlledSseResponse();
    let submittedPrompt = '';

    const buildSession = (): SessionState => ({
      sessionId: 'sess-live-1',
      repoName: 'auth-service',
      repoRootPath: '/repos/auth-service',
      activeStageId: 'grill-and-adr',
      activeRunner: 'codex',
      activeModel: 'o3',
      lastInvokedRunner: 'codex',
      lastInvokedModel: 'o3',
      pendingHandoff: false,
      settledDecisions: [],
      queuedChanges: {
        commentsCount: comments
          .filter((t) => t.status === 'open')
          .reduce((acc, t) => acc + t.messages.filter((m) => !m.sentAt).length, 0),
        editsCount: queuedEdits.length,
        queuedEditPaths: [...queuedEdits],
      },
      transcript: [...transcript],
      onboarding: {
        isGreenfield: false,
        hasAgentsMd: true,
        hasClaudeMd: false,
        hasGlossaryMd: false,
        docsDirectory: 'docs',
      },
    });

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/target-repo')) {
        return Promise.resolve(jsonResponse({ name: 'auth-service', rootPath: '/repos/auth-service' }));
      }
      if (url.endsWith('/api/docs')) {
        return Promise.resolve(
          jsonResponse({ documents: [{ path: 'docs/adr/0001-auth.md', name: '0001-auth.md', kind: 'adr' }] }),
        );
      }
      if (url.startsWith('/api/docs/content?path=') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse({ path: 'docs/adr/0001-auth.md', content: adrContent }));
      }
      if (url === '/api/docs/content' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { path: string; content: string };
        adrContent = body.content;
        if (!queuedEdits.includes(body.path)) {
          queuedEdits = [...queuedEdits, body.path];
        }
        return Promise.resolve(
          jsonResponse({ path: body.path, content: body.content, updatedAt: '2026-12-22T00:00:00Z' }),
        );
      }
      if (url.startsWith('/api/docs/comments?path=') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse({ threads: comments }));
      }
      if (url === '/api/docs/comments' && init?.method === 'POST') {
        const body = JSON.parse(String(init.body)) as {
          path: string;
          blockId: string;
          headingPath?: string;
          blockExcerpt?: string;
          body: string;
        };
        const created: DocCommentThread = {
          id: 'thr-1',
          docPath: body.path,
          blockId: body.blockId,
          headingPath: body.headingPath ?? null,
          blockExcerpt: body.blockExcerpt ?? null,
          status: 'open',
          messages: [
            {
              id: 'cm-1',
              author: 'user',
              body: body.body,
              createdAt: '2026-12-22T00:00:00Z',
              sentAt: null,
            },
          ],
          createdAt: '2026-12-22T00:00:00Z',
          updatedAt: '2026-12-22T00:00:00Z',
        };
        comments = [...comments, created];
        return Promise.resolve(jsonResponse(created, 201));
      }
      if (url.endsWith('/api/session')) {
        return Promise.resolve(jsonResponse(buildSession()));
      }
      if (url.endsWith('/api/agent/runs/stream') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body)) as { prompt: string; includeQueuedChanges?: boolean };
        submittedPrompt = body.prompt;
        return Promise.resolve(liveSse.response);
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<App />);

    // Wait for ADR preview to load.
    expect(await screen.findByText('Use HS256.')).toBeInTheDocument();

    // 1. Add an inline comment -> badge shows 1 comment · 0 edits.
    const commentButtons = screen.getAllByRole('button', { name: /comment on/i });
    const targetButton = commentButtons[1] ?? commentButtons[0];
    expect(targetButton).toBeDefined();
    await user.click(targetButton!);
    await user.type(screen.getByLabelText(/new inline comment/i), 'Switch to RS256.');
    await user.click(screen.getByRole('button', { name: /add comment/i }));

    expect(await screen.findByText(/1 comment · 0 edits queued/i)).toBeInTheDocument();

    // 2. Edit raw ADR -> badge increments to 1 comment · 1 edit.
    await user.click(screen.getByRole('tab', { name: 'Raw' }));
    const editor = screen.getByLabelText(/markdown editor/i);
    await user.clear(editor);
    await user.type(editor, '# ADR-0001: Auth\n\nUse RS256 draft.\n');

    expect(await screen.findByText(/1 comment · 1 edit queued/i)).toBeInTheDocument();

    // Switch back to Preview to observe the ADR refresh while Live Send streams.
    await user.click(screen.getByRole('tab', { name: 'Preview' }));

    // 3. Type prompt and click Live Send -> saves dirty edit and opens live SSE stream.
    await user.type(screen.getByLabelText(/^prompt$/i), 'Finalize ADR-0001 with my feedback');
    await user.click(screen.getByRole('button', { name: /live send/i }));

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/agent/runs/stream',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"includeQueuedChanges":true'),
        }),
      );
    });

    // While the stream is STILL OPEN: optimistic user turn + Stop button are visible.
    expect(await screen.findByText('Finalize ADR-0001 with my feedback')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /^stop$/i })).toBeInTheDocument();

    // Push incremental SSE frames while stream remains open.
    liveSse.push('event: thinking\ndata: {"kind":"thinking","text":"Checking RS256 details"}\n\n');
    liveSse.push('event: text\ndata: {"kind":"text","text":"Streaming live reply..."}\n\n');
    expect(await screen.findByText('Streaming live reply...')).toBeInTheDocument();

    // Simulate Agent Runner editing the ADR on disk mid-stream -> file_change refreshes ADR preview immediately.
    adrContent = '# ADR-0001: Auth\n\nUse RS256 with automatic key rotation.\n';
    liveSse.push('event: file_change\ndata: {"kind":"file_change","changedFiles":["docs/adr/0001-auth.md"]}\n\n');
    expect(await screen.findByText('Use RS256 with automatic key rotation.')).toBeInTheDocument();

    // Now persist server state and close the stream.
    comments = comments.map((t) => ({
      ...t,
      messages: t.messages.map((m) => ({ ...m, sentAt: '2026-12-22T00:05:00Z' })),
    }));
    queuedEdits = [];
    transcript = [
      {
        id: 'u-live',
        role: 'user',
        runner: 'codex',
        model: 'o3',
        text: submittedPrompt,
        queuedFeedbackSummary: '1 comment · 1 edit',
        createdAt: '2026-12-22T00:05:00Z',
      },
      {
        id: 'a-live',
        role: 'assistant',
        runner: 'codex',
        model: 'o3',
        text: 'Streaming live reply...',
        thinking: 'Checking RS256 details',
        changedFiles: ['docs/adr/0001-auth.md'],
        status: 'active',
        createdAt: '2026-12-22T00:05:01Z',
      },
    ];
    liveSse.push('event: completed\ndata: {"kind":"completed","exitCode":0}\n\n');
    liveSse.close();

    // Queue badge clears after Live Send completes, while the sent turn preserves what was batched.
    await waitFor(() => {
      expect(screen.queryByText(/1 comment · 1 edit queued/i)).not.toBeInTheDocument();
    });
    expect(screen.getByText(/batched: 1 comment · 1 edit/i)).toBeInTheDocument();
  });
});

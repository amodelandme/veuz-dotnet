import { useState } from 'react';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../../App';
import { AgentDrawerDock } from './AgentDrawerDock';
import type { AgentContextReference, SessionState } from './sessionApi';
import { useSession } from './useSession';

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

function makeBaseSession(overrides: Partial<SessionState> = {}): SessionState {
  return {
    sessionId: 'sess-dock-1',
    repoName: 'auth-service',
    repoRootPath: '/repos/auth-service',
    activeStageId: 'live-work',
    activeRunner: 'codex',
    activeModel: 'o3',
    lastInvokedRunner: 'codex',
    lastInvokedModel: 'o3',
    pendingHandoff: false,
    settledDecisions: [],
    queuedChanges: { commentsCount: 0, editsCount: 0, queuedEditPaths: [] },
    transcript: [
      {
        id: 'u0',
        role: 'user',
        runner: 'codex',
        model: 'o3',
        text: 'Earlier Stage 1 turn',
        createdAt: '2026-12-22T00:00:00Z',
      },
      {
        id: 'a0',
        role: 'assistant',
        runner: 'codex',
        model: 'o3',
        text: 'Earlier assistant summary.',
        status: 'settled',
        createdAt: '2026-12-22T00:00:01Z',
      },
    ],
    onboarding: {
      isGreenfield: false,
      hasAgentsMd: true,
      hasClaudeMd: false,
      hasGlossaryMd: true,
      docsDirectory: 'docs',
    },
    ...overrides,
  };
}

function DockTestHarness({ sampleContext }: { sampleContext: AgentContextReference }) {
  const sessionState = useSession('/repos/auth-service');
  const [selectedContext, setSelectedContext] = useState<AgentContextReference | null>(null);

  return (
    <div>
      <button type="button" onClick={() => setSelectedContext(sampleContext)}>
        Select diagnostic
      </button>
      <AgentDrawerDock
        session={sessionState.session}
        loading={sessionState.loading}
        error={sessionState.error}
        pendingUserTurn={sessionState.pendingUserTurn}
        streamingTurn={sessionState.streamingTurn}
        selectedContext={selectedContext}
        onClearContext={() => setSelectedContext(null)}
        onSwitchRunner={(runner, model) => {
          void sessionState.switchRunner(runner, model);
        }}
        onSendPrompt={sessionState.sendPrompt}
        onStopTurn={sessionState.stopTurn}
      />
    </div>
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('Universal bottom prompt bar and resizable Agent Drawer (Stages 2–5)', () => {
  it('shows the slim bottom prompt bar on Stages 2–5 only and triggers canonical handoff on runner/model switch', async () => {
    let currentSession = makeBaseSession();
    const sentPayloads: Array<{ runner: string; model: string | null; prompt: string }> = [];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/target-repo')) {
        return Promise.resolve(jsonResponse({ name: 'auth-service', rootPath: '/repos/auth-service' }));
      }
      if (url.endsWith('/api/docs')) {
        return Promise.resolve(jsonResponse({ documents: [] }));
      }
      if (url.endsWith('/api/session') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(currentSession));
      }
      if (url.endsWith('/api/session/runner') && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { runner: 'codex' | 'gemini'; model: string | null };
        currentSession = {
          ...currentSession,
          activeRunner: body.runner,
          activeModel: body.model,
          pendingHandoff: true,
        };
        return Promise.resolve(jsonResponse(currentSession));
      }
      if (url.endsWith('/api/agent/runs/stream') && init?.method === 'POST') {
        const body = JSON.parse(String(init.body)) as { runner: string; model: string | null; prompt: string };
        sentPayloads.push(body);
        const sse = createControlledSseResponse();
        sse.push('event: text\ndata: {"kind":"text","text":"Switched seamlessly to Gemini."}\n\n');
        sse.push('event: completed\ndata: {"kind":"completed","exitCode":0}\n\n');
        sse.close();
        return Promise.resolve(sse.response);
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<App />);

    // Stage 1 uses its dedicated grilling transcript panel, not the slim bottom bar.
    expect(await screen.findByText('Earlier Stage 1 turn')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /agent prompt bar/i })).not.toBeInTheDocument();

    const stageNav = screen.getByRole('navigation', { name: /stages/i });
    for (const stageName of ['Spec & Tickets', 'Live Work', 'Code Analysis', 'Final Review']) {
      await user.click(within(stageNav).getByRole('button', { name: new RegExp(stageName, 'i') }));
      const bar = screen.getByRole('region', { name: /agent prompt bar/i });
      expect(bar).toBeInTheDocument();
      expect(within(bar).getByRole('combobox', { name: /agent runner/i })).toBeInTheDocument();
    }

    // Switch runner & model from the bottom bar and confirm handoff badge + next turn payload.
    const bottomBar = screen.getByRole('region', { name: /agent prompt bar/i });
    await user.selectOptions(within(bottomBar).getByRole('combobox', { name: /agent runner/i }), 'gemini');

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/session/runner',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ runner: 'gemini', model: null }),
        }),
      );
    });
    expect(await within(bottomBar).findByText(/handoff queued/i)).toBeInTheDocument();

    const modelInput = within(bottomBar).getByRole('combobox', { name: /model/i });
    await user.type(modelInput, 'gemini-2.5-pro{Enter}');
    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/session/runner',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ runner: 'gemini', model: 'gemini-2.5-pro' }),
        }),
      );
    });

    await user.type(within(bottomBar).getByLabelText(/ask agent runner/i), 'Review PR risks');
    await user.click(within(bottomBar).getByRole('button', { name: /^send$/i }));

    await waitFor(() => {
      expect(sentPayloads).toHaveLength(1);
    });
    expect(sentPayloads[0]).toMatchObject({
      runner: 'gemini',
      model: 'gemini-2.5-pro',
      prompt: 'Review PR risks',
    });
  });

  it('attaches and removes typed context chips, serializes active chip on send, opens drawer at default height, and streams SSE live', async () => {
    const sampleChip: AgentContextReference = {
      kind: 'diagnostic',
      id: 'CS8602',
      label: 'CS8602: Dereference of a possibly null reference',
      summary: "Possible null reference argument for parameter 'payload'.",
      sourceLocation: 'src/Auth/TokenVerifier.cs:42',
    };

    const currentSession = makeBaseSession({ transcript: [] });
    const firstStream = createControlledSseResponse();
    const requestBodies: Array<Record<string, unknown>> = [];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/session')) {
        return Promise.resolve(jsonResponse(currentSession));
      }
      if (url.endsWith('/api/agent/runs/stream') && init?.method === 'POST') {
        const parsed = JSON.parse(String(init.body)) as Record<string, unknown>;
        requestBodies.push(parsed);
        if (requestBodies.length === 1) {
          return Promise.resolve(firstStream.response);
        }
        const secondStream = createControlledSseResponse();
        secondStream.push('event: text\ndata: {"kind":"text","text":"Follow-up without context chip."}\n\n');
        secondStream.push('event: completed\ndata: {"kind":"completed","exitCode":0}\n\n');
        secondStream.close();
        return Promise.resolve(secondStream.response);
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<DockTestHarness sampleContext={sampleChip} />);

    // Wait for session load.
    const promptInput = await screen.findByLabelText(/ask agent runner/i);
    await waitFor(() => {
      expect(promptInput).not.toBeDisabled();
    });

    // Attach context chip via Stage selection callback.
    await user.click(screen.getByRole('button', { name: /select diagnostic/i }));
    const bar = screen.getByRole('region', { name: /agent prompt bar/i });
    expect(within(bar).getByText('CS8602: Dereference of a possibly null reference')).toBeInTheDocument();
    expect(within(bar).getByText('src/Auth/TokenVerifier.cs:42')).toBeInTheDocument();

    // Send prompt -> drawer opens at ~40-45% viewport height and serializes context chip.
    await user.type(promptInput, 'How should we guard payload?');
    await user.click(within(bar).getByRole('button', { name: /^send$/i }));

    const drawer = await screen.findByRole('region', { name: /agent drawer/i });
    const heightMatch = drawer.style.height.match(/^(\d+(?:\.\d+)?)vh$/);
    expect(heightMatch).not.toBeNull();
    const initialVh = Number(heightMatch![1]);
    expect(initialVh).toBeGreaterThanOrEqual(40);
    expect(initialVh).toBeLessThanOrEqual(45);

    await waitFor(() => {
      expect(requestBodies).toHaveLength(1);
    });
    expect(requestBodies[0]).toMatchObject({
      runner: 'codex',
      prompt: 'How should we guard payload?',
      context: sampleChip,
    });

    // Live SSE streaming renders sanitized Markdown (no raw script injection) and tool traces while stream is open.
    firstStream.push('event: thinking\ndata: {"kind":"thinking","text":"Inspecting TokenVerifier.cs"}\n\n');
    firstStream.push(
      'event: text\ndata: {"kind":"text","text":"Use `ArgumentNullException.ThrowIfNull(payload)`.<script>alert(1)</script>"}\n\n',
    );
    expect(await within(drawer).findByText(/ArgumentNullException\.ThrowIfNull/)).toBeInTheDocument();
    expect(drawer.querySelector('script')).toBeNull();

    // Finish stream and persist turn in mock session.
    currentSession.transcript = [
      {
        id: 'u1',
        role: 'user',
        runner: 'codex',
        model: 'o3',
        text: 'How should we guard payload?',
        contextReference: sampleChip,
        createdAt: '2026-12-22T00:05:00Z',
      },
      {
        id: 'a1',
        role: 'assistant',
        runner: 'codex',
        model: 'o3',
        text: 'Use `ArgumentNullException.ThrowIfNull(payload)`.',
        thinking: 'Inspecting TokenVerifier.cs',
        createdAt: '2026-12-22T00:05:01Z',
      },
    ];
    firstStream.push('event: completed\ndata: {"kind":"completed","exitCode":0}\n\n');
    firstStream.close();

    await waitFor(() => {
      expect(within(bar).getByRole('button', { name: /^send$/i })).toBeInTheDocument();
    });

    // Remove the context chip via × and verify the next prompt omits `context`.
    await user.click(within(bar).getByRole('button', { name: /remove context/i }));
    expect(within(bar).queryByText('CS8602: Dereference of a possibly null reference')).not.toBeInTheDocument();

    await user.type(within(bar).getByLabelText(/ask agent runner/i), 'General follow-up');
    await user.click(within(bar).getByRole('button', { name: /^send$/i }));

    await waitFor(() => {
      expect(requestBodies).toHaveLength(2);
    });
    expect(requestBodies[1]).not.toHaveProperty('context');
  });

  it('resizes the Agent Drawer up to 75vh via drag handle and keyboard, and closes via × and Esc while preserving history', async () => {
    Object.defineProperty(window, 'innerHeight', { configurable: true, value: 1000 });

    const currentSession = makeBaseSession();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/session')) {
        return Promise.resolve(jsonResponse(currentSession));
      }
      if (url.endsWith('/api/agent/runs/stream') && init?.method === 'POST') {
        const sse = createControlledSseResponse();
        currentSession.transcript = [
          ...currentSession.transcript,
          {
            id: 'u-new',
            role: 'user',
            runner: 'codex',
            model: 'o3',
            text: 'Check coupling metrics',
            createdAt: '2026-12-22T00:10:00Z',
          },
          {
            id: 'a-new',
            role: 'assistant',
            runner: 'codex',
            model: 'o3',
            text: 'Stability is 0.75 across 4 edges.',
            createdAt: '2026-12-22T00:10:01Z',
          },
        ];
        sse.push('event: text\ndata: {"kind":"text","text":"Stability is 0.75 across 4 edges."}\n\n');
        sse.push('event: completed\ndata: {"kind":"completed","exitCode":0}\n\n');
        sse.close();
        return Promise.resolve(sse.response);
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(
      <DockTestHarness
        sampleContext={{
          kind: 'call-graph-symbol',
          id: 'TokenVerifier',
          label: 'TokenVerifier',
          summary: '3 outgoing, 1 incoming',
        }}
      />,
    );

    const promptInput = await screen.findByLabelText(/ask agent runner/i);
    await waitFor(() => {
      expect(promptInput).not.toBeDisabled();
    });

    // Open drawer by sending a prompt.
    await user.type(promptInput, 'Check coupling metrics');
    await user.click(screen.getByRole('button', { name: /^send$/i }));

    const drawer = await screen.findByRole('region', { name: /agent drawer/i });
    expect(await within(drawer).findByText('Stability is 0.75 across 4 edges.')).toBeInTheDocument();
    expect(within(drawer).getByText('Earlier assistant summary.')).toBeInTheDocument();

    // Drag resize handle upward by 200px (20vh) -> 42vh + 20vh = 62vh; then drag 500px -> clamped to 75vh.
    const handle = within(drawer).getByRole('button', { name: /resize agent drawer/i });
    fireEvent.pointerDown(handle, { button: 0, clientY: 580, pointerId: 1 });
    fireEvent.pointerMove(window, { clientY: 380, pointerId: 1 });
    expect(drawer.style.height).toBe('62vh');

    fireEvent.pointerMove(window, { clientY: 50, pointerId: 1 });
    expect(drawer.style.height).toBe('75vh');
    fireEvent.pointerUp(window, { pointerId: 1 });

    // Keyboard resize (ArrowDown reduces height by 5vh -> 70vh).
    handle.focus();
    await user.keyboard('{ArrowDown}');
    expect(drawer.style.height).toBe('70vh');

    // Close via × button -> returns to slim bar.
    await user.click(within(drawer).getByRole('button', { name: /close agent drawer/i }));
    expect(screen.queryByRole('region', { name: /agent drawer/i })).not.toBeInTheDocument();

    // Reopen drawer via slim bar toggle -> history is preserved!
    await user.click(screen.getByRole('button', { name: /open agent drawer/i }));
    const reopened = await screen.findByRole('region', { name: /agent drawer/i });
    expect(within(reopened).getByText('Earlier assistant summary.')).toBeInTheDocument();
    expect(within(reopened).getByText('Stability is 0.75 across 4 edges.')).toBeInTheDocument();

    // Dismiss via Escape key -> closes back to slim bar without losing history.
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('region', { name: /agent drawer/i })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /open agent drawer/i }));
    expect(await screen.findByText('Stability is 0.75 across 4 edges.')).toBeInTheDocument();
  });

  it('surfaces runner-switch errors while collapsed and cleans up active drag listeners when Esc closes the drawer mid-drag', async () => {
    Object.defineProperty(window, 'innerHeight', { configurable: true, value: 1000 });

    const currentSession = makeBaseSession();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/session') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(currentSession));
      }
      if (url.endsWith('/api/session/runner') && init?.method === 'PUT') {
        return Promise.resolve(
          jsonResponse(
            { title: 'Invalid model identifier.', detail: "Model names must not start with '-'." },
            400,
          ),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(
      <DockTestHarness
        sampleContext={{
          kind: 'review-finding',
          id: 'rf-1',
          label: 'Missing null guard',
          summary: 'Validate input.',
        }}
      />,
    );

    const bar = await screen.findByRole('region', { name: /agent prompt bar/i });
    const modelInput = await within(bar).findByRole('combobox', { name: /model/i });
    await user.clear(modelInput);
    await user.type(modelInput, '--bad-flag{Enter}');

    // Error alert must be visible even while the Agent Drawer remains closed.
    expect(await screen.findByRole('alert')).toHaveTextContent(/invalid model identifier/i);
    expect(screen.queryByRole('region', { name: /agent drawer/i })).not.toBeInTheDocument();

    // Open drawer, start dragging the resize handle, press Esc mid-drag, then fire pointermove.
    await user.click(within(bar).getByRole('button', { name: /open agent drawer/i }));
    const drawer = await screen.findByRole('region', { name: /agent drawer/i });
    const handle = within(drawer).getByRole('button', { name: /resize agent drawer/i });

    fireEvent.pointerDown(handle, { button: 0, clientY: 580, pointerId: 7 });
    fireEvent.pointerMove(window, { clientY: 480, pointerId: 7 });
    expect(drawer.style.height).toBe('52vh');

    // Dismiss via Esc while pointer is still held -> cancels drag & detaches window listeners.
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('region', { name: /agent drawer/i })).not.toBeInTheDocument();

    // Subsequent pointermove events must NOT mutate drawer height behind the scenes.
    fireEvent.pointerMove(window, { clientY: 100, pointerId: 7 });
    fireEvent.pointerUp(window, { pointerId: 7 });

    await user.click(within(bar).getByRole('button', { name: /open agent drawer/i }));
    const reopened = await screen.findByRole('region', { name: /agent drawer/i });
    expect(reopened.style.height).toBe('52vh');
  });
});

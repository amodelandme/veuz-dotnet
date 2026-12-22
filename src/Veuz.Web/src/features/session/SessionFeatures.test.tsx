import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../../App';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });

function sseResponse(frames: string[]): Response {
  const encoder = new TextEncoder();
  const body = new ReadableStream<Uint8Array>({
    start(controller) {
      for (const frame of frames) {
        controller.enqueue(encoder.encode(frame));
      }
      controller.close();
    },
  });
  return new Response(body, {
    status: 200,
    headers: { 'Content-Type': 'text/event-stream' },
  });
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('Session runner switch, transcript, and greenfield onboarding', () => {
  it('switches Agent Runner and model and displays the queued handoff badge', async () => {
    const sessionState = {
      sessionId: 'sess-1',
      repoName: 'acme-api',
      repoRootPath: '/repos/acme-api',
      activeStageId: 'grill-and-adr',
      activeRunner: 'codex',
      activeModel: 'o3',
      lastInvokedRunner: 'codex',
      lastInvokedModel: 'o3',
      pendingHandoff: false,
      settledDecisions: [],
      transcript: [
        {
          id: 't1',
          role: 'user',
          runner: 'codex',
          model: 'o3',
          text: 'Initial architecture prompt',
          createdAt: '2026-12-21T00:00:00Z',
        },
        {
          id: 't2',
          role: 'assistant',
          runner: 'codex',
          model: 'o3',
          text: 'Let us use minimal APIs.',
          toolCalls: [{ toolName: 'command_execution', summary: 'dotnet test' }],
          changedFiles: ['src/Program.cs'],
          handoffFrom: null,
          createdAt: '2026-12-21T00:00:01Z',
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
        return Promise.resolve(jsonResponse({ name: 'acme-api', rootPath: '/repos/acme-api' }));
      }
      if (url.endsWith('/api/docs')) {
        return Promise.resolve(jsonResponse({ documents: [] }));
      }
      if (url.endsWith('/api/session') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(sessionState));
      }
      if (url.endsWith('/api/session/runner') && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { runner: string; model: string | null };
        return Promise.resolve(
          jsonResponse({
            ...sessionState,
            activeRunner: body.runner,
            activeModel: body.model,
            pendingHandoff: true,
          }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<App />);

    expect(await screen.findByText('Initial architecture prompt')).toBeInTheDocument();
    expect(screen.getByText('Let us use minimal APIs.')).toBeInTheDocument();
    expect(screen.getByText('command_execution')).toBeInTheDocument();
    expect(screen.getByText('src/Program.cs')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /greenfield onboarding/i })).not.toBeInTheDocument();
    expect(screen.getByLabelText(/detected repo files/i)).toHaveTextContent('AGENTS.md');
    expect(screen.getByLabelText(/detected repo files/i)).toHaveTextContent('GLOSSARY.md');

    const header = screen.getByRole('banner');
    await user.selectOptions(within(header).getByRole('combobox', { name: /agent runner/i }), 'gemini');

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/session/runner',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ runner: 'gemini', model: null }),
        }),
      );
    });
    expect(await within(header).findByText(/handoff queued/i)).toBeInTheDocument();

    const modelInput = within(header).getByRole('combobox', { name: /model/i });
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
  });

  it('surfaces the onboarding banner on a greenfield repo and invokes the bundled onboarding Skill', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/target-repo')) {
        return Promise.resolve(jsonResponse({ name: 'fresh-repo', rootPath: '/repos/fresh-repo' }));
      }
      if (url.endsWith('/api/docs')) {
        return Promise.resolve(jsonResponse({ documents: [] }));
      }
      if (url.endsWith('/api/session')) {
        return Promise.resolve(
          jsonResponse({
            sessionId: 'sess-2',
            repoName: 'fresh-repo',
            repoRootPath: '/repos/fresh-repo',
            activeStageId: 'grill-and-adr',
            activeRunner: 'codex',
            activeModel: null,
            pendingHandoff: false,
            settledDecisions: [],
            transcript: [],
            onboarding: {
              isGreenfield: true,
              hasAgentsMd: false,
              hasClaudeMd: false,
              hasGlossaryMd: false,
              docsDirectory: null,
            },
          }),
        );
      }
      if (url.endsWith('/api/agent/runs/stream') && init?.method === 'POST') {
        return Promise.resolve(
          sseResponse([
            'event: text\ndata: {"kind":"text","text":"Let us set up AGENTS.md."}\n\n',
            'event: completed\ndata: {"kind":"completed","exitCode":0}\n\n',
          ]),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<App />);

    const banner = await screen.findByRole('region', { name: /greenfield onboarding/i });
    await user.click(within(banner).getByRole('button', { name: /start onboarding/i }));

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/agent/runs/stream',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"onboarding"'),
        }),
      );
    });
  });
});

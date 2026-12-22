import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { App } from '../../App';
import { TicketsStage } from './TicketsStage';
import type { GitHubBoardResponse } from './ticketsApi';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' },
  });

function makeBoard(overrides: Partial<GitHubBoardResponse> = {}): GitHubBoardResponse {
  return {
    repository: 'acme/auth-service',
    leadIssue: {
      number: 100,
      title: 'Token-Based Authentication Service',
      state: 'open',
      url: 'https://github.com/acme/auth-service/issues/100',
      excerpt: 'Implement asymmetric RS256 token verification, Redis caching, and role permissions.',
      labels: ['to-spec', 'ready-for-agent'],
      totalSubIssues: 5,
      completedSubIssues: 1,
      acceptanceCriteria: { total: 7, completed: 2 },
    },
    leadCandidates: [
      {
        number: 100,
        title: 'Token-Based Authentication Service',
        state: 'open',
        url: 'https://github.com/acme/auth-service/issues/100',
        totalSubIssues: 5,
        completedSubIssues: 1,
      },
      {
        number: 200,
        title: 'Observability Rollout',
        state: 'open',
        url: 'https://github.com/acme/auth-service/issues/200',
        totalSubIssues: 2,
        completedSubIssues: 0,
      },
    ],
    columns: {
      ready: [
        {
          number: 101,
          title: 'Define Auth Schema',
          state: 'open',
          column: 'ready',
          url: 'https://github.com/acme/auth-service/issues/101',
          excerpt: 'Define token payload, user schema, and database migration boundary.',
          labels: ['tracer-bullet'],
          publicSeam: 'POST /tokens',
          criteria: [
            { text: 'Schema record defined', completed: true },
            { text: 'Migration tests green', completed: false },
          ],
          dependencyNumbers: [99],
          assignees: ['agent-bot'],
          openBlockers: [],
          acceptanceCriteria: { total: 2, completed: 1 },
        },
      ],
      blocked: [
        {
          number: 103,
          title: 'DB Migration',
          state: 'open',
          column: 'blocked',
          url: 'https://github.com/acme/auth-service/issues/103',
          dependencyNumbers: [101],
          publicSeam: '',
          criteria: [],
          excerpt: 'Create migration scripts for auth_tokens.',
          labels: [],
          assignees: [],
          openBlockers: [{ number: 101, title: 'Define Auth Schema', state: 'open' }],
          acceptanceCriteria: { total: 0, completed: 0 },
        },
        {
          number: 105,
          title: 'Posting Service',
          state: 'open',
          column: 'blocked',
          url: 'https://github.com/acme/auth-service/issues/105',
          dependencyNumbers: [101, 103],
          publicSeam: '',
          criteria: [],
          excerpt: 'Integrate posting queue boundary with decoded token payload.',
          labels: [],
          assignees: [],
          openBlockers: [
            { number: 101, title: 'Define Auth Schema', state: 'open' },
            { number: 103, title: 'DB Migration', state: 'open' },
          ],
          acceptanceCriteria: { total: 3, completed: 0 },
        },
      ],
      inProgress: [
        {
          number: 102,
          title: 'JWT Core Setup',
          state: 'open',
          column: 'in-progress',
          url: 'https://github.com/acme/auth-service/issues/102',
          dependencyNumbers: [],
          publicSeam: '',
          criteria: [],
          excerpt: 'Configure RS256 token generation and verification.',
          labels: ['in-progress'],
          assignees: ['octocat'],
          openBlockers: [],
          acceptanceCriteria: { total: 2, completed: 0 },
        },
      ],
      done: [
        {
          number: 99,
          title: 'Bootstrap Auth Project',
          state: 'closed',
          column: 'done',
          url: 'https://github.com/acme/auth-service/issues/99',
          dependencyNumbers: [],
          publicSeam: '',
          criteria: [],
          excerpt: 'Initial scaffold.',
          labels: [],
          assignees: [],
          openBlockers: [],
          acceptanceCriteria: { total: 1, completed: 1 },
        },
      ],
    },
    ...overrides,
  };
}

async function openTickets() {
  const board = makeBoard();
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url.endsWith('/api/target-repo')) {
        return Promise.resolve(jsonResponse({ name: 'auth-service', rootPath: '/repos/auth-service' }));
      }
      if (url.endsWith('/api/session')) {
        return Promise.resolve(
          jsonResponse({
            sessionId: 'sess-1',
            repoName: 'auth-service',
            repoRootPath: '/repos/auth-service',
            activeStageId: 'spec-and-tickets',
            activeRunner: 'codex',
            activeModel: 'o3',
            lastInvokedRunner: 'codex',
            lastInvokedModel: 'o3',
            pendingHandoff: false,
            settledDecisions: [],
            transcript: [],
            onboarding: {
              isGreenfield: false,
              hasAgentsMd: true,
              hasClaudeMd: false,
              hasGlossaryMd: true,
              docsDirectory: 'docs',
            },
          }),
        );
      }
      if (url.includes('/api/github/board')) {
        return Promise.resolve(jsonResponse({
          ...board,
          worktrees: url.includes('liveWork=true')
            ? [{ active: true, branch: 'feat/101-auth', path: '/repos/auth-service', issueNumber: 101 }]
            : null,
        }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    }),
  );

  render(<App />);
  await screen.findByText('auth-service');
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('Stage 2 (Spec & Tickets): Lead Banner, 4-column Kanban, and context chip selection', () => {
  it('renders the Lead Issue banner and 4-column Kanban with frontier and blocker badges', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() => Promise.resolve(jsonResponse(makeBoard()))),
    );

    render(
      <TicketsStage
        repoKey="/repos/auth-service"
        selectedContext={null}
        onSelectContext={vi.fn()}
      />,
    );

    // Lead Issue Banner
    const banner = await screen.findByRole('region', { name: /lead issue/i });
    expect(within(banner).getByText(/Lead Issue #100: Token-Based Authentication Service/i)).toBeInTheDocument();
    expect(within(banner).getByText('1 / 5 sub-tickets done')).toBeInTheDocument();
    expect(within(banner).getByText('7 Acceptance Criteria · 2 Verified')).toBeInTheDocument();
    expect(within(banner).getByText(/Implement asymmetric RS256 token verification/i)).toBeInTheDocument();
    const progress = within(banner).getByRole('progressbar', { name: /sub-tickets completion/i });
    expect(progress).toHaveAttribute('value', '1');
    expect(progress).toHaveAttribute('max', '5');

    // 4 Kanban columns
    const readyCol = screen.getByRole('region', { name: /Ready \(Frontier\)/i });
    const blockedCol = screen.getByRole('region', { name: /^Blocked/i });
    const inProgressCol = screen.getByRole('region', { name: /In Progress/i });
    const doneCol = screen.getByRole('region', { name: /^Done/i });

    expect(within(readyCol).getByText('#101')).toBeInTheDocument();
    expect(within(readyCol).getByText('Define Auth Schema')).toBeInTheDocument();
    expect(within(readyCol).getByText('Assignee: agent-bot')).toBeInTheDocument();
    expect(within(readyCol).getByText('1/2 criteria')).toBeInTheDocument();

    expect(within(blockedCol).getByText('DB Migration')).toBeInTheDocument();
    expect(within(blockedCol).getByText('Blocked by #101')).toBeInTheDocument();
    expect(within(blockedCol).getByText('Posting Service')).toBeInTheDocument();
    expect(within(blockedCol).getByText('Blocked by #101, #103')).toBeInTheDocument();

    expect(within(inProgressCol).getByText('JWT Core Setup')).toBeInTheDocument();
    expect(within(inProgressCol).getByText('Assignee: octocat')).toBeInTheDocument();

    expect(within(doneCol).getByText('Bootstrap Auth Project')).toBeInTheDocument();
    expect(within(doneCol).queryByText(/Blocked by/i)).not.toBeInTheDocument();
  });

  it('attaches and toggles a clicked ticket card as the active context chip in the universal bottom prompt bar', async () => {
    const user = userEvent.setup();
    await openTickets();

    // Navigate to Stage 2: Spec & Tickets
    const stageNav = screen.getByRole('navigation', { name: /stages/i });
    await user.click(within(stageNav).getByRole('button', { name: /Spec & Tickets/i }));

    // Click a Blocked ticket card (#103 DB Migration)
    const ticketButton = await screen.findByRole('button', { name: /#103.*DB Migration/i });
    await user.click(ticketButton);

    expect(ticketButton).toHaveAttribute('aria-pressed', 'true');

    // Bottom prompt bar shows the attached Ticket context chip
    const promptBar = screen.getByRole('region', { name: /agent prompt bar/i });
    expect(within(promptBar).getByText('Ticket')).toBeInTheDocument();
    expect(within(promptBar).getByText('#103: DB Migration')).toBeInTheDocument();

    // Clicking the selected card again toggles selection off cleanly
    await user.click(ticketButton);
    expect(ticketButton).toHaveAttribute('aria-pressed', 'false');
    expect(within(promptBar).queryByText('#103: DB Migration')).not.toBeInTheDocument();

    // Re-select and dismiss via the chip's × remove button
    await user.click(ticketButton);
    expect(ticketButton).toHaveAttribute('aria-pressed', 'true');
    await user.click(within(promptBar).getByRole('button', { name: /Remove context #103: DB Migration/i }));
    expect(within(promptBar).queryByText('#103: DB Migration')).not.toBeInTheDocument();
    expect(ticketButton).toHaveAttribute('aria-pressed', 'false');
  });

  it('switches Lead Issue when a different candidate is selected and retries on error', async () => {
    const requestedUrls: string[] = [];
    let shouldFail = true;

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = input instanceof Request ? input.url : input.toString();
        requestedUrls.push(url);
        if (shouldFail) {
          shouldFail = false;
          return Promise.resolve(
            jsonResponse({ title: 'GitHub CLI is not authenticated.', detail: 'Run gh auth login.' }, 502),
          );
        }
        if (url.includes('leadIssue=200')) {
          return Promise.resolve(
            jsonResponse(
              makeBoard({
                leadIssue: {
                  number: 200,
                  title: 'Observability Rollout',
                  state: 'open',
                  url: 'https://github.com/acme/auth-service/issues/200',
                  excerpt: 'Add OpenTelemetry traces.',
                  labels: [],
                  totalSubIssues: 2,
                  completedSubIssues: 0,
                  acceptanceCriteria: { total: 3, completed: 0 },
                },
              }),
            ),
          );
        }
        return Promise.resolve(jsonResponse(makeBoard()));
      }),
    );

    const user = userEvent.setup();
    render(
      <TicketsStage
        repoKey="/repos/auth-service"
        selectedContext={null}
        onSelectContext={vi.fn()}
      />,
    );

    // Initial failure surfaces ProblemDetails alert with Retry
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(/GitHub CLI is not authenticated/i);

    await user.click(screen.getByRole('button', { name: /Retry/i }));
    await screen.findByText(/Lead Issue #100: Token-Based Authentication Service/i);

    // Switch Lead Issue via selector
    const selector = screen.getByRole('combobox', { name: /Lead Issue/i });
    await user.selectOptions(selector, '200');

    expect(await screen.findByText(/Lead Issue #200: Observability Rollout/i)).toBeInTheDocument();
    expect(requestedUrls.some((url) => url.includes('/api/github/board?leadIssue=200'))).toBe(true);
  });

  it('shows a clear empty state when no Lead Issue with sub-issues exists', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(() =>
        Promise.resolve(
          jsonResponse({
            repository: 'acme/empty-repo',
            leadIssue: null,
            leadCandidates: [],
            columns: { ready: [], blocked: [], inProgress: [], done: [] },
          }),
        ),
      ),
    );

    render(
      <TicketsStage
        repoKey="/repos/empty-repo"
        selectedContext={null}
        onSelectContext={vi.fn()}
      />,
    );

    expect(await screen.findByText(/No Lead Issue with sub-issues found/i)).toBeInTheDocument();
  });
});

it('opens Live Work with horizontal dependencies, filters the graph and attaches inspector details', async () => {
  const user = userEvent.setup();
  await openTickets();
  const nav = within(screen.getByRole('navigation', { name: /stages/i }));
  await user.click(nav.getByRole('button', { name: /Live Work/i }));
  const graph = within(await screen.findByRole('region', { name: /ticket graph/i }));
  const node = (name: RegExp) => graph.getByRole('button', { name });
  expect(graph.getByLabelText('#99 blocks #101')).toBeInTheDocument();
  expect(graph.getByLabelText('#101 blocks #103')).toBeInTheDocument();
  expect(parseFloat(node(/DB Migration/).style.left)).toBeGreaterThan(
    parseFloat(node(/Define Auth Schema/).style.left),
  );
  await user.click(node(/^Blocked$/));
  expect(graph.queryByText('Define Auth Schema')).toBeNull();
  expect(graph.queryByLabelText('#101 blocks #103')).toBeNull();
  const search = graph.getByRole('searchbox');
  await user.type(search, 'migration');
  expect(node(/DB Migration/)).toBeVisible();
  expect(graph.queryByText('Posting Service')).toBeNull();
  await user.clear(search);
  await user.click(node(/^Tracer Bullet$/));
  expect(graph.queryByText('DB Migration')).toBeNull();
  await user.click(node(/Define Auth Schema/));
  const inspector = within(screen.getByRole('complementary', { name: 'Ticket Inspector' }));
  expect(inspector.getByText('Ready (Frontier)')).toBeVisible();
  expect(inspector.getByText('POST /tokens')).toBeVisible();
  expect(inspector.getByRole('checkbox', { name: 'Schema record defined' })).toBeChecked();
  expect(inspector.getByRole('checkbox', { name: 'Migration tests green' })).not.toBeChecked();
  expect(inspector.getByText('feat/101-auth')).toBeVisible();
  expect(inspector.getByText('/repos/auth-service')).toBeVisible();
  const bar = within(screen.getByRole('region', { name: /agent prompt bar/i }));
  expect(bar.getByTitle(/POST \/tokens.*Schema record defined.*Migration tests green/s)).toBeVisible();
  await user.click(bar.getByRole('button', { name: /Remove context/i }));
  await user.click(inspector.getByRole('button', { name: 'Ask Agent' }));
  expect(bar.getByText('#101: Define Auth Schema')).toBeVisible();
});

it('keeps the chosen Lead Issue when switching to Live Work and distinguishes unrelated checkouts', async () => {
  const user = userEvent.setup();
  await openTickets();
  const nav = within(screen.getByRole('navigation', { name: /stages/i }));
  await user.click(nav.getByRole('button', { name: /Spec & Tickets/i }));
  await user.selectOptions(await screen.findByRole('combobox', { name: /Lead Issue/i }), '200');
  await user.click(nav.getByRole('button', { name: /Live Work/i }));
  await user.click(await screen.findByRole('button', { name: /DB Migration/ }));
  expect(fetch).toHaveBeenCalledWith('/api/github/board?leadIssue=200&liveWork=true', expect.anything());
  const inspector = within(screen.getByRole('complementary', { name: 'Ticket Inspector' }));
  expect(inspector.getByText('No branch matched #103.')).toBeVisible();
  expect(inspector.getByText('Blocked by #101')).toBeVisible();
  expect(inspector.getByText('No criteria listed.')).toBeVisible();
  await user.click(nav.getByRole('button', { name: /Final Review/i }));
  expect(fetch).toHaveBeenCalledWith('/api/review?leadIssue=200', expect.anything());
});

it('distinguishes unavailable Git inspection from a checkout without a ticket match', async () => {
  const user = userEvent.setup();
  vi.stubGlobal('fetch', vi.fn(async () => jsonResponse(makeBoard({ worktrees: null }))));
  render(
    <TicketsStage
      liveWork
      repoKey="/repos/auth-service"
      selectedContext={null}
      onSelectContext={vi.fn()}
    />,
  );
  await user.click(await screen.findByRole('button', { name: /Define Auth Schema/ }));
  expect(screen.getByText(/Git inspection unavailable/)).toBeVisible();
  expect(screen.queryByText(/No branch matched/)).toBeNull();
});

it('filters Triage independently of a lead, renders safe Markdown and attaches issue context', async () => {
  const user = userEvent.setup();
  const select = vi.fn();
  const issue = {
    number: 42, title: 'Crash', labels: ['needs-info'],
    body: '**Steps** [bad](javascript:alert) <img src=x onerror=alert(1)>',
  };
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url === '/api/github/board') return jsonResponse(makeBoard({ leadIssue: null }));
    return jsonResponse({
      repository: 'acme/app',
      issues: url === '/api/github/triage?label=needs-info' ? [issue] : [],
    });
  }));
  render(<TicketsStage repoKey="app" selectedContext={null} onSelectContext={select} />);
  await user.click(screen.getByRole('button', { name: 'Triage' }));
  await screen.findByText(/No open issues/);
  const filter = screen.getByLabelText('Filter by label');
  expect(within(filter).getAllByRole('option').map(option => option.textContent)).toEqual([
    'All open issues', 'needs-triage', 'needs-info', 'ready-for-agent', 'ready-for-human', 'wontfix',
  ]);
  await user.selectOptions(filter, 'needs-info');
  await user.click(await screen.findByRole('button', { name: /#42.*Crash/ }));
  expect(screen.getByText('Steps').tagName).toBe('STRONG');
  expect(screen.queryByRole('link', { name: 'bad' })).toBeNull();
  expect(document.querySelector('img[onerror]')).toBeNull();
  expect(select).toHaveBeenCalledWith(expect.objectContaining({
    kind: 'ticket', id: '42', label: '#42: Crash', sourceLocation: 'acme/app#42',
  }));
  await user.click(screen.getByRole('button', { name: 'Kanban' }));
  expect(await screen.findByText(/No Lead Issue/)).toBeInTheDocument();
});

it('applies a canonical label and reloads the current triage filter', async () => {
  const user = userEvent.setup();
  const issue = { number: 7, title: 'Broken login', body: '', labels: ['needs-triage'] };
  let changed = false;
  const request = vi.fn(async (url: string, options?: RequestInit) => {
    if (url === '/api/github/board') return jsonResponse(makeBoard());
    if (url === '/api/github/triage/7' && options?.method === 'PUT') {
      changed = true;
      return new Response(null, { status: 204 });
    }
    return jsonResponse({ repository: 'acme/app', issues: changed ? [] : [issue] });
  });
  vi.stubGlobal('fetch', request);
  render(<TicketsStage repoKey="app" selectedContext={null} onSelectContext={vi.fn()} />);
  await user.click(screen.getByRole('button', { name: 'Triage' }));
  await user.click(await screen.findByRole('button', { name: /Broken login/ }));
  await user.selectOptions(screen.getByLabelText('Triage label'), 'ready-for-human');
  await user.click(screen.getByRole('button', { name: 'Apply label' }));
  expect(await screen.findByText(/No open issues/)).toBeInTheDocument();
  expect(request).toHaveBeenCalledWith('/api/github/triage/7', expect.objectContaining({
    method: 'PUT', body: JSON.stringify({ repository: 'acme/app', label: 'ready-for-human' }),
  }));
  expect(request).toHaveBeenLastCalledWith('/api/github/triage?label=needs-triage', expect.anything());
});

it('loads Live Work from Triage and keeps the view switcher in Stage 2', async () => {
  const user = userEvent.setup();
  vi.stubGlobal('fetch', vi.fn(async (url: string) => {
    if (url.startsWith('/api/github/triage')) return jsonResponse({ repository: 'acme/app', issues: [] });
    return jsonResponse(makeBoard());
  }));
  const props = { repoKey: 'app', selectedContext: null, onSelectContext: vi.fn() };
  const { rerender } = render(<TicketsStage {...props} />);
  await user.click(screen.getByRole('button', { name: 'Triage' }));
  await screen.findByText(/No open issues/);

  rerender(<TicketsStage {...props} liveWork />);
  expect(await screen.findByRole('region', { name: /ticket graph/i })).toBeVisible();
  expect(screen.queryByRole('group', { name: 'Issue view' })).toBeNull();
  expect(fetch).toHaveBeenLastCalledWith('/api/github/board?liveWork=true', expect.anything());

  rerender(<TicketsStage {...props} />);
  expect(await screen.findByText(/No open issues/)).toBeVisible();
});

it('streams TDD results and attaches failure details to the inspected ticket', async () => {
  const user = userEvent.setup();
  await openTickets();
  await user.click(screen.getByRole('button', { name: /Live Work/i }));
  await user.click(await screen.findByRole('button', { name: /Define Auth Schema/ }));
  const events = [
    { status: 'progress', output: 'Building Tiny' },
    { status: 'passed', name: 'Tests.Valid' },
    { status: 'failed', name: 'Tests.Invalid', output: 'Expected 401, got 200' },
    { status: 'complete' },
  ];
  let stream!: ReadableStreamDefaultController<Uint8Array>;
  vi.mocked(fetch).mockResolvedValueOnce(new Response(new ReadableStream({
    start(controller) { stream = controller; },
  })));
  const send = (event: unknown) => stream.enqueue(new TextEncoder().encode(`data: ${JSON.stringify(event)}\n\n`));
  await user.click(screen.getByRole('button', { name: 'Run Tests' }));
  send({ status: 'live', outcome: 'failed', name: 'Tests.Invalid' });
  expect(await screen.findByText('1 total · 0 passing · 1 failing')).toBeVisible();
  events.forEach(send);
  stream.close();
  expect(await screen.findByText('2 total · 1 passing · 1 failing')).toBeVisible();
  expect(screen.getByText(/passed.*Tests.Valid/i)).toBeVisible();
  expect(screen.getByText('Expected 401, got 200')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Ask Agent' }));
  expect(screen.getByTitle(/1 failing.*Tests.Invalid.*Expected 401.*POST \/tokens/s)).toBeVisible();
});

import { act, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, it, vi } from 'vitest';
import { App } from '../../App';

afterEach(() => vi.unstubAllGlobals());

async function openStage() {
  const user = userEvent.setup();
  let source: EventTarget;
  vi.stubGlobal('EventSource', class extends EventTarget {
    constructor(url: string) {
      super();
      if (url.startsWith('/api/analysis/events')) source = this;
    }
    close() {}
  });
  vi.stubGlobal('fetch', async (url: string) => {
    if (url === '/api/target-repo') return Response.json({ name: 'Tiny', rootPath: '/tiny' });
    if (url === '/api/session') return Response.json({
      sessionId: 'test', activeRunner: 'codex', transcript: [], settledDecisions: [],
      onboarding: { hasAgentsMd: true, hasClaudeMd: false, hasGlossaryMd: false, isGreenfield: false },
    });
    return new Response(null, { status: 404 });
  });
  render(<App />);
  await screen.findByText('Tiny');
  await user.click(screen.getByRole('button', { name: /code analysis/i }));
  return {
    user,
    emit(status: string, findings: unknown[] = []) {
      act(() => {
        source.dispatchEvent(new MessageEvent('message', { data: JSON.stringify({ status, findings }) }));
      });
    },
  };
}

it('shows loading until the analyzer reports N/A', async () => {
  const { emit } = await openStage();
  emit('loading');
  expect(screen.getByText(/loading code analysis/i)).toBeVisible();
  emit('notApplicable');
  expect(screen.getByText(/N\/A/)).toBeVisible();
  expect(screen.queryByText(/loading code analysis/i)).toBeNull();
});

it('filters the diff and attaches diagnostics and unused symbols to the prompt bar', async () => {
  const { user, emit } = await openStage();
  emit('ready', [
    { id: 'finding-0', code: 'CS0029', severity: 'error', category: 'compiler', message: 'Cannot convert', sourceLocation: 'A.cs:2:30' },
    { id: 'finding-1', code: 'VEUZ001', severity: 'warning', category: 'unused', message: 'Unused method', sourceLocation: 'B.cs:1:9' },
    { id: 'finding-2', code: 'CA1822', severity: 'warning', category: 'analyzer', message: 'Make static', sourceLocation: 'A.cs:4:8' },
  ]);
  await user.click(screen.getByRole('button', { name: /CS0029.*Cannot convert.*A.cs:2:30/ }));
  expect(screen.getByRole('button', { name: /remove context CS0029/i })).toBeVisible();
  await user.selectOptions(screen.getByLabelText('Severity'), 'warning');
  expect(screen.queryByText('Cannot convert')).toBeNull();
  expect(screen.getByText('Make static')).toBeVisible();
  await user.selectOptions(screen.getByLabelText('Category'), 'unused');
  expect(screen.queryByText('Make static')).toBeNull();
  await user.click(screen.getByRole('button', { name: /Unused method.*B.cs:1:9/ }));
  await user.click(screen.getByRole('button', { name: /remove context VEUZ001/i }));
  expect(screen.queryByRole('button', { name: /remove context/i })).toBeNull();
});

it('lets users refresh after a change', async () => {
  const { user, emit } = await openStage();
  emit('ready');
  await user.click(screen.getByRole('button', { name: 'Refresh' }));
  expect(screen.getByText(/loading code analysis/i)).toBeVisible();
  emit('ready');
  expect(screen.getByText(/no findings on changed lines/i)).toBeVisible();
});

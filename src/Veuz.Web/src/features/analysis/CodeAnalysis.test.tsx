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
    emit(status: string, findings: unknown[] = [], rules: unknown[] = [], symbols = {}) {
      act(() => {
        source.dispatchEvent(new MessageEvent('message', { data: JSON.stringify({ status, findings, rules, symbols }) }));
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

it('filters Architecture violations, attaches their locations and saves new rules', async () => {
  const { user, emit } = await openStage();
  emit('ready', [
    { id: 'a', code: 'UI1', severity: 'error', category: 'architecture', message: 'Forbidden dependency', sourceLocation: 'Page.cs:3:9' },
    { id: 'b', code: 'CS0029', severity: 'error', category: 'compiler', message: 'Cannot convert', sourceLocation: 'Page.cs:8:9' },
    { id: 'c', code: 'UI1', severity: 'error', category: 'architecture', changed: false, message: 'Existing violation', sourceLocation: 'Page.cs:1:9' },
  ], [{ id: 'UI1', scope: 'namespace', action: 'forbid', from: 'Ui', to: 'Sql' }]);
  expect(screen.queryByText('Existing violation')).toBeNull();
  await user.click(screen.getByRole('checkbox', { name: /Include violations/ }));
  expect(screen.getByText('Existing violation')).toBeVisible();
  await user.selectOptions(screen.getByLabelText('Category'), 'architecture');
  expect(screen.queryByText('Cannot convert')).toBeNull();
  await user.click(screen.getByRole('button', { name: /UI1.*Forbidden dependency.*Page.cs:3:9/ }));
  expect(screen.getByText('Boundary')).toBeVisible();
  expect(screen.getByRole('button', { name: /remove context UI1/i })).toBeVisible();
  const save = vi.fn(async () => new Response(null, { status: 204 }));
  vi.stubGlobal('fetch', save);
  await user.click(screen.getByText(/Boundary rules/));
  expect(screen.getByRole('button', { name: 'Remove rule UI1' })).toBeVisible();
  await user.type(screen.getByLabelText('Rule ID'), 'UI2');
  await user.type(screen.getByLabelText('From'), 'Ui');
  await user.type(screen.getByLabelText('To'), 'Data');
  await user.click(screen.getByRole('button', { name: 'Add rule' }));
  expect(save).toHaveBeenCalledWith('/api/analysis/rules', expect.objectContaining({ method: 'PUT', body: expect.stringContaining('UI2') }));
  expect(await screen.findByText(/loading code analysis/i)).toBeVisible();
});

it('inspects a forbidden call, previews the diff and follows both directions from the prompt bar', async () => {
  const { user, emit } = await openStage();
  emit('ready', [{
    id: 'v', category: 'architecture', severity: 'error', code: 'DOMAIN01',
    sourceLocation: 'Service.cs:4:5', symbolId: 'run', message: 'Forbidden call',
    suggestedFix: '-Db.Save();\n+port.Save();',
  }], [], {
    run: { label: 'Service.Run()', incoming: [], outgoing: [{ id: 'save', ruleId: 'DOMAIN01' }], stability: 0 },
    save: { label: 'Db.Save()', incoming: [{ id: 'run', ruleId: 'DOMAIN01' }], outgoing: [], stability: 1 },
  });
  await user.click(screen.getByRole('button', { name: /DOMAIN01.*Forbidden/ }));
  expect(screen.getByText('Boundary')).toBeVisible();
  expect(screen.getByText('Outgoing (1)')).toBeVisible();
  expect(screen.getByText('Stability 0%')).toBeVisible();
  await user.click(screen.getByRole('tab', { name: 'Suggested Fix' }));
  expect(screen.getByText('+port.Save();')).toBeVisible();
  await user.click(screen.getByRole('tab', { name: 'Call Graph' }));
  await user.click(screen.getByRole('button', { name: /DOMAIN01.*Db.Save/ }));
  expect(screen.getByRole('button', { name: /Remove context Db.Save/ })).toBeVisible();
  expect(screen.getByText('Incoming (1)')).toBeVisible();
  expect(screen.getByText('Stability 100%')).toBeVisible();
  await user.click(screen.getByRole('button', { name: /DOMAIN01.*Service.Run/ }));
  expect(screen.getByRole('button', { name: /Remove context Service.Run/ })).toBeVisible();
});

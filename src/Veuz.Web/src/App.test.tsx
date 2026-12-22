import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { App } from './App';

/** Stubs `fetch` with the server's real `/api/target-repo` response contract. */
function serveTargetRepo(response: Response): void {
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL) => {
      const url = input instanceof Request ? input.url : input.toString();
      return Promise.resolve(url.endsWith('/api/target-repo') ? response : new Response(null, { status: 404 }));
    }),
  );
}

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' },
  });

describe('App shell header', () => {
  it('shows the active Target Repo name and a repo switcher trigger', async () => {
    serveTargetRepo(jsonResponse({ name: 'acme-billing', rootPath: '/home/dev/acme-billing' }));

    render(<App />);

    const header = screen.getByRole('banner');
    expect(await within(header).findByText('acme-billing')).toBeInTheDocument();
    expect(within(header).getByRole('button', { name: /switch target repo/i })).toBeInTheDocument();
  });

  it('says so when no Target Repo is open', async () => {
    serveTargetRepo(jsonResponse({ title: 'No Target Repo is open.', status: 404 }, 404));

    render(<App />);

    expect(await within(screen.getByRole('banner')).findByText(/no target repo open/i)).toBeInTheDocument();
  });
});

describe('Stage navigation', () => {
  const stageNav = () => screen.getByRole('navigation', { name: /stages/i });
  const stageLink = (name: string) => within(stageNav()).getByRole('button', { name: new RegExp(name, 'i') });

  it('lists the five Stages in workflow order', async () => {
    serveTargetRepo(jsonResponse({ name: 'acme-billing', rootPath: '/r' }));

    render(<App />);
    await screen.findByText('acme-billing');

    const labels = within(stageNav())
      .getAllByRole('button')
      .map((button) => button.textContent);
    expect(labels).toEqual([
      expect.stringContaining('Grill & ADR'),
      expect.stringContaining('Spec & Tickets'),
      expect.stringContaining('Live Work'),
      expect.stringContaining('Code Analysis'),
      expect.stringContaining('Final Review'),
    ]);
  });

  it('lets the user enter any Stage in any order', async () => {
    serveTargetRepo(jsonResponse({ name: 'acme-billing', rootPath: '/r' }));
    const user = userEvent.setup();
    render(<App />);
    await screen.findByText('acme-billing');

    expect(stageLink('Grill & ADR')).toHaveAttribute('aria-current', 'page');
    expect(screen.getByRole('heading', { level: 1, name: 'Grill & ADR' })).toBeInTheDocument();

    // Jump straight to the last Stage, then back to earlier ones: no linear gating.
    for (const stage of ['Final Review', 'Spec & Tickets', 'Code Analysis', 'Live Work']) {
      await user.click(stageLink(stage));

      expect(stageLink(stage)).toHaveAttribute('aria-current', 'page');
      expect(screen.getByRole('heading', { level: 1, name: stage })).toBeInTheDocument();
      expect(within(stageNav()).getAllByRole('button', { current: 'page' })).toHaveLength(1);
    }
  });
});

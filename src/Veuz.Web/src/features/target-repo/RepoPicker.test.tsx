import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { App } from '../../App';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': status === 200 ? 'application/json' : 'application/problem+json' },
  });

function stubFetch(handler: (url: string, init?: RequestInit) => Response) {
  const fn = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = input instanceof Request ? input.url : input.toString();
    return Promise.resolve(handler(url, init));
  });
  vi.stubGlobal('fetch', fn);
  return fn;
}

describe('Repo Picker', () => {
  it('opens automatically when no Target Repo is open', async () => {
    stubFetch((url) =>
      url.endsWith('/api/target-repo')
        ? jsonResponse({ title: 'No Target Repo is open.', status: 404 }, 404)
        : jsonResponse({}, 404),
    );

    render(<App />);

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    expect(within(dialog).getByRole('tab', { name: /open local repo/i })).toHaveAttribute('aria-selected', 'true');
    expect(within(dialog).getByRole('tab', { name: /clone from url/i })).toBeInTheDocument();
  });

  it('opens a local git repo and updates the header without reloading', async () => {
    const fetchMock = stubFetch((url, init) => {
      if (url.endsWith('/api/target-repo') && (!init?.method || init.method === 'GET')) {
        return jsonResponse({ title: 'No Target Repo is open.', status: 404 }, 404);
      }
      if (url.endsWith('/api/target-repo/open') && init?.method === 'POST') {
        return jsonResponse({ name: 'billing-api', rootPath: '/repos/billing-api' });
      }
      return jsonResponse({}, 404);
    });

    const user = userEvent.setup();
    render(<App />);

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    await user.type(within(dialog).getByLabelText(/repository path/i), '/repos/billing-api');
    await user.click(within(dialog).getByRole('button', { name: /open repo/i }));

    expect(await within(screen.getByRole('banner')).findByText('billing-api')).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: /open target repo/i })).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/target-repo/open',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({ path: '/repos/billing-api' }),
      }),
    );
  });

  it('shows server validation errors when opening an invalid directory', async () => {
    stubFetch((url, init) => {
      if (url.endsWith('/api/target-repo') && (!init?.method || init.method === 'GET')) {
        return jsonResponse({ title: 'No Target Repo is open.', status: 404 }, 404);
      }
      if (url.endsWith('/api/target-repo/open')) {
        return jsonResponse(
          { title: 'Not a git repository.', detail: "'/tmp/plain' is not inside a git repository." },
          400,
        );
      }
      return jsonResponse({}, 404);
    });

    const user = userEvent.setup();
    render(<App />);

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    await user.type(within(dialog).getByLabelText(/repository path/i), '/tmp/plain');
    await user.click(within(dialog).getByRole('button', { name: /open repo/i }));

    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/not a git repository/i);
  });

  it('switches repos via the header button and clones from URL', async () => {
    const fetchMock = stubFetch((url, init) => {
      if (url.endsWith('/api/target-repo') && (!init?.method || init.method === 'GET')) {
        return jsonResponse({ name: 'existing-repo', rootPath: '/repos/existing-repo' });
      }
      if (url.endsWith('/api/target-repo/clone') && init?.method === 'POST') {
        return jsonResponse({ name: 'cloned-app', rootPath: '/clones/cloned-app' });
      }
      return jsonResponse({}, 404);
    });

    const user = userEvent.setup();
    render(<App />);

    expect(await within(screen.getByRole('banner')).findByText('existing-repo')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /switch target repo/i }));

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    await user.click(within(dialog).getByRole('tab', { name: /clone from url/i }));
    await user.type(within(dialog).getByLabelText(/repository url/i), 'https://github.com/org/cloned-app.git');
    await user.type(within(dialog).getByLabelText(/destination path/i), '/clones/cloned-app');
    await user.click(within(dialog).getByRole('button', { name: /clone repo/i }));

    expect(await within(screen.getByRole('banner')).findByText('cloned-app')).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: /open target repo/i })).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/target-repo/clone',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({
          url: 'https://github.com/org/cloned-app.git',
          destinationPath: '/clones/cloned-app',
        }),
      }),
    );
  });

  it('can be dismissed when a Target Repo is already open', async () => {
    stubFetch((url) =>
      url.endsWith('/api/target-repo')
        ? jsonResponse({ name: 'existing-repo', rootPath: '/repos/existing-repo' })
        : jsonResponse({}, 404),
    );

    const user = userEvent.setup();
    render(<App />);

    expect(await within(screen.getByRole('banner')).findByText('existing-repo')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /switch target repo/i }));

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    await user.click(within(dialog).getByRole('button', { name: /close repo picker/i }));

    expect(screen.queryByRole('dialog', { name: /open target repo/i })).not.toBeInTheDocument();
  });

  it('validates empty fields before sending requests', async () => {
    const fetchMock = stubFetch((url) =>
      url.endsWith('/api/target-repo')
        ? jsonResponse({ title: 'No Target Repo is open.', status: 404 }, 404)
        : jsonResponse({}, 404),
    );

    const user = userEvent.setup();
    render(<App />);

    const dialog = await screen.findByRole('dialog', { name: /open target repo/i });
    await user.click(within(dialog).getByRole('button', { name: /open repo/i }));
    expect(within(dialog).getByRole('alert')).toHaveTextContent(/enter the path/i);

    await user.click(within(dialog).getByRole('tab', { name: /clone from url/i }));
    await user.click(within(dialog).getByRole('button', { name: /clone repo/i }));
    expect(within(dialog).getByRole('alert')).toHaveTextContent(/enter a git repository url/i);

    expect(fetchMock).toHaveBeenCalledTimes(1);
  });
});

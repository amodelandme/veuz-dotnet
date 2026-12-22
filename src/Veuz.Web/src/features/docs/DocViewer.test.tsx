import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { DocViewer } from './DocViewer';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });

class FakeEventSource {
  static instances: FakeEventSource[] = [];
  readonly url: string;
  private listeners = new Map<string, Array<(event: MessageEvent) => void>>();

  constructor(url: string) {
    this.url = url;
    FakeEventSource.instances.push(this);
  }

  addEventListener(type: string, listener: (event: MessageEvent) => void) {
    const existing = this.listeners.get(type) ?? [];
    existing.push(listener);
    this.listeners.set(type, existing);
  }

  removeEventListener(type: string, listener: (event: MessageEvent) => void) {
    const existing = this.listeners.get(type) ?? [];
    this.listeners.set(
      type,
      existing.filter((item) => item !== listener),
    );
  }

  emit(type: string, payload: unknown) {
    const handlers = this.listeners.get(type) ?? [];
    const event = new MessageEvent(type, { data: JSON.stringify(payload) });
    for (const handler of handlers) {
      handler(event);
    }
  }

  close() {
    // No-op for tests.
  }
}

afterEach(() => {
  FakeEventSource.instances = [];
  vi.unstubAllGlobals();
});

describe('DocViewer', () => {
  it('switches between Preview, Raw, and Diff modes and saves edits', async () => {
    let savedContent = '# ADR 0001\n\nUse HS256.\n';

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url === '/api/docs') {
        return Promise.resolve(
          jsonResponse({
            documents: [
              { path: 'GLOSSARY.md', name: 'GLOSSARY.md', kind: 'glossary' },
              { path: 'docs/adr/0001-auth.md', name: '0001-auth.md', kind: 'adr' },
            ],
          }),
        );
      }
      if (url.startsWith('/api/docs/content?path=') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(
          jsonResponse({
            path: url.includes('GLOSSARY') ? 'GLOSSARY.md' : 'docs/adr/0001-auth.md',
            content: url.includes('GLOSSARY') ? '# Glossary\n\nTerms here.\n' : savedContent,
          }),
        );
      }
      if (url === '/api/docs/content' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { path: string; content: string };
        savedContent = body.content;
        return Promise.resolve(jsonResponse({ path: body.path, content: body.content, updatedAt: '2026-12-21T00:00:00Z' }));
      }
      if (url === '/api/docs/diff' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            path: 'docs/adr/0001-auth.md',
            source: 'unsaved',
            diff: '--- a/docs/adr/0001-auth.md\n+++ b/docs/adr/0001-auth.md\n@@ -1,3 +1,3 @@\n # ADR 0001\n-Use HS256.\n+Use RS256.\n',
          }),
        );
      }
      if (url.startsWith('/api/docs/diff?path=')) {
        return Promise.resolve(
          jsonResponse({
            path: 'docs/adr/0001-auth.md',
            source: 'git',
            diff: '--- a/docs/adr/0001-auth.md\n+++ b/docs/adr/0001-auth.md\n@@ -1,3 +1,3 @@\n # ADR 0001\n-Use HS256.\n+Use RS256.\n',
          }),
        );
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('EventSource', FakeEventSource);

    const user = userEvent.setup();
    render(<DocViewer repoKey="repo-1" />);

    expect(await screen.findByRole('heading', { level: 1, name: 'Glossary' })).toBeInTheDocument();

    // Select ADR doc.
    await user.selectOptions(screen.getByRole('combobox', { name: 'Document' }), 'docs/adr/0001-auth.md');
    expect(await screen.findByRole('heading', { level: 1, name: 'ADR 0001' })).toBeInTheDocument();

    // Switch to Raw mode (plain textarea, no WYSIWYG).
    await user.click(screen.getByRole('tab', { name: 'Raw' }));
    const editor = screen.getByLabelText(/markdown editor/i);
    expect(editor.tagName).toBe('TEXTAREA');
    await user.clear(editor);
    await user.type(editor, '# ADR 0001\n\nUse RS256.\n');

    // Switch to Diff mode to inspect unsaved changes.
    await user.click(screen.getByRole('tab', { name: 'Diff' }));
    expect(await screen.findByText(/unsaved draft diff/i)).toBeInTheDocument();
    expect(screen.getByText('+Use RS256.')).toBeInTheDocument();

    // Save changes and confirm git diff loads.
    await user.click(screen.getByRole('button', { name: /save/i }));
    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/docs/content',
        expect.objectContaining({
          method: 'PUT',
          body: JSON.stringify({ path: 'docs/adr/0001-auth.md', content: '# ADR 0001\n\nUse RS256.\n' }),
        }),
      );
    });
    expect(await screen.findByText(/git diff/i)).toBeInTheDocument();
  });

  it('sanitizes HTML and dangerous URLs in Preview mode without executing scripts', async () => {
    const xssMarkdown = [
      '# Security Check',
      '',
      '<script>window.__xss = true;</script>',
      '',
      '<img src="x" onerror="window.__xss = true" alt="bad" />',
      '',
      '[Click evil](javascript:alert(1))',
      '',
      '[Click proto](//evil.example.com/track)',
      '',
      '[Click safe](https://example.com)',
    ].join('\n');

    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = input instanceof Request ? input.url : input.toString();
        if (url === '/api/docs') {
          return Promise.resolve(
            jsonResponse({ documents: [{ path: 'GLOSSARY.md', name: 'GLOSSARY.md', kind: 'glossary' }] }),
          );
        }
        return Promise.resolve(jsonResponse({ path: 'GLOSSARY.md', content: xssMarkdown }));
      }),
    );
    vi.stubGlobal('EventSource', FakeEventSource);

    const { container } = render(<DocViewer repoKey="repo-1" />);

    expect(await screen.findByRole('heading', { level: 1, name: 'Security Check' })).toBeInTheDocument();
    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();

    expect(screen.queryByRole('link', { name: 'Click evil' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Click proto' })).toBeNull();

    const safeLink = screen.getByRole('link', { name: 'Click safe' });
    expect(safeLink).toHaveAttribute('href', 'https://example.com');
    expect(safeLink).toHaveAttribute('rel', 'noopener noreferrer');
  });

  it('refreshes the open document automatically when an external SSE doc_changed event arrives', async () => {
    let version = 1;
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = input instanceof Request ? input.url : input.toString();
        if (url === '/api/docs') {
          return Promise.resolve(
            jsonResponse({ documents: [{ path: 'GLOSSARY.md', name: 'GLOSSARY.md', kind: 'glossary' }] }),
          );
        }
        return Promise.resolve(
          jsonResponse({ path: 'GLOSSARY.md', content: version === 1 ? '# V1' : '# V2 External' }),
        );
      }),
    );
    vi.stubGlobal('EventSource', FakeEventSource);

    const { container } = render(<DocViewer repoKey="repo-1" />);
    expect(await within(container).findByRole('heading', { level: 1, name: 'V1' })).toBeInTheDocument();

    version = 2;
    FakeEventSource.instances[0]?.emit('doc_changed', { path: 'GLOSSARY.md', changeType: 'changed' });

    expect(await within(container).findByRole('heading', { level: 1, name: 'V2 External' })).toBeInTheDocument();
  });
});

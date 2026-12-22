import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { DocViewer } from './DocViewer';
import type { DocCommentThread } from './docsApi';

const jsonResponse = (body: unknown, status = 200): Response =>
  new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });

afterEach(() => {
  vi.unstubAllGlobals();
});

const SAMPLE_ADR = [
  '# ADR-0001: Auth Tokens',
  '',
  '## Decision',
  '',
  'Use HS256 for service-to-service tokens.',
  '',
  '## Rollback Plan',
  '',
  'Fall back to cached public keys if Redis is unavailable.',
].join('\n');

describe('Stage 1 block-anchored inline ADR comment threads', () => {
  it('renders open threads inline beside their block and collapses resolved threads until expanded', async () => {
    let threads: DocCommentThread[] = [
      {
        id: 'thr-open',
        docPath: 'docs/adr/0001-auth.md',
        blockId: 'legacy-block-id',
        headingPath: 'Decision',
        blockExcerpt: 'Use HS256 for service-to-service tokens.',
        status: 'open',
        messages: [
          {
            id: 'm1',
            author: 'user',
            body: 'Should we enforce RS256 instead of HS256?',
            createdAt: '2026-12-22T00:00:00Z',
            sentAt: null,
          },
        ],
        createdAt: '2026-12-22T00:00:00Z',
        updatedAt: '2026-12-22T00:00:00Z',
      },
      {
        id: 'thr-resolved',
        docPath: 'docs/adr/0001-auth.md',
        blockId: 'legacy-rollback-id',
        headingPath: 'Rollback Plan',
        blockExcerpt: 'Fall back to cached public keys if Redis is unavailable.',
        status: 'resolved',
        messages: [
          {
            id: 'm2',
            author: 'user',
            body: 'Check TTL for cached keys.',
            createdAt: '2026-12-22T00:01:00Z',
            sentAt: '2026-12-22T00:02:00Z',
          },
        ],
        createdAt: '2026-12-22T00:01:00Z',
        updatedAt: '2026-12-22T00:02:00Z',
      },
    ];

    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = input instanceof Request ? input.url : input.toString();
      if (url === '/api/docs') {
        return Promise.resolve(
          jsonResponse({
            documents: [{ path: 'docs/adr/0001-auth.md', name: '0001-auth.md', kind: 'adr' }],
          }),
        );
      }
      if (url.startsWith('/api/docs/content?path=')) {
        return Promise.resolve(jsonResponse({ path: 'docs/adr/0001-auth.md', content: SAMPLE_ADR }));
      }
      if (url.startsWith('/api/docs/comments?path=') && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse({ threads }));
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
          id: 'thr-new',
          docPath: body.path,
          blockId: body.blockId,
          headingPath: body.headingPath ?? null,
          blockExcerpt: body.blockExcerpt ?? null,
          status: 'open',
          messages: [
            {
              id: 'm-new',
              author: 'user',
              body: body.body,
              createdAt: '2026-12-22T00:03:00Z',
              sentAt: null,
            },
          ],
          createdAt: '2026-12-22T00:03:00Z',
          updatedAt: '2026-12-22T00:03:00Z',
        };
        threads = [...threads, created];
        return Promise.resolve(jsonResponse(created, 201));
      }
      if (url === '/api/docs/comments/thr-open/replies' && init?.method === 'POST') {
        const body = JSON.parse(String(init.body)) as { body: string };
        threads = threads.map((t) =>
          t.id === 'thr-open'
            ? {
                ...t,
                messages: [
                  ...t.messages,
                  {
                    id: 'm-reply',
                    author: 'user' as const,
                    body: body.body,
                    createdAt: '2026-12-22T00:04:00Z',
                    sentAt: null,
                  },
                ],
              }
            : t,
        );
        return Promise.resolve(jsonResponse(threads.find((t) => t.id === 'thr-open')));
      }
      if (url.startsWith('/api/docs/comments/') && init?.method === 'PATCH') {
        const id = url.split('/').pop()!;
        const body = JSON.parse(String(init.body)) as { status: 'open' | 'resolved' };
        threads = threads.map((t) => (t.id === id ? { ...t, status: body.status } : t));
        return Promise.resolve(jsonResponse(threads.find((t) => t.id === id)));
      }
      return Promise.resolve(jsonResponse({}, 404));
    });

    vi.stubGlobal('fetch', fetchMock);
    const user = userEvent.setup();
    render(<DocViewer repoKey="repo-1" />);

    // Open thread renders inline and immediately shows its body + Resolve action.
    expect(await screen.findByText('Should we enforce RS256 instead of HS256?')).toBeInTheDocument();
    const openThreadCard = screen.getByText('Should we enforce RS256 instead of HS256?').closest('article');
    expect(openThreadCard).not.toBeNull();
    expect(within(openThreadCard!).getByRole('button', { name: /resolve/i })).toBeInTheDocument();

    // Resolved thread renders inside a collapsed <details> element until expanded.
    const resolvedSummary = screen.getByText(/resolved thread/i);
    const resolvedDetails = resolvedSummary.closest('details');
    expect(resolvedDetails).not.toBeNull();
    expect(resolvedDetails).not.toHaveAttribute('open');

    // Expanding the resolved thread reveals its body and Reopen button.
    await user.click(resolvedSummary);
    expect(resolvedDetails).toHaveAttribute('open');
    expect(within(resolvedDetails!).getByText('Check TTL for cached keys.')).toBeInTheDocument();
    await user.click(within(resolvedDetails!).getByRole('button', { name: /reopen/i }));

    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/docs/comments/thr-resolved',
        expect.objectContaining({
          method: 'PATCH',
          body: JSON.stringify({ status: 'open' }),
        }),
      );
    });

    // Reply to the open thread.
    const replyInput = within(openThreadCard!).getByLabelText(/reply/i);
    await user.type(replyInput, 'RS256 avoids sharing symmetric secrets.');
    await user.click(within(openThreadCard!).getByRole('button', { name: /^reply$/i }));
    expect(await screen.findByText('RS256 avoids sharing symmetric secrets.')).toBeInTheDocument();

    // Resolve the open thread so it collapses.
    await user.click(within(openThreadCard!).getByRole('button', { name: /resolve/i }));
    await waitFor(() => {
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/docs/comments/thr-open',
        expect.objectContaining({
          method: 'PATCH',
          body: JSON.stringify({ status: 'resolved' }),
        }),
      );
    });

    // Add a new block-anchored comment on the Decision block.
    const commentButtons = screen.getAllByRole('button', { name: /comment on/i });
    const firstButton = commentButtons[0];
    expect(firstButton).toBeDefined();
    await user.click(firstButton!);
    const composer = screen.getByLabelText(/new inline comment/i);
    await user.type(composer, 'Document token lifetime here.');
    await user.click(screen.getByRole('button', { name: /add comment/i }));

    expect(await screen.findByText('Document token lifetime here.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/docs/comments',
      expect.objectContaining({ method: 'POST' }),
    );
  });

  it('sanitizes HTML and dangerous URLs inside inline comment bodies', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL) => {
        const url = input instanceof Request ? input.url : input.toString();
        if (url === '/api/docs') {
          return Promise.resolve(
            jsonResponse({ documents: [{ path: 'GLOSSARY.md', name: 'GLOSSARY.md', kind: 'glossary' }] }),
          );
        }
        if (url.startsWith('/api/docs/content?path=')) {
          return Promise.resolve(jsonResponse({ path: 'GLOSSARY.md', content: '# Glossary\n\nTerms.\n' }));
        }
        if (url.startsWith('/api/docs/comments?path=')) {
          return Promise.resolve(
            jsonResponse({
              threads: [
                {
                  id: 'thr-xss',
                  docPath: 'GLOSSARY.md',
                  blockId: 'glossary:b0',
                  headingPath: 'Glossary',
                  blockExcerpt: 'Terms.',
                  status: 'open',
                  messages: [
                    {
                      id: 'm1',
                      author: 'user',
                      body: '<script>window.__xss=1</script> [evil](javascript:alert(1))',
                      createdAt: '2026-12-22T00:00:00Z',
                      sentAt: null,
                    },
                  ],
                  createdAt: '2026-12-22T00:00:00Z',
                  updatedAt: '2026-12-22T00:00:00Z',
                },
              ],
            }),
          );
        }
        return Promise.resolve(jsonResponse({}, 404));
      }),
    );

    const { container } = render(<DocViewer repoKey="repo-1" />);
    expect(await screen.findByRole('heading', { level: 1, name: 'Glossary' })).toBeInTheDocument();
    expect(await screen.findByText(/evil/i)).toBeInTheDocument();
    expect(container.querySelector('script')).toBeNull();
    expect(screen.queryByRole('link', { name: 'evil' })).toBeNull();
  });

  it('does not hijack shifted comments onto horizontal rules and preserves draft when POST fails', async () => {
    const markdownWithHr = ['# Auth', '', '***', '', '## Decision', '', 'Enforce RS256 signing.'].join('\n');
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = input instanceof Request ? input.url : input.toString();
        if (url === '/api/docs') {
          return Promise.resolve(
            jsonResponse({ documents: [{ path: 'docs/adr/0001-auth.md', name: '0001-auth.md', kind: 'adr' }] }),
          );
        }
        if (url.startsWith('/api/docs/content?path=')) {
          return Promise.resolve(jsonResponse({ path: 'docs/adr/0001-auth.md', content: markdownWithHr }));
        }
        if (url.startsWith('/api/docs/comments?path=')) {
          return Promise.resolve(
            jsonResponse({
              threads: [
                {
                  id: 'thr-shifted',
                  docPath: 'docs/adr/0001-auth.md',
                  blockId: 'stale-block-id',
                  headingPath: 'Decision',
                  blockExcerpt: 'Use Auth tokens with RS256.',
                  status: 'open',
                  messages: [
                    {
                      id: 'm1',
                      author: 'user',
                      body: 'Stays under Decision, not on horizontal rule.',
                      createdAt: '2026-12-22T00:00:00Z',
                      sentAt: null,
                    },
                  ],
                  createdAt: '2026-12-22T00:00:00Z',
                  updatedAt: '2026-12-22T00:00:00Z',
                },
              ],
            }),
          );
        }
        if (url === '/api/docs/comments' && init?.method === 'POST') {
          return Promise.resolve(jsonResponse({ title: 'Disk error' }, 500));
        }
        return Promise.resolve(jsonResponse({}, 404));
      }),
    );

    const user = userEvent.setup();
    const { container } = render(<DocViewer repoKey="repo-1" />);

    expect(await screen.findByText('Stays under Decision, not on horizontal rule.')).toBeInTheDocument();
    const hrBlock = container.querySelector('hr')?.closest('.annotated-block');
    expect(hrBlock).not.toBeNull();
    expect(within(hrBlock as HTMLElement).queryByText('Stays under Decision, not on horizontal rule.')).toBeNull();

    // Failed comment POST shows alert AND preserves typed text in the composer.
    const commentBtn = screen.getByRole('button', { name: /comment on "enforce rs256 signing\."/i });
    await user.click(commentBtn);
    const composer = screen.getByLabelText(/new inline comment/i);
    await user.type(composer, 'Do not lose this draft.');
    await user.click(screen.getByRole('button', { name: /add comment/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(/disk error/i);
    expect(screen.getByLabelText(/new inline comment/i)).toHaveValue('Do not lose this draft.');
  });
});

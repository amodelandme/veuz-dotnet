import { render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, expect, it, vi } from 'vitest';
import { FinalReview } from './FinalReview';

afterEach(() => vi.unstubAllGlobals());

it('shows evidence and risks, safely previews, copies and publishes the edited Markdown', async () => {
  const user = userEvent.setup();
  const review = {
    number: 42, title: 'Login', repository: 'acme/app', sessionId: 's', branch: 'login', head: 'abcdef123456',
    criteria: [{ id: '#42 AC1', text: 'Sign in', verified: true,
      tests: [{ name: 'AuthTests.SignIn', sha: 'abcdef123456', status: 'passed' }] }],
    risks: ['Deploy schema first'], findings: ['Check timeout'],
    body: '**Summary**\n\n<script>alert(1)</script> [bad](javascript:alert(2))',
  };
  const url = 'https://github.com/acme/app/pull/7';
  const fetchMock = vi.fn().mockResolvedValueOnce(Response.json(review))
    .mockResolvedValueOnce(Response.json({ detail: 'Push first' }, { status: 409 }))
    .mockResolvedValueOnce(Response.json({ url, status: 'updated' }));
  vi.stubGlobal('fetch', fetchMock);
  const select = vi.fn();
  render(<FinalReview leadIssue={42} onSelectContext={select} />);
  expect(await screen.findByText('Sign in')).toBeVisible();
  expect(screen.getByRole('checkbox')).toBeChecked();
  expect(screen.getByText(/AuthTests.SignIn.*passed/)).toBeVisible();
  expect(screen.getByText(/abcdef1/)).toBeVisible();
  expect(screen.getByText('Deploy schema first')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Check timeout' }));
  expect(select).toHaveBeenCalledWith(expect.objectContaining({ kind: 'review-finding' }));
  const preview = screen.getByRole('region', { name: 'PR Description' });
  expect(within(preview).getByText('Summary').tagName).toBe('STRONG');
  expect(preview.querySelector('script, a')).toBeNull();
  await user.type(screen.getByLabelText('PR Markdown'), '{End}{Enter}{Enter}Ready');
  expect(within(preview).getByText('Ready')).toBeVisible();
  await user.click(screen.getByRole('button', { name: 'Copy PR Body' }));
  const body = await navigator.clipboard.readText();
  expect(body).toBe(review.body + '\n\nReady');
  const submit = screen.getByRole('button', { name: 'Create / Update PR' });
  await user.click(submit);
  expect(await screen.findByRole('alert')).toHaveTextContent('Push first');
  await user.click(submit);
  expect(await screen.findByRole('link', { name: /PR updated/i })).toHaveAttribute('href', url);
  expect(fetchMock).toHaveBeenLastCalledWith('/api/review/pr', expect.objectContaining({
    method: 'POST', body: expect.stringContaining(JSON.stringify(body)),
  }));
});

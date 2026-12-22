import { useEffect, useState } from 'react';
import { readErrorMessage } from '../../lib/http';
import { SafeMarkdown } from '../docs/SafeMarkdown';
import type { AgentContextReference } from '../session';

interface Review {
  sessionId: string;
  repository: string;
  title: string;
  number: number;
  branch: string;
  head: string;
  criteria: {
    id: string; text: string; verified: boolean;
    tests: { name: string; status: string; sha: string }[];
  }[];
  risks: string[];
  findings: string[];
  body: string;
}

interface Props {
  leadIssue: number | null;
  onSelectContext: (context: AgentContextReference) => void;
}

export function FinalReview({ leadIssue, onSelectContext }: Props) {
  const [request, setRequest] = useState({ number: leadIssue });
  const [review, setReview] = useState<Review | null>(null);
  const [error, setError] = useState('');
  const [publishing, setPublishing] = useState(false);

  useEffect(() => {
    const controller = new AbortController();
    const query = request.number ? `?leadIssue=${request.number}` : '';
    setError('');
    setReview(null);
    async function load() {
      const response = await fetch('/api/review' + query, { signal: controller.signal });
      if (!response.ok) throw new Error(await readErrorMessage(response, 'Unable to load review'));
      const data: Review = await response.json();
      if (!controller.signal.aborted) setReview(data);
    }
    void load().catch((cause: unknown) => {
      if (!controller.signal.aborted) setError(cause instanceof Error ? cause.message : 'Unable to load review');
    });
    return () => controller.abort();
  }, [request]);

  return (
    <>
      <form className="review-actions" onSubmit={(event) => {
        event.preventDefault();
        setRequest({ number: Number(new FormData(event.currentTarget).get('issue')) || null });
      }}>
        <label>Lead Issue <input name="issue" type="number" min="1" placeholder="Auto" defaultValue={leadIssue ?? ''} /></label>
        <button className="button" disabled={publishing}>Refresh</button>
        {review && <strong>{review.repository} #{review.number} · {review.title}</strong>}
      </form>
      {error && <p role="alert">{error}</p>}
      {!review && !error && <p role="status">Loading Final Review…</p>}
      {review && (
        <div className="review-grid">
          <section className="panel">
            <h2>Spec-to-Code Traceability</h2>
            <p>Latest recorded results from the last 100 commits. Push the reviewed branch before publishing.</p>
            {review.criteria.map((row) => (
              <article key={row.id}>
                <label><input type="checkbox" checked={row.verified} readOnly /> {row.id} <strong>{row.text}</strong></label>
                {!row.tests.length && <p>Unverified · No recorded tests</p>}
                {row.tests.map((test) => (
                  <p key={test.name}>{test.name} · {test.status} <code title={test.sha}>{test.sha.slice(0, 8)}</code></p>
                ))}
              </article>
            ))}
            <details>
              <summary>How to record evidence</summary>
              <p>Add lines to the commit message, using the issue number and exact task text. Use passed, failed or skipped.</p>
              <code>Test: #{review.number} passed LoginTests.SignIn | Sign in</code>
              <p>Include Risk: or Review: lines in commits referencing the issue to add notes.</p>
            </details>
            <aside>
              <h3>Key Risks &amp; Migrations</h3>
              {review.risks.length ? review.risks.map((risk, i) => <p key={i}>{risk}</p>) : <p>No risks recorded.</p>}
            </aside>
          </section>
          <section className="panel">
            <h2>Code Review</h2>
            {!review.findings.length && <p>No findings recorded.</p>}
            {review.findings.map((finding, i) => (
              <button key={i} className="analysis-item" onClick={() => onSelectContext({
                kind: 'review-finding', id: `${review.number}-${review.head}-${i}`, label: `Finding ${i + 1}`, summary: finding,
              })}>{finding}</button>
            ))}
            <PullRequest review={review} publishing={publishing} setPublishing={setPublishing} />
          </section>
        </div>
      )}
    </>
  );
}

function PullRequest({ review, publishing, setPublishing }: {
  review: Review; publishing: boolean; setPublishing: (value: boolean) => void;
}) {
  const [body, setBody] = useState(review.body);
  const [result, setResult] = useState<{ status: string; url: string } | null>(null);
  const [copied, setCopied] = useState(false);
  const [error, setError] = useState('');
  const { sessionId, repository, branch, head, title } = review;

  async function publish() {
    setPublishing(true);
    setError('');
    setResult(null);
    try {
      const response = await fetch('/api/review/pr', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ sessionId, repository, branch, head, title, body }),
      });
      if (!response.ok) throw new Error(await readErrorMessage(response, 'Could not publish PR'));
      setResult(await response.json());
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Could not publish PR');
    } finally {
      setPublishing(false);
    }
  }

  async function copy() {
    setError('');
    try {
      await navigator.clipboard.writeText(body);
      setCopied(true);
    } catch {
      setError('Clipboard unavailable. Select and copy the Markdown directly.');
    }
  }

  return (
    <>
      <section aria-label="PR Description">
        <h2>PR Description</h2>
        <textarea aria-label="PR Markdown" rows={5} disabled={publishing} value={body}
          onChange={(e) => { setBody(e.target.value); setCopied(false); setResult(null); }} />
        <SafeMarkdown content={body} />
      </section>
      <p>{branch || 'Detached HEAD'} · Replaces the open PR body or creates a PR for this branch.</p>
      <div className="review-actions">
        <button className="button" onClick={() => void copy()}>{copied ? 'Copied' : 'Copy PR Body'}</button>
        <button className="button button--primary" disabled={!branch || !body.trim() || publishing}
          onClick={() => void publish()}>{publishing ? 'Publishing…' : 'Create / Update PR'}</button>
        {result && <a href={result.url} target="_blank" rel="noreferrer">PR {result.status} ↗</a>}
      </div>
      {error && <p role="alert">{error}</p>}
    </>
  );
}

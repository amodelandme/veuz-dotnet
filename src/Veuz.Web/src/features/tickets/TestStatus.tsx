import { useEffect, useRef, useState } from 'react';
import { readEvents } from '../readEvents';

type Result = { status: 'passed' | 'failed' | 'skipped'; name: string; output?: string };
type Update = Result
  | { status: 'progress' | 'error' | 'complete'; output?: string }
  | { status: 'live'; outcome: Result['status']; name: string };

export function TestStatus({ onAsk }: { onAsk: (failures: string) => void }) {
  const active = useRef<AbortController | null>(null);
  const [running, setRunning] = useState(false);
  const [log, setLog] = useState('');
  const [results, setResults] = useState<Result[]>([]);
  const [error, setError] = useState('');
  useEffect(() => () => active.current?.abort(), []);

  async function run() {
    const controller = new AbortController();
    active.current = controller;
    setRunning(true);
    setResults([]);
    setLog('');
    setError('');
    let finished = false;
    let reporting = false;
    try {
      const response = await fetch('/api/tests/run', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{}', signal: controller.signal,
      });
      if (!response.ok) throw new Error();
      await readEvents<Update>(response, event => {
        if (event.status === 'progress') setLog(old => (old + event.output + '\n').slice(-12000));
        else if (event.status === 'live') {
          setResults(old => [...old, { status: event.outcome, name: event.name }]);
        } else if (event.status === 'error' || event.status === 'complete') {
          finished = true;
          if (event.status === 'error') setError(event.output ?? 'Test run failed.');
        } else if ('name' in event) {
          if (!reporting) setResults([]);
          reporting = true;
          setResults(old => [...old, event]);
        }
      });
      if (!finished) throw new Error();
    } catch {
      setError(controller.signal.aborted ? 'Cancelled.' : 'Test stream interrupted. Check the .NET SDK and retry.');
    } finally {
      setRunning(false);
      active.current = null;
    }
  }

  const failures = results.filter(result => result.status === 'failed');
  const passed = results.filter(result => result.status === 'passed').length;
  const summary = `${results.length} total · ${passed} passing · ${failures.length} failing`;
  const perFailure = Math.max(240, Math.floor(2500 / failures.length));
  const context = failures.length
    ? [summary, ...failures.map(item =>
        `${item.name.slice(0, 160)}\n${item.output ?? ''}`.slice(0, perFailure))].join('\n')
    : error ? `${error}\n${log.slice(-2000)}` : '';

  return <>
    <section className="test-status">
      <h3>TDD Test Status</h3>
      {running
        ? <button className="button" onClick={() => active.current?.abort()}>Cancel tests</button>
        : <button className="button" onClick={run}>Run Tests</button>}
      <p role="status">{summary}</p>
      {error && <p role="alert">{error}</p>}
      {log && <details open={running || !!error}><summary>Test output</summary><pre>{log}</pre></details>}
      {results.map(({ status, name, output }, index) => (
        <div key={index} data-status={status}>
          {status} · {name}
          {status === 'failed' && <pre>{output}</pre>}
        </div>
      ))}
    </section>
    <button disabled={running} className="button button--primary" onClick={() => onAsk(context.slice(0, 2600))}>Ask Agent</button>
  </>;
}

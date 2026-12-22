import { useState } from 'react';
import { readErrorMessage } from '../../lib/http';

export interface Rule {
  id: string;
  scope: string;
  action: string;
  from: string;
  to: string;
}

export function BoundaryRules({ rules, refresh }: { rules: Rule[]; refresh: () => void }) {
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  async function save(next: Rule[]) {
    setSaving(true);
    setError('');
    try {
      const response = await fetch('/api/analysis/rules', {
        method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(next),
      });
      if (!response.ok) throw new Error(await readErrorMessage(response, 'Could not save rules'));
      refresh();
    } catch (cause) {
      setError(cause instanceof Error ? cause.message : 'Could not save rules');
    } finally {
      setSaving(false);
    }
  }

  return (
    <details className="boundary-rules">
      <summary>Boundary rules ({rules.length})</summary>
      <p>Use project names or namespace prefixes. Allow lists restrict each source to the listed targets.
        Forbids take priority. Select “Include violations outside changed lines” for the entire solution.</p>
      {rules.map((rule) => (
        <div key={rule.id}>
          <strong>{rule.id}</strong> · {rule.scope} · {rule.action} {rule.from} → {rule.to}
          <button className="button" disabled={saving} aria-label={`Remove rule ${rule.id}`}
            onClick={() => void save(rules.filter((r) => r.id !== rule.id))}>Remove</button>
        </div>
      ))}
      <form className="analysis-filters" onSubmit={(event) => {
        event.preventDefault();
        const data = new FormData(event.currentTarget);
        const field = (key: string) => String(data.get(key)).trim();
        void save([...rules, { id: field('id'), scope: field('scope'), action: field('action'), from: field('from'), to: field('to') }]);
      }}>
        <label>Rule ID<input name="id" required maxLength={120} /></label>
        <label>Scope<select name="scope"><option value="namespace">Namespace</option><option value="project">Project</option></select></label>
        <label>Action<select name="action"><option value="forbid">Forbid</option><option value="allow">Allow</option></select></label>
        <label>From<input name="from" required maxLength={120} /></label>
        <label>To<input name="to" required maxLength={120} /></label>
        <button className="button" disabled={saving}>Add rule</button>
      </form>
      {error && <p role="alert">{error}</p>}
    </details>
  );
}

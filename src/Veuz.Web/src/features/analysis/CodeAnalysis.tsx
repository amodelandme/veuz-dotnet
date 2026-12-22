import { SymbolInspector, type Symbols } from './SymbolInspector';
import './analysis.css';
import { BoundaryRules, type Rule } from './BoundaryRules';
import { useEffect, useState } from 'react';
import type { AgentContextReference } from '../session';

interface Props {
  selectedContext: AgentContextReference | null;
  onSelectContext: (context: AgentContextReference) => void;
}

export interface Finding {
  symbolId?: string | null;
  suggestedFix?: string | null;
  id: string;
  code: string;
  severity: 'error' | 'warning';
  category: 'compiler' | 'analyzer' | 'unused' | 'architecture';
  message: string;
  sourceLocation: string;
  changed?: boolean;
}

interface Update {
  symbols?: Symbols;
  findings?: Finding[];
  rules?: Rule[];
  status: 'loading' | 'ready' | 'notApplicable' | 'error';
}

function useAnalysis(revision: number) {
  const [update, setUpdate] = useState<Update>({ status: 'loading' });

  useEffect(() => {
    setUpdate({ status: 'loading' });
    if (typeof EventSource === 'undefined') {
      setUpdate({ status: 'error' });
      return;
    }
    const source = new EventSource('/api/analysis/events');
    source.addEventListener('message', (event) => {
      const next = JSON.parse(event.data) as Update;
      setUpdate(next);
      if (next.status !== 'loading') source.close();
    });
    source.addEventListener('error', () => {
      source.close();
      setUpdate({ status: 'error' });
    });
    return () => source.close();
  }, [revision]);

  return update;
}

export function CodeAnalysis({ selectedContext, onSelectContext }: Props) {
  const [revision, setRevision] = useState(0);
  const update = useAnalysis(revision);
  const [includeUnchanged, setIncludeUnchanged] = useState(false);
  const [severity, setSeverity] = useState('');
  const [category, setCategory] = useState('');
  const visible = (update.findings ?? []).filter(
    (item) => (includeUnchanged || item.changed !== false) && (!severity || item.severity === severity) && (!category || item.category === category),
  );

  const finding = update.findings?.find(item => item.id === selectedContext?.id);
  const symbolId = selectedContext?.kind === 'call-graph-symbol' ? selectedContext.id : finding?.symbolId;

  return (
    <div className="analysis-layout">
      <section className="panel analysis" aria-label="Diagnostics">
        <div className="analysis-header">
          <h2>Diagnostics {update.status === 'ready' && <span>{visible.length}</span>}</h2>
          <button type="button" className="button" disabled={update.status === 'loading'} onClick={() => setRevision((value) => value + 1)}>
            Refresh
          </button>
        </div>
        {update.status === 'loading' && <p role="status">Loading code analysis…</p>}
        {update.status === 'notApplicable' && <p role="status">N/A · No Code Analyzer supports this repository.</p>}
        {update.status === 'error' && <p role="alert">Analysis failed. Check the project and installed SDK.</p>}
        {update.status === 'ready' && (
          <>
            <BoundaryRules rules={update.rules ?? []} refresh={() => setRevision((value) => value + 1)} />
            {!!update.rules?.length && <label className="boundary-scope">
              <input type="checkbox" checked={includeUnchanged} onChange={(event) => setIncludeUnchanged(event.target.checked)} />
              Include violations outside changed lines
            </label>}
            <div className="analysis-filters">
              <label>Severity
                <select value={severity} onChange={(event) => setSeverity(event.target.value)}>
                  <option value="">All severities</option>
                  <option value="error">Errors</option>
                  <option value="warning">Warnings</option>
                </select>
              </label>
              <label>Category
                <select value={category} onChange={(event) => setCategory(event.target.value)}>
                  <option value="">All categories</option>
                  <option value="compiler">Compiler</option>
                  <option value="analyzer">Analyzer</option>
                  <option value="unused">Unused symbols</option>
                  <option value="architecture">Architecture</option>
                </select>
              </label>
            </div>
            {!visible.length && <p role="status">{update.findings?.length
              ? 'No findings match these filters.' : update.rules?.length ? 'No boundary violations or findings on changed lines.' : 'No findings on changed lines.'}</p>}
            <div className="analysis-list">
              {visible.map(({ id, code, message, severity, category, sourceLocation }) => {
                const kind = category === 'architecture' ? 'boundary-violation' : 'diagnostic';
                return (
                  <button key={id} type="button" className="analysis-item"
                    aria-pressed={selectedContext?.kind === kind && selectedContext.id === id}
                    onClick={() => onSelectContext({
                      kind, id, label: code, summary: message, sourceLocation,
                    })}>
                    <strong data-severity={severity}>{code} · {severity}</strong>
                    <span>{category}</span>
                    <div>{message}</div>
                    <code>{sourceLocation}</code>
                  </button>
                );
              })}
            </div>
          </>
        )}
      </section>
      {update.status === 'ready' && (
        <SymbolInspector key={selectedContext?.id} symbols={update.symbols ?? {}} symbolId={symbolId}
          finding={finding} onSelect={onSelectContext} />
      )}
    </div>
  );
}

import { useState } from 'react';
import type { AgentContextReference } from '../session';
import type { Finding } from './CodeAnalysis';

interface Edge { id: string; ruleId: string | null }
interface GraphSymbol {
  label: string;
  sourceLocation: string | null;
  incoming: Edge[];
  outgoing: Edge[];
  stability: number | null;
}
export type Symbols = Record<string, GraphSymbol>;

interface Props {
  symbols: Symbols;
  symbolId: string | null | undefined;
  finding: Finding | undefined;
  onSelect: (context: AgentContextReference) => void;
}

export function SymbolInspector({ symbols, symbolId, finding, onSelect }: Props) {
  const [tab, setTab] = useState('Call Graph');
  const current = symbolId ? symbols[symbolId] : undefined;

  function attach(id: string) {
    const symbol = symbols[id];
    if (!symbol) return;
    onSelect({
      kind: 'call-graph-symbol', id, label: symbol.label, sourceLocation: symbol.sourceLocation,
      summary: `${symbol.label} · ${symbol.incoming.length} incoming · ${symbol.outgoing.length} outgoing`,
    });
  }

  function edges(title: string, items: Edge[]) {
    return <section>
      <h3>{title} ({items.length})</h3>
      {items.map(({ id, ruleId }) => (
        <button className="graph-node" key={id} data-violation={!!ruleId} onClick={() => attach(id)}>
          {ruleId && <strong>⚠ {ruleId} </strong>}
          {title === 'Incoming' ? '←' : '→'} {symbols[id]?.label}
        </button>
      ))}
    </section>;
  }

  return (
    <aside className="panel analysis symbol-inspector" aria-label="Symbol & Dependency Inspector">
      <h2>Symbol &amp; Dependency Inspector</h2>
      <div role="tablist" aria-label="Inspector views">
        {['Call Graph', 'Suggested Fix'].map(name => (
          <button key={name} className="button" role="tab" aria-selected={tab === name}
            onClick={() => setTab(name)}>{name}</button>
        ))}
      </div>
      <div role="tabpanel" aria-label={tab}>
        {tab === 'Suggested Fix' ? finding?.suggestedFix ? (
          <>
            <code>{finding.sourceLocation}</code>
            <pre>{finding.suggestedFix.split('\n').map((line, index) =>
              <span key={index} data-prefix={line[0]}>{line}</span>)}</pre>
          </>
        ) : <p>No suggested fix for this selection.</p> : (
          <>
            <label>Symbol
              <select value={symbolId ?? ''} onChange={event => attach(event.target.value)}>
                <option value="" disabled>Select a symbol</option>
                {Object.entries(symbols).map(([id, symbol]) =>
                  <option key={id} value={id}>{symbol.label}</option>)}
              </select>
            </label>
            {current && symbolId ? (
              <>
                <p>Stability {current.stability === null ? 'N/A' : Math.round(current.stability * 100) + '%'}</p>
                <meter aria-label="Stability" value={current.stability ?? 0} />
                {edges('Incoming', current.incoming)}
                <button className="graph-node graph-center" onClick={() => attach(symbolId)}>
                  {current.label}<br /><code>{current.sourceLocation}</code>
                </button>
                {edges('Outgoing', current.outgoing)}
              </>
            ) : <p>{finding ? 'No enclosing symbol found.' : 'Select a finding or symbol to inspect its calls.'}</p>}
          </>
        )}
      </div>
    </aside>
  );
}

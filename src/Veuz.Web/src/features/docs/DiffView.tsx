interface DiffViewProps {
  diff: string;
  source: string;
}

function classifyDiffLine(line: string): 'meta' | 'hunk' | 'add' | 'remove' | 'context' {
  if (line.startsWith('@@')) {
    return 'hunk';
  }
  if (line.startsWith('+++') || line.startsWith('---') || line.startsWith('diff --git') || line.startsWith('index ')) {
    return 'meta';
  }
  if (line.startsWith('+')) {
    return 'add';
  }
  if (line.startsWith('-')) {
    return 'remove';
  }
  return 'context';
}

export function DiffView({ diff, source }: DiffViewProps) {
  if (!diff.trim()) {
    return (
      <div className="doc-viewer__empty">
        No changes to display ({source === 'clean' ? 'matches git HEAD' : source}).
      </div>
    );
  }

  const lines = diff.replace(/\r\n/g, '\n').split('\n');
  if (lines.length > 0 && lines[lines.length - 1] === '') {
    lines.pop();
  }

  return (
    <div className="diff-view" role="region" aria-label="Document diff">
      <div className="diff-view__badge-row">
        <span className="badge">{source === 'unsaved' ? 'Unsaved draft diff' : source === 'untracked' ? 'New untracked file' : 'Git diff'}</span>
      </div>
      <pre className="diff-view__pre">
        <code>
          {lines.map((line, index) => {
            const kind = classifyDiffLine(line);
            return (
              <span key={index} className={`diff-view__line diff-view__line--${kind}`}>
                {line || ' '}
              </span>
            );
          })}
        </code>
      </pre>
    </div>
  );
}

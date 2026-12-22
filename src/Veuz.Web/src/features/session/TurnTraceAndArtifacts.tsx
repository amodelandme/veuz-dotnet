import type { TranscriptEntry, TranscriptToolCall } from './sessionApi';

function formatTraceSummary(toolCalls?: TranscriptToolCall[] | null): string {
  const toolCount = toolCalls?.length ?? 0;
  if (toolCount > 0) {
    const toolWord = toolCount === 1 ? '1 tool call' : `${toolCount} tool calls`;
    return `Raw Thinking Trace (${toolWord})`;
  }
  return 'Raw Thinking Trace';
}

/** Renders collapsible raw thinking/tool-call trace and changed-file badges for an agent turn. */
export function TurnTraceAndArtifacts({
  thinking,
  toolCalls,
  changedFiles,
}: Pick<TranscriptEntry, 'thinking' | 'toolCalls' | 'changedFiles'>) {
  const hasTrace = Boolean(thinking) || Boolean(toolCalls && toolCalls.length > 0);
  const hasChangedFiles = Boolean(changedFiles && changedFiles.length > 0);

  if (!hasTrace && !hasChangedFiles) {
    return null;
  }

  return (
    <>
      {hasTrace ? (
        <details className="transcript-turn__trace">
          <summary className="transcript-turn__trace-summary">{formatTraceSummary(toolCalls)}</summary>
          <div className="transcript-turn__trace-content">
            {thinking ? <pre className="transcript-turn__thinking-pre">{thinking}</pre> : null}
            {toolCalls && toolCalls.length > 0 ? (
              <ul className="transcript-turn__tool-list">
                {toolCalls.map((call, index) => (
                  <li key={`${call.toolName}-${index}`} className="transcript-turn__tool-item">
                    <span className="badge">{call.toolName}</span>
                    {call.summary ? <code className="transcript-turn__tool-summary">{call.summary}</code> : null}
                  </li>
                ))}
              </ul>
            ) : null}
          </div>
        </details>
      ) : null}

      {hasChangedFiles ? (
        <div className="transcript-turn__artifacts">
          {changedFiles!.map((file) => (
            <span key={file} className="badge badge--accent">
              {file}
            </span>
          ))}
        </div>
      ) : null}
    </>
  );
}

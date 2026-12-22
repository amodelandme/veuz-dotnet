import { useCallback, useEffect, useRef, useState } from 'react';
import { DiffView } from './DiffView';
import {
  fetchDocContent,
  fetchDocDiff,
  fetchDraftDiff,
  listDocs,
  saveDocContent,
  type DocChangedEvent,
  type DocDiffResponse,
  type DocSummary,
} from './docsApi';
import { SafeMarkdown } from './SafeMarkdown';

type ViewMode = 'preview' | 'raw' | 'diff';

const VIEW_MODE_LABELS: Record<ViewMode, string> = {
  preview: 'Preview',
  raw: 'Raw',
  diff: 'Diff',
};

const SELF_SAVE_SUPPRESSION_MS = 250;

interface DocViewerProps {
  /** Changes when the user switches Target Repo, resetting selection and reconnecting SSE. */
  repoKey: string;
}

export function DocViewer({ repoKey }: DocViewerProps) {
  const [documents, setDocuments] = useState<DocSummary[]>([]);
  const [selectedPath, setSelectedPath] = useState<string>('');
  const [savedContent, setSavedContent] = useState<string>('');
  const [draftContent, setDraftContent] = useState<string>('');
  const [mode, setMode] = useState<ViewMode>('preview');
  const [diff, setDiff] = useState<DocDiffResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [externalChangePending, setExternalChangePending] = useState(false);

  const isDirty = draftContent !== savedContent;
  const selectedPathRef = useRef(selectedPath);
  const isDirtyRef = useRef(isDirty);
  const modeRef = useRef(mode);
  const lastSaveRef = useRef<{ path: string; timestamp: number } | null>(null);
  selectedPathRef.current = selectedPath;
  isDirtyRef.current = isDirty;
  modeRef.current = mode;

  const loadDocumentList = useCallback(async (signal?: AbortSignal) => {
    const docs = await listDocs(signal);
    setDocuments(docs);
    setSelectedPath((current) => {
      if (current && docs.some((doc) => doc.path === current)) {
        return current;
      }
      return docs[0]?.path ?? '';
    });
  }, []);

  const loadSelectedContent = useCallback(async (path: string, signal?: AbortSignal) => {
    if (!path) {
      setSavedContent('');
      setDraftContent('');
      setDiff(null);
      return;
    }

    const doc = await fetchDocContent(path, signal);
    setSavedContent(doc.content);
    setDraftContent(doc.content);
    setExternalChangePending(false);
  }, []);

  const loadDiff = useCallback(
    async (path: string, draft: string, dirty: boolean, signal?: AbortSignal) => {
      if (!path) {
        setDiff(null);
        return;
      }

      const result = dirty
        ? await fetchDraftDiff(path, draft, signal)
        : await fetchDocDiff(path, signal);
      setDiff(result);
    },
    [],
  );

  // Initial load / Target Repo switch.
  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);
    setSelectedPath('');
    setSavedContent('');
    setDraftContent('');
    setDiff(null);
    setExternalChangePending(false);

    loadDocumentList(controller.signal)
      .catch((err: unknown) => {
        if (!controller.signal.aborted) {
          setError(err instanceof Error ? err.message : String(err));
        }
      })
      .finally(() => {
        if (!controller.signal.aborted) {
          setLoading(false);
        }
      });

    return () => controller.abort();
  }, [repoKey, loadDocumentList]);

  // Load content when selected path changes, or clear stale state when the last doc disappears.
  useEffect(() => {
    if (!selectedPath) {
      setSavedContent('');
      setDraftContent('');
      setDiff(null);
      setExternalChangePending(false);
      return;
    }
    const controller = new AbortController();
    setError(null);
    loadSelectedContent(selectedPath, controller.signal).catch((err: unknown) => {
      if (!controller.signal.aborted) {
        setError(err instanceof Error ? err.message : String(err));
      }
    });
    return () => controller.abort();
  }, [selectedPath, repoKey, loadSelectedContent]);

  // Refresh diff when viewing Diff mode.
  useEffect(() => {
    if (mode !== 'diff' || !selectedPath) {
      return;
    }
    const controller = new AbortController();
    loadDiff(selectedPath, draftContent, isDirty, controller.signal).catch((err: unknown) => {
      if (!controller.signal.aborted) {
        setError(err instanceof Error ? err.message : String(err));
      }
    });
    return () => controller.abort();
  }, [mode, selectedPath, draftContent, isDirty, loadDiff]);

  // Subscribe to live Target Repo document updates via SSE.
  useEffect(() => {
    if (typeof EventSource === 'undefined') {
      return;
    }

    const source = new EventSource('/api/docs/events');
    const handleDocChanged = (event: Event) => {
      const message = event as MessageEvent<string>;
      let payload: DocChangedEvent;
      try {
        payload = JSON.parse(message.data) as DocChangedEvent;
      } catch {
        return;
      }

      loadDocumentList().catch(() => {
        // Keep current list on transient refresh failure.
      });

      if (payload.path === selectedPathRef.current) {
        const lastSave = lastSaveRef.current;
        if (
          lastSave &&
          lastSave.path === payload.path &&
          Date.now() - lastSave.timestamp < SELF_SAVE_SUPPRESSION_MS
        ) {
          return;
        }

        if (isDirtyRef.current) {
          setExternalChangePending(true);
        } else {
          loadSelectedContent(payload.path).catch(() => {
            // Keep current content on transient refresh failure.
          });
          if (modeRef.current === 'diff') {
            loadDiff(payload.path, '', false).catch(() => {
              // Ignore transient diff errors.
            });
          }
        }
      }
    };

    source.addEventListener('doc_changed', handleDocChanged);
    return () => {
      source.removeEventListener('doc_changed', handleDocChanged);
      source.close();
    };
  }, [repoKey, loadDocumentList, loadSelectedContent, loadDiff]);

  async function handleSave() {
    if (!selectedPath || !isDirty) {
      return;
    }

    setSaving(true);
    setError(null);
    try {
      const saved = await saveDocContent(selectedPath, draftContent);
      lastSaveRef.current = { path: selectedPath, timestamp: Date.now() };
      setSavedContent(saved.content);
      setDraftContent(saved.content);
      setExternalChangePending(false);
      // When already on Diff mode, flipping isDirty -> false triggers the diff effect automatically.
      if (modeRef.current !== 'diff') {
        const updatedDiff = await fetchDocDiff(selectedPath);
        setDiff(updatedDiff);
      }
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setSaving(false);
    }
  }

  async function handleReloadFromDisk() {
    if (!selectedPath) {
      return;
    }
    setError(null);
    try {
      await loadSelectedContent(selectedPath);
      if (mode === 'diff') {
        await loadDiff(selectedPath, '', false);
      }
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    }
  }

  return (
    <section className="panel doc-viewer" aria-label="ADR and Glossary viewer">
      <div className="doc-viewer__toolbar">
        <div className="doc-viewer__picker">
          <label className="sr-only" htmlFor="doc-viewer-select">
            Document
          </label>
          <select
            id="doc-viewer-select"
            className="select"
            aria-label="Document"
            value={selectedPath}
            onChange={(event) => setSelectedPath(event.target.value)}
            disabled={documents.length === 0}
          >
            {documents.length === 0 ? (
              <option value="">No docs found</option>
            ) : (
              documents.map((doc) => (
                <option key={doc.path} value={doc.path}>
                  {doc.path}
                </option>
              ))
            )}
          </select>
          {isDirty ? <span className="badge badge--warn">Unsaved</span> : null}
        </div>

        <div className="doc-viewer__controls">
          <div className="segmented" role="tablist" aria-label="Document view mode">
            {(['preview', 'raw', 'diff'] as const).map((tab) => (
              <button
                key={tab}
                type="button"
                role="tab"
                aria-selected={mode === tab}
                className="segmented__tab"
                onClick={() => setMode(tab)}
              >
                {VIEW_MODE_LABELS[tab]}
              </button>
            ))}
          </div>
          <button
            type="button"
            className="button button--primary"
            onClick={handleSave}
            disabled={!selectedPath || !isDirty || saving}
          >
            {saving ? 'Saving…' : 'Save'}
          </button>
        </div>
      </div>

      {externalChangePending ? (
        <div className="doc-viewer__banner" role="status">
          <span>This document changed on disk while you have unsaved edits.</span>
          <button type="button" className="button" onClick={handleReloadFromDisk}>
            Reload from disk
          </button>
        </div>
      ) : null}

      {error ? (
        <div className="inline-error" role="alert">
          {error}
        </div>
      ) : null}

      <div className="doc-viewer__body">
        {loading ? (
          <div className="doc-viewer__empty">Loading documents…</div>
        ) : !selectedPath ? (
          <div className="doc-viewer__empty">
            No <code>GLOSSARY.md</code> or Markdown files found under <code>docs/</code> or <code>Docs/</code>.
          </div>
        ) : mode === 'preview' ? (
          <SafeMarkdown content={draftContent} />
        ) : mode === 'raw' ? (
          <textarea
            aria-label="Markdown editor"
            className="doc-viewer__textarea"
            value={draftContent}
            onChange={(event) => setDraftContent(event.target.value)}
            spellCheck={false}
          />
        ) : (
          <DiffView diff={diff?.diff ?? ''} source={diff?.source ?? 'clean'} />
        )}
      </div>
    </section>
  );
}

import { useCallback, useEffect, useRef, useState, type MutableRefObject } from 'react';
import { AnnotatedMarkdownView } from './AnnotatedMarkdownView';
import { DiffView } from './DiffView';
import {
  createDocComment,
  fetchDocComments,
  fetchDocContent,
  fetchDocDiff,
  fetchDraftDiff,
  listDocs,
  replyToDocComment,
  saveDocContent,
  updateDocCommentStatus,
  type DocChangedEvent,
  type DocCommentThread,
  type DocDiffResponse,
  type DocSummary,
} from './docsApi';
import type { MarkdownBlock } from './markdownBlocks';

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
  /** Incremented by Stage 1 Live Send when the Agent Runner modifies files or clears sent comments. */
  refreshToken?: number;
  /** Notifies Stage 1 whenever a comment or saved edit changes the server-side queue. */
  onQueueChanged?: () => void;
  /** Reports the relative path of an unsaved raw edit (or null when clean) for the queued badge. */
  onDirtyPathChange?: (dirtyPath: string | null) => void;
  /** Allows Live Send to persist any unsaved raw edit before invoking the Agent Runner. */
  flushDirtyRef?: MutableRefObject<(() => Promise<boolean>) | null>;
}

export function DocViewer({
  repoKey,
  refreshToken = 0,
  onQueueChanged,
  onDirtyPathChange,
  flushDirtyRef,
}: DocViewerProps) {
  const [documents, setDocuments] = useState<DocSummary[]>([]);
  const [selectedPath, setSelectedPath] = useState<string>('');
  const [savedContent, setSavedContent] = useState<string>('');
  const [draftContent, setDraftContent] = useState<string>('');
  const [comments, setComments] = useState<DocCommentThread[]>([]);
  const [commentBusy, setCommentBusy] = useState(false);
  const [mode, setMode] = useState<ViewMode>('preview');
  const [diff, setDiff] = useState<DocDiffResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [externalChangePending, setExternalChangePending] = useState(false);

  const isDirty = draftContent !== savedContent;
  const selectedPathRef = useRef(selectedPath);
  const isDirtyRef = useRef(isDirty);
  const draftContentRef = useRef(draftContent);
  const modeRef = useRef(mode);
  const lastSaveRef = useRef<{ path: string; timestamp: number } | null>(null);
  selectedPathRef.current = selectedPath;
  isDirtyRef.current = isDirty;
  draftContentRef.current = draftContent;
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
      setComments([]);
      setDiff(null);
      return;
    }

    const [doc, threads] = await Promise.all([
      fetchDocContent(path, signal),
      fetchDocComments(path, signal),
    ]);
    setSavedContent(doc.content);
    setDraftContent(doc.content);
    setComments(threads);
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

  // Report unsaved raw edit path up to Stage 1 for the queued-changes badge.
  useEffect(() => {
    onDirtyPathChange?.(isDirty && selectedPath ? selectedPath : null);
  }, [isDirty, selectedPath, onDirtyPathChange]);

  // Initial load / Target Repo switch.
  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);
    setSelectedPath('');
    setSavedContent('');
    setDraftContent('');
    setComments([]);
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
      setComments([]);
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

  // Refresh docs & comments when Live Send emits file_change or completes a queued batch.
  useEffect(() => {
    if (refreshToken === 0) {
      return;
    }
    const controller = new AbortController();
    loadDocumentList(controller.signal).catch(() => {
      // Keep current document list on transient refresh failure.
    });
    const activePath = selectedPathRef.current;
    if (activePath) {
      if (isDirtyRef.current) {
        setExternalChangePending(true);
        fetchDocComments(activePath, controller.signal)
          .then((threads) => {
            if (!controller.signal.aborted) {
              setComments(threads);
            }
          })
          .catch(() => {
            // Ignore transient comment refresh failures.
          });
      } else {
        loadSelectedContent(activePath, controller.signal).catch(() => {
          // Keep current content on transient refresh failure.
        });
        if (modeRef.current === 'diff') {
          loadDiff(activePath, '', false, controller.signal).catch(() => {
            // Ignore transient diff errors.
          });
        }
      }
    }
    return () => controller.abort();
  }, [refreshToken, loadDocumentList, loadSelectedContent, loadDiff]);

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

  const persistCurrentDraft = useCallback(async (): Promise<boolean> => {
    const activePath = selectedPathRef.current;
    if (!activePath || !isDirtyRef.current) {
      return true;
    }

    setSaving(true);
    setError(null);
    try {
      const saved = await saveDocContent(activePath, draftContentRef.current);
      lastSaveRef.current = { path: activePath, timestamp: Date.now() };
      setSavedContent(saved.content);
      setDraftContent(saved.content);
      isDirtyRef.current = false;
      setExternalChangePending(false);
      onQueueChanged?.();
      // When already on Diff mode, flipping isDirty -> false triggers the diff effect automatically.
      if (modeRef.current !== 'diff') {
        fetchDocDiff(activePath)
          .then((updatedDiff) => setDiff(updatedDiff))
          .catch(() => {
            // Non-fatal if diff preview isn't active.
          });
      }
      return true;
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
      return false;
    } finally {
      setSaving(false);
    }
  }, [onQueueChanged]);

  useEffect(() => {
    if (!flushDirtyRef) {
      return;
    }
    flushDirtyRef.current = persistCurrentDraft;
    return () => {
      flushDirtyRef.current = null;
    };
  }, [flushDirtyRef, persistCurrentDraft]);

  function handleSave() {
    void persistCurrentDraft();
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

  async function handleCreateComment(block: MarkdownBlock, body: string) {
    if (!selectedPath) {
      return;
    }
    setCommentBusy(true);
    setError(null);
    try {
      const created = await createDocComment({
        path: selectedPath,
        blockId: block.id,
        headingPath: block.headingPath,
        blockExcerpt: block.excerpt,
        body,
      });
      setComments((prev) => [...prev, created]);
      onQueueChanged?.();
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setCommentBusy(false);
    }
  }

  async function handleReplyComment(threadId: string, body: string) {
    setCommentBusy(true);
    setError(null);
    try {
      const updated = await replyToDocComment(threadId, body);
      setComments((prev) => prev.map((thread) => (thread.id === threadId ? updated : thread)));
      onQueueChanged?.();
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setCommentBusy(false);
    }
  }

  async function handleToggleCommentStatus(threadId: string, nextStatus: 'open' | 'resolved') {
    setCommentBusy(true);
    setError(null);
    try {
      const updated = await updateDocCommentStatus(threadId, nextStatus);
      setComments((prev) => prev.map((thread) => (thread.id === threadId ? updated : thread)));
      onQueueChanged?.();
    } catch (err: unknown) {
      setError(err instanceof Error ? err.message : String(err));
    } finally {
      setCommentBusy(false);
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
          <AnnotatedMarkdownView
            content={draftContent}
            threads={comments}
            busy={commentBusy}
            onCreateComment={handleCreateComment}
            onReply={handleReplyComment}
            onToggleStatus={handleToggleCommentStatus}
          />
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

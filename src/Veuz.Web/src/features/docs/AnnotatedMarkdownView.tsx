import { useId, useMemo, useState, type FormEvent } from 'react';
import { DocCommentThreadCard } from './DocCommentThreadCard';
import type { DocCommentThread } from './docsApi';
import { anchorThreadsToBlocks, parseMarkdownBlocks, type MarkdownBlock } from './markdownBlocks';
import { SafeMarkdown } from './SafeMarkdown';

interface AnnotatedMarkdownViewProps {
  content: string;
  threads: DocCommentThread[];
  busy: boolean;
  onCreateComment: (block: MarkdownBlock, body: string) => Promise<boolean>;
  onReply: (threadId: string, body: string) => Promise<boolean>;
  onToggleStatus: (threadId: string, nextStatus: 'open' | 'resolved') => Promise<boolean>;
}

/**
 * Renders Stage 1 Markdown split into stable blocks with Google-Docs/PR-style inline comment
 * threads anchored beside their corresponding block.
 */
export function AnnotatedMarkdownView({
  content,
  threads,
  busy,
  onCreateComment,
  onReply,
  onToggleStatus,
}: AnnotatedMarkdownViewProps) {
  const [composingBlockId, setComposingBlockId] = useState<string | null>(null);
  const [draft, setDraft] = useState('');
  const composerInputId = useId();

  const blocks = useMemo(() => parseMarkdownBlocks(content), [content]);
  const anchored = useMemo(() => anchorThreadsToBlocks(blocks, threads), [blocks, threads]);

  if (blocks.length === 0) {
    return <SafeMarkdown content={content} />;
  }

  async function handleCreateSubmit(event: FormEvent, block: MarkdownBlock) {
    event.preventDefault();
    const trimmed = draft.trim();
    if (!trimmed || busy) {
      return;
    }
    const ok = await onCreateComment(block, trimmed);
    if (ok) {
      setDraft('');
      setComposingBlockId(null);
    }
  }

  return (
    <div className="annotated-doc">
      {blocks.map((block) => {
        const blockThreads = anchored.byBlockId.get(block.id) ?? [];
        const isComposing = composingBlockId === block.id;
        const hasOpenThreads = blockThreads.some((t) => t.status !== 'resolved');
        const hasRailContent = blockThreads.length > 0 || isComposing;

        return (
          <div
            key={block.id}
            className={`annotated-block${hasOpenThreads ? ' annotated-block--commented' : ''}${
              hasRailContent ? ' annotated-block--with-rail' : ''
            }`}
          >
            <div className="annotated-block__content">
              <SafeMarkdown content={block.markdown} />
              <div className="annotated-block__gutter">
                <button
                  type="button"
                  className="button button--compact annotated-block__comment-trigger"
                  aria-label={`Comment on "${block.excerpt || 'section'}"`}
                  onClick={() => {
                    setComposingBlockId(isComposing ? null : block.id);
                    setDraft('');
                  }}
                >
                  + Comment
                </button>
              </div>
            </div>

            {hasRailContent ? (
              <div className="annotated-block__rail">
                {blockThreads.map((thread) => (
                  <DocCommentThreadCard
                    key={thread.id}
                    thread={thread}
                    busy={busy}
                    onReply={onReply}
                    onToggleStatus={onToggleStatus}
                  />
                ))}

                {isComposing ? (
                  <form
                    className="comment-composer"
                    onSubmit={(event) => void handleCreateSubmit(event, block)}
                  >
                    <label className="field__label" htmlFor={composerInputId}>
                      New inline comment
                    </label>
                    <textarea
                      id={composerInputId}
                      className="comment-composer__input"
                      rows={2}
                      placeholder="Leave feedback on this block…"
                      value={draft}
                      disabled={busy}
                      onChange={(event) => setDraft(event.target.value)}
                    />
                    <div className="comment-composer__actions">
                      <button
                        type="button"
                        className="button button--compact"
                        disabled={busy}
                        onClick={() => {
                          setComposingBlockId(null);
                          setDraft('');
                        }}
                      >
                        Cancel
                      </button>
                      <button
                        type="submit"
                        className="button button--primary button--compact"
                        disabled={busy || !draft.trim()}
                      >
                        Add comment
                      </button>
                    </div>
                  </form>
                ) : null}
              </div>
            ) : null}
          </div>
        );
      })}

      {anchored.unanchored.length > 0 ? (
        <div className="annotated-doc__unanchored">
          <div className="annotated-doc__unanchored-title">Other comments on this document</div>
          {anchored.unanchored.map((thread) => (
            <DocCommentThreadCard
              key={thread.id}
              thread={thread}
              busy={busy}
              onReply={onReply}
              onToggleStatus={onToggleStatus}
            />
          ))}
        </div>
      ) : null}
    </div>
  );
}

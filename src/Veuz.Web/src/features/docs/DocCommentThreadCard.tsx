import { useId, useState, type FormEvent } from 'react';
import type { DocCommentThread } from './docsApi';
import { SafeMarkdown } from './SafeMarkdown';

interface DocCommentThreadCardProps {
  thread: DocCommentThread;
  busy: boolean;
  onReply: (threadId: string, body: string) => Promise<boolean>;
  onToggleStatus: (threadId: string, nextStatus: 'open' | 'resolved') => Promise<boolean>;
}

/**
 * Renders an inline block-anchored ADR comment thread: open threads appear expanded beside
 * their Markdown block, while resolved threads collapse into a native `<details>` disclosure.
 */
export function DocCommentThreadCard({
  thread,
  busy,
  onReply,
  onToggleStatus,
}: DocCommentThreadCardProps) {
  const [replyDraft, setReplyDraft] = useState('');
  const replyInputId = useId();
  const isResolved = thread.status === 'resolved';
  const unsentCount = thread.messages.filter((m) => m.author === 'user' && !m.sentAt).length;

  async function handleReplySubmit(event: FormEvent) {
    event.preventDefault();
    const trimmed = replyDraft.trim();
    if (!trimmed || busy) {
      return;
    }
    const ok = await onReply(thread.id, trimmed);
    if (ok) {
      setReplyDraft('');
    }
  }

  const messageList = (
    <div className="comment-thread__messages">
      {thread.messages.map((message) => (
        <div key={message.id} className="comment-thread__message">
          <div className="comment-thread__meta">
            <span className="comment-thread__author">
              {message.author === 'agent' ? 'Agent' : '@user'}
            </span>
            {message.author === 'user' && !message.sentAt && !isResolved ? (
              <span className="badge badge--warn">Queued</span>
            ) : null}
          </div>
          <div className="comment-thread__body">
            <SafeMarkdown content={message.body} />
          </div>
        </div>
      ))}
    </div>
  );

  if (isResolved) {
    const countLabel =
      thread.messages.length === 1 ? '1 comment' : `${thread.messages.length} comments`;
    return (
      <details className="comment-thread comment-thread--resolved">
        <summary className="comment-thread__summary">
          <span>Resolved thread ({countLabel})</span>
          {thread.blockExcerpt ? (
            <span className="comment-thread__summary-excerpt">{thread.blockExcerpt}</span>
          ) : null}
        </summary>
        <div className="comment-thread__resolved-body">
          {messageList}
          <div className="comment-thread__actions">
            <button
              type="button"
              className="button button--compact"
              disabled={busy}
              onClick={() => {
                void onToggleStatus(thread.id, 'open');
              }}
            >
              Reopen
            </button>
          </div>
        </div>
      </details>
    );
  }

  return (
    <article className="comment-thread comment-thread--open" aria-label="Inline comment thread">
      <div className="comment-thread__header">
        <span className="badge badge--warn">
          {unsentCount > 0 ? 'Open · Queued' : 'Open'}
        </span>
        <button
          type="button"
          className="button button--compact"
          disabled={busy}
          onClick={() => {
            void onToggleStatus(thread.id, 'resolved');
          }}
        >
          Resolve
        </button>
      </div>

      {messageList}

      <form className="comment-thread__reply-form" onSubmit={(event) => void handleReplySubmit(event)}>
        <label className="sr-only" htmlFor={replyInputId}>
          Reply to comment thread
        </label>
        <input
          id={replyInputId}
          type="text"
          className="field__input comment-thread__reply-input"
          placeholder="Reply…"
          value={replyDraft}
          disabled={busy}
          onChange={(event) => setReplyDraft(event.target.value)}
        />
        <button
          type="submit"
          className="button button--compact"
          disabled={busy || !replyDraft.trim()}
        >
          Reply
        </button>
      </form>
    </article>
  );
}

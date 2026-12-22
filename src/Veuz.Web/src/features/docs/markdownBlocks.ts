import type { DocCommentThread } from './docsApi';

export interface MarkdownBlock {
  id: string;
  headingPath: string;
  excerpt: string;
  markdown: string;
}

const FENCE_PATTERN = /^\s*(`{3,}|~{3,})/;
const HEADING_PATTERN = /^(#{1,6})\s+(.+?)\s*#*\s*$/;
const TABLE_ROW_PATTERN = /^\s*\|.*\|\s*$/;
const LIST_ITEM_PATTERN = /^\s*(?:[-*+]|\d+[.)])\s+/;
const BLOCKQUOTE_PATTERN = /^\s*>/;
const HR_PATTERN = /^\s*(?:[-*_]\s*){3,}$/;

function slugify(value: string): string {
  const slug = value
    .toLowerCase()
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '');
  return slug || 'root';
}

function hashText(value: string): string {
  // Deterministic FNV-1a 32-bit hash for stable cross-reload block anchors.
  let hash = 0x811c9dc5;
  for (let i = 0; i < value.length; i += 1) {
    hash ^= value.charCodeAt(i);
    hash = Math.imul(hash, 0x01000193);
  }
  return (hash >>> 0).toString(16).padStart(8, '0');
}

function buildExcerpt(markdown: string): string {
  const cleaned = markdown
    .replace(/^#{1,6}\s+/, '')
    .replace(/[`*_>#]/g, ' ')
    .replace(/\s+/g, ' ')
    .trim();
  return cleaned.length <= 120 ? cleaned : `${cleaned.slice(0, 117)}…`;
}

/**
 * Splits a Markdown document into top-level renderable blocks with stable heading-path +
 * content-hash identifiers so inline comment threads stay anchored across reloads.
 */
export function parseMarkdownBlocks(content: string): MarkdownBlock[] {
  const lines = content.replace(/\r\n/g, '\n').replace(/\r/g, '\n').split('\n');
  const rawBlocks: Array<{ markdown: string; headingPath: string }> = [];
  const headingStack: Array<{ level: number; text: string }> = [];

  let i = 0;
  const lineAt = (index: number): string => lines[index] ?? '';
  const currentHeadingPath = () => headingStack.map((item) => item.text).join(' / ');

  while (i < lines.length) {
    const line = lineAt(i);
    if (!line.trim()) {
      i += 1;
      continue;
    }

    // Fenced code block.
    const fenceMatch = FENCE_PATTERN.exec(line);
    const fence = fenceMatch?.[1];
    if (fence) {
      const marker = fence.charAt(0);
      const markerPrefix = marker.repeat(fence.length);
      const start = i;
      i += 1;
      while (i < lines.length) {
        const trimmed = lineAt(i).trim();
        if (trimmed.startsWith(markerPrefix) && trimmed.replaceAll(marker, '') === '') {
          i += 1;
          break;
        }
        i += 1;
      }
      rawBlocks.push({
        markdown: lines.slice(start, i).join('\n'),
        headingPath: currentHeadingPath(),
      });
      continue;
    }

    // ATX heading.
    const headingMatch = HEADING_PATTERN.exec(line);
    if (headingMatch?.[1] && headingMatch[2]) {
      const level = headingMatch[1].length;
      const text = headingMatch[2].trim();
      while (headingStack.length > 0 && (headingStack[headingStack.length - 1]?.level ?? 0) >= level) {
        headingStack.pop();
      }
      headingStack.push({ level, text });
      rawBlocks.push({
        markdown: line,
        headingPath: currentHeadingPath(),
      });
      i += 1;
      continue;
    }

    // Horizontal rule.
    if (HR_PATTERN.test(line)) {
      rawBlocks.push({ markdown: line, headingPath: currentHeadingPath() });
      i += 1;
      continue;
    }

    // Table block.
    if (TABLE_ROW_PATTERN.test(line)) {
      const start = i;
      i += 1;
      while (i < lines.length && lineAt(i).trim() && TABLE_ROW_PATTERN.test(lineAt(i))) {
        i += 1;
      }
      rawBlocks.push({ markdown: lines.slice(start, i).join('\n'), headingPath: currentHeadingPath() });
      continue;
    }

    // Blockquote block.
    if (BLOCKQUOTE_PATTERN.test(line)) {
      const start = i;
      i += 1;
      while (i < lines.length && lineAt(i).trim() && BLOCKQUOTE_PATTERN.test(lineAt(i))) {
        i += 1;
      }
      rawBlocks.push({ markdown: lines.slice(start, i).join('\n'), headingPath: currentHeadingPath() });
      continue;
    }

    // List block (contiguous list items and indented continuations).
    if (LIST_ITEM_PATTERN.test(line)) {
      const start = i;
      i += 1;
      while (
        i < lines.length &&
        lineAt(i).trim() &&
        (LIST_ITEM_PATTERN.test(lineAt(i)) || /^\s{2,}/.test(lineAt(i)))
      ) {
        i += 1;
      }
      rawBlocks.push({ markdown: lines.slice(start, i).join('\n'), headingPath: currentHeadingPath() });
      continue;
    }

    // Plain paragraph until blank line or next structural block.
    const start = i;
    i += 1;
    while (i < lines.length) {
      const next = lineAt(i);
      if (
        !next.trim() ||
        FENCE_PATTERN.test(next) ||
        HEADING_PATTERN.test(next) ||
        HR_PATTERN.test(next) ||
        TABLE_ROW_PATTERN.test(next) ||
        BLOCKQUOTE_PATTERN.test(next) ||
        LIST_ITEM_PATTERN.test(next)
      ) {
        break;
      }
      i += 1;
    }
    rawBlocks.push({ markdown: lines.slice(start, i).join('\n'), headingPath: currentHeadingPath() });
  }

  const seenIds = new Map<string, number>();
  return rawBlocks.map((block) => {
    const normalized = block.markdown.replace(/\s+/g, ' ').trim();
    const baseId = `${slugify(block.headingPath)}:${hashText(normalized)}`;
    const count = seenIds.get(baseId) ?? 0;
    seenIds.set(baseId, count + 1);
    const id = count === 0 ? baseId : `${baseId}-${count}`;
    return {
      id,
      headingPath: block.headingPath,
      excerpt: buildExcerpt(block.markdown),
      markdown: block.markdown,
    };
  });
}

function normalizeMatch(value: string | null | undefined): string {
  return (value ?? '').replace(/…+$/, '').replace(/\s+/g, ' ').trim().toLowerCase();
}

const MIN_REVERSE_SUBSTRING_LENGTH = 16;

export interface AnchoredComments {
  byBlockId: Map<string, DocCommentThread[]>;
  unanchored: DocCommentThread[];
}

/**
 * Matches persisted comment threads to parsed Markdown blocks by exact blockId first, then
 * gracefully falls back to blockExcerpt or headingPath when surrounding Markdown shifts.
 */
export function anchorThreadsToBlocks(
  blocks: MarkdownBlock[],
  threads: DocCommentThread[],
): AnchoredComments {
  const byBlockId = new Map<string, DocCommentThread[]>();
  const unanchored: DocCommentThread[] = [];

  const append = (blockId: string, thread: DocCommentThread) => {
    const existing = byBlockId.get(blockId) ?? [];
    existing.push(thread);
    byBlockId.set(blockId, existing);
  };

  for (const thread of threads) {
    const exact = blocks.find((b) => b.id === thread.blockId);
    if (exact) {
      append(exact.id, thread);
      continue;
    }

    const threadExcerpt = normalizeMatch(thread.blockExcerpt);
    if (threadExcerpt) {
      const byExcerpt = blocks.find((b) => {
        const blockText = normalizeMatch(b.excerpt);
        const blockRaw = normalizeMatch(b.markdown);
        if (!blockText) {
          return false;
        }
        return (
          blockText === threadExcerpt ||
          blockRaw.includes(threadExcerpt) ||
          (blockText.length >= MIN_REVERSE_SUBSTRING_LENGTH && threadExcerpt.includes(blockText))
        );
      });
      if (byExcerpt) {
        append(byExcerpt.id, thread);
        continue;
      }
    }

    const threadHeading = normalizeMatch(thread.headingPath);
    if (threadHeading) {
      const byHeading = blocks.find((b) => {
        const blockHeading = normalizeMatch(b.headingPath);
        return blockHeading === threadHeading || blockHeading.endsWith(` / ${threadHeading}`);
      });
      if (byHeading) {
        append(byHeading.id, thread);
        continue;
      }
    }

    unanchored.push(thread);
  }

  return { byBlockId, unanchored };
}

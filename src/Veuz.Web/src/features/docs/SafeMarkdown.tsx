import ReactMarkdown, { type Components } from 'react-markdown';
import remarkGfm from 'remark-gfm';

const SAFE_PROTOCOLS = new Set(['http:', 'https:', 'mailto:']);

/**
 * Allows only safe external protocols and relative/hash links; blocks `javascript:`,
 * `vbscript:`, and `data:` URIs in rendered Markdown.
 */
function sanitizeUrl(url: string): string {
  const trimmed = url.trim();
  if (!trimmed) {
    return '';
  }

  if (trimmed.startsWith('//')) {
    return '';
  }

  if (trimmed.startsWith('#') || trimmed.startsWith('/') || trimmed.startsWith('./') || trimmed.startsWith('../')) {
    return trimmed;
  }

  try {
    const parsed = new URL(trimmed, 'http://localhost');
    if (trimmed.includes(':')) {
      return SAFE_PROTOCOLS.has(parsed.protocol) ? trimmed : '';
    }
    return trimmed;
  } catch {
    return '';
  }
}

const markdownComponents: Components = {
  a: ({ href, children, ...props }) => {
    const safeHref = href ? sanitizeUrl(href) : '';
    if (!safeHref) {
      return <span>{children}</span>;
    }
    const isExternal = safeHref.startsWith('http://') || safeHref.startsWith('https://');
    return (
      <a
        {...props}
        href={safeHref}
        {...(isExternal ? { target: '_blank', rel: 'noopener noreferrer' } : {})}
      >
        {children}
      </a>
    );
  },
  img: ({ src, alt, ...props }) => {
    const safeSrc = src ? sanitizeUrl(src) : '';
    if (!safeSrc) {
      return <span>{alt ?? ''}</span>;
    }
    return <img {...props} src={safeSrc} alt={alt ?? ''} />;
  },
};

/**
 * Renders Markdown safely into React elements using `react-markdown` without `rehype-raw` or
 * `dangerouslySetInnerHTML`. Raw HTML inside Markdown is escaped as inert text.
 */
export function SafeMarkdown({ content }: { content: string }) {
  return (
    <div className="markdown-body">
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        urlTransform={sanitizeUrl}
        components={markdownComponents}
      >
        {content}
      </ReactMarkdown>
    </div>
  );
}

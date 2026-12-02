/** Minimal, XSS-safe rendering model for assistant answers: paragraphs, lists, **bold**, and [n] citations. */
export type Inline = { t: 'text'; v: string } | { t: 'bold'; v: string } | { t: 'cite'; n: number };
export type Block = { type: 'p'; inlines: Inline[] } | { type: 'ol' | 'ul'; items: Inline[][] };

const INLINE = /(\*\*[^*]+\*\*|\[\d+\])/g;

export function parseInline(text: string): Inline[] {
  const out: Inline[] = [];
  for (const part of text.split(INLINE)) {
    if (!part) continue;
    if (part.startsWith('**') && part.endsWith('**')) out.push({ t: 'bold', v: part.slice(2, -2) });
    else if (/^\[\d+\]$/.test(part)) out.push({ t: 'cite', n: Number(part.slice(1, -1)) });
    else out.push({ t: 'text', v: part });
  }
  return out;
}

export function parseAnswer(text: string): Block[] {
  const blocks: Block[] = [];
  let list: { type: 'ol' | 'ul'; items: Inline[][] } | null = null;
  let para: string[] = [];

  const flushPara = () => {
    if (para.length) blocks.push({ type: 'p', inlines: parseInline(para.join(' ')) });
    para = [];
  };
  const flushList = () => {
    if (list) blocks.push(list);
    list = null;
  };

  for (const raw of text.split('\n')) {
    const line = raw.trim();
    const ordered = /^\d+[.)]\s+(.*)$/.exec(line);
    const bullet = /^[-*•]\s+(.*)$/.exec(line);
    if (ordered || bullet) {
      flushPara();
      const type = ordered ? 'ol' : 'ul';
      if (!list || list.type !== type) {
        flushList();
        list = { type, items: [] };
      }
      list.items.push(parseInline((ordered ?? bullet)![1]));
    } else if (line === '') {
      flushPara();
      flushList();
    } else {
      flushList();
      para.push(line);
    }
  }
  flushPara();
  flushList();
  return blocks;
}

export const pct = (score: number) => `${Math.round(score * 100)}%`;
export const ms = (value: number) => (value >= 1000 ? `${(value / 1000).toFixed(1)} s` : `${value} ms`);

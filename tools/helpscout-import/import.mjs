#!/usr/bin/env node
// Imports a public help-center site (Help Scout Docs layout) into the DeskRAG knowledge base.
//
//   node tools/helpscout-import/import.mjs --site https://example.helpscoutdocs.com --report
//   node tools/helpscout-import/import.mjs --site https://example.helpscoutdocs.com --dry-run
//   node tools/helpscout-import/import.mjs --site https://example.helpscoutdocs.com --demo-role support_agent
//
// Standard library only (Node 20+). Discovery reads sitemap.xml first and fills gaps by following on-site links;
// it never leaves the site's host. Requests are sequential with a delay, retried with backoff, and honour
// Retry-After and robots.txt. Run with --help for every option.

import { createHash } from 'node:crypto';
import { mkdir, readFile, writeFile } from 'node:fs/promises';
import { dirname, resolve } from 'node:path';
import { parseArgs } from 'node:util';

const USER_AGENT = 'DeskRAG-docs-importer/1.0';
const IMPORT_BATCH = 25; // server limit per request

const HELP = `Usage: node import.mjs --site <url> [options]

Discovery and scraping
  --site <url>          Help-center home page (required unless --from is given)
  --report              Analyse the site (page counts, depth, URL patterns) and stop
  --delay <ms>          Pause between requests (default 1000)
  --max-pages <n>       Safety cap on pages fetched (default 1000)
  --out <file>          Dataset JSON to write (default tools/helpscout-import/output/<host>.json)
  --from <file>         Skip scraping and ingest a dataset written earlier

Ingestion
  --dry-run             Scrape and write the dataset, but do not send it to DeskRAG
  --api <url>           DeskRAG server (default http://localhost:5080)
  --token <jwt>         Staff access token (or env DESKRAG_TOKEN)
  --username <name>     Staff password sign-in (password from env DESKRAG_PASSWORD)
  --demo-role <role>    One-click sign-in on demo deployments, e.g. support_agent
  --source-type <type>  manual | faq | resolved_ticket | internal_policy (default manual)
  --access-role <role>  public | support_agent | hr_admin (default public)
  --prune               Delete documents previously imported from this site that are no longer on it
`;

// ---------------------------------------------------------------------------------------------- options

const { values: opt } = parseArgs({
  options: {
    site: { type: 'string' },
    report: { type: 'boolean', default: false },
    delay: { type: 'string', default: '1000' },
    'max-pages': { type: 'string', default: '1000' },
    out: { type: 'string' },
    from: { type: 'string' },
    'dry-run': { type: 'boolean', default: false },
    api: { type: 'string', default: 'http://localhost:5080' },
    token: { type: 'string' },
    username: { type: 'string' },
    'demo-role': { type: 'string' },
    'source-type': { type: 'string', default: 'manual' },
    'access-role': { type: 'string', default: 'public' },
    prune: { type: 'boolean', default: false },
    help: { type: 'boolean', short: 'h', default: false },
  },
  strict: true,
});

if (opt.help || (!opt.site && !opt.from)) {
  console.log(HELP);
  process.exit(opt.help ? 0 : 1);
}

const delayMs = Math.max(0, Number(opt.delay) || 0);
const maxPages = Math.max(1, Number(opt['max-pages']) || 1000);
const log = (...a) => console.log(...a);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

// ---------------------------------------------------------------------------------------------- HTTP

let lastRequestAt = 0;
let requestCount = 0;

/** Polite GET: sequential, spaced by --delay, retried on network errors, 429 and 5xx. Returns null on 404/410. */
async function fetchText(url, { attempts = 4 } = {}) {
  for (let attempt = 1; ; attempt++) {
    const wait = lastRequestAt + delayMs - Date.now();
    if (wait > 0) await sleep(wait);
    lastRequestAt = Date.now();
    requestCount++;

    let res;
    try {
      res = await fetch(url, {
        headers: { 'User-Agent': USER_AGENT, Accept: 'text/html,application/xml;q=0.9,*/*;q=0.5' },
        redirect: 'follow',
        signal: AbortSignal.timeout(20_000),
      });
    } catch (err) {
      if (attempt >= attempts) throw new Error(`${url}: ${err.message}`);
      await sleep(backoff(attempt));
      continue;
    }

    if (res.ok) return { url: res.url, text: await res.text(), type: res.headers.get('content-type') ?? '' };
    if (res.status === 404 || res.status === 410) return null;
    if ((res.status === 429 || res.status >= 500) && attempt < attempts) {
      const retryAfter = Number(res.headers.get('retry-after'));
      await sleep(Number.isFinite(retryAfter) && retryAfter > 0 ? Math.min(retryAfter, 120) * 1000 : backoff(attempt));
      continue;
    }
    throw new Error(`${url}: HTTP ${res.status}`);
  }
}

const backoff = (attempt) => Math.min(30_000, 1000 * 2 ** attempt) + Math.floor(Math.random() * 500);

// ---------------------------------------------------------------------------------------------- URLs

let origin; // e.g. https://example.helpscoutdocs.com

/** Same-host absolute URL without fragment or trailing slash; null for anything we must not follow. */
function normalize(href, base) {
  if (!href) return null;
  href = decodeEntities(href.trim());
  if (/^(javascript|mailto|tel|data):/i.test(href) || href.startsWith('#')) return null;
  let u;
  try {
    u = new URL(href, base);
  } catch {
    return null;
  }
  if (!/^https?:$/.test(u.protocol) || u.host.toLowerCase() !== new URL(origin).host.toLowerCase()) return null;
  if (/\.(png|jpe?g|gif|svg|webp|ico|css|js|pdf|zip|mp4|woff2?)$/i.test(u.pathname)) return null;
  if (/^\/(search|assets)\b/i.test(u.pathname)) return null;
  // Only category listings paginate; every other query string is noise (tracking, sort orders).
  const page = /^\/category\//.test(u.pathname) ? u.searchParams.get('page') : null;
  const path = u.pathname.replace(/\/+$/, '');
  return `${origin}${path}${page && page !== '1' ? `?page=${page}` : ''}`;
}

const kindOf = (url) => {
  const path = new URL(url).pathname;
  if (path === '' || path === '/') return 'home';
  return /^\/(article|category|collection)\//.exec(path)?.[1] ?? 'other';
};

// ---------------------------------------------------------------------------------------------- robots.txt

let disallowed = [];

async function loadRobots() {
  const res = await fetchText(`${origin}/robots.txt`).catch(() => null);
  // Some hosts answer robots.txt with an HTML "not found" page and status 200.
  if (!res || /<html/i.test(res.text)) return [];
  const sitemaps = [];
  let applies = false;
  for (const raw of res.text.split(/\r?\n/)) {
    const line = raw.replace(/#.*/, '').trim();
    const [, key, value] = /^([A-Za-z-]+)\s*:\s*(.*)$/.exec(line) ?? [];
    if (!key) continue;
    const k = key.toLowerCase();
    if (k === 'user-agent') applies = value === '*' || USER_AGENT.toLowerCase().startsWith(value.toLowerCase());
    else if (k === 'disallow' && applies && value) disallowed.push(value);
    else if (k === 'sitemap') sitemaps.push(value);
  }
  return sitemaps;
}

const allowedByRobots = (url) => !disallowed.some((rule) => new URL(url).pathname.startsWith(rule));

// ---------------------------------------------------------------------------------------------- sitemap

async function readSitemap(url, seen = new Set()) {
  if (seen.has(url) || seen.size > 20) return [];
  seen.add(url);
  const res = await fetchText(url).catch(() => null);
  if (!res || !/<(urlset|sitemapindex)\b/i.test(res.text)) return [];
  const locs = [...res.text.matchAll(/<loc>\s*([^<]+?)\s*<\/loc>/gi)].map((m) => decodeEntities(m[1]));
  if (/<sitemapindex\b/i.test(res.text)) {
    const nested = [];
    for (const loc of locs) nested.push(...(await readSitemap(loc, seen)));
    return nested;
  }
  return locs;
}

// ---------------------------------------------------------------------------------------------- HTML helpers

const ENTITIES = {
  amp: '&', lt: '<', gt: '>', quot: '"', apos: "'", nbsp: ' ', rsquo: '’', lsquo: '‘', rdquo: '”', ldquo: '“',
  ndash: '–', mdash: '—', hellip: '…', copy: '©', reg: '®', trade: '™', bull: '•', middot: '·', rarr: '→',
  larr: '←', times: '×', deg: '°', euro: '€', pound: '£', laquo: '«', raquo: '»', zwj: '', zwnj: '', shy: '',
};

function decodeEntities(s) {
  return s.replace(/&(#x[0-9a-f]+|#\d+|[a-z]+);/gi, (m, e) => {
    if (e[0] === '#') {
      const code = e[1].toLowerCase() === 'x' ? parseInt(e.slice(2), 16) : parseInt(e.slice(1), 10);
      return Number.isFinite(code) && code > 0 && code < 0x110000 ? String.fromCodePoint(code) : '';
    }
    return ENTITIES[e.toLowerCase()] ?? m;
  });
}

const attr = (attrs, name) =>
  decodeEntities(new RegExp(`\\b${name}\\s*=\\s*(?:"([^"]*)"|'([^']*)'|([^\\s>]+))`, 'i').exec(attrs)?.slice(1).find((v) => v !== undefined) ?? '');

const stripTags = (html) => decodeEntities(html.replace(/<[^>]*>/g, ' ')).replace(/\s+/g, ' ').trim();

/** Inner HTML of the first element matching the opening-tag regex, honouring nesting of the same tag name. */
function innerOf(html, openTag) {
  const m = openTag.exec(html);
  if (!m) return null;
  const tag = /^<([a-z0-9]+)/i.exec(m[0])[1].toLowerCase();
  const re = new RegExp(`<(/?)${tag}\\b[^>]*>`, 'gi');
  re.lastIndex = m.index + m[0].length;
  let depth = 1;
  for (let t; (t = re.exec(html)); ) {
    depth += t[1] ? -1 : 1;
    if (depth === 0) return html.slice(m.index + m[0].length, t.index);
  }
  return html.slice(m.index + m[0].length);
}

const links = (html, base) =>
  [...html.matchAll(/<a\b([^>]*)>/gi)].map((m) => normalize(attr(m[1], 'href'), base)).filter(Boolean);

// Elements whose content is never article text.
const DROP = new Set(['script', 'style', 'noscript', 'svg', 'iframe', 'object', 'video', 'audio', 'form', 'button', 'nav', 'footer', 'aside', 'template', 'select']);
const VOID = new Set(['img', 'br', 'hr', 'input', 'meta', 'link', 'source', 'wbr', 'col', 'area', 'embed', 'track', 'param']);
const BLOCK = new Set(['p', 'div', 'section', 'article', 'header', 'blockquote', 'pre', 'table', 'thead', 'tbody', 'tfoot', 'tr', 'ul', 'ol', 'dl', 'dt', 'dd', 'figure', 'figcaption', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6', 'hr', 'br']);

/**
 * Converts article HTML to plain text split into sections at each <h2>. Lists keep "-" / "1." markers, sub-headings
 * stay on their own line, table cells are joined with " | ", and images, scripts, embeds and print links are dropped.
 */
function htmlToSections(html) {
  const sections = [{ heading: 'Overview', parts: [] }];
  let current = sections[0];
  let skipDepth = 0;
  let skipTag = null;
  let inPre = 0;
  let heading = null; // collecting an <h2>
  const lists = [];
  let cellIndex = 0;

  const emit = (s) => (heading ? heading.push(s) : current.parts.push(s));
  const newline = (n = 1) => emit('\n'.repeat(n));

  for (const m of html.matchAll(/<!--[\s\S]*?-->|<(\/?)([a-zA-Z][a-zA-Z0-9]*)([^>]*?)(\/?)>|([^<]+)|</g)) {
    const [, closing, rawTag, attrs = '', selfClose, text] = m;
    if (text !== undefined || m[0] === '<') {
      if (skipDepth) continue;
      const t = decodeEntities(text ?? '<');
      emit(inPre ? t : t.replace(/\s+/g, ' '));
      continue;
    }
    if (!rawTag) continue; // comment
    const tag = rawTag.toLowerCase();

    if (skipDepth) {
      if (tag === skipTag) skipDepth += closing ? -1 : VOID.has(tag) || selfClose ? 0 : 1;
      continue;
    }
    if (!closing && (DROP.has(tag) || /class\s*=\s*["'][^"']*\bprintArticle\b/i.test(attrs))) {
      if (!VOID.has(tag) && !selfClose) {
        skipTag = tag;
        skipDepth = 1;
      }
      continue;
    }

    if (tag === 'h2') {
      if (!closing) heading = [];
      else if (heading) {
        const title = heading.join('').replace(/\s+/g, ' ').trim();
        heading = null;
        if (title) sections.push((current = { heading: title, parts: [] }));
      }
      continue;
    }
    if (heading) continue; // markup inside a heading

    if (tag === 'pre') inPre += closing ? -1 : 1;
    if (tag === 'ul' || tag === 'ol') {
      if (closing) lists.pop();
      else lists.push({ ordered: tag === 'ol', n: Number(attr(attrs, 'start')) || 1 });
      newline();
      continue;
    }
    if (tag === 'li' && !closing) {
      const list = lists.at(-1);
      newline();
      emit(`${'  '.repeat(Math.max(0, lists.length - 1))}${list?.ordered ? `${list.n++}.` : '-'} `);
      continue;
    }
    if (tag === 'tr') {
      cellIndex = 0;
      newline();
      continue;
    }
    if ((tag === 'td' || tag === 'th') && !closing) {
      if (cellIndex++ > 0) emit(' | ');
      continue;
    }
    if (/^h[3-6]$/.test(tag)) {
      newline(2);
      continue;
    }
    if (BLOCK.has(tag)) newline(tag === 'p' || tag === 'blockquote' || tag === 'table' ? 2 : 1);
  }

  return sections
    .map((s) => ({ heading: s.heading, text: tidy(s.parts.join('')) }))
    .filter((s) => s.text.length > 0);
}

function tidy(text) {
  return text
    .split('\n')
    .map((line) => line.replace(/[ \t ]+/g, ' ').replace(/^ (?=\S)/, '').replace(/ +$/, ''))
    .join('\n')
    .replace(/^(\s*(?:-|\d+\.))\s*$/gm, '') // bullets left empty by dropped images
    .replace(/\n{3,}/g, '\n\n')
    .trim();
}

// ---------------------------------------------------------------------------------------------- page parsing

function parseArticle(html, url, siteName) {
  const body = innerOf(html, /<article\b[^>]*\bid\s*=\s*["']fullArticle["'][^>]*>/i);
  if (body === null) return null;

  const canonical = normalize(attr(/<link\b[^>]*rel\s*=\s*["']canonical["'][^>]*>/i.exec(html)?.[0] ?? '', 'href'), url) ?? url;
  const h1 = /<h1\b[^>]*>([\s\S]*?)<\/h1>/i.exec(body);
  const pageTitle = stripTags(/<title>([\s\S]*?)<\/title>/i.exec(html)?.[1] ?? '');
  const title = (h1 ? stripTags(h1[1]) : pageTitle.replace(new RegExp(`\\s*[-|]\\s*${escapeRe(siteName)}$`), '')).slice(0, 200);
  const updated = attr(/<time\b[^>]*>/i.exec(html)?.[0] ?? '', 'datetime') || null;

  // The JSON-LD breadcrumb on this layout lists only home > article, so categories come from category pages instead.
  const sections = htmlToSections(h1 ? body.replace(h1[0], '') : body);
  return { title, canonical, updated, sections };
}

function parseCategory(html, url) {
  const name = stripTags(/<h1\b[^>]*>([\s\S]*?)<\/h1>/i.exec(html)?.[1] ?? '');
  const list = innerOf(html, /<ul\b[^>]*class\s*=\s*["'][^"']*\barticleList\b[^"']*["'][^>]*>/i) ?? '';
  const articles = links(list, url).filter((u) => kindOf(u) === 'article');
  const pagination = links(innerOf(html, /<ul\b[^>]*class\s*=\s*["'][^"']*\bpagination\b[^"']*["'][^>]*>/i) ?? '', url);
  return { name, articles, pagination };
}

const escapeRe = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const sha256 = (s) => createHash('sha256').update(s).digest('hex');

// ---------------------------------------------------------------------------------------------- crawl

async function scrape(site) {
  origin = new URL(site).origin;
  const home = `${origin}`;
  log(`Site: ${origin}`);

  const robotSitemaps = await loadRobots();
  if (disallowed.length) log(`robots.txt: ${disallowed.length} disallow rule(s) honoured`);

  // 1. Sitemap first.
  const sitemapUrls = new Set();
  for (const sm of [...new Set([...robotSitemaps, `${origin}/sitemap.xml`])]) {
    for (const loc of await readSitemap(sm)) {
      const u = normalize(loc, origin);
      if (u) sitemapUrls.add(u);
    }
  }
  log(sitemapUrls.size ? `sitemap.xml: ${sitemapUrls.size} URLs` : 'sitemap.xml: not available, discovering by links');

  // 2. Breadth-first walk of navigation pages (home, collections, categories) to learn link depth and categories,
  //    and to discover anything the sitemap missed. Articles are fetched afterwards.
  const depth = new Map([[home, 0]]);
  const queue = [home, ...[...sitemapUrls].filter((u) => kindOf(u) !== 'article' && u !== home)];
  const fetched = new Set();
  const categoriesOf = new Map(); // article URL -> [category names]
  const categoryPages = [];
  const failures = [];
  const htmlCache = new Map();
  let siteName = '';

  const discover = (u, from) => {
    if (!depth.has(u) || depth.get(u) > depth.get(from) + 1) depth.set(u, depth.get(from) + 1);
  };

  while (queue.length && fetched.size < maxPages) {
    const url = queue.shift();
    if (fetched.has(url) || !allowedByRobots(url)) continue;
    fetched.add(url);
    let res;
    try {
      res = await fetchText(url);
    } catch (err) {
      failures.push({ url, error: err.message });
      continue;
    }
    if (!res || !/html/i.test(res.type)) continue;
    if (!depth.has(url)) depth.set(url, 1);
    if (url === home) siteName = stripTags(/<title>([\s\S]*?)<\/title>/i.exec(res.text)?.[1] ?? '');

    // Article pages reached here (sitemap-less sites) are parsed later from the cache.
    if (kindOf(url) === 'article' || /id\s*=\s*["']fullArticle["']/i.test(res.text)) {
      htmlCache.set(url, res.text);
    }
    if (kindOf(url) === 'category') {
      const cat = parseCategory(res.text, url);
      categoryPages.push({ url, name: cat.name, articles: cat.articles.length });
      for (const a of cat.articles) {
        const names = categoriesOf.get(a) ?? [];
        if (cat.name && !names.includes(cat.name)) names.push(cat.name);
        categoriesOf.set(a, names);
      }
    }
    for (const link of links(res.text, res.url)) {
      discover(link, url);
      if (!fetched.has(link) && kindOf(link) !== 'article' && !queue.includes(link)) queue.push(link);
      if (kindOf(link) === 'article' && !sitemapUrls.has(link)) sitemapUrls.add(link);
    }
  }

  const all = new Set([...sitemapUrls, ...fetched]);
  for (const u of all) if (!depth.has(u)) depth.set(u, NaN);
  const articleUrls = [...all].filter((u) => kindOf(u) === 'article' && allowedByRobots(u)).sort(byId);

  const report = siteReport(all, depth, categoryPages, sitemapUrls.size);
  printReport(report);
  if (opt.report) return { report, documents: [], failures };

  // 3. Articles.
  siteName ||= new URL(origin).hostname;
  const documents = [];
  const seenCanonical = new Set();
  const seenBody = new Set();
  let skipped = 0;
  log(`\nScraping ${articleUrls.length} articles (${delayMs} ms between requests)…`);

  for (const [i, url] of articleUrls.entries()) {
    if (requestCount >= maxPages) {
      log(`Stopped at --max-pages ${maxPages}.`);
      break;
    }
    let html = htmlCache.get(url);
    if (!html) {
      try {
        const res = await fetchText(url);
        html = res?.text;
      } catch (err) {
        failures.push({ url, error: err.message });
        continue;
      }
    }
    if (!html) {
      failures.push({ url, error: 'not found' });
      continue;
    }

    const parsed = parseArticle(html, url, siteName);
    if (!parsed || parsed.sections.length === 0) {
      skipped++;
      log(`  skip (no article body): ${url}`);
      continue;
    }
    const bodyHash = sha256(parsed.sections.map((s) => s.text).join('\n'));
    if (seenCanonical.has(parsed.canonical) || seenBody.has(bodyHash)) {
      skipped++;
      continue;
    }
    seenCanonical.add(parsed.canonical);
    seenBody.add(bodyHash);

    const categories = categoriesOf.get(parsed.canonical) ?? categoriesOf.get(url) ?? [];
    const category = categories[0] ?? null;
    documents.push({
      title: parsed.title,
      sourceUrl: parsed.canonical,
      category,
      categories,
      breadcrumb: [siteName, ...(category ? [category] : []), parsed.title],
      lastUpdated: parsed.updated,
      sourceType: opt['source-type'],
      accessRole: opt['access-role'],
      characters: parsed.sections.reduce((n, s) => n + s.text.length, 0),
      sections: parsed.sections,
    });
    if ((i + 1) % 10 === 0 || i + 1 === articleUrls.length) log(`  ${i + 1}/${articleUrls.length}`);
  }

  log(`Scraped ${documents.length} articles, skipped ${skipped}, failed ${failures.length}.`);
  return { report, documents, failures, siteName };
}

const byId = (a, b) => (Number(/\/(\d+)-/.exec(a)?.[1]) || 0) - (Number(/\/(\d+)-/.exec(b)?.[1]) || 0) || a.localeCompare(b);

// Listing pages after the first: /category/11-x/2 (and ?page=2 on some layouts).
const PAGED = /(?:\/\d+|\?page=\d+)$/;

function siteReport(urls, depth, categoryPages, sitemapCount) {
  const byKind = {};
  const byDepth = {};
  for (const u of urls) {
    const k = kindOf(u) === 'category' && PAGED.test(u) ? 'category (page 2+)' : kindOf(u);
    byKind[k] = (byKind[k] ?? 0) + 1;
    // Articles linked only from other articles aren't reached by the navigation walk; the sitemap lists them.
    const d = Number.isNaN(depth.get(u)) ? 'sitemap only' : String(depth.get(u));
    byDepth[d] = (byDepth[d] ?? 0) + 1;
  }
  const depths = [...depth.values()].filter((d) => !Number.isNaN(d));
  // Paginated listings belong to one category.
  const categories = new Map();
  for (const c of categoryPages) {
    const key = c.url.replace(PAGED, '');
    const entry = categories.get(key) ?? { name: c.name, url: key, articles: 0, pages: 0 };
    entry.articles += c.articles;
    entry.pages++;
    categories.set(key, entry);
  }
  return {
    site: origin,
    sitemapUrls: sitemapCount,
    totalPages: urls.size,
    maxDepth: depths.length ? Math.max(...depths) : 0,
    byKind,
    byDepth,
    patterns: ['/ (home)', '/collection/{id}-{slug}', '/category/{id}-{slug}[/N]', '/article/{id}-{slug}'],
    categories: [...categories.values()],
  };
}

function printReport(r) {
  log('\nSite structure');
  log(`  pages: ${r.totalPages} (sitemap ${r.sitemapUrls}, plus ${r.totalPages - r.sitemapUrls} found by following links)`);
  log(`  by type: ${Object.entries(r.byKind).map(([k, v]) => `${k} ${v}`).join(', ')}`);
  log(`  click depth from home: ${Object.entries(r.byDepth).sort().map(([d, v]) => `${d}: ${v}`).join(', ')} (max ${r.maxDepth})`);
  log(`  URL patterns: ${r.patterns.join('  ')}`);
  log('  categories:');
  for (const c of r.categories)
    log(`    ${String(c.articles).padStart(3)}  ${c.name}${c.articles ? '' : '  (empty)'}${c.pages > 1 ? `  (${c.pages} listing pages)` : ''}`);
}

// ---------------------------------------------------------------------------------------------- DeskRAG

async function api(path, { method = 'GET', token, body } = {}) {
  for (let attempt = 1; ; attempt++) {
    const res = await fetch(new URL(`/api${path}`, opt.api), {
      method,
      headers: {
        Accept: 'application/json',
        ...(body ? { 'Content-Type': 'application/json' } : {}),
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
      },
      body: body ? JSON.stringify(body) : undefined,
      signal: AbortSignal.timeout(300_000), // embedding a batch can take a while on a local model
    });
    if (res.status === 429 && attempt < 4) {
      const wait = Number(res.headers.get('retry-after')) || 60;
      log(`  DeskRAG rate limit reached; waiting ${wait}s…`);
      await sleep(wait * 1000);
      continue;
    }
    const data = res.status === 204 ? null : await res.json().catch(() => null);
    if (!res.ok) throw new Error(`${method} ${path}: HTTP ${res.status} ${data?.detail ?? data?.title ?? ''}`.trim());
    return data;
  }
}

async function signIn() {
  const token = opt.token ?? process.env.DESKRAG_TOKEN;
  if (token) return token;
  if (opt.username) {
    const password = process.env.DESKRAG_PASSWORD;
    if (!password) throw new Error('Set DESKRAG_PASSWORD to sign in with --username.');
    return (await api('/auth/login', { method: 'POST', body: { username: opt.username, password } })).accessToken;
  }
  if (opt['demo-role']) return (await api('/auth/demo', { method: 'POST', body: { role: opt['demo-role'] } })).accessToken;
  throw new Error('Importing needs a staff sign-in: pass --token, --username, or --demo-role (demo deployments).');
}

async function ingest(dataset) {
  const token = await signIn();
  const totals = { created: 0, updated: 0, unchanged: 0, failed: 0, chunks: 0 };
  const warnings = new Set();
  const docs = dataset.documents;
  log(`\nSending ${docs.length} articles to ${opt.api} in batches of ${IMPORT_BATCH}…`);

  for (let i = 0; i < docs.length; i += IMPORT_BATCH) {
    const batch = docs.slice(i, i + IMPORT_BATCH).map((d) => ({
      title: d.title,
      sourceUrl: d.sourceUrl,
      sourceType: d.sourceType,
      accessRole: d.accessRole,
      // The category travels with the text so a question phrased by area ("Xero settings…") still matches.
      sections: d.sections.map((s, j) =>
        j === 0 && d.category ? { heading: s.heading, text: `Category: ${d.category}\n\n${s.text}` } : s,
      ),
    }));
    const r = await api('/documents/import', { method: 'POST', token, body: { documents: batch } });
    for (const k of Object.keys(totals)) totals[k] += r[k] ?? 0;
    if (r.embeddingWarning) warnings.add(r.embeddingWarning);
    for (const item of r.results ?? []) if (item.outcome === 'failed') log(`  failed: ${item.sourceUrl}: ${item.error}`);
    log(`  ${Math.min(i + IMPORT_BATCH, docs.length)}/${docs.length}: +${r.created} new, ${r.updated} updated, ${r.unchanged} unchanged, ${r.chunks} chunks`);
  }

  if (opt.prune) totals.pruned = await prune(token, new Set(docs.map((d) => d.sourceUrl)), dataset.site);
  for (const w of warnings) log(`  note: ${w}`);
  return totals;
}

/** Removes documents that came from this site but were not in this scrape (articles deleted upstream). */
async function prune(token, keep, site) {
  const host = new URL(site).host;
  const list = await api('/documents', { token });
  const stale = (list.documents ?? []).filter(
    (d) => d.sourceUrl && d.canDelete && new URL(d.sourceUrl).host === host && !keep.has(d.sourceUrl),
  );
  for (const d of stale) {
    await api(`/documents/${d.id}`, { method: 'DELETE', token });
    log(`  pruned: ${d.title}`);
  }
  return stale.length;
}

// ---------------------------------------------------------------------------------------------- main

try {
  let dataset;
  if (opt.from) {
    dataset = JSON.parse(await readFile(resolve(opt.from), 'utf8'));
    log(`Loaded ${dataset.documents.length} articles from ${opt.from}`);
  } else {
    const result = await scrape(opt.site);
    if (opt.report) process.exit(0);
    dataset = {
      site: origin,
      siteName: result.siteName,
      scrapedAt: new Date().toISOString(),
      report: result.report,
      failures: result.failures,
      documents: result.documents,
    };
    const out = resolve(opt.out ?? `tools/helpscout-import/output/${new URL(origin).hostname}.json`);
    await mkdir(dirname(out), { recursive: true });
    await writeFile(out, JSON.stringify(dataset, null, 2));
    const sections = dataset.documents.reduce((n, d) => n + d.sections.length, 0);
    const chars = dataset.documents.reduce((n, d) => n + d.characters, 0);
    log(`Dataset: ${out}\n  ${dataset.documents.length} articles, ${sections} sections, ${chars.toLocaleString()} characters`);
    for (const f of result.failures) log(`  failed: ${f.url}: ${f.error}`);
  }

  if (opt['dry-run']) {
    log('\nDry run: nothing was sent to DeskRAG.');
  } else if (dataset.documents.length) {
    const t = await ingest(dataset);
    log(`\nDone: ${t.created} created, ${t.updated} updated, ${t.unchanged} unchanged, ${t.failed} failed, ${t.chunks} chunks indexed${t.pruned !== undefined ? `, ${t.pruned} pruned` : ''}.`);
    if (t.failed) process.exitCode = 2;
  }
} catch (err) {
  console.error(`\nError: ${err.message}`);
  process.exit(1);
}

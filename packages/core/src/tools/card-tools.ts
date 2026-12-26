import type { CardView, ComparisonItem, ComparisonProductsData } from '@mimi/shared';
import { z } from 'zod';
import type { AttachmentStore } from '../chat/attachments.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import { safeFetch, type Lookup } from '../workflows/net-guard.ts';
import { PUBLIC_AGENT } from '../version.ts';
import { defineTool, type ToolDefinition } from './registry.ts';

/**
 * Cards: components the agent shows under its message. The model gives plain data to a tool; the tool
 * checks it, makes the markdown fallback, and the clients draw the component from their catalog.
 * Pictures never reach a client as a link: the core downloads each one (through the same guard as every
 * outgoing request) and the card names the stored file.
 */
export interface CardToolDeps {
  attachments: AttachmentStore;
  messages: MessagesRepo;
  fetchFn?: typeof fetch;
  /** Test seam: resolves host names for the net guard. */
  lookup?: Lookup;
  /** The user's country and language: which Wikipedia is asked for a picture, and the default currency. */
  region?: { country: string; language: string };
}

const MAX_PICTURE_BYTES = 5 * 1024 * 1024;
const PICTURE_TIMEOUT_MS = 6_000;
const PAGE_TIMEOUT_MS = 6_000;
/** All the picture work of one call: the user waits for the card, so it is shown without what came too late. */
const PICTURES_BUDGET_MS = 18_000;
/** The tags that name a page's picture are in its head; the rest of a shop page is not needed. */
const MAX_PAGE_BYTES = 768 * 1024;
const MAX_REDIRECTS = 3;
/** Wikipedia asks callers to say what they are (same name as in web-tools.ts). */
const AGENT = PUBLIC_AGENT;

/** The type a picture really is, from its first bytes; undefined for anything a client should not be given as a card picture (no SVG: it can carry script). */
export function pictureMime(data: Buffer): string | undefined {
  const ascii = (start: number, end: number) => data.subarray(start, end).toString('latin1');
  if (data.length >= 4 && data[0] === 0x89 && ascii(1, 4) === 'PNG') return 'image/png';
  if (data.length >= 3 && data[0] === 0xff && data[1] === 0xd8 && data[2] === 0xff) return 'image/jpeg';
  if (ascii(0, 4) === 'GIF8') return 'image/gif';
  if (ascii(0, 4) === 'RIFF' && ascii(8, 12) === 'WEBP') return 'image/webp';
  return undefined;
}

/** One line of text written by someone else: no line breaks, control or direction characters, and not endless. */
export function cleanText(value: string, max: number): string {
  const line = value.replace(/[\p{Cc}\p{Zl}\p{Zp}\u200b\u200e\u200f\u202a-\u202e\u2060-\u2069\ufeff]/gu, ' ').replace(/\s+/g, ' ').trim();
  const letters = [...line];
  return letters.length > max ? `${letters.slice(0, max - 1).join('')}…` : line;
}

/** The body of an answer, never more than `max` bytes in memory; a longer one is an error, or is cut with `cut`. */
export async function readLimited(response: Response, max: number, cut = false): Promise<Buffer> {
  const chunks: Uint8Array[] = [];
  let size = 0;
  const reader = response.body?.getReader();
  while (reader) {
    const { done, value } = await reader.read();
    if (done) break;
    chunks.push(value);
    size += value.length;
    if (size > max) {
      await reader.cancel().catch(() => {});
      if (!cut) throw new Error(`larger than ${Math.round(max / 1024 / 1024)} MB`);
      break;
    }
  }
  return Buffer.concat(chunks).subarray(0, max);
}

const cell = (value: string): string => value.replace(/\r?\n/g, ' ').replace(/\|/g, '\\|').trim();

/** Words that describe a product without telling it apart from another one. */
const GENERIC_WORDS = new Set(
  'the a an and with for of in new camera mirrorless digital body only kit lens full frame black white silver gray grey blue red green wireless bluetooth headphone headphones earbuds smartphone phone laptop tablet smartwatch watch console gb tb official'.split(' '),
);
/** Words that make it another model: "iPhone 16 Pro" is not "iPhone 16". */
const VARIANT_WORD = /^(pro|max|plus|ultra|mini|lite|air|se|fe|slim|neo|edge|fold|flip|mark|mk|gen|super|ti|xl|i{2,3}|iv|vi{0,3}|ix|\p{L})$/u;

const pieces = (text: string): string[] =>
  text
    .normalize('NFKC')
    .toLowerCase()
    .replace(/α/g, 'a')
    .split(/[^\p{L}\p{M}\p{N}+]+/u)
    .filter(Boolean);

/** Which of `a` are also in `b`, however the two are cut by spaces and hyphens ("X-T6", "XT6", "X T6"). */
function covered(a: string[], b: string[]): boolean[] {
  const runs = new Set<string>();
  for (let from = 0; from < b.length; from++) for (let to = from + 1; to <= Math.min(b.length, from + 4); to++) runs.add(b.slice(from, to).join(''));
  const result = a.map(() => false);
  for (let from = 0; from < a.length; from++) {
    for (let to = from + 1; to <= Math.min(a.length, from + 4); to++) {
      if (runs.has(a.slice(from, to).join(''))) result.fill(true, from, to);
    }
  }
  return result;
}

/**
 * Whether an article is about exactly this product. Strict on purpose: the picture of the X-T5 next to
 * the name X-T6 is worse than no picture.
 */
export function titleIsProduct(product: string, title: string): boolean {
  if (/^(list|comparison|history) of\b/i.test(title)) return false;
  let name = pieces(product).filter((word) => !GENERIC_WORDS.has(word));
  // "กล้อง Fujifilm X-T6": the Thai words only describe it when the Latin ones already name it.
  const latin = name.filter((word) => !/\p{Script=Thai}/u.test(word));
  if (latin.length >= 2) name = latin;
  const article = pieces(title.replace(/\([^)]*\)/g, ' '));
  // A model number alone ("T6") names many things: a second word has to match too.
  if (name.length < 2 || !name.some((word) => word.length > 1 && !/\d/.test(word))) return false;
  if (!covered(name, article).every(Boolean)) return false;
  const inName = covered(article, pieces(product));
  const extra = article.filter((_, index) => !inName[index]);
  return extra.length <= 2 && !extra.some((word) => /\d/.test(word) || VARIANT_WORD.test(word));
}

/** A shop page is about the product when its title has the model numbers, or any word of a name without one. */
function pageIsProduct(product: string, title: string): boolean {
  const name = pieces(product).filter((word) => !GENERIC_WORDS.has(word));
  const found = covered(name, pieces(title));
  const numbered = found.filter((_, index) => /\d/.test(name[index]!));
  return numbered.length > 0 ? numbered.every(Boolean) : found.some(Boolean);
}

const decodeAttribute = (value: string): string =>
  value.replace(/&quot;/g, '"').replace(/&#x27;|&#39;/gi, "'").replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&#x2f;|&#47;/gi, '/').replace(/&amp;/g, '&');

/** The picture a page names for sharing (`og:image`, else `twitter:image`), and the page's title. */
export function pagePicture(html: string): { image?: string; title: string } {
  const meta = new Map<string, string>();
  for (const [tag] of html.matchAll(/<meta\b[^>]*>/gi)) {
    const attribute = (name: string) => {
      const match = new RegExp(`\\b${name}\\s*=\\s*(?:"([^"]*)"|'([^']*)')`, 'i').exec(tag);
      return match ? (match[1] ?? match[2]) : undefined;
    };
    const key = (attribute('property') ?? attribute('name'))?.toLowerCase();
    const content = attribute('content');
    if (key && content && !meta.has(key)) meta.set(key, decodeAttribute(content).trim());
  }
  const image = meta.get('og:image:secure_url') ?? meta.get('og:image') ?? meta.get('twitter:image');
  const title = meta.get('og:title') ?? decodeAttribute(/<title[^>]*>([^<]*)/i.exec(html)?.[1] ?? '').trim();
  return { ...(image ? { image } : {}), title };
}

const hostOf = (url: string): string => new URL(url).hostname.replace(/^www\./, '');

/** The shop link as the card may carry it: http(s) only, no user name or password in it. */
function shopLink(value: string | null | undefined): string | undefined {
  try {
    const url = new URL(value ?? '');
    return /^https?:$/.test(url.protocol) && !url.username && !url.password && url.href.length <= 2000 ? url.href : undefined;
  } catch {
    return undefined;
  }
}

const BAHT = /฿|บาท|\bTHB\b/i;
/** The currency a price text shows, as it is written there. */
const currencyIn = (price: string): string | undefined =>
  /฿|บาท|US\$|\$|€|£|¥|₩|₫|₹|\b(?:THB|USD|EUR|GBP|JPY|CNY|KRW|SGD|MYR|VND|INR|AUD|HKD|TWD)\b/i.exec(price)?.[0];

/** An amount written like the prices on the card: a sign goes before the number, a word or code after it. */
function money(amount: number, currency: string): string {
  const number = amount.toLocaleString('en-US', { maximumFractionDigits: 2 });
  if (!currency) return number;
  return /^[\p{L}\p{M}.]+$/u.test(currency) ? `${number} ${currency}` : `${currency}${number}`;
}

const product = z.object({
  name: z.string().trim().min(1).max(120).describe('Exact product name with brand and model, e.g. "Fujifilm X-T6"; the picture is looked up by it'),
  image_url: z.string().url().nullish().describe('Public https link to one picture of the product, if you have one; when left out the picture is looked up for you'),
  price: z.string().trim().max(40).nullish().describe('Price with its currency as you found it, e.g. "฿1,520"; leave out when you did not find one'),
  price_amount: z.number().min(0).nullish().describe('The same price as a plain number, e.g. 1520, in the currency of the budget; needed to check it against `budget_amount`'),
  url: z.string().max(2000).nullish().describe('Link (http/https) to the shop page the price is from'),
  shop: z.string().trim().max(60).nullish().describe('Name of the shop the price is from'),
  // Models write null for "I do not know"; that is not a reason to refuse the whole card.
  rating: z.number().min(0).max(5).nullish().describe('Stars, 0-5'),
  reviews: z.number().int().min(0).max(10_000_000).nullish().describe('How many reviews the rating is from'),
});

const spec = z.object({
  label: z.string().trim().min(1).max(60).describe('Name of the property, e.g. "Scale"'),
  values: z.array(z.string().max(160)).describe('One value per product, in the same order as `products`'),
});

const input = z.object({
  products: z.array(product).min(2).max(4).describe('The products to compare (2-4)'),
  specs: z.array(spec).max(20).default([]).describe('Rows of the comparison table'),
  budget_amount: z.number().positive().nullish().describe('The most the user wants to pay for one product, when they said so, e.g. 30000. The card then marks each price as within or over it'),
  currency: z.string().trim().max(8).nullish().describe('Currency of the amounts, as a sign or code, e.g. "฿" or "USD"'),
});

/** The card as markdown, for a client that does not know the component. */
export function comparisonFallback(data: ComparisonProductsData): string {
  const header = `| |${data.items.map((item) => ` ${cell(item.name)} |`).join('')}`;
  const divider = `|---|${data.items.map(() => '---|').join('')}`;
  const line = (label: string, values: string[]) => `| ${cell(label)} |${values.map((value) => ` ${cell(value) || '-'} |`).join('')}`;
  const rows: string[] = [];
  if (data.items.some((item) => item.price)) rows.push(line('ราคา', data.items.map((item) => item.price ?? '')));
  if (data.items.some((item) => item.rating !== undefined)) {
    rows.push(line('คะแนน', data.items.map((item) => (item.rating === undefined ? '' : `${item.rating}/5${item.reviews !== undefined ? ` (${item.reviews})` : ''}`))));
  }
  if (data.items.some((item) => item.budget)) {
    rows.push(line('งบ', data.items.map((item) => (item.budget === 'within' ? 'ในงบ' : item.budget === 'over' ? `เกินงบ${item.overBy ? ` ${item.overBy}` : ''}` : ''))));
  }
  if (data.items.some((item) => item.url || item.shop)) {
    const shopOf = (item: ComparisonItem): string => {
      const shop = (item.shop ?? '').replace(/[[\]\\]/g, ' ').trim();
      return item.url ? `[${shop || 'ลิงก์'}](${item.url.replace(/[()|<>]/g, (sign) => `%${sign.charCodeAt(0).toString(16)}`)})` : shop;
    };
    rows.push(line('ร้าน', data.items.map(shopOf)));
  }
  for (const row of data.rows) rows.push(line(row.label, row.values));
  return [header, divider, ...rows].join('\n');
}

export function createCardTools(deps: CardToolDeps): ToolDefinition<any>[] {
  const region = deps.region ?? { country: 'th', language: 'th' };
  const guard = { maxRedirects: MAX_REDIRECTS, ...(deps.fetchFn ? { fetchFn: deps.fetchFn } : {}), ...(deps.lookup ? { lookup: deps.lookup } : {}) };
  const get = (url: string, timeoutMs: number, signal: AbortSignal, onTarget?: (url: URL) => void) =>
    safeFetch(
      url,
      { headers: { 'user-agent': AGENT }, signal: AbortSignal.any([signal, AbortSignal.timeout(timeoutMs)]) },
      { ...guard, ...(onTarget ? { onTarget } : {}) },
    );

  /** Downloads one product picture into the attachment store; the reason when it cannot be used. */
  const fetchPicture = async (url: string, name: string, signal: AbortSignal): Promise<{ id: string } | { error: string }> => {
    try {
      if (!/^https?:\/\//i.test(url)) return { error: 'only http(s) links' };
      const response = await get(url, PICTURE_TIMEOUT_MS, signal);
      if (!response.ok) return { error: `HTTP ${response.status}` };
      const declared = Number(response.headers.get('content-length') ?? 0);
      if (declared > MAX_PICTURE_BYTES) return { error: 'picture is larger than 5 MB' };
      const data = await readLimited(response, MAX_PICTURE_BYTES);
      const mime = pictureMime(data);
      if (!mime) return { error: 'not a PNG, JPEG, GIF or WebP picture' };
      const saved = deps.attachments.save({ name: `${name.replace(/[^\p{L}\p{N}]+/gu, '-').slice(0, 40) || 'product'}.${mime.split('/')[1]}`, mime, data });
      // Not linked to the message: the card shows it, so it must not also appear as a loose file under the message.
      deps.attachments.setText(saved.id, `Product picture: ${name}`);
      return { id: saved.id };
    } catch (error) {
      return { error: (error as Error).message.slice(0, 120) };
    }
  };

  /** The picture the shop page names for itself. */
  const shopPicture = async (url: string, name: string, signal: AbortSignal): Promise<string | undefined> => {
    let page = url;
    const response = await get(url, PAGE_TIMEOUT_MS, signal, (target) => {
      page = target.href;
    });
    if (!response.ok) return undefined;
    const found = pagePicture((await readLimited(response, MAX_PAGE_BYTES, true)).toString('utf8'));
    // A robot check or the shop's front page also has a picture: its logo.
    if (!found.image || (found.title && !pageIsProduct(name, found.title))) return undefined;
    return new URL(found.image, page).href;
  };

  /** The main picture of the article about exactly this product. */
  const wikipediaPicture = async (language: string, name: string, signal: AbortSignal): Promise<string | undefined> => {
    const params = new URLSearchParams({
      action: 'query',
      format: 'json',
      formatversion: '2',
      generator: 'search',
      gsrsearch: name,
      gsrlimit: '5',
      prop: 'pageimages',
      piprop: 'thumbnail',
      pithumbsize: '640',
    });
    const response = await get(`https://${language}.wikipedia.org/w/api.php?${params}`, PAGE_TIMEOUT_MS, signal);
    if (!response.ok) return undefined;
    const answer = JSON.parse((await readLimited(response, MAX_PAGE_BYTES)).toString('utf8')) as {
      query?: { pages?: Array<{ title?: string; index?: number; thumbnail?: { source?: string } }> };
    };
    return (answer.query?.pages ?? [])
      .filter((page) => page.thumbnail?.source && page.title && titleIsProduct(name, page.title))
      .sort((a, b) => (a.index ?? 99) - (b.index ?? 99))[0]?.thumbnail?.source;
  };

  /** A picture of the product from the first place that has one: the given link, the shop page, Wikipedia. */
  const findPicture = async (
    entry: { name: string; image_url?: string | null },
    shopUrl: string | undefined,
    signal: AbortSignal,
  ): Promise<{ id: string; source: string } | { error: string }> => {
    let error = '';
    if (entry.image_url) {
      const picture = await fetchPicture(entry.image_url, entry.name, signal);
      if ('id' in picture) return { id: picture.id, source: hostOf(entry.image_url) };
      error = picture.error;
    }
    const languages = [...new Set(['en', region.language])].filter((language) => /^[a-z]{2,3}$/.test(language));
    const places: Array<{ source: string; find: () => Promise<string | undefined> }> = [
      ...(shopUrl ? [{ source: hostOf(shopUrl), find: () => shopPicture(shopUrl, entry.name, signal) }] : []),
      ...languages.map((language) => ({ source: `${language}.wikipedia.org`, find: () => wikipediaPicture(language, entry.name, signal) })),
    ];
    for (const place of places) {
      if (signal.aborted) break;
      // What went wrong here stays here: an error can quote the page, and the model must not read that as ours.
      const link = await place.find().catch(() => undefined);
      const picture = link ? await fetchPicture(link, entry.name, signal) : undefined;
      if (picture && 'id' in picture) return { id: picture.id, source: place.source };
    }
    return { error: error || 'none found' };
  };

  const showComparison = defineTool({
    name: 'show_comparison',
    description:
      'Show a side-by-side comparison of 2-4 products as a card in the chat: a picture, name, price, shop and stars for each, and a table of specs below. Always use this when the user compares or chooses between products, or asks which one to buy; do not write the comparison as a text table. For a purchase question first look up current prices in the user\'s country, and give for each product `price`, `price_amount`, `url` and `shop`; give `budget_amount` when the user named a budget (the card works out what is over it). Never invent a price, rating or spec: leave a field out when you did not find it. Pictures are found for you. After the card, state your pick in one line and why; do not repeat the table.',
    risk: 'read',
    target: 'core',
    inputSchema: input,
    summarize: (value) => `Show a comparison of ${value.products.map((item) => item.name).join(' / ').slice(0, 120)}`,
    async execute(value, context) {
      for (const row of value.specs) {
        if (row.values.length !== value.products.length) {
          throw new Error(`Spec "${row.label}" has ${row.values.length} value(s) but there are ${value.products.length} products; give exactly one value per product, in order.`);
        }
      }
      const budget = AbortSignal.timeout(PICTURES_BUDGET_MS);
      const signal = context.signal ? AbortSignal.any([context.signal, budget]) : budget;
      const withoutPicture: string[] = [];
      const badLinks: string[] = [];
      const showsBaht = value.products.some((entry) => BAHT.test(entry.price ?? ''));
      const items = await Promise.all(
        value.products.map(async (entry): Promise<ComparisonItem> => {
          const url = shopLink(entry.url);
          if (entry.url && !url) badLinks.push(entry.name);
          const shop = entry.shop || (url ? hostOf(url) : undefined);
          const picture = await findPicture(entry, url, signal);
          if ('error' in picture) withoutPicture.push(`${entry.name}: ${picture.error}`);
          // Worked out here from the two numbers: a model that does the sum itself gets it wrong now and then.
          const over = typeof entry.price_amount === 'number' && value.budget_amount ? entry.price_amount - value.budget_amount : undefined;
          const currency = currencyIn(entry.price ?? '') ?? (value.currency || (region.country.toLowerCase() === 'th' && showsBaht ? '฿' : ''));
          return {
            name: entry.name,
            ...('id' in picture ? { image: picture.id, imageSource: picture.source } : {}),
            ...(entry.price ? { price: entry.price } : {}),
            ...(typeof entry.rating === 'number' ? { rating: entry.rating } : {}),
            ...(typeof entry.reviews === 'number' ? { reviews: entry.reviews } : {}),
            ...(url ? { url } : {}),
            ...(shop ? { shop } : {}),
            ...(over === undefined ? {} : over > 0 ? { budget: 'over' as const, overBy: money(over, currency) } : { budget: 'within' as const }),
          };
        }),
      );
      const data: ComparisonProductsData = {
        items,
        rows: value.specs.map((row) => ({ label: row.label, values: row.values })),
        ...(items.some((item) => item.price) ? { checkedAt: new Date().toISOString() } : {}),
      };
      const card: CardView = { type: 'comparison_products', fallback: comparisonFallback(data), data };
      const stored = context.messageId !== undefined ? deps.messages.addCard(context.messageId, card) : false;
      context.emit?.({ type: 'card', card });
      return [
        `Showed a comparison card of ${items.length} products in the chat; the user sees it under your message${stored ? '' : ' (it is not kept in the history)'}.`,
        withoutPicture.length > 0 ? `No picture on the card for: ${withoutPicture.join('; ')}.` : '',
        badLinks.length > 0 ? `The shop link was left out (not a plain http/https link) for: ${badLinks.join('; ')}.` : '',
        value.budget_amount && items.some((item) => !item.budget) ? 'Some products are not marked against the budget: they had no `price_amount`.' : '',
        'Now state your pick in one line and why; do not repeat the table.',
      ]
        .filter(Boolean)
        .join('\n');
    },
  });

  return [showComparison];
}

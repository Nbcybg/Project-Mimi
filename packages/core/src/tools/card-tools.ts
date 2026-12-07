import type { CardView, ComparisonProductsData } from '@mimi/shared';
import { z } from 'zod';
import type { AttachmentStore } from '../chat/attachments.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import { safeFetch, type Lookup } from '../workflows/net-guard.ts';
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
}

const MAX_PICTURE_BYTES = 5 * 1024 * 1024;
const PICTURE_TIMEOUT_MS = 15_000;
const MAX_REDIRECTS = 3;

/** The type a picture really is, from its first bytes; undefined for anything a client should not be given as a card picture (no SVG: it can carry script). */
export function pictureMime(data: Buffer): string | undefined {
  const ascii = (start: number, end: number) => data.subarray(start, end).toString('latin1');
  if (data.length >= 4 && data[0] === 0x89 && ascii(1, 4) === 'PNG') return 'image/png';
  if (data.length >= 3 && data[0] === 0xff && data[1] === 0xd8 && data[2] === 0xff) return 'image/jpeg';
  if (ascii(0, 4) === 'GIF8') return 'image/gif';
  if (ascii(0, 4) === 'RIFF' && ascii(8, 12) === 'WEBP') return 'image/webp';
  return undefined;
}

const cell = (value: string): string => value.replace(/\r?\n/g, ' ').replace(/\|/g, '\\|').trim();

const product = z.object({
  name: z.string().trim().min(1).max(120).describe('Product name as shown in the shop'),
  image_url: z.string().url().optional().describe('Public https link to one picture of the product (optional)'),
  price: z.string().trim().max(40).optional().describe('Price with its currency, e.g. "฿1,520"'),
  rating: z.number().min(0).max(5).optional().describe('Stars, 0-5'),
  reviews: z.number().int().min(0).max(10_000_000).optional().describe('How many reviews the rating is from'),
});

const spec = z.object({
  label: z.string().trim().min(1).max(60).describe('Name of the property, e.g. "Scale"'),
  values: z.array(z.string().max(160)).describe('One value per product, in the same order as `products`'),
});

const input = z.object({
  products: z.array(product).min(2).max(4).describe('The products to compare (2-4)'),
  specs: z.array(spec).max(20).default([]).describe('Rows of the comparison table'),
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
  for (const row of data.rows) rows.push(line(row.label, row.values));
  return [header, divider, ...rows].join('\n');
}

export function createCardTools(deps: CardToolDeps): ToolDefinition<any>[] {
  /** Downloads one product picture into the attachment store; undefined (with the reason) when it cannot be used. */
  const fetchPicture = async (url: string, name: string, signal?: AbortSignal): Promise<{ id: string } | { error: string }> => {
    try {
      if (!/^https?:\/\//i.test(url)) return { error: 'only http(s) links' };
      const timeout = AbortSignal.timeout(PICTURE_TIMEOUT_MS);
      const response = await safeFetch(
        url,
        { signal: signal ? AbortSignal.any([signal, timeout]) : timeout },
        { maxRedirects: MAX_REDIRECTS, ...(deps.fetchFn ? { fetchFn: deps.fetchFn } : {}), ...(deps.lookup ? { lookup: deps.lookup } : {}) },
      );
      if (!response.ok) return { error: `HTTP ${response.status}` };
      const declared = Number(response.headers.get('content-length') ?? 0);
      if (declared > MAX_PICTURE_BYTES) return { error: 'picture is larger than 5 MB' };
      const data = Buffer.from(await response.arrayBuffer());
      if (data.length > MAX_PICTURE_BYTES) return { error: 'picture is larger than 5 MB' };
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

  const showComparison = defineTool({
    name: 'show_comparison',
    description:
      'Show a side-by-side comparison of 2-4 products as a card in the chat: a picture, name, price and stars for each, and a table of specs below. Use it when the user asks to compare products or choose between them and you know the facts (from a search or from them). Do not invent prices, ratings or specs: leave a field out when you do not know it. After the card, write a short comment (which one fits whom); do not repeat the table.',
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
      const failures: string[] = [];
      const items = await Promise.all(
        value.products.map(async (entry) => {
          let image: string | undefined;
          if (entry.image_url) {
            const picture = await fetchPicture(entry.image_url, entry.name, context.signal);
            if ('id' in picture) image = picture.id;
            else failures.push(`${entry.name}: ${picture.error}`);
          }
          return {
            name: entry.name,
            ...(image ? { image } : {}),
            ...(entry.price ? { price: entry.price } : {}),
            ...(entry.rating !== undefined ? { rating: entry.rating } : {}),
            ...(entry.reviews !== undefined ? { reviews: entry.reviews } : {}),
          };
        }),
      );
      const data: ComparisonProductsData = { items, rows: value.specs.map((row) => ({ label: row.label, values: row.values })) };
      const card: CardView = { type: 'comparison_products', fallback: comparisonFallback(data), data };
      const stored = context.messageId !== undefined ? deps.messages.addCard(context.messageId, card) : false;
      context.emit?.({ type: 'card', card });
      return [
        `Showed a comparison card of ${items.length} products in the chat; the user sees it under your message${stored ? '' : ' (it is not kept in the history)'}.`,
        failures.length > 0 ? `Pictures that could not be used (the card shows no picture for them): ${failures.join('; ')}.` : '',
        'Now add a short comment; do not repeat the table.',
      ]
        .filter(Boolean)
        .join('\n');
    },
  });

  return [showComparison];
}

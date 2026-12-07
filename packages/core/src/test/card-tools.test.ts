import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import type { AgentEvent, CardView, ComparisonProductsData, ToolContext } from '@mimi/shared';
import { MAX_CARDS_PER_MESSAGE } from '@mimi/shared';
import { AttachmentStore } from '../chat/attachments.ts';
import { openDb } from '../db/db.ts';
import { MessagesRepo } from '../db/messages-repo.ts';
import { comparisonFallback, createCardTools, pictureMime } from '../tools/card-tools.ts';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-cards-'));
after(async () => fs.promises.rm(tmp, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));

const PNG = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 1, 2, 3, 4]);
const SVG = Buffer.from('<svg xmlns="http://www.w3.org/2000/svg"><script>alert(1)</script></svg>');

function setup(fetchFn: typeof fetch) {
  const db = openDb(':memory:');
  const messages = new MessagesRepo(db);
  const attachments = new AttachmentStore(db, path.join(tmp, `files-${Math.random().toString(36).slice(2)}`));
  // A public address for every host, so the net guard is on and lets only the private ones through the check below.
  const lookup = async (host: string) => (host === 'intranet.test' ? ['10.0.0.5'] : ['93.184.216.34']);
  const [tool] = createCardTools({ attachments, messages, fetchFn, lookup });
  const messageId = messages.append({ thread: 'main', traceId: 't', agent: 'mimi', role: 'assistant', content: [], text: '' });
  const events: AgentEvent[] = [];
  const context = { traceId: 't', thread: 'main', agent: 'mimi', allowedDirs: [], messageId, emit: (event: AgentEvent) => events.push(event) } as ToolContext;
  return { tool: tool!, messages, attachments, messageId, events, context };
}

const answer = (body: Buffer, type = 'image/png') => async () => new Response(new Uint8Array(body), { status: 200, headers: { 'content-type': type } });

const products = [
  { name: 'Kit A', price: '฿1,520', rating: 5, reviews: 15, image_url: 'https://shop.test/a.png' },
  { name: 'Kit | B', price: '฿990', image_url: 'https://shop.test/b.png' },
];

test('show_comparison: stores the card with its message, saves the pictures, and streams a card event', async () => {
  const { tool, messages, attachments, messageId, events, context } = setup(answer(PNG) as typeof fetch);
  const parsed = tool.inputSchema.parse({ products, specs: [{ label: 'สเกล', values: ['1/72 และ 1/48', '1/72 เท่านั้น'] }] });
  const output = await tool.execute(parsed, context);
  assert.match(output, /Showed a comparison card of 2 products/);

  const [event] = events;
  assert.equal(event?.type, 'card');
  const card = (event as Extract<AgentEvent, { type: 'card' }>).card;
  const data = card.data as ComparisonProductsData;
  assert.equal(card.type, 'comparison_products');
  assert.equal(data.items.length, 2);
  for (const item of data.items) {
    // The card names a stored file, never the link the model gave.
    assert.ok(item.image && attachments.get(item.image), 'picture stored as an attachment');
    assert.equal(attachments.get(item.image)!.mime, 'image/png');
    assert.equal(attachments.get(item.image)!.messageId ?? null, null, 'not shown again as a loose file under the message');
  }
  assert.ok(!JSON.stringify(card).includes('shop.test'), 'no outside link in the card');

  // Kept with the message: the history loads it back.
  const stored = messages.get(messageId)!;
  assert.deepEqual(stored.cards, [card]);
});

test('show_comparison: a picture that is blocked, missing or not a picture leaves the card without it and says why', async () => {
  const calls: string[] = [];
  const fetchFn = (async (target: URL | string) => {
    calls.push(String(target));
    if (String(target).includes('c.png')) return new Response('nope', { status: 404 });
    if (String(target).includes('d.svg')) return new Response(new Uint8Array(SVG), { status: 200, headers: { 'content-type': 'image/png' } });
    return new Response(new Uint8Array(PNG), { status: 200, headers: { 'content-type': 'image/png' } });
  }) as typeof fetch;
  const { tool, events, context } = setup(fetchFn);
  const parsed = tool.inputSchema.parse({
    products: [
      { name: 'Local', image_url: 'http://intranet.test/a.png' },
      { name: 'Gone', image_url: 'https://shop.test/c.png' },
      { name: 'Script', image_url: 'https://shop.test/d.svg' },
      { name: 'Fine', image_url: 'https://shop.test/e.png' },
    ],
  });
  const output = await tool.execute(parsed, context);
  const card = (events[0] as Extract<AgentEvent, { type: 'card' }>).card;
  const items = (card.data as ComparisonProductsData).items;
  assert.deepEqual(
    items.map((item) => Boolean(item.image)),
    [false, false, false, true],
  );
  assert.ok(!calls.some((url) => url.includes('intranet.test')), 'a private address is never requested');
  assert.match(output, /Local: /);
  assert.match(output, /Gone: HTTP 404/);
  assert.match(output, /Script: not a PNG, JPEG, GIF or WebP picture/);
});

test('show_comparison: bad input is refused so the model can fix it', async () => {
  const { tool, context } = setup(answer(PNG) as typeof fetch);
  // One product is not a comparison; five is too many; a rating is 0-5.
  assert.equal(tool.inputSchema.safeParse({ products: [{ name: 'A' }] }).success, false);
  assert.equal(tool.inputSchema.safeParse({ products: ['a', 'b', 'c', 'd', 'e'].map((name) => ({ name })) }).success, false);
  assert.equal(tool.inputSchema.safeParse({ products: [{ name: 'A', rating: 9 }, { name: 'B' }] }).success, false);
  // A row needs one value per product.
  const uneven = tool.inputSchema.parse({ products: [{ name: 'A' }, { name: 'B' }], specs: [{ label: 'x', values: ['1'] }] });
  await assert.rejects(() => tool.execute(uneven, context), /one value per product/);
});

test('show_comparison: without a stored message the card is still shown, and the model is told it is not kept', async () => {
  const { tool, events, context } = setup(answer(PNG) as typeof fetch);
  const output = await tool.execute(tool.inputSchema.parse({ products: [{ name: 'A' }, { name: 'B' }] }), { ...context, messageId: undefined });
  assert.equal(events.length, 1);
  assert.match(output, /not kept in the history/);
});

test('the markdown fallback is a table with price, stars and the spec rows; pipes and line breaks cannot break it', () => {
  const data: ComparisonProductsData = {
    items: [
      { name: 'Kit A', price: '฿1,520', rating: 5, reviews: 15 },
      { name: 'Kit | B', price: '฿990' },
    ],
    rows: [{ label: 'สเกล', values: ['1/72\nและ 1/48', ''] }],
  };
  assert.equal(
    comparisonFallback(data),
    ['| | Kit A | Kit \\| B |', '|---|---|---|', '| ราคา | ฿1,520 | ฿990 |', '| คะแนน | 5/5 (15) | - |', '| สเกล | 1/72 และ 1/48 | - |'].join('\n'),
  );
});

test('cards in the log: unknown fields survive, damaged JSON is ignored, and a message keeps at most four', () => {
  const db = openDb(':memory:');
  const messages = new MessagesRepo(db);
  const id = messages.append({ thread: 'main', traceId: 't', agent: 'mimi', role: 'assistant', content: [], text: '' });
  const future: CardView = { type: 'places', fallback: '- ร้าน A', data: { items: [{ name: 'A', extra: 1 }] } };
  for (let index = 0; index < MAX_CARDS_PER_MESSAGE + 2; index++) messages.addCard(id, future);
  assert.equal(messages.get(id)!.cards!.length, MAX_CARDS_PER_MESSAGE);
  assert.deepEqual(messages.get(id)!.cards![0], future);
  assert.equal(messages.addCard(9999, future), false);

  db.prepare(`UPDATE messages SET cards = ? WHERE id = ?`).run('{not json', id);
  assert.equal(messages.get(id)!.cards, undefined);
  db.prepare(`UPDATE messages SET cards = ? WHERE id = ?`).run(JSON.stringify([{ type: 5 }, { type: 'x', fallback: 'y', data: null }]), id);
  assert.deepEqual(messages.get(id)!.cards, [{ type: 'x', fallback: 'y', data: null }]);
});

test('pictureMime knows PNG, JPEG, GIF and WebP by their bytes, and nothing else', () => {
  assert.equal(pictureMime(PNG), 'image/png');
  assert.equal(pictureMime(Buffer.from([0xff, 0xd8, 0xff, 0xe0])), 'image/jpeg');
  assert.equal(pictureMime(Buffer.from('GIF89a')), 'image/gif');
  assert.equal(pictureMime(Buffer.concat([Buffer.from('RIFF'), Buffer.alloc(4), Buffer.from('WEBP')])), 'image/webp');
  assert.equal(pictureMime(SVG), undefined);
  assert.equal(pictureMime(Buffer.from('<html>')), undefined);
});

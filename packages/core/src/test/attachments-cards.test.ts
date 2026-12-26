import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, test } from 'node:test';
import { AttachmentStore } from '../chat/attachments.ts';
import { ChatStore } from '../chat/chat-store.ts';
import { openDb } from '../db/db.ts';
import { MessagesRepo } from '../db/messages-repo.ts';

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'mimi-card-media-'));
after(async () => fs.promises.rm(tmp, { recursive: true, force: true, maxRetries: 20, retryDelay: 100 }));
const LATER = new Date(Date.now() + 8 * 24 * 60 * 60 * 1000);

function setup(cardBytes?: number) {
  const db = openDb(':memory:');
  const messages = new MessagesRepo(db);
  const store = new AttachmentStore(db, path.join(tmp, Math.random().toString(36).slice(2)), cardBytes ? { cardBytes } : {});
  const picture = (size = 10) => store.save({ name: 'a.png', mime: 'image/png', data: Buffer.alloc(size, 1) }).id;
  const chat = () => {
    const id = Number(db.prepare(`INSERT INTO chats (kind, title, agents) VALUES ('direct', '', '["mimi"]')`).run().lastInsertRowid);
    db.prepare(`INSERT INTO sessions (chat_id, thread, title) VALUES (?, ?, 's')`).run(id, `thread-${id}`);
    return { id, thread: `thread-${id}` };
  };
  const show = (thread: string, data: unknown) => {
    const id = messages.append({ thread, traceId: 't', agent: 'mimi', role: 'assistant', content: [], text: '' });
    messages.addCard(id, { type: 'x', fallback: '', data });
  };
  return { db, store, picture, chat, show };
}

test('media retention keeps the pictures cards show, and nothing else', () => {
  const { store, picture, chat, show } = setup();
  const [product, tile, loose, quoted] = [picture(), picture(), picture(), picture()];
  const { thread } = chat();
  show(thread, { items: [{ name: `"image":"${quoted}"`, image: product }] });
  show(thread, { map: { tiles: [{ image: tile, x: 0, y: 0 }] } });
  assert.deepEqual(store.expireOlderThan(7, LATER), { files: 2, bytes: 20 });
  assert.deepEqual([product, tile, loose, quoted].map((id) => Boolean(store.read(id))), [true, true, false, false]);
});

test('the pictures of a deleted chat expire as before; a tile another chat still shows stays', () => {
  const { db, store, picture, chat, show } = setup();
  const [own, shared] = [picture(), picture()];
  const [gone, stays] = [chat(), chat()];
  show(gone.thread, { tiles: [{ image: own }, { image: shared }] });
  show(stays.thread, { tiles: [{ image: shared }] });
  new ChatStore(db).deleteChat(gone.id);
  store.expireOlderThan(7, LATER);
  assert.deepEqual([own, shared].map((id) => Boolean(store.read(id))), [false, true]);
});

test('card pictures have their own cap: the oldest ones expire first', () => {
  const { store, picture, chat, show } = setup(25);
  const { thread } = chat();
  const ids = [picture(), picture(), picture()];
  for (const image of ids) show(thread, { items: [{ image }] });
  store.expireOlderThan(7, LATER);
  assert.deepEqual(ids.map((id) => Boolean(store.read(id))), [false, true, true]);
});

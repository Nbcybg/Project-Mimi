#!/usr/bin/env node
// Summarises a ws-meter JSONL log: per connection (by hello name) the welcome size,
// handshake bytes, lifetime, close code, and the idle rate between ticks where only
// ping/pong moved. Read-only; used for the AN1 report.
//
//   node apps/tauri/scripts/meter-summary.mjs apps/tauri/out/an1/meter-normal.jsonl
import fs from 'node:fs';

const file = process.argv[2];
if (!file) {
  console.error('usage: meter-summary.mjs <meter.jsonl>');
  process.exit(2);
}
const events = fs
  .readFileSync(file, 'utf8')
  .split(/\r?\n/)
  .filter(Boolean)
  .map((line) => {
    try {
      return JSON.parse(line);
    } catch {
      return null;
    }
  })
  .filter(Boolean);

const connections = new Map();
for (const event of events) {
  if (!event.conn) continue;
  const entry = connections.get(event.conn) ?? { conn: event.conn, name: '', ticks: [] };
  if (event.event === 'hello') entry.name = event.name;
  if (event.event === 'welcome') entry.welcome = event;
  if (event.event === 'open') entry.open = event.at;
  if (event.event === 'close') {
    entry.close = event;
    entry.name = event.name || entry.name;
  }
  if (event.event === 'tick') entry.ticks.push(event);
  connections.set(event.conn, entry);
}

const ids = (byType = {}) => Object.keys(byType).sort().join(',');
const quiet = (byType = {}) => Object.keys(byType).every((id) => id === 'ping' || id === 'pong');

for (const entry of connections.values()) {
  const close = entry.close;
  const last = close ?? entry.ticks[entry.ticks.length - 1];
  if (!last) continue;
  const welcome = entry.welcome?.bytes ?? last.down?.welcome?.bytes ?? '-';
  console.log(`conn ${entry.conn} name=${entry.name || 'unknown'} open=${entry.open ?? '?'} welcome=${welcome}B`);
  console.log(
    `  end: ${close ? `closed ${close.at} after ${(close.durationMs / 1000).toFixed(1)}s why=${close.why} close=${close.down.close?.code ?? close.up.close?.code ?? '-'}` : `still open at ${last.at}`}`,
  );
  console.log(`  totals: down=${last.down.total}B up=${last.up.total}B handshake=${last.down.handshake}/${last.up.handshake}B frames=${last.down.frames}/${last.up.frames}`);
  let previous = null;
  for (const tick of entry.ticks) {
    if (previous) {
      const seconds = (tick.uptimeMs - previous.uptimeMs) / 1000;
      const downDelta = tick.down.total - previous.down.total;
      const upDelta = tick.up.total - previous.up.total;
      const downTypes = Object.keys(tick.down.byType).filter((id) => (tick.down.byType[id]?.count ?? 0) !== (previous.down.byType[id]?.count ?? 0));
      const upTypes = Object.keys(tick.up.byType).filter((id) => (tick.up.byType[id]?.count ?? 0) !== (previous.up.byType[id]?.count ?? 0));
      const isQuiet = downTypes.every((id) => id === 'ping' || id === 'pong') && upTypes.every((id) => id === 'ping' || id === 'pong');
      if (isQuiet && downDelta + upDelta > 0) {
        console.log(
          `  quiet ${seconds.toFixed(0)}s: down ${downDelta}B up ${upDelta}B = ${((downDelta + upDelta) / seconds * 3600).toFixed(0)}B/h`,
        );
      } else if (!isQuiet) {
        console.log(`  active ${seconds.toFixed(0)}s: down ${downDelta}B up ${upDelta}B [${ids(Object.fromEntries(downTypes.map((id) => [id, 1])))}]`);
      }
    }
    previous = tick;
  }
}

import assert from 'node:assert/strict';
import { test } from 'node:test';
import { createWebTools, pageText } from '../tools/web-tools.ts';

const tools = createWebTools({
  key: () => undefined,
  fetchFn: (async (url: URL | Request) => {
    const target = String(url);
    if (target.includes('/page')) {
      return new Response(
        '<html><head><style>.x{}</style><script>alert(1)</script><title>Hi</title></head>' +
          '<body><h1>Morning</h1><p>first &amp; last</p><br><p>second line</p><!-- note --></body></html>',
        { status: 200, headers: { 'content-type': 'text/html; charset=utf-8' } },
      );
    }
    if (target.includes('/api.json')) return new Response('{"ok":true}', { status: 200, headers: { 'content-type': 'application/json' } });
    if (target.includes('/gone')) return new Response('nope', { status: 404, headers: { 'content-type': 'text/plain' } });
    if (target.includes('/pic')) return new Response('binary', { status: 200, headers: { 'content-type': 'image/png' } });
    return new Response('', { status: 200 });
  }) as unknown as typeof fetch,
  // The net guard stays on in these tests: local names resolve to a private address.
  lookup: async (hostname) =>
    hostname === 'localhost' || hostname === '127.0.0.1' || hostname === '192.168.1.1' ? ['127.0.0.1'] : ['93.184.216.34'],
});

const fetchTool = tools.find((tool) => tool.name === 'web_fetch')!;

test('web_fetch: a page becomes its text — scripts, styles and comments gone, entities decoded', async () => {
  assert.equal(
    pageText('<p>a</p><script>evil()</script><style>.s{}</style><p>b&nbsp;&amp; c</p>'),
    'a\nb & c',
  );
  const text = await fetchTool.execute({ url: 'https://example.com/page' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] });
  assert.match(text, /Morning/);
  assert.match(text, /first & last/);
  assert.match(text, /second line/);
  assert.doesNotMatch(text, /alert|evil|note|\.x\{\}/);
});

test('web_fetch: JSON passes through, errors and binaries say what to use instead', async () => {
  assert.equal(await fetchTool.execute({ url: 'https://example.com/api.json' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), '{"ok":true}');
  await assert.rejects(fetchTool.execute({ url: 'https://example.com/gone' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /HTTP 404/);
  await assert.rejects(fetchTool.execute({ url: 'https://example.com/pic' }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /image\/png.*browser tools/s);
});

test('web_fetch: stays on the public internet — the local network is refused', async () => {
  for (const url of ['https://localhost/secret', 'https://127.0.0.1:8787/mimi.db', 'https://192.168.1.1/admin']) {
    await assert.rejects(fetchTool.execute({ url }, { traceId: 't', thread: 'th', agent: 'mimi', allowedDirs: [] }), /local network/i);
  }
});

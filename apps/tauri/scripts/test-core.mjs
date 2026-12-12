// The isolated measurement core for Android AN1/AN3 work: a real Mimi core from source in a
// throwaway workspace (temp dir, in-memory DB, three test agents, mock model). It streams a
// configurable number of text deltas, so a background WebSocket sees a realistic token stream.
// Nothing of the owner's data or keys is used.
//
//   node apps/tauri/scripts/test-core.mjs
//
// Env: MIMI_TEST_TOKEN (default below), MIMI_TEST_PORT (8789), MIMI_TEST_TOKENS (600),
//      MIMI_TEST_DELAY_MS (40), MIMI_TEST_HOST (127.0.0.1).
import { MockLanguageModelV4 } from 'ai/test';
import { ModelCatalog } from '../../../packages/core/src/providers/catalog.ts';
import { startServer } from '../../../packages/core/src/server/server.ts';
import { testCoreParts } from '../../../packages/core/src/test/core-helpers.ts';
import { fakeModels, replyingModel } from '../../../packages/core/src/test/helpers.ts';

const TOKEN = process.env.MIMI_TEST_TOKEN ?? 'baseline-token-0123456789abcdefghij';
const PORT = Number(process.env.MIMI_TEST_PORT ?? 8789);
const HOST = process.env.MIMI_TEST_HOST ?? '127.0.0.1';
const TOKENS = Number(process.env.MIMI_TEST_TOKENS ?? 600);
const DELAY_MS = Number(process.env.MIMI_TEST_DELAY_MS ?? 40);

const parts = testCoreParts({ env: { MIMI_TOKEN: TOKEN } });

const slowModel = new MockLanguageModelV4({
  doStream: async () => ({
    stream: new ReadableStream({
      async start(controller) {
        controller.enqueue({ type: 'text-start', id: 't1' });
        for (let i = 0; i < TOKENS; i++) {
          controller.enqueue({ type: 'text-delta', id: 't1', delta: `token-${i} ` });
          await new Promise((resolve) => setTimeout(resolve, DELAY_MS));
        }
        controller.enqueue({ type: 'text-end', id: 't1' });
        controller.enqueue({
          type: 'finish',
          finishReason: { unified: 'stop', raw: undefined },
          usage: {
            inputTokens: { total: 10, noCache: 10, cacheRead: 0, cacheWrite: undefined },
            outputTokens: { total: TOKENS, text: TOKENS, reasoning: undefined },
          },
        });
        controller.close();
      },
    }),
  }),
});

const server = await startServer(
  { ...parts.config, token: TOKEN, host: HOST, port: PORT },
  {
    settings: parts.settings,
    catalog: new ModelCatalog(),
    models: fakeModels({ chat: slowModel, small: replyingModel([{ text: 'nothing' }]) }),
  },
);
console.log(`test core listening on http://${HOST}:${server.port} tokens=${TOKENS} delayMs=${DELAY_MS} workspace=${parts.root}`);

const stop = async () => {
  await server.close();
  process.exit(0);
};
process.on('SIGINT', stop);
process.on('SIGTERM', stop);

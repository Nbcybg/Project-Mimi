// Baseline-measurement core for AN0. Runs a real Mimi core server in an isolated
// throwaway workspace (testCoreParts -> temp dir, in-memory DB) with a mock model
// that streams one long answer slowly. Nothing of the owner's data is used.
//
//   node apps/tauri/scripts/baseline-core.mjs
//
// Env: MIMI_BASELINE_TOKEN (default below), MIMI_BASELINE_PORT (default 8787).
import { MockLanguageModelV4 } from 'ai/test';
import { ModelCatalog } from '../../../packages/core/src/providers/catalog.ts';
import { startServer } from '../../../packages/core/src/server/server.ts';
import { testCoreParts } from '../../../packages/core/src/test/core-helpers.ts';
import { fakeModels, replyingModel } from '../../../packages/core/src/test/helpers.ts';

const TOKEN = process.env.MIMI_BASELINE_TOKEN ?? 'baseline-token-0123456789abcdefghij';
const PORT = Number(process.env.MIMI_BASELINE_PORT ?? 8787);
const TOKENS = Number(process.env.MIMI_BASELINE_TOKENS ?? 600);
const DELAY_MS = Number(process.env.MIMI_BASELINE_DELAY_MS ?? 40);

const parts = testCoreParts({ env: { MIMI_TOKEN: TOKEN } });

// Streams TOKENS text deltas one every DELAY_MS (600 * 40 ms = 24 s by default),
// so RAM/FPS can be sampled while the answer is arriving.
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
  { ...parts.config, token: TOKEN, host: '127.0.0.1', port: PORT },
  {
    settings: parts.settings,
    catalog: new ModelCatalog(),
    models: fakeModels({ chat: slowModel, small: replyingModel([{ text: 'nothing' }]) }),
  },
);
console.log(`baseline core listening on http://127.0.0.1:${server.port} (workspace ${parts.root})`);

const stop = async () => {
  await server.close();
  process.exit(0);
};
process.on('SIGINT', stop);
process.on('SIGTERM', stop);

import assert from 'node:assert/strict';
import fs from 'node:fs';
import { test } from 'node:test';

// The CLA check of pull requests (.github/scripts/cla.mjs) against a made-up GitHub.

const root = new URL('../../../../', import.meta.url);
const cla = (await import(new URL('.github/scripts/cla.mjs', root).href)) as {
  claVersion(text: string): string;
  acceptance(version: string): string;
  run(options: Record<string, unknown>): Promise<{ skipped: boolean; passed?: boolean; unsigned?: string[]; problems?: string[] }>;
};
const claText = fs.readFileSync(new URL('CLA.md', root), 'utf8');
const config = JSON.parse(fs.readFileSync(new URL('.github/cla/config.json', root), 'utf8')) as { branch: string; file: string; exemptIds: number[] };
const version = cla.claVersion(claText);
const phrase = cla.acceptance(version);

const alice = { id: 11, login: 'alice', type: 'User' };
const bob = { id: 22, login: 'bob', type: 'User' };

interface Commit {
  sha: string;
  author: typeof alice | null;
  commit: { message: string };
}
const commit = (sha: string, author: typeof alice | null, message = 'change'): Commit => ({ sha, author, commit: { message } });

function github(options: { commits: Commit[]; opener?: typeof alice; head?: string; signatures?: unknown[] }) {
  let file: string | undefined = options.signatures ? JSON.stringify(options.signatures) : undefined;
  let branch = file !== undefined;
  const statuses: Array<{ state: string; description: string; sha: string }> = [];
  const comments: Array<{ id: number; body: string; user: { login: string } }> = [];
  const api = async (method: string, path: string, body?: any) => {
    const ok = (data: unknown) => ({ status: 200, data });
    const route = path.split('?')[0]!.replace('/repos/o/r/', '');
    if (route === `contents/${config.file}`) {
      if (method === 'GET') return file === undefined ? { status: 404, data: null } : ok({ content: Buffer.from(file).toString('base64'), sha: 'f1' });
      file = Buffer.from(body.content, 'base64').toString('utf8');
      return ok({});
    }
    if (route === `git/ref/heads/${config.branch}`) return branch ? ok({}) : { status: 404, data: null };
    if (route === 'git/trees') {
      file = body.tree[0].content;
      return ok({ sha: 't1' });
    }
    if (route === 'git/commits') {
      assert.deepEqual(body.parents, []);
      return ok({ sha: 'c1' });
    }
    if (route === 'git/refs') {
      assert.equal(body.ref, `refs/heads/${config.branch}`);
      branch = true;
      return ok({});
    }
    if (route === 'pulls/5') return ok({ user: options.opener ?? alice, commits: options.commits.length, head: { sha: options.head ?? options.commits.at(-1)!.sha } });
    if (route === 'pulls/5/commits') return ok(options.commits);
    if (route.startsWith('statuses/')) {
      statuses.push({ ...body, sha: route.slice('statuses/'.length) });
      return ok({});
    }
    if (route === 'issues/5/comments') {
      if (method === 'GET') return ok(comments);
      comments.push({ id: comments.length + 1, body: body.body, user: { login: 'github-actions[bot]' } });
      return ok({});
    }
    if (route.startsWith('issues/comments/')) {
      comments[0]!.body = body.body;
      return ok({});
    }
    return { status: 500, data: { message: `unexpected ${method} ${path}` } };
  };
  const check = (eventName: string, event: unknown) => cla.run({ api, repo: 'o/r', eventName, event, config, claText, now: () => '2026-12-01T00:00:00Z' });
  const opened = () => check('pull_request_target', { pull_request: { number: 5 } });
  const comment = (user: typeof alice, text: string) =>
    check('issue_comment', { issue: { number: 5, pull_request: {} }, comment: { user, body: text, html_url: 'https://example.test/c' } });
  return { opened, comment, statuses, comments, signatures: () => (file === undefined ? [] : (JSON.parse(file) as any[])) };
}

test('CLA: an unsigned pull request fails, and passes once every author posts the exact sentence', async () => {
  const hub = github({ commits: [commit('a1', alice), commit('b2', bob)] });
  assert.deepEqual((await hub.opened()).unsigned, ['alice', 'bob']);
  assert.equal(hub.statuses.at(-1)!.state, 'failure');
  assert.equal(hub.statuses.at(-1)!.sha, 'b2');
  assert.match(hub.comments[0]!.body, /@alice, @bob/);

  // Not the sentence: nothing is recorded.
  assert.ok((await hub.comment(alice, `${phrase} (not really)`)).skipped);
  await hub.comment(alice, 'recheck');
  assert.deepEqual(hub.signatures(), []);

  assert.deepEqual((await hub.comment(alice, `  ${phrase}\n`)).unsigned, ['bob']);
  assert.equal((await hub.comment(bob, phrase)).passed, true);
  assert.equal(hub.statuses.at(-1)!.state, 'success');
  assert.deepEqual(hub.signatures().map((entry) => [entry.id, entry.version, entry.type]), [[11, version, 'individual'], [22, version, 'individual']]);
  assert.match(hub.signatures()[0].cla, /^[0-9a-f]{64}$/);
  assert.equal(hub.comments.length, 1, 'one comment, kept up to date');
  assert.match(hub.comments[0]!.body, /has accepted/);
});

test('CLA: the opener must sign even when the commits carry someone who did', async () => {
  // Anyone can write another person's email on a commit; the opener is who GitHub signed in.
  const hub = github({ commits: [commit('a1', alice)], opener: bob, signatures: [{ id: 11, login: 'alice', version }] });
  assert.deepEqual((await hub.opened()).unsigned, ['bob']);
});

test('CLA: an author or co-author that cannot be identified does not pass', async () => {
  const signed = [{ id: 11, login: 'alice', version }];
  const unknown = github({ commits: [commit('a1', null)], signatures: signed });
  assert.equal((await unknown.opened()).passed, false);
  const stranger = github({ commits: [commit('a1', alice, 'x\n\nCo-Authored-By: Someone <someone@example.test>')], signatures: signed });
  assert.equal((await stranger.opened()).passed, false);
  const linked = github({ commits: [commit('a1', alice, 'x\n\nCo-authored-by: bob <22+bob@users.noreply.github.com>')], signatures: signed });
  assert.deepEqual((await linked.opened()).unsigned, ['bob']);
  // An AI tool's line, and an address a record lists, are accepted.
  const allowed = github({
    commits: [commit('a1', alice, 'x\n\nCo-Authored-By: Claude <noreply@anthropic.com>\nCo-Authored-By: A <Work@Example.test>')],
    signatures: [{ id: 11, login: 'alice', version, emails: ['work@example.test'] }],
  });
  assert.equal((await allowed.opened()).passed, true);
  assert.equal(allowed.comments.length, 0, 'nothing is said when there is nothing to do');
});

test('CLA: another version of the agreement does not count; the maintainer needs no signature', async () => {
  const old = github({ commits: [commit('a1', alice)], signatures: [{ id: 11, login: 'alice', version: '0.9' }] });
  assert.equal((await old.opened()).passed, false);
  const maintainer = { id: config.exemptIds[0]!, login: 'maintainer', type: 'User' };
  assert.equal((await github({ commits: [commit('a1', maintainer)], opener: maintainer }).opened()).passed, true);
  // A name that only looks like an allowed bot is not one.
  const imitation = github({ commits: [commit('a1', { id: 33, login: 'dependabot[bot]', type: 'User' })], opener: { id: 33, login: 'dependabot[bot]', type: 'User' } });
  assert.equal((await imitation.opened()).passed, false);
});

test('CLA: no status is set when the commits read are not the head, or when GitHub fails', async () => {
  const moved = github({ commits: [commit('a1', alice)], head: 'zz', signatures: [{ id: 11, login: 'alice', version }] });
  await assert.rejects(moved.opened(), /changed while/);
  assert.equal(moved.statuses.length, 0);
  await assert.rejects(
    cla.run({ api: async () => ({ status: 502, data: null }), repo: 'o/r', eventName: 'pull_request_target', event: { pull_request: { number: 5 } }, config, claText }),
    /answered 502/,
  );
});

test('CLA: the sentence in CLA.md and CONTRIBUTING.md is the one the check looks for', () => {
  assert.ok(claText.includes(`> ${phrase}`));
  assert.ok(fs.readFileSync(new URL('CONTRIBUTING.md', root), 'utf8').includes(phrase));
});

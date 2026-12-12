// Checks that everyone who wrote a pull request has accepted CLA.md, and records an acceptance posted
// as a comment. Run by .github/workflows/cla.yml, which checks out the base branch only: this script
// never runs, or reads files from, the pull request's own code.
//
// It closes on doubt: an author it cannot identify, or a GitHub call that fails, never passes.
//
// Signatures are kept in signatures.json on their own branch, one record each:
//   { "id": 1, "login": "name", "version": "1.0", "type": "individual", "at": "...", "comment": "https://...", "cla": "<sha256>" }
// For an Entity (CLA.md section 10) the maintainer adds the records by hand, with "type": "entity" and
// "entity": "<legal name>". "emails": [] on a record lists addresses accepted in Co-authored-by lines.

import { createHash } from 'node:crypto';
import fs from 'node:fs';
import { fileURLToPath, pathToFileURL } from 'node:url';

const MARKER = '<!-- mimi-cla -->';
const MAX_COMMITS = 250; // GitHub lists no more than this for a pull request

export const claVersion = (text) => {
  const found = /^Version (\d+(?:\.\d+)*)\s*$/m.exec(text);
  if (!found) throw new Error('CLA.md has no "Version x.y" line');
  return found[1];
};

export const acceptance = (version) => `I have read the Mimi CLA version ${version} and I agree to it.`;

const lower = (text) => String(text ?? '').toLowerCase();

/** `api(method, path, body)` answers `{ status, data }`. */
async function call(api, method, path, body, accept = []) {
  const reply = await api(method, path, body);
  if (reply.status >= 200 && reply.status < 300) return reply;
  if (accept.includes(reply.status)) return reply;
  throw new Error(`GitHub ${method} ${path} answered ${reply.status}: ${JSON.stringify(reply.data)?.slice(0, 300)}`);
}

async function pages(api, path) {
  const all = [];
  for (let page = 1; ; page++) {
    const { data } = await call(api, 'GET', `${path}${path.includes('?') ? '&' : '?'}per_page=100&page=${page}`);
    all.push(...data);
    if (data.length < 100) return all;
  }
}

async function readSignatures(api, repo, config) {
  const reply = await call(api, 'GET', `/repos/${repo}/contents/${config.file}?ref=${config.branch}`, undefined, [404]);
  if (reply.status === 404) return { records: [], sha: undefined };
  const records = JSON.parse(Buffer.from(reply.data.content, 'base64').toString('utf8'));
  if (!Array.isArray(records)) throw new Error(`${config.file} on ${config.branch} is not a list`);
  return { records, sha: reply.data.sha };
}

const asFile = (records) => `${JSON.stringify(records, null, 2)}\n`;

/** Adds one record, creating the branch the first time; tries again when another run wrote first. */
async function record(api, repo, config, entry) {
  for (let attempt = 0; attempt < 6; attempt++) {
    const { records, sha } = await readSignatures(api, repo, config);
    if (records.some((known) => known.id === entry.id && known.version === entry.version)) return records;
    const next = [...records, entry];
    const message = `CLA ${entry.version}: ${entry.login} (${entry.id})`;
    const branch = await call(api, 'GET', `/repos/${repo}/git/ref/heads/${config.branch}`, undefined, [404]);
    if (branch.status === 404) {
      // A branch with no history of its own: it holds the signatures and nothing else.
      const tree = await call(api, 'POST', `/repos/${repo}/git/trees`, { tree: [{ path: config.file, mode: '100644', type: 'blob', content: asFile(next) }] });
      const commit = await call(api, 'POST', `/repos/${repo}/git/commits`, { message, tree: tree.data.sha, parents: [] });
      const made = await call(api, 'POST', `/repos/${repo}/git/refs`, { ref: `refs/heads/${config.branch}`, sha: commit.data.sha }, [422]);
      if (made.status !== 422) return next;
    } else {
      const body = { message, branch: config.branch, content: Buffer.from(asFile(next)).toString('base64'), ...(sha ? { sha } : {}) };
      const put = await call(api, 'PUT', `/repos/${repo}/contents/${config.file}`, body, [409, 422]);
      if (put.status < 300) return next;
    }
  }
  throw new Error('the signature could not be written; comment "recheck" and post the acceptance again');
}

/** Who must have accepted, and what stands in the way of knowing it. */
export function contributors(pull, commits, records, config) {
  const people = new Map();
  const problems = [];
  const add = (id, login, type) => {
    if (config.exemptIds.includes(id) || (type === 'Bot' && config.exemptBots.includes(login))) return;
    people.set(id, login);
  };
  add(pull.user.id, pull.user.login, pull.user.type);
  const emails = new Set([...config.allowedCoauthorEmails, ...records.flatMap((entry) => entry.emails ?? [])].map(lower));
  for (const commit of commits) {
    const short = commit.sha.slice(0, 7);
    if (commit.author?.id) add(commit.author.id, commit.author.login, commit.author.type);
    else problems.push(`commit \`${short}\`: its author's email is not linked to a GitHub account`);
    for (const [, email] of String(commit.commit.message).matchAll(/^co-authored-by:[^<\n]*<([^>\n]+)>/gim)) {
      const noreply = /^(\d+)\+([^@]+)@users\.noreply\.github\.com$/i.exec(email.trim());
      if (emails.has(lower(email.trim()))) continue;
      if (noreply) add(Number(noreply[1]), noreply[2], 'User');
      else problems.push(`commit \`${short}\`: a co-author could not be identified; a maintainer has to check it`);
    }
  }
  return { people, problems: [...new Set(problems)] };
}

export async function run({ api, repo, eventName, event, config, claText, now = () => new Date().toISOString() }) {
  const version = claVersion(claText);
  const phrase = acceptance(version);
  let number;
  if (eventName === 'pull_request_target') {
    number = event.pull_request.number;
  } else if (eventName === 'issue_comment' && event.issue?.pull_request) {
    const text = String(event.comment.body ?? '').trim();
    if (text !== phrase && text !== 'recheck') return { skipped: true };
    number = event.issue.number;
    if (text === phrase && event.comment.user.type === 'User') {
      await record(api, repo, config, {
        id: event.comment.user.id,
        login: event.comment.user.login,
        version,
        type: 'individual',
        at: now(),
        comment: event.comment.html_url,
        cla: createHash('sha256').update(claText.replace(/\r\n/g, '\n')).digest('hex'),
      });
    }
  } else {
    return { skipped: true };
  }

  const { data: pull } = await call(api, 'GET', `/repos/${repo}/pulls/${number}`);
  const commits = await pages(api, `/repos/${repo}/pulls/${number}/commits`);
  // The status goes on the head: the commits read must be the ones it ends.
  if (pull.commits <= MAX_COMMITS && commits.at(-1)?.sha !== pull.head.sha) {
    throw new Error('the pull request changed while it was being checked; comment "recheck"');
  }
  const { records } = await readSignatures(api, repo, config);
  const { people, problems } = contributors(pull, commits, records, config);
  if (pull.commits > MAX_COMMITS) problems.push(`more than ${MAX_COMMITS} commits cannot be checked; split the pull request`);
  const signed = new Set(records.filter((entry) => entry.version === version).map((entry) => entry.id));
  const unsigned = [...people].filter(([id]) => !signed.has(id)).map(([, login]) => login);
  const passed = unsigned.length === 0 && problems.length === 0;

  const description = passed
    ? `Everyone has accepted CLA ${version}`
    : unsigned.length > 0
      ? `Waiting for CLA ${version} from ${unsigned.join(', ')}`
      : 'Some authors cannot be identified';
  await call(api, 'POST', `/repos/${repo}/statuses/${pull.head.sha}`, { state: passed ? 'success' : 'failure', context: 'CLA', description: description.slice(0, 140) });

  const lines = [MARKER];
  if (passed) lines.push(`**CLA:** everyone who wrote this pull request has accepted version ${version}.`);
  else {
    lines.push(`**CLA:** before this can be merged, its authors must accept the [Contributor License Agreement](https://github.com/${repo}/blob/HEAD/CLA.md) (version ${version}). You keep your copyright. Read it first.`);
    if (unsigned.length > 0) {
      lines.push('', `Still needed: ${unsigned.map((login) => `@${login}`).join(', ')}. Each posts this sentence, exactly, as a comment here (it is recorded publicly):`, '', '```text', phrase, '```');
    }
    if (problems.length > 0) lines.push('', ...problems.map((problem) => `- ${problem}`));
    lines.push('', 'Comment `recheck` to run the check again.');
  }
  const body = lines.join('\n');
  const mine = (await pages(api, `/repos/${repo}/issues/${number}/comments`)).find((comment) => comment.user?.login === 'github-actions[bot]' && comment.body?.startsWith(MARKER));
  if (mine) {
    if (mine.body !== body) await call(api, 'PATCH', `/repos/${repo}/issues/comments/${mine.id}`, { body });
  } else if (!passed) {
    await call(api, 'POST', `/repos/${repo}/issues/${number}/comments`, { body });
  }
  return { skipped: false, passed, unsigned, problems };
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const token = process.env.GITHUB_TOKEN;
  const api = async (method, path, body) => {
    const response = await fetch(`${process.env.GITHUB_API_URL ?? 'https://api.github.com'}${path}`, {
      method,
      headers: { authorization: `Bearer ${token}`, accept: 'application/vnd.github+json', 'x-github-api-version': '2022-11-28', 'user-agent': 'cla-check' },
      ...(body ? { body: JSON.stringify(body) } : {}),
      signal: AbortSignal.timeout(30_000),
    });
    return { status: response.status, data: await response.json().catch(() => null) };
  };
  const here = (file) => fs.readFileSync(fileURLToPath(new URL(file, import.meta.url)), 'utf8');
  const result = await run({
    api,
    repo: process.env.GITHUB_REPOSITORY,
    eventName: process.env.GITHUB_EVENT_NAME,
    event: JSON.parse(fs.readFileSync(process.env.GITHUB_EVENT_PATH, 'utf8')),
    config: JSON.parse(here('../cla/config.json')),
    claText: here('../../CLA.md'),
  });
  // The job passes either way; the "CLA" commit status is what blocks a merge.
  console.log(JSON.stringify(result));
}

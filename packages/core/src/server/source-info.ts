// AGPL-3.0 section 13: people who use Mimi over a network must be able to get the source of the
// version that is running. /health says where it is, and each app's Credits link there.

export const LICENSE_ID = 'AGPL-3.0-only';
const REPOSITORY = 'Nbcybg/Project-Mimi';

export interface SourceInfo {
  license: string;
  source: string;
}

/**
 * Where this server's source is:
 * - `MIMI_SOURCE_URL`, which whoever runs a modified Mimi sets to their own source. A value that is
 *   not a web address stops the server: pointing at upstream instead would claim it runs that code.
 * - else the exact commit, when the host names it (Railway does for a deploy from GitHub);
 * - else the main repository.
 */
export function sourceInfo(env: NodeJS.ProcessEnv = process.env): SourceInfo {
  const own = env.MIMI_SOURCE_URL?.trim();
  if (own) {
    let url: URL | undefined;
    try {
      url = new URL(own);
    } catch {
      // said below
    }
    if (url?.protocol !== 'https:' && url?.protocol !== 'http:') throw new Error(`MIMI_SOURCE_URL must be an http(s) address of this server's source code, not "${own}".`);
    return { license: LICENSE_ID, source: url.href };
  }
  const name = /^[A-Za-z0-9_.-]+$/;
  const commit = env.RAILWAY_GIT_COMMIT_SHA?.trim() ?? '';
  const owner = env.RAILWAY_GIT_REPO_OWNER?.trim() ?? '';
  const repo = env.RAILWAY_GIT_REPO_NAME?.trim() ?? '';
  if (/^[0-9a-f]{40}$/i.test(commit) && name.test(owner) && name.test(repo)) {
    return { license: LICENSE_ID, source: `https://github.com/${owner}/${repo}/tree/${commit}` };
  }
  return { license: LICENSE_ID, source: `https://github.com/${REPOSITORY}` };
}

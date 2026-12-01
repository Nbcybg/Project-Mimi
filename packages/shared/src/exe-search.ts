/**
 * Windows looks in the current folder before PATH for a program named without a path: here
 * that is the folder a child is started in, which an agent or a repository may write. A file
 * planted there as `git.exe` or `powershell.exe` would run in place of the real one.
 *
 * `NoDefaultCurrentDirectoryInExePath` turns that lookup off. It counts in the process that
 * does the looking, so it is set on THIS process (setting it only in a child's environment
 * does not help the child's own start). It happens on import: every module that starts a
 * program imports `@mimi/shared`, so the PC agent used as a library is covered too.
 *
 * It does not reach what `node-pty` or the Windows app start; those use full paths.
 */
const VARIABLE = 'NoDefaultCurrentDirectoryInExePath';

const setBefore = process.env[VARIABLE] !== undefined;
if (process.platform === 'win32') process.env[VARIABLE] ??= '1';

/**
 * The environment for a command line the person or an agent wrote (a shell command, a custom
 * tool, a coding CLI): what it would have been without the setting above. Inside `cmd` such
 * a command may well mean a script in its own folder, and that keeps working.
 */
export function userCommandEnv(env: NodeJS.ProcessEnv = process.env): NodeJS.ProcessEnv {
  if (setBefore) return env;
  const copy = { ...env };
  delete copy[VARIABLE];
  return copy;
}

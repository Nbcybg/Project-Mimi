// Undo of a coding session's turn (founder/undo-design.md), on real temporary folders.
import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { createHash } from 'node:crypto';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { after, describe, it } from 'node:test';
import { LocalConsent, PcAgent, writeFileTool } from '@mimi/pc-agent';
import type { ToolContext } from '@mimi/shared';
import { WebSocketServer } from 'ws';
import { findGit, trustedFolders } from '../../../pc-agent/src/undo/git.ts';
import { TurnUndo } from '../../../pc-agent/src/undo/turn-undo.ts';
import { PcHub } from '../server/pc-hub.ts';


const made: string[] = [];
after(() => {
  for (const dir of made) fs.rmSync(dir, { recursive: true, force: true, maxRetries: 5, retryDelay: 100 });
});

function temp(prefix: string): string {
  const dir = fs.realpathSync.native(fs.mkdtempSync(path.join(os.tmpdir(), prefix)));
  made.push(dir);
  return dir;
}

const write = (root: string, name: string, content: string | Buffer) => {
  fs.mkdirSync(path.dirname(path.join(root, name)), { recursive: true });
  fs.writeFileSync(path.join(root, name), content);
};
const read = (root: string, name: string) => fs.readFileSync(path.join(root, name), 'utf8');
const exists = (root: string, name: string) => fs.existsSync(path.join(root, name));
const git = (root: string, ...args: string[]) => execFileSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@t', '-C', root, ...args], { encoding: 'utf8' });

interface World {
  root: string;
  store: string;
  undo: TurnUndo;
  /** Runs `change` as a shell command of the turn would. */
  shell: (change: () => void, turn?: string, command?: Record<string, unknown>) => Promise<void>;
  /** Runs `change` as a file tool that names `name`. */
  edit: (name: string, change: () => void, turn?: string) => Promise<void>;
  view: (turn?: string) => Promise<NonNullable<Awaited<ReturnType<TurnUndo['view1']>>>>;
  take: (turn?: string, force?: string[]) => ReturnType<TurnUndo['undo']>;
}

function world(options: Partial<ConstructorParameters<typeof TurnUndo>[0]> = {}, root = temp('mimi undo ')): World {
  const store = temp('mimi-undo-store-');
  const undo = new TurnUndo({ dir: store, limits: { minFreeBytes: 0 }, ...options });
  const run = async (tool: string, input: unknown, change: () => void, turn: string) => {
    const step = await undo.before({ turn, thread: 'code-1', tool, input, root, allowedDirs: [root] });
    change();
    await step?.after();
  };
  return {
    root,
    store,
    undo,
    shell: (change, turn = 't1', command = { command: 'x' }) => run('run_shell', command, change, turn),
    edit: (name, change, turn = 't1') => run('write_file', { path: name, content: '' }, change, turn),
    view: async (turn = 't1') => (await undo.view1(turn))!,
    take: (turn = 't1', force = []) => undo.undo(turn, { allowedDirs: [root], force }),
  };
}

const summary = (files: Array<{ name: string; kind: string; added: number | null; removed: number | null; state: string }>) =>
  files.map((file) => `${file.kind} ${file.name} +${file.added} -${file.removed} ${file.state}`);

describe('turn undo', () => {
  it('counts and restores added, edited and deleted files, and takes the undo back', async () => {
    const w = world();
    write(w.root, 'edit me.txt', 'one\ntwo\nthree\n');
    write(w.root, 'drop.txt', 'bye\n');
    write(w.root, 'same.txt', 'same\n');
    await w.shell(() => {
      write(w.root, 'edit me.txt', 'one\n2\nthree\nfour\n');
      fs.rmSync(path.join(w.root, 'drop.txt'));
      write(w.root, 'ใหม่/ไฟล์ ไทย.txt', 'ก\nข\n');
    });
    const view = await w.view();
    // The list is in the reader's own alphabet order, which puts Thai names first or last: compare without the order.
    assert.deepEqual(summary(view.files).sort(), ['added ใหม่/ไฟล์ ไทย.txt +2 -0 ready', 'deleted drop.txt +0 -1 ready', 'modified edit me.txt +2 -1 ready']);
    assert.equal(view.canUndo, true);
    const diff = await w.undo.diff('t1', path.join(w.root, 'edit me.txt'));
    assert.match(diff!.diff, /^-two\n\+2$/m);

    const undone = await w.take();
    assert.equal(undone.ok, true);
    assert.equal(read(w.root, 'edit me.txt'), 'one\ntwo\nthree\n');
    assert.equal(read(w.root, 'drop.txt'), 'bye\n');
    assert.equal(exists(w.root, 'ใหม่/ไฟล์ ไทย.txt'), false);
    assert.equal(read(undone.backupDir!, 'ใหม่/ไฟล์ ไทย.txt'), 'ก\nข\n');
    assert.equal(read(undone.backupDir!, 'edit me.txt'), 'one\n2\nthree\nfour\n');
    assert.ok((await w.view()).files.every((file) => file.state === 'done'));

    const redone = await w.undo.redo('t1', { allowedDirs: [w.root] });
    assert.equal(redone.ok, true);
    assert.equal(read(w.root, 'edit me.txt'), 'one\n2\nthree\nfour\n');
    assert.equal(exists(w.root, 'drop.txt'), false);
    assert.equal(read(w.root, 'ใหม่/ไฟล์ ไทย.txt'), 'ก\nข\n');
    assert.equal((await w.view()).undone, null);
  });

  it('shows a rename as one row and undoes it, keeps binary bytes and CRLF', async () => {
    const w = world();
    const binary = Buffer.from([0, 1, 2, 255, 0, 13, 10, 7]);
    write(w.root, 'old name.txt', 'kept\n');
    write(w.root, 'pic.bin', binary);
    write(w.root, 'win.txt', 'a\r\nb\r\n');
    await w.shell(() => {
      fs.renameSync(path.join(w.root, 'old name.txt'), path.join(w.root, 'new name.txt'));
      write(w.root, 'pic.bin', Buffer.from([0, 9]));
      write(w.root, 'win.txt', 'a\r\nB\r\n');
    });
    const view = await w.view();
    const renamed = view.files.find((file) => file.kind === 'renamed')!;
    assert.deepEqual([renamed.from, renamed.name, renamed.added, renamed.removed], ['old name.txt', 'new name.txt', 0, 0]);
    assert.equal(view.files.find((file) => file.name === 'pic.bin')!.binary, true);
    assert.deepEqual(summary(view.files.filter((file) => file.name === 'win.txt')), ['modified win.txt +1 -1 ready']);
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'old name.txt'), 'kept\n');
    assert.equal(exists(w.root, 'new name.txt'), false);
    assert.deepEqual(fs.readFileSync(path.join(w.root, 'pic.bin')), binary);
    assert.equal(read(w.root, 'win.txt'), 'a\r\nb\r\n');
  });

  it('leaves a file changed after the turn alone unless it is named', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'b.txt', 'b1\n');
    });
    write(w.root, 'a.txt', 'mine\n');
    assert.equal((await w.view()).files[0]!.state, 'changed');
    const first = await w.take();
    assert.deepEqual(first.skipped, [{ name: 'a.txt', why: 'changed' }]);
    assert.equal(read(w.root, 'a.txt'), 'mine\n');
    assert.equal(read(w.root, 'b.txt'), 'b0\n');

    const second = await w.take('t1', [path.join(w.root, 'a.txt')]);
    assert.equal(read(w.root, 'a.txt'), 'a0\n');
    assert.equal(read(second.backupDir!, 'a.txt'), 'mine\n');
  });

  it('asks about a file the person changed between two tools of the turn', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    write(w.root, 'a.txt', 'a1\nmine\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a2\nmine\n'));
    assert.equal((await w.view()).files[0]!.state, 'changed');
    assert.deepEqual((await w.take()).skipped, [{ name: 'a.txt', why: 'changed' }]);
    assert.equal(read(w.root, 'a.txt'), 'a2\nmine\n');
  });

  it('does not touch what the turn did not change, even between its own tools', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'mine.txt', 'm0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    write(w.root, 'mine.txt', 'm1\n');
    await w.shell(() => {});
    write(w.root, 'later.txt', 'also mine\n');
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'mine.txt'), 'm1\n');
    assert.equal(read(w.root, 'later.txt'), 'also mine\n');
    assert.equal(read(w.root, 'a.txt'), 'a0\n');
  });

  it('keeps two sessions in one folder apart', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'first\n'), 't1');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'second\n'), 't2');
    assert.deepEqual((await w.take('t1')).skipped, [{ name: 'a.txt', why: 'changed' }]);
    assert.equal((await w.take('t2')).ok, true);
    assert.equal(read(w.root, 'a.txt'), 'first\n');
    assert.equal((await w.take('t1')).ok, true);
    assert.equal(read(w.root, 'a.txt'), 'a0\n');

    // Two commands at once: who wrote what cannot be told, so it is asked.
    const one = await w.undo.before({ turn: 't3', thread: 'code-1', tool: 'run_shell', input: {}, root: w.root, allowedDirs: [w.root] });
    const two = await w.undo.before({ turn: 't4', thread: 'code-2', tool: 'run_shell', input: {}, root: w.root, allowedDirs: [w.root] });
    write(w.root, 'a.txt', 'both\n');
    assert.equal((await w.take('t1')).error, 'busy');
    await one!.after();
    await two!.after();
    assert.deepEqual((await w.take('t3')).skipped, [{ name: 'a.txt', why: 'changed' }]);
  });

  it('never deletes a file that only stopped being ignored', async () => {
    const w = world();
    git(w.root, 'init', '-q');
    write(w.root, '.gitignore', '.env\nout/\n');
    write(w.root, '.env', 'SECRET=1\n');
    write(w.root, 'out/keep.txt', 'built long ago\n');
    const past = new Date(Date.now() - 60_000);
    fs.utimesSync(path.join(w.root, '.env'), past, past);
    fs.utimesSync(path.join(w.root, 'out/keep.txt'), past, past);
    await w.shell(() => write(w.root, '.gitignore', 'nothing\n'));
    assert.deepEqual((await w.view()).files.map((file) => file.name), ['.gitignore']);
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, '.env'), 'SECRET=1\n');
    assert.equal(read(w.root, 'out/keep.txt'), 'built long ago\n');
  });

  it('keeps an ignored file a shell command rewrote out of reach, and covers one a file tool names', async () => {
    const w = world();
    git(w.root, 'init', '-q');
    write(w.root, '.gitignore', '*.log\n');
    write(w.root, 'a.log', 'a0\n');
    write(w.root, 'b.log', 'b0\n');
    await w.shell(() => write(w.root, 'a.log', 'a1\n'));
    await w.edit('b.log', () => write(w.root, 'b.log', 'b1\n'));
    assert.deepEqual((await w.view()).files.map((file) => file.name), ['b.log']);
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'a.log'), 'a1\n');
    assert.equal(read(w.root, 'b.log'), 'b0\n');
  });

  it('leaves HEAD, the index, branches and stashes alone and runs nothing of the project', async () => {
    const w = world();
    git(w.root, 'init', '-q');
    write(w.root, 'a.txt', 'a0\n');
    git(w.root, 'add', 'a.txt');
    git(w.root, 'commit', '-qm', 'first');
    write(w.root, 'staged.txt', 's\n');
    git(w.root, 'add', 'staged.txt');
    const ran = path.join(temp('mimi-undo-ran-'), 'ran').replaceAll('\\', '/');
    const program = `sh -c 'echo x >> "${ran}"; cat'`;
    git(w.root, 'config', 'filter.spy.clean', program);
    git(w.root, 'config', 'filter.spy.smudge', program);
    git(w.root, 'config', 'diff.spy.textconv', program);
    git(w.root, 'config', 'core.fsmonitor', `echo x >> "${ran}"`);
    fs.mkdirSync(path.join(w.root, '.git/hooks'), { recursive: true });
    for (const hook of ['post-checkout', 'pre-commit', 'reference-transaction', 'post-index-change']) {
      fs.writeFileSync(path.join(w.root, '.git/hooks', hook), `#!/bin/sh\necho x >> "${ran}"\n`, { mode: 0o755 });
    }
    write(w.root, '.gitattributes', '*.txt filter=spy diff=spy\n');
    const state = () => [read(w.root, '.git/HEAD'), fs.readFileSync(path.join(w.root, '.git/index')).toString('base64'), fs.readdirSync(path.join(w.root, '.git/refs'), { recursive: true }).join()].join('|');
    const before = state();
    await w.shell(() => write(w.root, 'a.txt', 'a1\n'));
    await w.view();
    await w.undo.diff('t1', path.join(w.root, 'a.txt'));
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'a.txt'), 'a0\n');
    assert.equal(state(), before);
    assert.equal(fs.existsSync(ran), false, 'a program of the project ran');
  });

  it('works for file tools with no git, and says why a command is not covered', async () => {
    const w = world({ git: null });
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    await w.shell(() => write(w.root, 'b.txt', 'b1\n'));
    const view = await w.view();
    assert.deepEqual(view.notes, ['not-covered']);
    assert.equal(view.noteDetail, 'no-git');
    assert.deepEqual(summary(view.files), ['modified a.txt +null -null ready']);
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'a.txt'), 'a0\n');
    assert.equal(read(w.root, 'b.txt'), 'b1\n');
  });

  it('covers a folder without git and leaves heavy folders out', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'node_modules/x/i.js', 'x0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'node_modules/x/i.js', 'x1\n');
    });
    assert.deepEqual((await w.view()).files.map((file) => file.name), ['a.txt']);
    assert.equal(exists(w.root, '.git'), false);
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'a.txt'), 'a0\n');
  });

  it('refuses a folder over the limits and never touches a file too big to keep', async () => {
    const w = world({ limits: { minFreeBytes: 0, maxFiles: 2 } });
    for (const name of ['a', 'b', 'c']) write(w.root, name, '0\n');
    await w.shell(() => write(w.root, 'a', '1\n'));
    assert.equal((await w.view()).noteDetail, 'too-many');
    assert.equal((await w.view()).canUndo, false);

    const big = world({ limits: { minFreeBytes: 0, maxFileBytes: 16 } });
    write(big.root, 'big.txt', 'x'.repeat(100));
    write(big.root, 'grows.txt', 'small\n');
    await big.shell(() => {
      write(big.root, 'big.txt', 'y'.repeat(100));
      write(big.root, 'grows.txt', 'z'.repeat(100));
    });
    assert.deepEqual((await big.view()).files.map((file) => file.state), ['blocked', 'blocked']);
    assert.equal((await big.take()).ok, true);
    assert.equal(read(big.root, 'big.txt'), 'y'.repeat(100));
    assert.equal(read(big.root, 'grows.txt'), 'z'.repeat(100));
  });

  it('does nothing when the disk is nearly full', async () => {
    const w = world({ limits: { minFreeBytes: Number.MAX_SAFE_INTEGER } });
    write(w.root, 'a.txt', 'a0\n');
    await w.shell(() => write(w.root, 'a.txt', 'a1\n'));
    assert.equal((await w.view()).noteDetail, 'disk');
  });

  it('changes nothing when one file is locked or read-only', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'b.txt', 'b1\n');
    });
    const locked = path.join(w.root, 'b.txt');
    let release = async () => {
      fs.chmodSync(locked, 0o644);
    };
    if (process.platform === 'win32') {
      // Another program holding the file open and sharing nothing.
      const holder = spawn('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', "$f=[IO.File]::Open($env:MIMI_LOCK,'Open','Read','None'); 'held'; [Console]::In.ReadLine() | Out-Null; $f.Close()"], {
        env: { ...process.env, MIMI_LOCK: locked },
        stdio: ['pipe', 'pipe', 'ignore'],
      });
      await new Promise<void>((resolve) => holder.stdout.once('data', () => resolve()));
      release = () =>
        new Promise<void>((resolve) => {
          holder.once('close', () => resolve());
          holder.stdin.end('\n');
        });
    } else {
      fs.chmodSync(locked, 0o444);
    }
    // A test run as root could write a read-only file: nothing to see then.
    if (process.platform !== 'win32' && process.getuid?.() === 0) return void (await release());
    const result = await w.take();
    await release();
    assert.equal(result.error, 'locked');
    assert.deepEqual(result.locked, ['b.txt']);
    assert.equal(read(w.root, 'a.txt'), 'a1\n');
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'b.txt'), 'b0\n');
  });

  it('puts back what it had done when a write fails half way', async () => {
    const w = world({
      applied: () => {
        throw new Error('the disk said no');
      },
    });
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'b.txt', 'b1\n');
    });
    assert.equal((await w.take()).ok, false);
    assert.equal(read(w.root, 'a.txt'), 'a1\n');
    assert.equal(read(w.root, 'b.txt'), 'b1\n');
    assert.equal((await w.view()).undone, null);
  });

  for (const way of ['finishes', 'goes back'] as const) {
    it(`after a crash half way through, ${way}`, async () => {
      let stopped!: () => void;
      const crashed = new Promise<void>((resolve) => (stopped = resolve));
      const w = world({
        applied: () => {
          stopped();
          return new Promise<void>(() => {});
        },
      });
      write(w.root, 'a.txt', 'a0\n');
      write(w.root, 'b.txt', 'b0\n');
      await w.shell(() => {
        write(w.root, 'a.txt', 'a1\n');
        write(w.root, 'b.txt', 'b1\n');
      });
      void w.take();
      await crashed;
      // Another process, as after a restart.
      const again = new TurnUndo({ dir: w.store, limits: { minFreeBytes: 0 } });
      const view = (await again.view1('t1'))!;
      assert.equal(view.undone!.interrupted, true);
      assert.equal([read(w.root, 'a.txt'), read(w.root, 'b.txt')].filter((text) => text.endsWith('0\n')).length, 1);
      const result = way === 'finishes' ? await again.undo('t1', { allowedDirs: [w.root] }) : await again.redo('t1', { allowedDirs: [w.root] });
      assert.equal(result.ok, true);
      assert.deepEqual(result.skipped, []);
      const digit = way === 'finishes' ? '0' : '1';
      assert.equal(read(w.root, 'a.txt'), `a${digit}\n`);
      assert.equal(read(w.root, 'b.txt'), `b${digit}\n`);
      assert.equal((await again.view1('t1'))!.undone?.interrupted ?? false, false);
    });
  }

  it('leaves a file the person saves while the undo is writing', async () => {
    const w: World = world({
      applied: (count) => {
        if (count === 1) write(w.root, 'b.txt', 'mine\n');
      },
    });
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'b.txt', 'b1\n');
    });
    const result = await w.take();
    assert.equal(read(w.root, 'b.txt'), 'mine\n');
    assert.deepEqual(result.done, ['a.txt']);
    assert.deepEqual(result.skipped, [{ name: 'b.txt', why: 'changed' }]);
    assert.equal((await w.view()).files.find((one) => one.name === 'b.txt')!.state, 'changed');
  });

  it('says so, and keeps the way back, when even putting it back fails', async () => {
    const w: World = world({
      applied: () => {
        // The content the rollback needs is gone.
        const hash = createHash('sha256').update('a1\n').digest('hex');
        fs.rmSync(path.join(w.store, 'blobs', hash.slice(0, 2), hash));
        throw new Error('the disk said no');
      },
    });
    write(w.root, 'a.txt', 'a0\n');
    write(w.root, 'b.txt', 'b0\n');
    await w.shell(() => {
      write(w.root, 'a.txt', 'a1\n');
      write(w.root, 'b.txt', 'b1\n');
    });
    const result = await w.take();
    assert.equal(result.ok, false);
    assert.deepEqual(result.locked, ['a.txt']);
    assert.ok(result.backupDir);
    assert.equal((await w.view()).undone!.interrupted, true);
  });

  it('does not show a list as complete when a command never ended', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    await w.undo.before({ turn: 't1', thread: 'code-1', tool: 'run_shell', input: { command: 'x' }, root: w.root, allowedDirs: [w.root] });
    // The agent dies here; another one reads the record.
    const again = new TurnUndo({ dir: w.store, limits: { minFreeBytes: 0 } });
    assert.deepEqual((await again.view1('t1'))!.notes, ['unfinished']);
  });

  it('keeps no empty record for a command that changed nothing', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.shell(() => {});
    assert.equal(await w.undo.view1('t1'), undefined);
  });

  it('keeps the backups under a total size, and always the newest', async () => {
    const w = world({ retention: { maxBackupBytes: 10 } });
    write(w.root, 'a.txt', 'a0 long enough\n');
    for (const turn of ['t1', 't2']) {
      await w.edit('a.txt', () => write(w.root, 'a.txt', `${turn} long enough\n`), turn);
      assert.equal((await w.take(turn)).ok, true);
    }
    const kept = fs.readdirSync(path.join(w.store, 'backups'));
    assert.equal(kept.length, 1);
    assert.equal(fs.readFileSync(path.join(w.store, 'backups', kept[0]!, 'a.txt'), 'utf8'), 't2 long enough\n');
  });

  it('says the disk is full, not that a file is locked', async () => {
    const w = world({
      applied: () => {
        throw Object.assign(new Error('no space left'), { code: 'ENOSPC' });
      },
    });
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    assert.equal((await w.take()).error, 'disk');
    assert.equal(read(w.root, 'a.txt'), 'a1\n');
  });

  it('notes a repository inside the folder, which it does not cover', async () => {
    const w = world();
    git(w.root, 'init', '-q');
    fs.mkdirSync(path.join(w.root, 'inner'));
    git(path.join(w.root, 'inner'), 'init', '-q');
    write(w.root, 'inner/x.txt', 'x\n');
    await w.shell(() => write(w.root, 'a.txt', 'a\n'));
    assert.deepEqual((await w.view()).notes, ['nested']);
  });

  it('deletes everything it kept when asked, but not under a running command', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    const step = await w.undo.before({ turn: 't2', thread: 'code-1', tool: 'write_file', input: { path: 'a.txt' }, root: w.root, allowedDirs: [w.root] });
    assert.equal(await w.undo.clear(), false);
    await step!.after();
    assert.equal(await w.undo.clear(), true);
    assert.equal(await w.undo.view1('t1'), undefined);
    assert.equal(fs.existsSync(path.join(w.store, 'blobs')), false);
  });

  it('gives up reading the folder once stopped', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    const step = await w.undo.before({ turn: 't1', thread: 'code-1', tool: 'run_shell', input: { command: 'x' }, root: w.root, allowedDirs: [w.root], stopped: () => true });
    await step!.after();
    assert.deepEqual((await w.view()).notes, ['not-covered']);
  });

  it('reads the folders the person told git to trust, and nothing they did not write', async () => {
    const home = temp('mimi-undo-home-');
    const env = { ...process.env, HOME: home, USERPROFILE: home, XDG_CONFIG_HOME: home };
    assert.deepEqual(await trustedFolders(findGit()!, home, env), []);
    write(home, '.gitconfig', '[safe]\n\tdirectory = D:/work/app\n\tdirectory = E:/other\n');
    assert.deepEqual(await trustedFolders(findGit()!, home, env), ['D:/work/app', 'E:/other']);
  });

  it('covers a later command when the first reading ran out of time', async () => {
    const limits = { minFreeBytes: 0, beforeMs: 0 };
    const w = world({ limits });
    write(w.root, 'a.txt', 'a0\n');
    await w.shell(() => write(w.root, 'a.txt', 'a1\n'));
    assert.deepEqual((await w.view()).notes, ['not-covered']);
    assert.equal((await w.view()).noteDetail, 'slow');
    // The same agent, the next turn: a slow reading is not held against the folder.
    (w.undo as unknown as { limits: { beforeMs: number } }).limits.beforeMs = 8_000;
    await w.shell(() => write(w.root, 'a.txt', 'a2\n'), 't2');
    assert.deepEqual(summary((await w.view('t2')).files), ['modified a.txt +1 -1 ready']);
  });

  it('does not write where it may not, whatever a record says', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    const elsewhere = temp('mimi-undo-elsewhere-');
    write(elsewhere, 'x.txt', 'keep\n');
    const file = path.join(w.store, 'turns', 't1.json');
    const record = JSON.parse(fs.readFileSync(file, 'utf8'));
    const [entry] = Object.values(record.files) as Array<Record<string, unknown>>;
    record.files = { one: { ...entry, path: path.join(elsewhere, 'x.txt') }, two: { ...entry, path: path.join(w.root, '.git', 'config') } };
    fs.writeFileSync(file, JSON.stringify(record));
    const result = await w.take('t1', ['one', 'two']);
    assert.deepEqual(result.skipped.map((one) => one.why), ['blocked', 'blocked']);
    assert.equal(read(elsewhere, 'x.txt'), 'keep\n');
    assert.equal(exists(w.root, '.git'), false);
    assert.equal((await w.take('../t1')).error, 'gone');
  });

  it('does not write through a folder that became a link', async () => {
    const w = world();
    write(w.root, 'dir/a.txt', 'a0\n');
    await w.edit('dir/a.txt', () => write(w.root, 'dir/a.txt', 'a1\n'));
    const elsewhere = temp('mimi-undo-link-');
    write(elsewhere, 'a.txt', 'a1\n');
    fs.rmSync(path.join(w.root, 'dir'), { recursive: true });
    fs.symlinkSync(elsewhere, path.join(w.root, 'dir'), process.platform === 'win32' ? 'junction' : 'dir');
    assert.deepEqual((await w.take()).skipped, [{ name: 'dir/a.txt', why: 'blocked' }]);
    assert.equal(read(elsewhere, 'a.txt'), 'a1\n');
  });

  it('does not use a damaged copy', async () => {
    const w = world();
    write(w.root, 'a.txt', 'a0\n');
    await w.edit('a.txt', () => write(w.root, 'a.txt', 'a1\n'));
    for (const name of fs.readdirSync(path.join(w.store, 'blobs'), { recursive: true }) as string[]) {
      const file = path.join(w.store, 'blobs', name);
      if (fs.statSync(file).isFile()) fs.writeFileSync(file, 'broken');
    }
    assert.equal((await w.take()).error, 'damaged');
    assert.equal(read(w.root, 'a.txt'), 'a1\n');
  });

  it('cleans up old turns and contents, and keeps what a turn still needs', async () => {
    const w = world({ retention: { maxTurns: 2 } });
    write(w.root, 'a.txt', '0\n');
    for (const turn of ['t1', 't2', 't3']) await w.edit('a.txt', () => write(w.root, 'a.txt', `${turn}\n`), turn);
    await w.undo.cleanNow(0);
    assert.equal(await w.undo.view1('t1'), undefined);
    assert.equal((await w.take('t3')).ok, true);
    assert.equal(read(w.root, 'a.txt'), 't2\n');
    const small = world({ retention: { maxStoreBytes: 1 } });
    write(small.root, 'a.txt', '0\n');
    for (const turn of ['t1', 't2']) await small.edit('a.txt', () => write(small.root, 'a.txt', `${turn}\n`), turn);
    await small.undo.cleanNow(0);
    assert.equal(await small.undo.view1('t1'), undefined);
    assert.equal((await small.take('t2')).ok, true);
    assert.equal(read(small.root, 'a.txt'), 't1\n');
  });

  it('never deletes a file that was moved in from elsewhere', async () => {
    const w = world();
    const elsewhere = temp('mimi-undo-from-');
    write(elsewhere, 'precious.txt', 'years of work\n');
    await new Promise((resolve) => setTimeout(resolve, 300));
    await w.shell(() => fs.renameSync(path.join(elsewhere, 'precious.txt'), path.join(w.root, 'precious.txt')));
    const view = await w.view();
    assert.deepEqual(view.files.map((file) => [file.name, file.state, file.why]), [['precious.txt', 'blocked', 'existed']]);
    assert.equal((await w.take('t1', [path.join(w.root, 'precious.txt')])).ok, true);
    assert.equal(read(w.root, 'precious.txt'), 'years of work\n');
  });

  it('turns a folder back into the file it replaced, and survives a change of case', async () => {
    const w = world();
    write(w.root, 'thing', 'a file\n');
    write(w.root, 'case.txt', 'low\n');
    await w.shell(() => {
      fs.rmSync(path.join(w.root, 'thing'));
      write(w.root, 'thing/inner.txt', 'inside\n');
      fs.renameSync(path.join(w.root, 'case.txt'), path.join(w.root, 'CASE.txt'));
      write(w.root, 'CASE.txt', 'high\n');
    });
    assert.equal((await w.take()).ok, true);
    assert.equal(read(w.root, 'thing'), 'a file\n');
    const cased = fs.readdirSync(w.root).filter((name) => name.toLowerCase() === 'case.txt');
    assert.equal(cased.length, 1);
    assert.equal(read(w.root, cased[0]!), 'low\n');
  });

  it('is kept by the PC agent for a coding session only, and answers only its own process', async () => {
    const allowed = temp('mimi-undo-pc-');
    const hub = new PcHub();
    const server = new WebSocketServer({ port: 0, host: '127.0.0.1' });
    let ready!: () => void;
    const connected = new Promise<void>((resolve) => (ready = resolve));
    server.on('connection', (socket) => {
      socket.on('message', (data) => {
        const message = JSON.parse(String(data));
        if (message.type === 'hello') {
          hub.attach(socket, message);
          ready();
        } else if (message.type === 'tool-result') hub.handleResult(message);
      });
    });
    await new Promise<void>((resolve) => server.on('listening', () => resolve()));
    const changed: string[] = [];
    const agent = new PcAgent({
      url: `ws://127.0.0.1:${(server.address() as { port: number }).port}`,
      token: 't',
      allowedDirs: [allowed],
      reconnect: false,
      consent: new LocalConsent({ prompt: { ask: async (request) => !request.summary.includes('no.txt') } }),
      undoDir: path.join(temp('mimi-undo-app-'), 'undo'),
      onTurnChanged: (turn) => changed.push(turn),
    });
    agent.start();
    try {
      await connected;
      const context = (who: string, traceId: string): ToolContext => ({ traceId, thread: who, agent: who, allowedDirs: ['/not/used'] });
      write(allowed, 'a.txt', 'a0\n');
      await hub.execute(writeFileTool.name, { path: 'a.txt', content: 'chat\n' }, context('mimi', 'chat1'));
      await hub.execute(writeFileTool.name, { path: 'a.txt', content: 'code\n' }, context('code-7', 'turn1'));
      await assert.rejects(hub.execute(writeFileTool.name, { path: 'no.txt', content: 'x' }, context('code-7', 'turn2')));
      assert.deepEqual(changed, ['turn1']);
      const listed = await agent.turnRequest({ id: 'r1', action: 'list', turns: ['turn1', 'chat1', 'turn2'] });
      assert.deepEqual((listed.turns as Array<{ turn: string }>).map((one) => one.turn), ['turn1']);
      // No tool of this agent reaches the undo.
      assert.ok(!agent.offered().some((name) => name.includes('turn') || name === 'undo'));
      const undone = await agent.turnRequest({ id: 'r2', action: 'undo', turn: 'turn1' });
      assert.equal(undone.ok, true);
      assert.equal(read(allowed, 'a.txt'), 'chat\n');
    } finally {
      agent.stop();
      server.close();
    }
  });

  it('keeps nothing where the agents could reach it', () => {
    const allowed = temp('mimi-undo-allowed-');
    assert.equal(TurnUndo.usable(path.join(allowed, 'undo'), [allowed]), false);
    assert.equal(TurnUndo.usable(allowed, [path.join(allowed, 'work')]), false);
    assert.equal(TurnUndo.usable(temp('mimi-undo-apart-'), [allowed]), true);
  });
});

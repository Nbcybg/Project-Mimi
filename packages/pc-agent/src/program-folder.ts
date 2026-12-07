import fs from 'node:fs';
import path from 'node:path';

/** The folders of Mimi's own program on this computer: this package, and the repository when run from the sources. */
function programFolders(start: string = import.meta.dirname): string[] {
  const own = path.resolve(start, '..');
  const found = [own];
  for (let dir = own; path.dirname(dir) !== dir; dir = path.dirname(dir)) {
    try {
      const manifest = JSON.parse(fs.readFileSync(path.join(dir, 'package.json'), 'utf8')) as { name?: unknown };
      if (manifest.name === 'mimi') found.push(dir);
    } catch {
      // no manifest here
    }
  }
  return found;
}

const fold = (value: string): string => {
  let real = path.resolve(value);
  try {
    real = fs.realpathSync.native(real);
  } catch {
    // not there: compared as written
  }
  return process.platform === 'win32' ? real.toLowerCase() : real;
};

const within = (child: string, parent: string): boolean => {
  const relative = path.relative(parent, child);
  return relative === '' || (!relative.startsWith('..') && !path.isAbsolute(relative));
};

/** The part of Mimi's program that `folder` is inside, or holds; undefined when they are apart. */
export function programOverlap(folder: string, programs: string[] = programFolders()): string | undefined {
  const wanted = fold(folder);
  return programs.find((program) => within(wanted, fold(program)) || within(fold(program), wanted));
}

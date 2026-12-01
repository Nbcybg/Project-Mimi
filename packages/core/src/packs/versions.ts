/**
 * Compares pack versions the way semantic versioning orders them: numbers part by part
 * (`1.10.0` is after `1.9.0`), and a pre-release (`2.0.0-beta`) before its release.
 * Build metadata (`+abc`) does not count. Returns a negative, zero or positive number.
 */
export function compareVersions(a: string, b: string): number {
  const parse = (value: string) => {
    const [core = '', ...pre] = value.trim().replace(/^v/i, '').split('+')[0]!.split('-');
    return { core: core.split('.'), pre: pre.join('-') };
  };
  const left = parse(a);
  const right = parse(b);
  const order = (x: string, y: string): number => {
    const numbers = /^\d+$/;
    if (numbers.test(x) && numbers.test(y)) return Math.sign(Number(x) - Number(y));
    return x < y ? -1 : x > y ? 1 : 0;
  };
  for (let index = 0; index < Math.max(left.core.length, right.core.length); index += 1) {
    const part = order(left.core[index] ?? '0', right.core[index] ?? '0');
    if (part !== 0) return part;
  }
  if (left.pre === right.pre) return 0;
  if (!left.pre) return 1;
  if (!right.pre) return -1;
  const x = left.pre.split('.');
  const y = right.pre.split('.');
  for (let index = 0; index < Math.max(x.length, y.length); index += 1) {
    if (x[index] === undefined) return -1;
    if (y[index] === undefined) return 1;
    const part = order(x[index]!, y[index]!);
    if (part !== 0) return part;
  }
  return 0;
}

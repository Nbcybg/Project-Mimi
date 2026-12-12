import zlib from 'node:zlib';

/** Nothing a skill or a report bundles needs more than this once unzipped; a zip bomb stops here. */
const MAX_INFLATED_BYTES = 64 * 1024 * 1024;

/** The files inside a zip archive (stored or deflated entries), in central-directory order. */
export function unzip(data: Buffer): Map<string, Buffer> {
  // The end-of-central-directory record sits in the last 64 KB.
  let end = -1;
  for (let at = data.length - 22; at >= Math.max(0, data.length - 65_558); at--) {
    if (data.readUInt32LE(at) === 0x06054b50) {
      end = at;
      break;
    }
  }
  if (end < 0) throw new Error('not a zip file (no central directory)');
  const count = data.readUInt16LE(end + 10);
  let at = data.readUInt32LE(end + 16);
  const files = new Map<string, Buffer>();
  let inflatedBytes = 0;
  for (let index = 0; index < count; index++) {
    if (data.readUInt32LE(at) !== 0x02014b50) throw new Error('broken zip central directory');
    const method = data.readUInt16LE(at + 10);
    const compressed = data.readUInt32LE(at + 20);
    const nameLength = data.readUInt16LE(at + 28);
    const extraLength = data.readUInt16LE(at + 30);
    const commentLength = data.readUInt16LE(at + 32);
    const local = data.readUInt32LE(at + 42);
    const name = data.toString('utf8', at + 46, at + 46 + nameLength);
    at += 46 + nameLength + extraLength + commentLength;
    if (name.endsWith('/')) continue;
    const localName = data.readUInt16LE(local + 26);
    const localExtra = data.readUInt16LE(local + 28);
    const start = local + 30 + localName + localExtra;
    const body = data.subarray(start, start + compressed);
    inflatedBytes += body.length;
    if (inflatedBytes > MAX_INFLATED_BYTES) throw new Error(`zip is larger than ${MAX_INFLATED_BYTES / 1024 / 1024} MB unzipped`);
    if (method === 0) files.set(name, Buffer.from(body));
    else if (method === 8) {
      // maxOutputLength stops a small zip that inflates without bound.
      const inflated = zlib.inflateRawSync(body, { maxOutputLength: MAX_INFLATED_BYTES });
      inflatedBytes += inflated.length - body.length;
      if (inflatedBytes > MAX_INFLATED_BYTES) throw new Error(`zip is larger than ${MAX_INFLATED_BYTES / 1024 / 1024} MB unzipped`);
      files.set(name, inflated);
    } else throw new Error(`zip entry ${name} uses an unsupported compression (${method})`);
  }
  return files;
}

/**
 * A minimal ZIP writer (stored entries only): the same shape the .docx export has always
 * written and Word opens fine. Every unzipper (Windows Explorer, macOS, Python, `unzip`) reads it.
 */
export function buildZip(files: Map<string, Buffer> | Array<[string, Buffer]>): Buffer {
  const chunks: Buffer[] = [];
  const central: Buffer[] = [];
  let offset = 0;
  for (const [name, data] of files instanceof Map ? files : [...files]) {
    const nameBuf = Buffer.from(name, 'utf8');
    const crc = zlib.crc32(data) >>> 0;
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0);
    local.writeUInt16LE(20, 4);
    local.writeUInt32LE(crc, 14);
    local.writeUInt32LE(data.length, 18);
    local.writeUInt32LE(data.length, 22);
    local.writeUInt16LE(nameBuf.length, 26);
    chunks.push(local, nameBuf, data);
    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50, 0);
    entry.writeUInt16LE(20, 4);
    entry.writeUInt16LE(20, 6);
    entry.writeUInt32LE(crc, 16);
    entry.writeUInt32LE(data.length, 20);
    entry.writeUInt32LE(data.length, 24);
    entry.writeUInt16LE(nameBuf.length, 28);
    entry.writeUInt32LE(offset, 42);
    central.push(entry, nameBuf);
    offset += local.length + nameBuf.length + data.length;
  }
  const centralSize = central.reduce((sum, part) => sum + part.length, 0);
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0);
  end.writeUInt16LE(central.length / 2, 8);
  end.writeUInt16LE(central.length / 2, 10);
  end.writeUInt32LE(centralSize, 12);
  end.writeUInt32LE(offset, 16);
  return Buffer.concat([...chunks, ...central, end]);
}

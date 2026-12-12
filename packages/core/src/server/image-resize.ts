import { createHash } from 'node:crypto';
import zlib from 'node:zlib';

/**
 * `?w=` for pictures on a slow link. The core has no image codec dependency, so PNG
 * (the format of agent pictures, sprites and screenshots) is decoded, box-downsampled
 * and re-encoded here; any other format is answered with the original bytes, which is
 * always a valid answer. Clients must use the size they actually received.
 */

export interface ImageVariant {
  data: Buffer;
  mime: string;
  resized: boolean;
}

/** A width from a query string, or undefined when it is absent or outside 16..4096. */
export function parseImageWidth(value: string | null): number | undefined {
  if (value === null || value.trim() === '') return undefined;
  const width = Number(value);
  if (!Number.isFinite(width)) return undefined;
  const rounded = Math.round(width);
  return rounded >= 16 && rounded <= 4096 ? rounded : undefined;
}

const PNG_SIGNATURE = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
const CACHE_LIMIT = 32 * 1024 * 1024;
/**
 * Ceilings on the source picture itself, checked before any decode work: a tiny
 * compressed file can claim enormous dimensions (an 8000x8000 PNG of one colour
 * is ~62 KB) and decoding it synchronously would allocate hundreds of MB and
 * stall the event loop for every client. Over a ceiling the original bytes are
 * answered unresized, which is always a valid picture. The byte ceiling matches
 * the largest attachment an image can arrive as.
 */
const MAX_SOURCE_PIXELS = 40_000_000;
const MAX_SOURCE_BYTES = 25 * 1024 * 1024;
const cache = new Map<string, ImageVariant>();
let cachedBytes = 0;

/** The picture at `width` (PNG only), cached by content so a gallery keeps costing little. */
export function imageVariant(data: Buffer, mime: string, width: number): ImageVariant {
  if (!mime.startsWith('image/') || mime !== 'image/png' || data.length <= 8) return { data, mime, resized: false };
  if (data.length > MAX_SOURCE_BYTES) return { data, mime, resized: false };
  const key = `${createHash('sha1').update(data).digest('hex')}:${width}`;
  const hit = cache.get(key);
  if (hit) {
    // Most recently used goes last.
    cache.delete(key);
    cache.set(key, hit);
    return hit;
  }
  const small = downscalePng(data, width);
  const made: ImageVariant = small ? { data: small, mime: 'image/png', resized: true } : { data, mime, resized: false };
  if (!made.resized) return made;
  cache.set(key, made);
  cachedBytes += made.data.length;
  while (cachedBytes > CACHE_LIMIT) {
    const oldest = cache.entries().next().value as [string, ImageVariant] | undefined;
    if (!oldest) break;
    cache.delete(oldest[0]);
    cachedBytes -= oldest[1].data.length;
  }
  return made;
}

function pngChunk(type: string, data: Buffer): Buffer {
  const body = Buffer.concat([Buffer.from(type, 'ascii'), data]);
  const chunk = Buffer.alloc(body.length + 8);
  chunk.writeUInt32BE(data.length, 0);
  body.copy(chunk, 4);
  chunk.writeUInt32BE(zlib.crc32(body) >>> 0, body.length + 4);
  return chunk;
}

function encodePng(width: number, height: number, rgba: Buffer): Buffer {
  const stride = width * 4;
  const raw = Buffer.alloc((stride + 1) * height);
  for (let y = 0; y < height; y++) {
    raw[y * (stride + 1)] = 0; // filter: none
    rgba.copy(raw, y * (stride + 1) + 1, y * stride, (y + 1) * stride);
  }
  const header = Buffer.alloc(13);
  header.writeUInt32BE(width, 0);
  header.writeUInt32BE(height, 4);
  header.set([8, 6, 0, 0, 0], 8); // 8-bit RGBA
  return Buffer.concat([PNG_SIGNATURE, pngChunk('IHDR', header), pngChunk('IDAT', zlib.deflateSync(raw, { level: 6 })), pngChunk('IEND', Buffer.alloc(0))]);
}

/** Decodes an 8-bit, non-interlaced PNG of any colour type into RGBA; null when it cannot. */
export function decodePng(data: Buffer): { width: number; height: number; rgba: Buffer } | null {
  if (data.length < 8 || data.length > MAX_SOURCE_BYTES || !data.subarray(0, 8).equals(PNG_SIGNATURE)) return null;
  let at = 8;
  let width = 0;
  let height = 0;
  let depth = 0;
  let color = -1;
  let interlace = 0;
  const idat: Buffer[] = [];
  let palette: Buffer | null = null;
  let transparency: Buffer | null = null;
  while (at + 12 <= data.length) {
    const length = data.readUInt32BE(at);
    if (at + 12 + length > data.length) return null;
    const type = data.toString('latin1', at + 4, at + 8);
    const body = data.subarray(at + 8, at + 8 + length);
    at += 12 + length;
    if (type === 'IHDR' && body.length >= 13) {
      width = body.readUInt32BE(0);
      height = body.readUInt32BE(4);
      depth = body[8]!;
      color = body[9]!;
      interlace = body[12]!;
    } else if (type === 'IDAT') idat.push(body);
    else if (type === 'PLTE') palette = body;
    else if (type === 'tRNS') transparency = body;
    else if (type === 'IEND') break;
  }
  if (!width || !height || depth !== 8 || interlace !== 0) return null;
  // The claimed size alone: an image over the pixel ceiling is a bomb until
  // proven otherwise, and nothing has been allocated for its pixels yet.
  // (Division form: width*height of two 32-bit dimensions can exceed 2^53.)
  if (width > MAX_SOURCE_PIXELS / height) return null;
  const channels = color === 0 ? 1 : color === 2 ? 3 : color === 3 ? 1 : color === 4 ? 2 : color === 6 ? 4 : 0;
  if (!channels || (color === 3 && !palette)) return null;
  const stride = width * channels;
  let raw: Buffer;
  try {
    // Never inflate past what these dimensions need: a small IDAT that expands
    // far beyond the declared rows is refused, not materialised.
    raw = zlib.inflateSync(Buffer.concat(idat), { maxOutputLength: (stride + 1) * height });
  } catch {
    return null;
  }
  if (raw.length < (stride + 1) * height) return null;
  const rgba = Buffer.alloc(width * height * 4);
  const line = Buffer.alloc(stride);
  const prior = Buffer.alloc(stride);
  for (let y = 0; y < height; y++) {
    const base = y * (stride + 1);
    const filter = raw[base]!;
    for (let x = 0; x < stride; x++) {
      const a = x >= channels ? line[x - channels]! : 0;
      const b = prior[x]!;
      const c = x >= channels ? prior[x - channels]! : 0;
      let value = raw[base + 1 + x]!;
      if (filter === 1) value = (value + a) & 255;
      else if (filter === 2) value = (value + b) & 255;
      else if (filter === 3) value = (value + ((a + b) >> 1)) & 255;
      else if (filter === 4) {
        const p = a + b - c;
        const pa = Math.abs(p - a);
        const pb = Math.abs(p - b);
        const pc = Math.abs(p - c);
        value = (value + (pa <= pb && pa <= pc ? a : pb <= pc ? b : c)) & 255;
      } else if (filter !== 0) return null;
      line[x] = value;
    }
    for (let x = 0; x < width; x++) {
      const out = (y * width + x) * 4;
      if (color === 0) {
        const grey = line[x]!;
        rgba[out] = grey;
        rgba[out + 1] = grey;
        rgba[out + 2] = grey;
        rgba[out + 3] = 255;
      } else if (color === 2) {
        rgba[out] = line[x * 3]!;
        rgba[out + 1] = line[x * 3 + 1]!;
        rgba[out + 2] = line[x * 3 + 2]!;
        rgba[out + 3] = 255;
      } else if (color === 3) {
        const index = line[x]!;
        rgba[out] = palette![index * 3] ?? 0;
        rgba[out + 1] = palette![index * 3 + 1] ?? 0;
        rgba[out + 2] = palette![index * 3 + 2] ?? 0;
        rgba[out + 3] = transparency && index < transparency.length ? transparency[index]! : 255;
      } else if (color === 4) {
        const grey = line[x * 2]!;
        rgba[out] = grey;
        rgba[out + 1] = grey;
        rgba[out + 2] = grey;
        rgba[out + 3] = line[x * 2 + 1]!;
      } else {
        rgba[out] = line[x * 4]!;
        rgba[out + 1] = line[x * 4 + 1]!;
        rgba[out + 2] = line[x * 4 + 2]!;
        rgba[out + 3] = line[x * 4 + 3]!;
      }
    }
    line.copy(prior);
  }
  return { width, height, rgba };
}

function downscalePng(data: Buffer, targetWidth: number): Buffer | null {
  const decoded = decodePng(data);
  if (!decoded || decoded.width <= targetWidth) return null;
  const targetHeight = Math.max(1, Math.round((decoded.height * targetWidth) / decoded.width));
  const out = Buffer.alloc(targetWidth * targetHeight * 4);
  const scaleX = decoded.width / targetWidth;
  const scaleY = decoded.height / targetHeight;
  for (let y = 0; y < targetHeight; y++) {
    const fromY = Math.floor(y * scaleY);
    const toY = Math.max(fromY + 1, Math.floor((y + 1) * scaleY));
    for (let x = 0; x < targetWidth; x++) {
      const fromX = Math.floor(x * scaleX);
      const toX = Math.max(fromX + 1, Math.floor((x + 1) * scaleX));
      let red = 0;
      let green = 0;
      let blue = 0;
      let alpha = 0;
      let count = 0;
      for (let sy = fromY; sy < toY && sy < decoded.height; sy++) {
        for (let sx = fromX; sx < toX && sx < decoded.width; sx++) {
          const source = (sy * decoded.width + sx) * 4;
          red += decoded.rgba[source]!;
          green += decoded.rgba[source + 1]!;
          blue += decoded.rgba[source + 2]!;
          alpha += decoded.rgba[source + 3]!;
          count++;
        }
      }
      const target = (y * targetWidth + x) * 4;
      out[target] = Math.round(red / count);
      out[target + 1] = Math.round(green / count);
      out[target + 2] = Math.round(blue / count);
      out[target + 3] = Math.round(alpha / count);
    }
  }
  return encodePng(targetWidth, targetHeight, out);
}

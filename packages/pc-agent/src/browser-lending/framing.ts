/** Chrome/Firefox native messaging: a 32-bit little-endian length followed by UTF-8 JSON. */
const MAX_FRAME_BYTES = 4 * 1024 * 1024;

export function encodeFrame(message: unknown): Buffer {
  const body = Buffer.from(JSON.stringify(message), 'utf8');
  if (body.length > MAX_FRAME_BYTES) throw new Error(`Native messaging frame too large (${body.length} bytes).`);
  const header = Buffer.alloc(4);
  header.writeUInt32LE(body.length, 0);
  return Buffer.concat([header, body]);
}

/** Reassembles frames from arbitrary stdio chunks. */
export class FrameReader {
  private buffer = Buffer.alloc(0);

  push(chunk: Buffer): unknown[] {
    this.buffer = this.buffer.length === 0 ? Buffer.from(chunk) : Buffer.concat([this.buffer, chunk]);
    const messages: unknown[] = [];
    while (this.buffer.length >= 4) {
      const size = this.buffer.readUInt32LE(0);
      if (size > MAX_FRAME_BYTES) throw new Error(`Native messaging frame too large (${size} bytes).`);
      if (this.buffer.length < 4 + size) break;
      const body = this.buffer.subarray(4, 4 + size).toString('utf8');
      this.buffer = this.buffer.subarray(4 + size);
      messages.push(JSON.parse(body));
    }
    return messages;
  }
}

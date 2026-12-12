// Packs TrueType fonts into one TrueType collection (.ttc). WinUI 3 loads only the file a FontFamily names, so
// with one file per weight the others are never used and bold is faked from the regular one. In a collection it
// finds every weight. Each table is copied byte for byte; only the offsets that point at them are new.
//
//   node scripts/font-collection.mjs <out.ttc> <in.ttf> <in.ttf> ...
//
// The Kanit fonts came from https://github.com/google/fonts/tree/main/ofl/kanit (SIL Open Font License 1.1,
// no Reserved Font Name; licenses/Kanit-OFL.txt).
import fs from 'node:fs';

const [out, ...inputs] = process.argv.slice(2);
if (!out || inputs.length < 2) {
  console.error('usage: node scripts/font-collection.mjs <out.ttc> <in.ttf> <in.ttf> ...');
  process.exit(1);
}

const pad = (length) => (4 - (length % 4)) % 4;

const fonts = inputs.map((file) => {
  const data = fs.readFileSync(file);
  if (data.readUInt32BE(0) !== 0x00010000) throw new Error(`${file} is not a TrueType font`);
  const tables = Array.from({ length: data.readUInt16BE(4) }, (_, index) => {
    const at = 12 + index * 16;
    const offset = data.readUInt32BE(at + 8);
    const length = data.readUInt32BE(at + 12);
    return { record: data.subarray(at, at + 8), body: data.subarray(offset, offset + length) };
  });
  return { head: data.subarray(0, 12), tables };
});

const header = Buffer.alloc(12 + fonts.length * 4);
header.write('ttcf', 0, 'latin1');
header.writeUInt32BE(0x00010000, 4);
header.writeUInt32BE(fonts.length, 8);

// First every font's table directory, then all the tables.
let at = header.length;
for (const [index, font] of fonts.entries()) {
  header.writeUInt32BE(at, 12 + index * 4);
  at += 12 + font.tables.length * 16;
}
const directories = [];
const bodies = [];
for (const font of fonts) {
  const directory = Buffer.alloc(12 + font.tables.length * 16);
  font.head.copy(directory);
  for (const [index, table] of font.tables.entries()) {
    const entry = 12 + index * 16;
    table.record.copy(directory, entry);
    directory.writeUInt32BE(at, entry + 8);
    directory.writeUInt32BE(table.body.length, entry + 12);
    bodies.push(table.body, Buffer.alloc(pad(table.body.length)));
    at += table.body.length + pad(table.body.length);
  }
  directories.push(directory);
}

fs.writeFileSync(out, Buffer.concat([header, ...directories, ...bodies]));
console.log(`${out}: ${fonts.length} fonts, ${fs.statSync(out).size} bytes`);

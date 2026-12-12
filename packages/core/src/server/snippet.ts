const RADIUS = 70;
/** ไกลสุดที่ยอมเลื่อนขอบออกไปเพื่อจบที่ขอบคำไทย (ไม่ให้ snippet สั้นลงมาก) */
const WORD_SLACK = 16;
const THAI = /[\u0E00-\u0E7F]/u;
/** Thai marks that attach to the letter before them (a snippet must never start with one). */
const THAI_MARK = /[\u0E31\u0E34-\u0E3A\u0E47-\u0E4E]/u;

const GRAPHEMES = new Intl.Segmenter(undefined, { granularity: 'grapheme' });
const THAI_WORDS = new Intl.Segmenter('th', { granularity: 'word' });

/**
 * เลื่อนขอบให้อยู่บนเส้นแบ่ง grapheme (ไม่ตัดอีโมจิ/สระเหนือ-ล่างกลางตัว) และถ้าเป็นข้อความไทย
 * ให้จบที่ขอบคำเมื่ออยู่ไกล้พอ — ไทยไม่มีช่องว่าง การตัดตามตัวอักษรจึงทำให้ snippet ขึ้นต้นด้วย "ั"
 * หรือตัดกลางคำได้ (แผน 2026-12-05 ข้อ 4.4)
 */
function snap(text: string, at: number, backwards: boolean): number {
  if (at <= 0) return 0;
  if (at >= text.length) return text.length;
  const from = Math.max(0, at - 24);
  const to = Math.min(text.length, at + 24);
  const window = text.slice(from, to);
  /** The nearest boundary of one segmenter, or -1. */
  const pick = (segmenter: Intl.Segmenter): number => {
    let best = -1;
    for (const part of segmenter.segment(window)) {
      const index = from + part.index;
      if (backwards) {
        if (index <= at) best = index;
      } else {
        const end = index + part.segment.length;
        if (end >= at && (best < 0 || end < best)) best = end;
      }
    }
    return best;
  };
  const word = THAI.test(window) ? pick(THAI_WORDS) : -1;
  if (word >= 0 && Math.abs(word - at) <= WORD_SLACK) return word;
  const grapheme = pick(GRAPHEMES);
  return grapheme >= 0 ? grapheme : at;
}

/** A short around-the-match excerpt, cut at a Thai word or grapheme boundary where it can be. */
export function snippet(text: string, term: string): string {
  const flat = text.replace(/\s+/g, ' ');
  const at = Math.max(flat.toLowerCase().indexOf(term.toLowerCase()), 0);
  const start = snap(flat, Math.max(at - RADIUS, 0), true);
  const end = snap(flat, Math.min(at + term.length + RADIUS, flat.length), false);
  return `${start > 0 ? '…' : ''}${flat.slice(start, end)}${end < flat.length ? '…' : ''}`;
}

/** For tests: does this text begin with a Thai mark that has lost its letter? */
export function startsWithLoneThaiMark(text: string): boolean {
  return THAI_MARK.test(text[0] ?? '');
}

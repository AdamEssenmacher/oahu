// The runtime encodes and decodes UTF-8 itself. The platform's TextDecoder is not in every JavaScript host, and a
// reader must reject ill-formed bytes for the cause the wire format names, never repair them.

/**
 * The number of UTF-8 bytes of a string, with each lone surrogate counted as the three bytes of U+FFFD, which is what
 * {@link encodeUtf8} writes for it.
 */
export function utf8Length(value: string): number {
  let length = 0;
  const units = value.length;
  for (let index = 0; index < units; index++) {
    const unit = value.charCodeAt(index);
    if (unit < 0x80) {
      length += 1;
    } else if (unit < 0x800) {
      length += 2;
    } else if (unit >= 0xd800 && unit < 0xdc00 && index + 1 < units && isLowSurrogate(value.charCodeAt(index + 1))) {
      length += 4;
      index++;
    } else {
      // The rest of the Basic Multilingual Plane, and a lone surrogate, written as U+FFFD.
      length += 3;
    }
  }
  return length;
}

/** Writes the string's UTF-8 at `offset` and returns the offset after it. The caller has made room. */
export function encodeUtf8(value: string, bytes: Uint8Array, offset: number): number {
  const units = value.length;
  for (let index = 0; index < units; index++) {
    const unit = value.charCodeAt(index);
    if (unit < 0x80) {
      bytes[offset++] = unit;
    } else if (unit < 0x800) {
      bytes[offset++] = 0xc0 | (unit >> 6);
      bytes[offset++] = 0x80 | (unit & 0x3f);
    } else if (unit < 0xd800 || unit >= 0xe000) {
      bytes[offset++] = 0xe0 | (unit >> 12);
      bytes[offset++] = 0x80 | ((unit >> 6) & 0x3f);
      bytes[offset++] = 0x80 | (unit & 0x3f);
    } else if (unit < 0xdc00 && index + 1 < units && isLowSurrogate(value.charCodeAt(index + 1))) {
      const scalar = 0x10000 + ((unit - 0xd800) << 10) + (value.charCodeAt(++index) - 0xdc00);
      bytes[offset++] = 0xf0 | (scalar >> 18);
      bytes[offset++] = 0x80 | ((scalar >> 12) & 0x3f);
      bytes[offset++] = 0x80 | ((scalar >> 6) & 0x3f);
      bytes[offset++] = 0x80 | (scalar & 0x3f);
    } else {
      // A lone surrogate is written as U+FFFD.
      bytes[offset++] = 0xef;
      bytes[offset++] = 0xbf;
      bytes[offset++] = 0xbd;
    }
  }
  return offset;
}

// String.fromCharCode takes its code units as arguments, and an engine limits how many a call may have.
const CHUNK = 4096;

/**
 * Decodes bytes[start, end) and returns the string, or null for bytes that are not well-formed UTF-8 by table 3-7 of
 * the Unicode Standard: a stray or missing continuation byte, an overlong form, an encoded surrogate, a value above
 * U+10FFFF, or a sequence that `end` cuts short. It never reads a byte at or after `end`. U+0000 and a leading U+FEFF
 * are ordinary characters.
 */
export function decodeUtf8(bytes: Uint8Array, start: number, end: number): string | null {
  let result = "";
  const units: number[] = [];
  let index = start;
  while (index < end) {
    if (units.length >= CHUNK) {
      result += String.fromCharCode(...units);
      units.length = 0;
    }
    const first = bytes[index]!;
    if (first < 0x80) {
      units.push(first);
      index++;
    } else if (first < 0xc2) {
      // 0x80 to 0xbf continue a sequence, and 0xc0 and 0xc1 could only start an overlong form.
      return null;
    } else if (first < 0xe0) {
      if (index + 1 >= end) return null;
      const second = bytes[index + 1]!;
      if ((second & 0xc0) !== 0x80) return null;
      units.push(((first & 0x1f) << 6) | (second & 0x3f));
      index += 2;
    } else if (first < 0xf0) {
      if (index + 2 >= end) return null;
      const second = bytes[index + 1]!;
      const third = bytes[index + 2]!;
      // After 0xe0, a second byte below 0xa0 is an overlong form. After 0xed, one above 0x9f is a surrogate.
      const low = first === 0xe0 ? 0xa0 : 0x80;
      const high = first === 0xed ? 0x9f : 0xbf;
      if (second < low || second > high || (third & 0xc0) !== 0x80) return null;
      units.push(((first & 0x0f) << 12) | ((second & 0x3f) << 6) | (third & 0x3f));
      index += 3;
    } else if (first < 0xf5) {
      if (index + 3 >= end) return null;
      const second = bytes[index + 1]!;
      const third = bytes[index + 2]!;
      const fourth = bytes[index + 3]!;
      // After 0xf0, a second byte below 0x90 is an overlong form. After 0xf4, one above 0x8f passes U+10FFFF.
      const low = first === 0xf0 ? 0x90 : 0x80;
      const high = first === 0xf4 ? 0x8f : 0xbf;
      if (second < low || second > high || (third & 0xc0) !== 0x80 || (fourth & 0xc0) !== 0x80) return null;
      const scalar = ((first & 0x07) << 18) | ((second & 0x3f) << 12) | ((third & 0x3f) << 6) | (fourth & 0x3f);
      // The surrogate pair of a scalar value from U+10000: 0xd7c0 is 0xd800 less the 0x10000 shifted down by ten.
      units.push(0xd7c0 + (scalar >> 10), 0xdc00 + (scalar & 0x3ff));
      index += 4;
    } else {
      return null;
    }
  }
  return units.length === 0 ? result : result + String.fromCharCode(...units);
}

function isLowSurrogate(unit: number): boolean {
  return unit >= 0xdc00 && unit < 0xe000;
}

/**
 * Whether a string can be a keyed-list row's key: it holds no lone surrogate and no U+0000. Replacing either, as a
 * writer or another runtime's reader does, could make two keys one.
 */
export function isValidRowKey(key: string): boolean {
  const units = key.length;
  for (let index = 0; index < units; index++) {
    const unit = key.charCodeAt(index);
    if (unit === 0 || isLowSurrogate(unit)) return false;
    if (unit >= 0xd800 && unit < 0xdc00) {
      if (index + 1 === units || !isLowSurrogate(key.charCodeAt(index + 1))) return false;
      index++;
    }
  }
  return true;
}

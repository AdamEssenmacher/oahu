import assert from "node:assert/strict";
import { test } from "node:test";
import { isValidRowKey, OahuFormatError, OahuReader, OahuWriter } from "../src/index.js";
import { decodeUtf8, encodeUtf8, utf8Length } from "../src/utf8.js";
import { toHex } from "./support/files.js";

// The runtime has its own UTF-8, so it needs nothing of a browser or of Node. Node's is the reference here.
const strict = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });

function encode(value: string): Uint8Array {
  const bytes = new Uint8Array(utf8Length(value));
  assert.equal(encodeUtf8(value, bytes, 0), bytes.length);
  return bytes;
}

function reference(bytes: Uint8Array): string | null {
  try {
    return strict.decode(bytes);
  } catch {
    return null;
  }
}

// A small generator with a fixed seed, so a failure repeats.
function random(seed: number): () => number {
  let state = seed;
  return () => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return state / 0x100000000;
  };
}

test("every scalar value at the edges of each length encodes as Node encodes it and decodes back", () => {
  const edges = [0, 1, 0x7f, 0x80, 0x7ff, 0x800, 0xd7ff, 0xe000, 0xfeff, 0xfffd, 0xffff, 0x10000, 0x10ffff];
  for (const scalar of edges) {
    const value = `a${String.fromCodePoint(scalar)}z`;
    const bytes = encode(value);
    assert.equal(toHex(bytes), Buffer.from(value, "utf8").toString("hex"), `U+${scalar.toString(16)}`);
    assert.equal(decodeUtf8(bytes, 0, bytes.length), value);
  }
});

test("a lone surrogate is written as U+FFFD, and a pair as its scalar value", () => {
  assert.equal(toHex(encode("\ud800")), "efbfbd");
  assert.equal(toHex(encode("\udc00")), "efbfbd");
  assert.equal(toHex(encode("a\ud800b")), "61efbfbd62");
  assert.equal(toHex(encode("\udc00\ud800")), "efbfbdefbfbd");
  assert.equal(toHex(encode("\ud83d\ude00")), "f09f9880");
  assert.equal(toHex(encode("\ud83d\ud83d\ude00")), "efbfbdf09f9880");
});

test("random strings of UTF-16 code units encode as Node encodes them", () => {
  const next = random(1);
  for (let round = 0; round < 2_000; round++) {
    const units: number[] = [];
    const length = Math.floor(next() * 12);
    for (let index = 0; index < length; index++) {
      const pick = next();
      // Surrogates and the edges of each length are far more common than in a uniform choice.
      units.push(
        pick < 0.3
          ? 0xd800 + Math.floor(next() * 0x800)
          : pick < 0.6
            ? Math.floor(next() * 0x900)
            : Math.floor(next() * 0x10000),
      );
    }
    const value = String.fromCharCode(...units);
    assert.equal(toHex(encode(value)), Buffer.from(value, "utf8").toString("hex"), JSON.stringify(units));
  }
});

test("random bytes decode exactly when Node's strict decoder accepts them, to the same string", () => {
  const next = random(2);
  // Bytes that start and continue sequences, so that many inputs are nearly well-formed.
  const interesting = [
    0x00, 0x41, 0x7f, 0x80, 0x8f, 0x90, 0x9f, 0xa0, 0xbf, 0xc0, 0xc1, 0xc2, 0xdf, 0xe0, 0xe1, 0xec, 0xed, 0xee, 0xef,
    0xf0, 0xf1, 0xf3, 0xf4, 0xf5, 0xff,
  ];
  let accepted = 0;
  for (let round = 0; round < 40_000; round++) {
    const bytes = new Uint8Array(Math.floor(next() * 7));
    for (let index = 0; index < bytes.length; index++) {
      bytes[index] = next() < 0.8 ? interesting[Math.floor(next() * interesting.length)]! : Math.floor(next() * 256);
    }
    const expected = reference(bytes);
    assert.equal(decodeUtf8(bytes, 0, bytes.length), expected, toHex(bytes));
    if (expected !== null) accepted++;
  }
  assert.ok(accepted > 1_000, `only ${accepted} inputs were well-formed`);
});

test("every two-byte input decodes as Node's strict decoder decides", () => {
  const bytes = new Uint8Array(2);
  for (let first = 0; first < 256; first++) {
    for (let second = 0; second < 256; second++) {
      bytes[0] = first;
      bytes[1] = second;
      assert.equal(decodeUtf8(bytes, 0, 2), reference(bytes), toHex(bytes));
    }
  }
});

test("a long string decodes across the chunks it is built in", () => {
  const value = "aé€😀\u0000\ufeff".repeat(5_000);
  const bytes = encode(value);
  assert.equal(decodeUtf8(bytes, 0, bytes.length), value);
  assert.equal(utf8Length(value), Buffer.byteLength(value, "utf8"));
});

test("a decode reads only the window it is given", () => {
  const bytes = Uint8Array.of(0xc3, 0xa9, 0xc3, 0xa9);
  assert.equal(decodeUtf8(bytes, 0, 2), "é");
  assert.equal(decodeUtf8(bytes, 2, 4), "é");
  // The window ends inside a sequence whose continuation byte is the next byte of the buffer.
  assert.equal(decodeUtf8(bytes, 0, 3), null);
  assert.equal(decodeUtf8(bytes, 1, 2), null);
  assert.equal(decodeUtf8(bytes, 2, 2), "");
});

test("a string cannot borrow a continuation byte from the field after it", () => {
  // A string of one byte, 0xc3, then a field whose byte would continue it.
  assert.throws(
    () => OahuReader.decode(Uint8Array.of(0x01, 0xc3, 0xa9), (reader) => [reader.readString(), reader.readBool()]),
    (failure) =>
      failure instanceof OahuFormatError && // The failure is at the start of the string's field, its length.
      failure.reason === "string-utf8" &&
      failure.offset === 0,
  );
});

test("U+0000 and a leading U+FEFF are kept by a reader and a writer", () => {
  const value = "\ufeffa\u0000b";
  const bytes = OahuWriter.encode((writer) => {
    writer.writeString(value);
  });
  assert.equal(toHex(bytes), "06efbbbf610062");
  assert.equal(
    OahuReader.decode(bytes, (reader) => reader.readString()),
    value,
  );
});

test("a row key holds no U+0000 and no lone surrogate", () => {
  for (const key of ["", "a", "é€", "\ud83d\ude00", "a\ud83d\ude00b", "\ufeff", "\ufffd"]) {
    assert.ok(isValidRowKey(key), JSON.stringify(key));
  }
  for (const key of [
    "\u0000",
    "a\u0000",
    "\ud800",
    "\udc00",
    "a\ud83d",
    "\ude00\ud83d",
    "\ud83d\ud83d\ude00",
    "\ud83d\ude00\ude00",
  ]) {
    assert.ok(!isValidRowKey(key), JSON.stringify(key.split("").map((unit) => unit.charCodeAt(0))));
  }
});

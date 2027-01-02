import { existsSync, readFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

/** A JSON value, as the conformance files hold them. */
export type Json = null | boolean | number | string | Json[] | { [key: string]: Json };
export type JsonObject = Record<string, Json>;

/**
 * The path of a file or folder under tests/conformance, read in place from the checkout: the first folder above this
 * file that has tests/conformance is the repository's root.
 */
export function conformance(...parts: string[]): string {
  let folder = dirname(fileURLToPath(import.meta.url));
  for (;;) {
    const candidate = join(folder, "tests", "conformance");
    if (existsSync(join(candidate, "wire-format", "vectors.json"))) return join(candidate, ...parts);
    const parent = dirname(folder);
    if (parent === folder) throw new Error("tests/conformance is not above the tests: run them from a checkout.");
    folder = parent;
  }
}

export function readJson(path: string): Json {
  return JSON.parse(readFileSync(path, "utf8")) as Json;
}

export function object(value: Json | undefined, what: string): JsonObject {
  if (value === null || typeof value !== "object" || Array.isArray(value)) throw new Error(`${what} is not an object.`);
  return value;
}

export function array(value: Json | undefined, what: string): Json[] {
  if (!Array.isArray(value)) throw new Error(`${what} is not an array.`);
  return value;
}

export function text(value: Json | undefined, what: string): string {
  if (typeof value !== "string") throw new Error(`${what} is not a string.`);
  return value;
}

export function integer(value: Json | undefined, what: string): number {
  if (typeof value !== "number" || !Number.isInteger(value)) throw new Error(`${what} is not an integer.`);
  return value;
}

/** Bytes as the conformance files write them: lowercase hex digits, two to a byte, with no separators. */
export function fromHex(hex: string): Uint8Array {
  if (!/^([0-9a-f]{2})*$/.test(hex)) throw new Error(`"${hex}" is not an even number of lowercase hex digits.`);
  const bytes = new Uint8Array(hex.length / 2);
  for (let index = 0; index < bytes.length; index++)
    bytes[index] = Number.parseInt(hex.slice(index * 2, index * 2 + 2), 16);
  return bytes;
}

export function toHex(bytes: Uint8Array): string {
  let hex = "";
  for (const byte of bytes) hex += byte.toString(16).padStart(2, "0");
  return hex;
}

const scratch = new DataView(new ArrayBuffer(8));

/** A double from its IEEE 754 bit pattern, as 16 hex digits, most significant first. */
export function doubleFromBits(bits: string): number {
  scratch.setBigUint64(0, BigInt(`0x${bits}`));
  return scratch.getFloat64(0);
}

/** A double's bit pattern, as the files write it. */
export function bitsOfDouble(value: number): string {
  scratch.setFloat64(0, value);
  return scratch.getBigUint64(0).toString(16).padStart(16, "0");
}

/**
 * Whether this JavaScript engine keeps the sign and payload of a NaN from a byte buffer to a number and back. ECMAScript
 * lets an engine keep any NaN for a NaN. Node's engine keeps them; one that does not cannot write or compare the bits
 * of the vectors' NaNs, and the tests then compare a NaN as a NaN.
 */
export const keepsNaNBits = ["7ff0000000000001", "fff8000000000000", "7ff8000000000001"].every(
  (bits) => bitsOfDouble(doubleFromBits(bits)) === bits,
);

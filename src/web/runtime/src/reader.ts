import { OahuCodecError, OahuFormatError, type OahuFormatReason } from "./errors.js";
import { CLEAR, type ListOp } from "./listOp.js";
import { decodeUtf8 } from "./utf8.js";

/** The largest nesting depth of records and unions, as the wire format fixes it. */
export const MAX_NESTING_DEPTH = 64;

/** The first and last valid instants, in milliseconds since the Unix epoch: the range of a C# `DateTimeOffset`. */
export const MIN_INSTANT = -62_135_596_800_000n;
export const MAX_INSTANT = 253_402_300_799_999n;
/** The first and last valid days, in days since 1970-01-01: 0001-01-01 and 9999-12-31. */
export const MIN_DAY = -719_162;
export const MAX_DAY = 2_932_896;
/** The last valid time of day, in ticks of 100 nanoseconds since midnight. */
export const MAX_TIME = 863_999_999_999n;

/** A color: straight sRGB components, each a whole number from 0 to 255. A transparent color keeps its red, green and blue. */
export interface OahuColor {
  readonly red: number;
  readonly green: number;
  readonly blue: number;
  readonly alpha: number;
}

/** Reads one value from a reader: a generated codec's read function. */
export type OahuRead<T> = (reader: OahuReader) => T;

const TWO_28 = 0x1000_0000;

/**
 * Reads the values of one message, in the wire format of docs/wire-format.md. A generated codec reads its fields in
 * order with these methods. {@link OahuReader.decode} makes the reader and checks that the message ended.
 *
 * What the wire writes as an `int` is a `number` here, and what it writes as a `long` is a `bigint`: a `long`, an
 * instant's milliseconds, a duration's ticks and a time of day's ticks. A day is a `number` of days.
 *
 * A read that fails throws {@link OahuFormatError} and leaves the reader where the value started. The message is then
 * rejected as a whole, even if a codec catches the error and reads on.
 */
export class OahuReader {
  private readonly bytes: Uint8Array;
  private readonly end: number;
  private offset = 0;
  private depth = 0;
  // Callbacks of composite values that have begun and not returned. One that throws never returns.
  private open = 0;
  private failure: OahuFormatError | null = null;
  private view: DataView | null = null;
  // The variable-length integer last read: bits 0 to 27, 28 to 55 and 56 to 63.
  private low = 0;
  private middle = 0;
  private high = 0;

  private constructor(message: Uint8Array) {
    this.bytes = message;
    this.end = message.length;
  }

  /**
   * Reads one message: runs `read` on a reader over the bytes, then checks that the message has ended. The bytes are
   * borrowed for the call and not kept: a string, a bytes value and every other value read is a copy.
   */
  static decode<T>(message: Uint8Array, read: OahuRead<T>): T {
    const reader = new OahuReader(message);
    const value = read(reader);
    reader.ensureEnd();
    return value;
  }

  /** The number of bytes not yet read. */
  get remaining(): number {
    return this.end - this.offset;
  }

  /**
   * Checks that the message has ended and that no read failed.
   *
   * @internal
   */
  ensureEnd(): void {
    if (this.failure !== null) throw this.failure;
    if (this.open !== 0) throw new OahuCodecError("A codec left a composite value unfinished.");
    if (this.offset !== this.end) throw this.reject("leftover-bytes", this.offset);
  }

  private reject(reason: OahuFormatReason, offset: number): OahuFormatError {
    const error = new OahuFormatError(reason, offset);
    this.failure ??= error;
    return error;
  }

  // Reads a variable-length integer into low, middle and high, and moves past it.
  private readParts(): void {
    const bytes = this.bytes;
    const start = this.offset;
    const end = this.end;
    let low = 0;
    let middle = 0;
    let high = 0;
    for (let index = 0; index < 9; index++) {
      const position = start + index;
      if (position >= end) throw this.reject("varuint-truncated", start);
      const byte = bytes[position]!;
      const group = byte & 0x7f;
      if (index < 4) low |= group << (7 * index);
      else if (index < 8) middle |= group << (7 * (index - 4));
      else high = group;
      if (byte < 0x80) {
        this.low = low;
        this.middle = middle;
        this.high = high;
        this.offset = position + 1;
        return;
      }
    }

    // The tenth byte must end the integer and can carry only bit 63.
    if (start + 9 >= end) throw this.reject("varuint-truncated", start);
    const last = bytes[start + 9]!;
    if (last >= 0x80) throw this.reject("varuint-too-long", start);
    if (last > 1) throw this.reject("varuint-overflow", start);
    this.low = low;
    this.middle = middle;
    this.high = high | (last << 7);
    this.offset = start + 10;
  }

  // The integer last read, when it is at most `max`, which is below 2^32. Otherwise the reader goes back to `start`.
  private bounded(start: number, max: number, reason: OahuFormatReason): number {
    const value = this.low + this.middle * TWO_28;
    if (this.high !== 0 || this.middle > 0xf || value > max) {
      this.offset = start;
      throw this.reject(reason, start);
    }
    return value;
  }

  /**
   * An unsigned 64-bit integer, a building block of the format.
   *
   * @internal
   */
  readVarUint(): bigint {
    this.readParts();
    // Below 2^53 the value is exact as a number.
    if (this.high === 0 && this.middle < 0x200_0000) return BigInt(this.low + this.middle * TWO_28);
    return BigInt(this.low) | (BigInt(this.middle) << 28n) | (BigInt(this.high) << 56n);
  }

  /**
   * A count: a length, a number of items or an index of a keyed list's operation.
   *
   * @internal
   */
  readCount(): number {
    const start = this.offset;
    this.readParts();
    return this.bounded(start, 0x7fff_ffff, "count-too-large");
  }

  /**
   * The index of an enum's value or a union's case, which is below `count`, the number of the type's values or cases.
   */
  readIndex(count: number): number {
    if (!Number.isInteger(count) || count < 1) {
      throw new OahuCodecError("An enum or a union has at least one value or case.");
    }
    const start = this.offset;
    this.readParts();
    return this.bounded(start, Math.min(count - 1, 0xffff_ffff), "index-range");
  }

  /** A boolean. */
  readBool(): boolean {
    return this.readFlag("bool-or-double-truncated", "bool-invalid");
  }

  /** The presence byte of a nullable value: whether the value follows. */
  readPresence(): boolean {
    return this.readFlag("presence-invalid", "presence-invalid");
  }

  private readFlag(truncated: OahuFormatReason, invalid: OahuFormatReason): boolean {
    const start = this.offset;
    if (start >= this.end) throw this.reject(truncated, start);
    const byte = this.bytes[start]!;
    if (byte > 1) throw this.reject(invalid, start);
    this.offset = start + 1;
    return byte === 1;
  }

  /** An `int`: a whole number from -2,147,483,648 to 2,147,483,647. */
  readInt(): number {
    const start = this.offset;
    this.readParts();
    const bits = this.bounded(start, 0xffff_ffff, "int-overflow");
    return (bits >>> 1) ^ -(bits & 1);
  }

  /** A `long`: a signed 64-bit integer. */
  readLong(): bigint {
    this.readParts();
    if (this.high === 0 && this.middle < 0x200_0000) {
      // Below 2^53 the zigzag value is exact as a number.
      const bits = this.low + this.middle * TWO_28;
      const half = Math.floor(bits / 2);
      return BigInt(bits % 2 === 0 ? half : -half - 1);
    }
    const bits = BigInt(this.low) | (BigInt(this.middle) << 28n) | (BigInt(this.high) << 56n);
    return (bits >> 1n) ^ -(bits & 1n);
  }

  /**
   * A double, with the bits it was written with. ECMAScript lets an engine keep any NaN for a NaN, so a NaN's sign and
   * payload may not survive, as the wire format says of every runtime.
   */
  readDouble(): number {
    const start = this.offset;
    if (this.end - start < 8) throw this.reject("bool-or-double-truncated", start);
    this.view ??= new DataView(this.bytes.buffer, this.bytes.byteOffset, this.bytes.byteLength);
    this.offset = start + 8;
    return this.view.getFloat64(start, true);
  }

  /** A string. Its bytes must be well-formed UTF-8; U+0000 and a leading U+FEFF are kept. */
  readString(): string {
    const start = this.offset;
    const length = this.readCount();
    const from = this.offset;
    if (length > this.end - from) {
      this.offset = start;
      throw this.reject("string-length-exceeds-bytes", start);
    }
    const value = decodeUtf8(this.bytes, from, from + length);
    if (value === null) {
      this.offset = start;
      throw this.reject("string-utf8", start);
    }
    this.offset = from + length;
    return value;
  }

  /** An instant, as milliseconds since the Unix epoch, from {@link MIN_INSTANT} to {@link MAX_INSTANT}. */
  readInstant(): bigint {
    const start = this.offset;
    const milliseconds = this.readLong();
    if (milliseconds < MIN_INSTANT || milliseconds > MAX_INSTANT) {
      this.offset = start;
      throw this.reject("instant-range", start);
    }
    return milliseconds;
  }

  /** A duration, as a signed count of ticks of 100 nanoseconds. Every `long` is a duration. */
  readDuration(): bigint {
    return this.readLong();
  }

  /** A day of the proleptic Gregorian calendar, as days since 1970-01-01, from {@link MIN_DAY} to {@link MAX_DAY}. */
  readDay(): number {
    const start = this.offset;
    const days = this.readInt();
    if (days < MIN_DAY || days > MAX_DAY) {
      this.offset = start;
      throw this.reject("day-range", start);
    }
    return days;
  }

  /** A time of day, as ticks of 100 nanoseconds since midnight, from 0 to {@link MAX_TIME}. */
  readTime(): bigint {
    const start = this.offset;
    const ticks = this.readLong();
    if (ticks < 0n || ticks > MAX_TIME) {
      this.offset = start;
      throw this.reject("time-range", start);
    }
    return ticks;
  }

  /** A color: its red, green, blue and alpha bytes, unchanged. */
  readColor(): OahuColor {
    const start = this.offset;
    if (this.end - start < 4) throw this.reject("color-truncated", start);
    const bytes = this.bytes;
    this.offset = start + 4;
    return { red: bytes[start]!, green: bytes[start + 1]!, blue: bytes[start + 2]!, alpha: bytes[start + 3]! };
  }

  /** A bytes value, in an array of its own: the value does not keep the message's buffer. */
  readBytes(): Uint8Array {
    const start = this.offset;
    const length = this.readCount();
    const from = this.offset;
    if (length > this.end - from) {
      this.offset = start;
      throw this.reject("bytes-length-exceeds-bytes", start);
    }
    this.offset = from + length;
    return this.bytes.slice(from, from + length);
  }

  /** A nullable value: null when it is absent, and otherwise what `read` reads. */
  readNullable<T>(read: OahuRead<T>): T | null {
    if (!this.readPresence()) return null;
    this.open++;
    const value = read(this);
    this.open--;
    return value;
  }

  /** A list: its count, then each item read with `read`, which must take at least one byte. */
  readList<T>(read: OahuRead<T>): T[] {
    const count = this.readSequenceCount(false);
    const items = new Array<T>(count);
    for (let index = 0; index < count; index++) items[index] = this.readItem(read);
    return items;
  }

  // Each item or operation takes at least one byte, so the count is checked before room is made for them.
  private readSequenceCount(batch: boolean): number {
    const start = this.offset;
    const count = this.readCount();
    if (!(batch && count === 0) && count <= this.end - this.offset) return count;
    this.offset = start;
    throw this.reject(
      !batch ? "list-count-exceeds-bytes" : count === 0 ? "batch-empty" : "batch-count-exceeds-bytes",
      start,
    );
  }

  private readItem<T>(read: OahuRead<T>): T {
    const before = this.offset;
    this.open++;
    const item = read(this);
    this.open--;
    if (this.offset <= before) throw new OahuCodecError("A list item must consume at least one byte.");
    return item;
  }

  /**
   * A keyed list's batch: its count, which is at least 1, then each operation, with its row read with `readRow`.
   * Only the bytes are checked: whether an index or a key is valid depends on the list the batch applies to.
   *
   * @internal
   */
  readBatch<T>(readRow: OahuRead<T>): ListOp<T>[] {
    const count = this.readSequenceCount(true);
    const operations = new Array<ListOp<T>>(count);
    for (let position = 0; position < count; position++) {
      const start = this.offset;
      this.readParts();
      const tag = this.bounded(start, 4, "tag-range");
      let operation: ListOp<T>;
      switch (tag) {
        case 0:
          operation = { kind: "insert", index: this.readCount(), item: this.readItem(readRow) };
          break;
        case 1:
          operation = { kind: "remove", index: this.readCount() };
          break;
        case 2:
          operation = { kind: "move", from: this.readCount(), to: this.readCount() };
          break;
        case 3:
          operation = { kind: "replace", index: this.readCount(), item: this.readItem(readRow) };
          break;
        default:
          operation = CLEAR;
      }
      operations[position] = operation;
    }
    return operations;
  }

  /**
   * One record or union value, read by `read`: a record's fields in order, or a union's case index and that case's
   * fields. Each counts one level of nesting depth, a record with no fields too, and a value at depth 65 is rejected.
   */
  nested<T>(read: () => T): T {
    if (this.depth === MAX_NESTING_DEPTH) throw this.reject("too-deep", this.offset);
    this.depth++;
    this.open++;
    const value = read();
    this.open--;
    this.depth--;
    return value;
  }
}

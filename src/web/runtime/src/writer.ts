import { OahuCodecError, OahuWriteError, type OahuWriteReason } from "./errors.js";
import type { ListOp } from "./listOp.js";
import { MAX_DAY, MAX_INSTANT, MAX_NESTING_DEPTH, MAX_TIME, MIN_DAY, MIN_INSTANT, type OahuColor } from "./reader.js";
import { encodeUtf8, isValidRowKey, utf8Length } from "./utf8.js";

/** Writes one value to a writer: a generated codec's write function. */
export type OahuWrite<T> = (writer: OahuWriter, value: T) => void;

/**
 * A field of a message whose contract equality can differ from the equality of its bytes: a double that is zero or a
 * NaN, which C# compares by value, and a string with a surrogate, whose lone surrogates all have the bytes of U+FFFD.
 *
 * @internal
 */
export interface PreviewField {
  readonly start: number;
  readonly end: number;
  readonly value: number | string;
}

const MIN_LONG = -(2n ** 63n);
const MAX_LONG = 2n ** 63n - 1n;
const MAX_VARUINT = 2n ** 64n - 1n;
const MAX_COUNT = 0x7fff_ffff;
// Up to here a bigint's zigzag value is exact as a number.
const EXACT = 2n ** 52n;
const SURROGATE = /[\ud800-\udfff]/;

/**
 * Writes the values of one message, in the wire format of docs/wire-format.md. A generated codec writes its fields in
 * order with these methods. {@link OahuWriter.encode} makes the writer and is the only way to get the message's bytes.
 *
 * An `int`, a count and a day are a `number`; a `long`, an instant's milliseconds, a duration's ticks and a time of
 * day's ticks are a `bigint`. A value the format cannot hold is refused with {@link OahuWriteError}, before any of its
 * bytes. A refusal refuses the whole message, even if a codec catches it and writes on.
 */
export class OahuWriter {
  private bytes = new Uint8Array(64);
  private length = 0;
  private view: DataView | null = null;
  private depth = 0;
  private failed = false;
  private failure: unknown = undefined;
  private readingKey = false;
  private readonly fields: PreviewField[] | null;

  private constructor(fields: PreviewField[] | null) {
    this.fields = fields;
  }

  /**
   * Writes one message: runs `write` on a new writer and returns the bytes, in an array of their own. Throws what the
   * writer first refused, or what `write` threw, and then returns no bytes.
   */
  static encode(write: (writer: OahuWriter) => void): Uint8Array {
    const writer = new OahuWriter(null);
    return writer.finish(write);
  }

  /**
   * Writes a message and lists the fields whose equality is not that of their bytes.
   *
   * @internal
   */
  static encodePreview(write: (writer: OahuWriter) => void): { bytes: Uint8Array; fields: PreviewField[] } {
    const fields: PreviewField[] = [];
    const writer = new OahuWriter(fields);
    return { bytes: writer.finish(write), fields };
  }

  private finish(write: (writer: OahuWriter) => void): Uint8Array {
    write(this);
    // A codec may have caught a refusal and finished the message.
    if (this.failed) throw this.failure;
    return this.bytes.slice(0, this.length);
  }

  // Every write begins here: nothing is written after a refusal, or by a row's key accessor.
  private begin(): void {
    if (this.failed) throw this.failure;
    if (this.readingKey) this.fail(new OahuCodecError("A row's key accessor cannot write to the message."));
  }

  private fail(failure: unknown): never {
    if (!this.failed) {
      this.failed = true;
      this.failure = failure;
    }
    throw failure;
  }

  private refuse(reason: OahuWriteReason): never {
    this.fail(new OahuWriteError(reason));
  }

  private reserve(extra: number): void {
    const needed = this.length + extra;
    if (needed <= this.bytes.length) return;
    const grown = new Uint8Array(Math.max(needed, this.bytes.length * 2));
    grown.set(this.bytes.subarray(0, this.length));
    this.bytes = grown;
    this.view = null;
  }

  // A whole number from 0 to 2^53 - 1, as a variable-length integer.
  private writeVarNumber(value: number): void {
    this.reserve(8);
    const bytes = this.bytes;
    let length = this.length;
    while (value >= 0x80) {
      bytes[length++] = (value & 0x7f) | 0x80;
      value = Math.floor(value / 0x80);
    }
    bytes[length++] = value;
    this.length = length;
  }

  /**
   * An unsigned 64-bit integer, a building block of the format.
   *
   * @internal
   */
  writeVarUint(value: bigint): void {
    this.begin();
    if (typeof value !== "bigint") this.refuse("wrong-type");
    if (value < 0n || value > MAX_VARUINT) this.refuse("long-range");
    this.writeVarBig(value);
  }

  private writeVarBig(value: bigint): void {
    if (value <= EXACT) {
      this.writeVarNumber(Number(value));
      return;
    }
    this.reserve(10);
    const bytes = this.bytes;
    let length = this.length;
    while (value >= 0x80n) {
      bytes[length++] = Number(value & 0x7fn) | 0x80;
      value >>= 7n;
    }
    bytes[length++] = Number(value);
    this.length = length;
  }

  /**
   * A count: a length, a number of items or an index of a keyed list's operation.
   *
   * @internal
   */
  writeCount(value: number): void {
    this.begin();
    if (typeof value !== "number") this.refuse("wrong-type");
    if (!Number.isInteger(value)) this.refuse("not-an-integer");
    if (value < 0) this.refuse("negative-count");
    if (value > MAX_COUNT) this.refuse("count-too-large");
    this.writeVarNumber(value);
  }

  /**
   * The index of an enum's value or a union's case, which is below `count`, the number of the type's values or cases.
   * An index outside them is a fault in the codec.
   */
  writeIndex(index: number, count: number): void {
    this.begin();
    if (!Number.isInteger(index) || !Number.isInteger(count) || index < 0 || index >= count) {
      this.fail(new OahuCodecError("An index must be below the number of values or cases."));
    }
    this.writeVarNumber(index);
  }

  /**
   * Refuses a value that is none of its type's, with `wrong-type`: an enum's string that is not one of its values, or
   * a union's object whose `kind` is not one of its cases. A generated codec calls it where its switch finds no case.
   */
  refuseValue(): never {
    this.begin();
    this.refuse("wrong-type");
  }

  /** A boolean. */
  writeBool(value: boolean): void {
    this.begin();
    if (typeof value !== "boolean") this.refuse("wrong-type");
    this.reserve(1);
    this.bytes[this.length++] = value ? 1 : 0;
  }

  /** The presence byte of a nullable value: whether the value follows. */
  writePresence(present: boolean): void {
    this.writeBool(present);
  }

  /** An `int`: a whole number from -2,147,483,648 to 2,147,483,647. */
  writeInt(value: number): void {
    this.begin();
    if (typeof value !== "number") this.refuse("wrong-type");
    if (!Number.isInteger(value)) this.refuse("not-an-integer");
    if (value < -0x8000_0000 || value > 0x7fff_ffff) this.refuse("int-range");
    this.writeVarNumber(((value << 1) ^ (value >> 31)) >>> 0);
  }

  /** A `long`: a signed 64-bit integer. */
  writeLong(value: bigint): void {
    this.begin();
    if (typeof value !== "bigint") this.refuse("wrong-type");
    if (value < MIN_LONG || value > MAX_LONG) this.refuse("long-range");
    this.writeVarBig(value < 0n ? -2n * value - 1n : 2n * value);
  }

  /**
   * A double, with the bits of the number given. ECMAScript lets an engine keep any NaN for a NaN, so a NaN's sign and
   * payload may not be the ones it was read with.
   */
  writeDouble(value: number): void {
    this.begin();
    if (typeof value !== "number") this.refuse("wrong-type");
    this.reserve(8);
    // Only signed zeros and NaNs have equal values with different bytes.
    if (this.fields !== null && (value === 0 || Number.isNaN(value))) {
      this.fields.push({ start: this.length, end: this.length + 8, value: value === 0 ? 0 : Number.NaN });
    }
    this.view ??= new DataView(this.bytes.buffer);
    this.view.setFloat64(this.length, value, true);
    this.length += 8;
  }

  /** A string, as UTF-8. Each lone surrogate is written as U+FFFD; U+0000 and a leading U+FEFF are kept. */
  writeString(value: string): void {
    this.begin();
    if (typeof value !== "string") this.refuse("wrong-type");
    const start = this.length;
    const size = utf8Length(value);
    if (size > MAX_COUNT) this.refuse("count-too-large");
    this.writeVarNumber(size);
    this.reserve(size);
    this.length = encodeUtf8(value, this.bytes, this.length);
    // The wire replaces lone surrogates, so the bytes of two different strings can be equal.
    if (this.fields !== null && SURROGATE.test(value)) this.fields.push({ start, end: this.length, value });
  }

  /** An instant, as milliseconds since the Unix epoch. Refuses one outside years 0001 through 9999. */
  writeInstant(milliseconds: bigint): void {
    this.begin();
    if (typeof milliseconds !== "bigint") this.refuse("wrong-type");
    if (milliseconds < MIN_INSTANT || milliseconds > MAX_INSTANT) this.refuse("instant-range");
    this.writeLong(milliseconds);
  }

  /** A duration, as a signed count of ticks of 100 nanoseconds. */
  writeDuration(ticks: bigint): void {
    this.writeLong(ticks);
  }

  /** A day, as days since 1970-01-01. Refuses one outside 0001-01-01 through 9999-12-31. */
  writeDay(days: number): void {
    this.begin();
    if (typeof days !== "number") this.refuse("wrong-type");
    if (!Number.isInteger(days)) this.refuse("not-an-integer");
    if (days < MIN_DAY || days > MAX_DAY) this.refuse("day-range");
    this.writeInt(days);
  }

  /** A time of day, as ticks of 100 nanoseconds since midnight. Refuses one outside a day. */
  writeTime(ticks: bigint): void {
    this.begin();
    if (typeof ticks !== "bigint") this.refuse("wrong-type");
    if (ticks < 0n || ticks > MAX_TIME) this.refuse("time-range");
    this.writeLong(ticks);
  }

  /** A color: its red, green, blue and alpha, one byte each, unchanged. */
  writeColor(value: OahuColor): void {
    this.begin();
    if (typeof value !== "object" || (value as unknown) === null) this.refuse("wrong-type");
    const { red, green, blue, alpha } = value;
    if (!isComponent(red) || !isComponent(green) || !isComponent(blue) || !isComponent(alpha)) {
      this.refuse("color-range");
    }
    this.reserve(4);
    const bytes = this.bytes;
    bytes[this.length++] = red;
    bytes[this.length++] = green;
    bytes[this.length++] = blue;
    bytes[this.length++] = alpha;
  }

  /** A bytes value: its length, then its bytes, unchanged. */
  writeBytes(value: Uint8Array): void {
    this.begin();
    if (!(value instanceof Uint8Array)) this.refuse("wrong-type");
    if (value.length > MAX_COUNT) this.refuse("count-too-large");
    this.writeVarNumber(value.length);
    this.reserve(value.length);
    this.bytes.set(value, this.length);
    this.length += value.length;
  }

  /** A nullable value: absent for null or undefined, and otherwise present and written with `write`. */
  writeNullable<T>(value: T | null | undefined, write: OahuWrite<T>): void {
    if (value === null || value === undefined) {
      this.writeBool(false);
      return;
    }
    this.writeBool(true);
    this.guarded(write, value);
  }

  /** A list: its count, then each item written with `write`, which must write at least one byte. */
  writeList<T>(items: readonly T[], write: OahuWrite<T>): void {
    this.begin();
    if (!Array.isArray(items)) this.refuse("wrong-type");
    const count = items.length;
    this.writeCount(count);
    for (let index = 0; index < count; index++) this.writeItem(items[index] as T, write);
  }

  private writeItem<T>(item: T, write: OahuWrite<T>): void {
    const before = this.length;
    this.guarded(write, item);
    if (this.length <= before) this.fail(new OahuCodecError("A list item must occupy at least one byte."));
  }

  // Runs a codec's callback. What it throws refuses the message, even if the codec around it catches it.
  private guarded<T>(write: OahuWrite<T>, value: T): void {
    try {
      write(this, value);
    } catch (failure) {
      this.fail(failure);
    }
  }

  /**
   * A keyed list's batch: its count, then each operation, with its row written with `writeRow`. A batch with no
   * operations is refused before any byte, and so is an insert or a replace whose row's key, from `keyOf`, holds a
   * lone surrogate or U+0000.
   *
   * @internal
   */
  writeBatch<T>(operations: readonly ListOp<T>[], keyOf: (row: T) => string, writeRow: OahuWrite<T>): void {
    this.begin();
    if (operations.length === 0) this.refuse("empty-batch");
    this.writeCount(operations.length);
    this.writeOperations(operations, keyOf, writeRow);
  }

  /**
   * The operations of a batch with no count before them, for a writer that joins several batches into one message.
   *
   * @internal
   */
  writeOperations<T>(operations: readonly ListOp<T>[], keyOf: (row: T) => string, writeRow: OahuWrite<T>): void {
    this.begin();
    for (const operation of operations) {
      switch (operation.kind) {
        case "insert":
          this.writeRowOperation(0, operation.index, operation.item, keyOf, writeRow);
          break;
        case "remove":
          this.writeVarNumber(1);
          this.writeCount(operation.index);
          break;
        case "move":
          this.writeVarNumber(2);
          this.writeCount(operation.from);
          this.writeCount(operation.to);
          break;
        case "replace":
          this.writeRowOperation(3, operation.index, operation.item, keyOf, writeRow);
          break;
        case "clear":
          this.writeVarNumber(4);
          break;
        default:
          this.fail(new OahuCodecError("A batch holds something that is not one of the five operations."));
      }
    }
  }

  private writeRowOperation<T>(
    tag: number,
    index: number,
    item: T,
    keyOf: (row: T) => string,
    writeRow: OahuWrite<T>,
  ): void {
    let key: string;
    this.readingKey = true;
    try {
      key = keyOf(item);
    } catch (failure) {
      this.readingKey = false;
      this.fail(failure);
    }
    this.readingKey = false;
    // The accessor may have caught the refusal of a write it tried.
    if (this.failed) throw this.failure;
    if (typeof key !== "string" || !isValidRowKey(key)) this.refuse("row-key");
    this.writeVarNumber(tag);
    this.writeCount(index);
    this.writeItem(item, writeRow);
  }

  /**
   * One record or union value, written by `write`: a record's fields in order, or a union's case index and that case's
   * fields. Each counts one level of nesting depth, a record with no fields too, and a value at depth 65 is refused.
   */
  nested(write: () => void): void {
    this.begin();
    if (this.depth === MAX_NESTING_DEPTH) this.refuse("too-deep");
    this.depth++;
    try {
      write();
    } catch (failure) {
      this.fail(failure);
    }
    this.depth--;
  }
}

function isComponent(value: number): boolean {
  return Number.isInteger(value) && value >= 0 && value <= 255;
}

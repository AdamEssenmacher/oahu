/**
 * Why a reader rejects a message. Each is a cause code of the wire format's test vectors, in
 * tests/conformance/wire-format/vectors.json, which gives the rule of docs/wire-format.md that the bytes break.
 */
export type OahuFormatReason =
  | "varuint-truncated"
  | "varuint-too-long"
  | "varuint-overflow"
  | "count-too-large"
  | "bool-invalid"
  | "int-overflow"
  | "bool-or-double-truncated"
  | "instant-range"
  | "day-range"
  | "time-range"
  | "color-truncated"
  | "string-length-exceeds-bytes"
  | "string-utf8"
  | "bytes-length-exceeds-bytes"
  | "presence-invalid"
  | "list-count-exceeds-bytes"
  | "index-range"
  | "batch-empty"
  | "batch-count-exceeds-bytes"
  | "tag-range"
  | "too-deep"
  | "leftover-bytes";

/**
 * A malformed message. `offset` counts bytes from the start of the message: it is where the malformed value starts,
 * or the first byte left over. The message gives the reason and the offset and nothing of the message's content.
 */
export class OahuFormatError extends Error {
  override readonly name = "OahuFormatError";
  readonly reason: OahuFormatReason;
  readonly offset: number;

  /** @internal */
  constructor(reason: OahuFormatReason, offset: number) {
    super(`${reason} at byte offset ${offset}`);
    this.reason = reason;
    this.offset = offset;
  }
}

/**
 * Why a writer refuses a value. `negative-count`, `empty-batch`, `row-key` and `too-deep` are the refusals of the wire
 * format's test vectors. The others are values a JavaScript number, bigint or object can hold and the format cannot.
 */
export type OahuWriteReason =
  | "wrong-type"
  | "not-an-integer"
  | "int-range"
  | "long-range"
  | "negative-count"
  | "count-too-large"
  | "instant-range"
  | "day-range"
  | "time-range"
  | "color-range"
  | "empty-batch"
  | "row-key"
  | "too-deep";

const refusals: Record<OahuWriteReason, string> = {
  "wrong-type": "The value is not of the JavaScript type its codec writes.",
  "not-an-integer": "The number is not a whole number.",
  "int-range": "An int is from -2,147,483,648 to 2,147,483,647.",
  "long-range": "A long is from -9,223,372,036,854,775,808 to 9,223,372,036,854,775,807.",
  "negative-count": "A count or an index is not negative.",
  "count-too-large": "A count or an index is at most 2,147,483,647.",
  "instant-range": "An instant is from 0001-01-01T00:00:00Z to 9999-12-31T23:59:59.999Z.",
  "day-range": "A day is from 0001-01-01 to 9999-12-31.",
  "time-range": "A time of day is from 0 to 863,999,999,999 ticks.",
  "color-range": "Each component of a color is a whole number from 0 to 255.",
  "empty-batch": "A batch has at least one operation.",
  "row-key": "A row's key holds no lone surrogate and no U+0000.",
  "too-deep": "A record or union value is at most 64 levels deep.",
};

/** A value the wire format cannot hold. The message gives the rule and nothing of the value. */
export class OahuWriteError extends Error {
  override readonly name = "OahuWriteError";
  readonly reason: OahuWriteReason;

  /** @internal */
  constructor(reason: OahuWriteReason) {
    super(`${reason}: ${refusals[reason]}`);
    this.reason = reason;
  }
}

/**
 * A codec broke a rule of the reader or the writer, such as a list item that takes no bytes. It is a fault in the codec,
 * not in the message or the value. The message is fixed text from this runtime.
 */
export class OahuCodecError extends Error {
  override readonly name = "OahuCodecError";
}

/**
 * A keyed-list batch that is not valid against the rows it applies to. The message gives the operation's position in
 * the batch, the list's size there and the rule, and nothing of a row: keys and other content stay on the device.
 */
export class OahuBatchError extends Error {
  override readonly name = "OahuBatchError";
  /** The zero-based position in the batch of the first operation that is not valid. */
  readonly position: number;
  /** The number of rows after the operations before it. */
  readonly size: number;

  /** @internal */
  constructor(position: number, size: number, reason: string) {
    super(`Batch operation at position ${position} failed with list size ${size}. ${reason}`);
    this.position = position;
    this.size = size;
  }
}

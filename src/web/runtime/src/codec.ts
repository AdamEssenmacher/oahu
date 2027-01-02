import type { OahuRead } from "./reader.js";
import type { OahuWrite } from "./writer.js";

/**
 * The codec of one record, union or enum of a contract, as the TypeScript emitter generates it: a constant named as
 * the type, beside the type. `read` and `write` need no `this`, so either is passed as it is where a codec is taken,
 * as in `reader.readList(Point.read)`.
 */
export interface OahuCodec<T> {
  /** Reads one value, as the wire format gives it. */
  readonly read: OahuRead<T>;
  /** Writes one value. */
  readonly write: OahuWrite<T>;
}

/** The codec of an enum, which also lists the enum's values, in the order the contract declares them. */
export interface OahuEnumCodec<T> extends OahuCodec<T> {
  /** Every value of the enum, in declaration order. The array is frozen. */
  readonly values: readonly T[];
}

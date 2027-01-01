import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuCodecError, OahuFormatError, OahuReader, OahuWriter, type OahuFormatReason } from "../src/index.js";
import { fromHex, toHex } from "./support/files.js";

function rejects(hex: string, read: (reader: OahuReader) => unknown, reason: OahuFormatReason, offset: number): void {
  assert.throws(
    () => OahuReader.decode(fromHex(hex), read),
    (failure) => {
      assert.ok(failure instanceof OahuFormatError, String(failure));
      assert.equal(failure.reason, reason);
      assert.equal(failure.offset, offset);
      assert.equal(failure.message, `${reason} at byte offset ${offset}`);
      return true;
    },
  );
}

test("a message is read from the window its array views, not from the buffer under it", () => {
  const buffer = fromHex("ffff" + "02" + "0000000000000840" + "03616263" + "ffff");
  const window = buffer.subarray(2, buffer.length - 2);
  const values = OahuReader.decode(window, (reader) => [reader.readInt(), reader.readDouble(), reader.readString()]);
  assert.deepStrictEqual(values, [1, 3, "abc"]);
});

test("a bytes value is a copy that does not keep the message's buffer", () => {
  const message = fromHex("03010203");
  const bytes = OahuReader.decode(message, (reader) => reader.readBytes());
  message.fill(0xff);
  assert.equal(toHex(bytes), "010203");
  assert.notEqual(bytes.buffer, message.buffer);
  assert.equal(bytes.byteLength, bytes.buffer.byteLength);
});

test("a failure is at the start of the field that failed", () => {
  // An int, then a day out of range, a time out of range, an instant out of range and a count that overflows.
  rejects("02" + "8080808010", (reader) => [reader.readInt(), reader.readDay()], "int-overflow", 1);
  rejects("02" + "c2818003", (reader) => [reader.readInt(), reader.readDay()], "day-range", 1);
  rejects("02" + "8080e0dac9a432", (reader) => [reader.readInt(), reader.readTime()], "time-range", 1);
  rejects("02" + "ffffffffffffffffff01", (reader) => [reader.readInt(), reader.readInstant()], "instant-range", 1);
  rejects(
    "02" + "8080808008",
    (reader) => [reader.readInt(), reader.readList((item) => item.readBool())],
    "count-too-large",
    1,
  );
  rejects("02" + "05010203", (reader) => [reader.readInt(), reader.readBytes()], "bytes-length-exceeds-bytes", 1);
  rejects("02" + "80", (reader) => [reader.readInt(), reader.readBytes()], "varuint-truncated", 1);
  rejects("0102", (reader) => reader.readBool(), "leftover-bytes", 1);
});

test("a long is exact across the whole range", () => {
  for (const value of [
    0n,
    1n,
    -1n,
    2n ** 53n - 1n,
    2n ** 53n,
    2n ** 53n + 1n,
    -(2n ** 53n) - 1n,
    2n ** 63n - 1n,
    -(2n ** 63n),
    0x123456789abcdefn,
  ]) {
    const bytes = OahuWriter.encode((writer) => {
      writer.writeLong(value);
    });
    assert.equal(
      OahuReader.decode(bytes, (reader) => reader.readLong()),
      value,
      String(value),
    );
  }
});

test("a codec that catches a failure cannot accept the message", () => {
  const read = (reader: OahuReader): number => {
    try {
      return reader.readInt();
    } catch {
      return 7;
    }
  };
  rejects("80", read, "varuint-truncated", 0);
});

test("a codec that leaves a composite unfinished cannot accept the message", () => {
  for (const composite of ["record", "list", "nullable"] as const) {
    assert.throws(
      () =>
        OahuReader.decode(fromHex("0101"), (reader) => {
          const leave = (): never => {
            throw new Error("left early");
          };
          try {
            if (composite === "record") reader.nested(leave);
            else if (composite === "list") reader.readList(leave);
            else reader.readNullable(leave);
          } catch {
            // The codec goes on as if the value had been read.
          }
          return composite === "record" ? [reader.readBool(), reader.readBool()] : reader.readBool();
        }),
      (failure) =>
        failure instanceof OahuCodecError && failure.message === "A codec left a composite value unfinished.",
      composite,
    );
  }
});

test("a list item that reads no byte is a codec's mistake, not a message's", () => {
  assert.throws(
    () => OahuReader.decode(fromHex("0101"), (reader) => reader.readList(() => 0)),
    (failure) => failure instanceof OahuCodecError && failure.message === "A list item must consume at least one byte.",
  );
});

test("bytes, nullable values and lists of them round-trip", () => {
  const values: (Uint8Array | null)[] = [new Uint8Array(0), null, Uint8Array.of(0, 255), new Uint8Array(200).fill(7)];
  const bytes = OahuWriter.encode((writer) => {
    writer.writeList(values, (item, value) => {
      item.writeNullable(value, (inner, present) => {
        inner.writeBytes(present);
      });
    });
  });
  const read = OahuReader.decode(bytes, (reader) =>
    reader.readList((item) => item.readNullable((inner) => inner.readBytes())),
  );
  assert.deepStrictEqual(read, values);
});

test("an index is read against the count of what it chooses from", () => {
  assert.equal(
    OahuReader.decode(fromHex("01"), (reader) => reader.readIndex(2)),
    1,
  );
  rejects("02", (reader) => reader.readIndex(2), "index-range", 0);
  rejects("8080808008", (reader) => reader.readIndex(2), "index-range", 0);
  rejects("ffffffffffffffffff01", (reader) => reader.readIndex(2), "index-range", 0);
  rejects("ffffffffffffffffff7f", (reader) => reader.readIndex(2), "varuint-overflow", 0);
  assert.throws(() => OahuReader.decode(fromHex("00"), (reader) => reader.readIndex(0)), OahuCodecError);
});

test("the depth limit counts records inside lists and nullable values", () => {
  // A type that nests itself through a nullable field, 64 deep and then 65.
  const read = (reader: OahuReader): number => reader.nested(() => (reader.readNullable(read) ?? 0) + 1);
  assert.equal(OahuReader.decode(fromHex("01".repeat(63) + "00"), read), 64);
  rejects("01".repeat(64) + "00", read, "too-deep", 64);
});

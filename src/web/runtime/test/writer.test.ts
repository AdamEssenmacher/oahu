import assert from "node:assert/strict";
import { test } from "node:test";
import {
  ListOp,
  MAX_DAY,
  MAX_INSTANT,
  MAX_TIME,
  MIN_DAY,
  MIN_INSTANT,
  OahuCodecError,
  OahuReader,
  OahuWriteError,
  OahuWriter,
  type OahuWriteReason,
} from "../src/index.js";
import { toHex } from "./support/files.js";

function hex(write: (writer: OahuWriter) => void): string {
  return toHex(OahuWriter.encode(write));
}

function refuses(write: (writer: OahuWriter) => void, reason: OahuWriteReason): void {
  assert.throws(
    () => OahuWriter.encode(write),
    (failure) => {
      assert.ok(failure instanceof OahuWriteError, String(failure));
      assert.equal(failure.reason, reason);
      assert.ok(failure.message.startsWith(`${reason}: `), failure.message);
      return true;
    },
  );
}

// What JavaScript lets a caller pass where the type says otherwise.
// eslint-disable-next-line @typescript-eslint/no-unnecessary-type-parameters -- The caller's parameter type is the point.
function wrong<T>(value: unknown): T {
  return value as T;
}

test("an int is a whole number of 32 bits", () => {
  assert.equal(
    hex((writer) => {
      writer.writeInt(2_147_483_647);
    }),
    "feffffff0f",
  );
  assert.equal(
    hex((writer) => {
      writer.writeInt(-2_147_483_648);
    }),
    "ffffffff0f",
  );
  assert.equal(
    hex((writer) => {
      writer.writeInt(-0);
    }),
    "00",
  );
  refuses((writer) => {
    writer.writeInt(2_147_483_648);
  }, "int-range");
  refuses((writer) => {
    writer.writeInt(-2_147_483_649);
  }, "int-range");
  refuses((writer) => {
    writer.writeInt(1.5);
  }, "not-an-integer");
  refuses((writer) => {
    writer.writeInt(Number.NaN);
  }, "not-an-integer");
  refuses((writer) => {
    writer.writeInt(Number.POSITIVE_INFINITY);
  }, "not-an-integer");
  refuses((writer) => {
    writer.writeInt(wrong("1"));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeInt(wrong(1n));
  }, "wrong-type");
});

test("a long is a bigint of 64 bits", () => {
  assert.equal(
    hex((writer) => {
      writer.writeLong(2n ** 63n - 1n);
    }),
    "feffffffffffffffff01",
  );
  assert.equal(
    hex((writer) => {
      writer.writeLong(-(2n ** 63n));
    }),
    "ffffffffffffffffff01",
  );
  refuses((writer) => {
    writer.writeLong(2n ** 63n);
  }, "long-range");
  refuses((writer) => {
    writer.writeLong(-(2n ** 63n) - 1n);
  }, "long-range");
  refuses((writer) => {
    writer.writeLong(wrong(1));
  }, "wrong-type");
});

test("an instant, a day and a time are refused outside their ranges", () => {
  assert.equal(
    OahuReader.decode(
      OahuWriter.encode((writer) => {
        writer.writeInstant(MIN_INSTANT);
        writer.writeInstant(MAX_INSTANT);
      }),
      (reader) => [reader.readInstant(), reader.readInstant()],
    ).join(),
    `${MIN_INSTANT},${MAX_INSTANT}`,
  );
  refuses((writer) => {
    writer.writeInstant(MIN_INSTANT - 1n);
  }, "instant-range");
  refuses((writer) => {
    writer.writeInstant(MAX_INSTANT + 1n);
  }, "instant-range");
  refuses((writer) => {
    writer.writeInstant(2n ** 70n);
  }, "instant-range");
  refuses((writer) => {
    writer.writeInstant(wrong(new Date(0)));
  }, "wrong-type");
  assert.deepStrictEqual(
    OahuReader.decode(
      OahuWriter.encode((writer) => {
        writer.writeDay(MIN_DAY);
        writer.writeDay(MAX_DAY);
        writer.writeDay(19_782);
      }),
      (reader) => [reader.readDay(), reader.readDay(), reader.readDay()],
    ),
    [MIN_DAY, MAX_DAY, 19_782],
  );
  refuses((writer) => {
    writer.writeDay(MIN_DAY - 1);
  }, "day-range");
  refuses((writer) => {
    writer.writeDay(MAX_DAY + 1);
  }, "day-range");
  refuses((writer) => {
    writer.writeDay(0.5);
  }, "not-an-integer");
  assert.equal(
    OahuReader.decode(
      OahuWriter.encode((writer) => {
        writer.writeTime(0n);
        writer.writeTime(MAX_TIME);
      }),
      (reader) => [reader.readTime(), reader.readTime()],
    ).join(),
    `0,${MAX_TIME}`,
  );
  refuses((writer) => {
    writer.writeTime(-1n);
  }, "time-range");
  refuses((writer) => {
    writer.writeTime(MAX_TIME + 1n);
  }, "time-range");
});

test("a duration is any long", () => {
  for (const ticks of [0n, -1n, 2n ** 63n - 1n, -(2n ** 63n)]) {
    const bytes = OahuWriter.encode((writer) => {
      writer.writeDuration(ticks);
    });
    assert.equal(
      OahuReader.decode(bytes, (reader) => reader.readDuration()),
      ticks,
    );
  }
  refuses((writer) => {
    writer.writeDuration(2n ** 63n);
  }, "long-range");
});

test("every component of a color must fit in one byte", () => {
  assert.equal(
    hex((writer) => {
      writer.writeColor({ red: 0, green: 255, blue: 1, alpha: 128 });
    }),
    "00ff0180",
  );
  for (const component of ["red", "green", "blue", "alpha"] as const) {
    for (const value of [-1, 256, 0.5, Number.NaN]) {
      refuses((writer) => {
        writer.writeColor({ red: 0, green: 0, blue: 0, alpha: 0, [component]: value });
      }, "color-range");
    }
  }
  refuses((writer) => {
    writer.writeColor(wrong(null));
  }, "wrong-type");
});

test("a bool, a double, a string and bytes must be of their types", () => {
  refuses((writer) => {
    writer.writeBool(wrong(1));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeDouble(wrong("1"));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeDouble(wrong(1n));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeString(wrong(1));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeBytes(wrong([1, 2]));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeBytes(wrong(new ArrayBuffer(2)));
  }, "wrong-type");
  refuses((writer) => {
    writer.writeList(wrong<string[]>("ab"), () => undefined);
  }, "wrong-type");
});

test("bytes round-trip at the lengths where the count grows", () => {
  for (const length of [0, 1, 127, 128, 16_383, 16_384, 70_000]) {
    const value = new Uint8Array(length).map((_, index) => index & 0xff);
    const bytes = OahuWriter.encode((writer) => {
      writer.writeBool(true);
      writer.writeBytes(value);
      writer.writeBool(false);
    });
    const read = OahuReader.decode(
      bytes,
      (reader) => [reader.readBool(), reader.readBytes(), reader.readBool()] as const,
    );
    assert.equal(read[0], true);
    assert.equal(toHex(read[1]), toHex(value));
    assert.equal(read[2], false);
  }
});

test("bytes are written from the window their array views", () => {
  const buffer = Uint8Array.of(9, 1, 2, 3, 9);
  assert.equal(
    hex((writer) => {
      writer.writeBytes(buffer.subarray(1, 4));
    }),
    "03010203",
  );
});

test("a message is exactly its bytes, however far the buffer grew", () => {
  const long = "x".repeat(10_000);
  const bytes = OahuWriter.encode((writer) => {
    writer.writeString(long);
    writer.writeInt(1);
  });
  assert.equal(bytes.length, 2 + 10_000 + 1);
  assert.equal(bytes.length, bytes.buffer.byteLength);
  assert.deepStrictEqual(
    OahuReader.decode(bytes, (reader) => [reader.readString(), reader.readInt()]),
    [long, 1],
  );
  assert.equal(OahuWriter.encode(() => undefined).length, 0);
});

test("null and undefined are both the absent value", () => {
  const write = (value: number | null | undefined) => (writer: OahuWriter) => {
    writer.writeNullable(value, (inner, present) => {
      inner.writeInt(present);
    });
  };
  assert.equal(hex(write(null)), "00");
  assert.equal(hex(write(undefined)), "00");
  assert.equal(hex(write(0)), "0100");
});

test("a codec refuses a value that is none of its type's", () => {
  refuses((writer) => {
    writer.refuseValue();
  }, "wrong-type");
  refuses((writer) => {
    writer.writeInt(1);
    try {
      writer.refuseValue();
    } catch {
      // The codec goes on as if the value had been written.
    }
    writer.writeInt(2);
  }, "wrong-type");
});

test("catching a refusal cannot complete the message", () => {
  refuses((writer) => {
    try {
      writer.writeInt(1.5);
    } catch {
      // The codec goes on as if the value had been written.
    }
    writer.writeInt(1);
  }, "not-an-integer");
  assert.throws(
    () =>
      OahuWriter.encode((writer) => {
        try {
          writer.writeIndex(2, 2);
        } catch {
          // As above.
        }
        writer.writeInt(1);
      }),
    (failure) =>
      failure instanceof OahuCodecError && failure.message === "An index must be below the number of values or cases.",
  );
});

test("an item codec's own failure leaves as it was thrown and the list is not completed", () => {
  const failure = new Error("a codec's own failure");
  assert.throws(
    () =>
      OahuWriter.encode((writer) => {
        try {
          writer.writeList([1, 2], () => {
            throw failure;
          });
        } catch {
          // The codec goes on.
        }
        writer.writeInt(1);
      }),
    (thrown) => thrown === failure,
  );
});

test("a composite left unfinished cannot be a message", () => {
  assert.throws(
    () =>
      OahuWriter.encode((writer) => {
        try {
          writer.nested(() => {
            throw new Error("left early");
          });
        } catch {
          // The codec goes on.
        }
      }),
    Error,
  );
});

test("a list item that writes no byte is a codec's mistake", () => {
  assert.throws(
    () =>
      OahuWriter.encode((writer) => {
        writer.writeList([1], () => undefined);
      }),
    (failure) => failure instanceof OahuCodecError && failure.message === "A list item must occupy at least one byte.",
  );
});

const clear: ListOp<string> = ListOp.clear();

test("a batch is written with its count, its tags and its rows", () => {
  const row = (writer: OahuWriter, value: string): void => {
    writer.writeString(value);
  };
  const operations = [clear, ListOp.insert(0, "a"), ListOp.replace(0, "a"), ListOp.move(0, 0), ListOp.remove(0)];
  const bytes = OahuWriter.encode((writer) => {
    writer.writeBatch(operations, (key) => key, row);
  });
  assert.equal(toHex(bytes), "05" + "04" + "00000161" + "03000161" + "020000" + "0100");
  assert.deepStrictEqual(
    OahuReader.decode(bytes, (reader) => reader.readBatch((item) => item.readString())),
    operations,
  );
});

test("a batch with no operation, a bad row key or a bad index is refused", () => {
  const row = (writer: OahuWriter, value: string): void => {
    writer.writeString(value);
  };
  const batch = (operations: ListOp<string>[]) => (writer: OahuWriter) => {
    writer.writeBatch(operations, (key) => key, row);
  };
  refuses(batch([]), "empty-batch");
  refuses(batch([ListOp.insert(0, "\u0000")]), "row-key");
  refuses(batch([ListOp.replace(0, "\ud800")]), "row-key");
  refuses(batch([ListOp.insert(-1, "a")]), "negative-count");
  refuses(batch([ListOp.remove(-1)]), "negative-count");
  refuses(batch([ListOp.move(0, 2 ** 31)]), "count-too-large");
  refuses(batch([ListOp.remove(0.5)]), "not-an-integer");
  assert.throws(() => OahuWriter.encode(batch([wrong({ kind: "swap" })])), OahuCodecError);
});

test("a key accessor cannot write to the writer that is asking for the key", () => {
  assert.throws(() =>
    OahuWriter.encode((writer) => {
      writer.writeBatch(
        [ListOp.insert(0, "a")],
        (key) => {
          writer.writeInt(1);
          return key;
        },
        (item, value) => {
          item.writeString(value);
        },
      );
    }),
  );
});

test("lists and batches written one after another read back in order", () => {
  const bytes = OahuWriter.encode((writer) => {
    writer.writeList([1, 2], (item, value) => {
      item.writeInt(value);
    });
    writer.writeBatch(
      [clear],
      (key) => key,
      (item, value) => {
        item.writeString(value);
      },
    );
    writer.writeList([], () => undefined);
    writer.writeList(["a"], (item, value) => {
      item.writeString(value);
    });
  });
  const read = OahuReader.decode(bytes, (reader) => [
    reader.readList((item) => item.readInt()),
    reader.readBatch((item) => item.readString()),
    reader.readList((item) => item.readBool()),
    reader.readList((item) => item.readString()),
  ]);
  assert.deepStrictEqual(read, [[1, 2], [ListOp.clear()], [], ["a"]]);
});

test("the depth limit refuses the 65th level", () => {
  const nest = (writer: OahuWriter, levels: number): void => {
    writer.nested(() => {
      if (levels > 1) nest(writer, levels - 1);
      else writer.writeBool(true);
    });
  };
  assert.equal(
    hex((writer) => {
      nest(writer, 64);
    }),
    "01",
  );
  refuses((writer) => {
    nest(writer, 65);
  }, "too-deep");
});

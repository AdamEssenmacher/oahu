import assert from "node:assert/strict";
import { test } from "node:test";
import {
  ListOp,
  OahuBatchError,
  OahuConnection,
  OahuWriter,
  subscribeKeyedList,
  type OahuKeyedList,
  type OahuReader,
} from "../src/index.js";
import { applyBatch } from "../src/keyedList.js";
import { fromHex } from "./support/files.js";
import { TestPort } from "./support/testPort.js";

interface Row {
  readonly key: string;
  readonly text: string;
}

const keyOf = (row: Row): string => row.key;
const readRow = (reader: OahuReader): Row =>
  reader.nested(() => ({ key: reader.readString(), text: reader.readString() }));
const writeRow = (writer: OahuWriter, row: Row): void => {
  writer.nested(() => {
    writer.writeString(row.key);
    writer.writeString(row.text);
  });
};
const row = (key: string, text = key.toUpperCase()): Row => ({ key, text });
const rows = (...keys: string[]): Row[] => keys.map((key) => row(key));
const keys = (list: readonly Row[]): string => list.map(keyOf).join("");

function batch(operations: readonly ListOp<Row>[]): Uint8Array {
  return OahuWriter.encode((writer) => {
    writer.writeBatch(operations, keyOf, writeRow);
  });
}

function replay(...initial: string[]): ListOp<Row>[] {
  return [ListOp.clear(), ...initial.map((key, index) => ListOp.insert(index, row(key)))];
}

function open(...initial: string[]): { port: TestPort; connection: OahuConnection; list: OahuKeyedList<Row> } {
  const port = new TestPort();
  port.onSubscribe = (stream) => {
    if (stream === 4) port.send(4, batch(replay(...initial)));
  };
  const connection = new OahuConnection(port);
  return { port, connection, list: subscribeKeyedList(connection, 4, keyOf, readRow) };
}

function rejected(
  previous: readonly Row[] | null,
  operations: ListOp<Row>[],
  position: number,
  size: number,
  reason: string,
): void {
  const before = previous === null ? null : [...previous];
  assert.throws(
    () => applyBatch(previous, operations, keyOf),
    (failure) => {
      assert.ok(failure instanceof OahuBatchError, String(failure));
      assert.equal(failure.message, `Batch operation at position ${position} failed with list size ${size}. ${reason}`);
      assert.equal(failure.position, position);
      assert.equal(failure.size, size);
      return true;
    },
  );
  assert.deepStrictEqual(previous, before);
}

test("each operation does what the contract says of it", () => {
  const start = rows("a", "b", "c");
  assert.equal(keys(applyBatch(start, [ListOp.insert(0, row("x"))], keyOf)), "xabc");
  assert.equal(keys(applyBatch(start, [ListOp.insert(3, row("x"))], keyOf)), "abcx");
  assert.equal(keys(applyBatch(start, [ListOp.remove(1)], keyOf)), "ac");
  // A move's destination is the row's index once it has been taken out.
  assert.equal(keys(applyBatch(start, [ListOp.move(0, 2)], keyOf)), "bca");
  assert.equal(keys(applyBatch(start, [ListOp.move(2, 0)], keyOf)), "cab");
  assert.equal(keys(applyBatch(start, [ListOp.move(1, 1)], keyOf)), "abc");
  assert.deepStrictEqual(applyBatch(start, [ListOp.replace(1, row("b", "new"))], keyOf), [
    row("a"),
    row("b", "new"),
    row("c"),
  ]);
  assert.equal(keys(applyBatch(start, [ListOp.clear()], keyOf)), "");
  assert.equal(keys(applyBatch(start, [ListOp.clear(), ListOp.insert(0, row("a"))], keyOf)), "a");
  assert.equal(keys(start), "abc");
});

test("every operation checks its indexes against the size where it applies", () => {
  const start = rows("a", "b");
  rejected(start, [ListOp.insert(3, row("x"))], 0, 2, "Insert index 3 is out of range.");
  rejected(start, [ListOp.remove(2)], 0, 2, "Remove index 2 is out of range.");
  rejected(start, [ListOp.move(2, 0)], 0, 2, "Move source 2 is out of range.");
  rejected(start, [ListOp.move(0, 2)], 0, 2, "Move destination 2 is out of range.");
  rejected(start, [ListOp.replace(2, row("a"))], 0, 2, "Replace index 2 is out of range.");
  rejected(start, [ListOp.remove(0), ListOp.remove(1)], 1, 1, "Remove index 1 is out of range.");
  rejected(start, [ListOp.insert(2, row("c")), ListOp.insert(4, row("d"))], 1, 3, "Insert index 4 is out of range.");
  rejected([], [ListOp.move(0, 0)], 0, 0, "Move source 0 is out of range.");
  // An index a decoded batch cannot hold is not echoed.
  rejected(start, [ListOp.remove(-1)], 0, 2, "Remove index -1 is out of range.");
  rejected(start, [ListOp.remove(0.5)], 0, 2, "Remove index given is out of range.");
});

test("a key is unique in the list, also when its first holder is removed later in the batch", () => {
  const start = rows("a", "b");
  rejected(start, [ListOp.insert(2, row("a", "again"))], 0, 2, "Insert repeats an existing key.");
  rejected(start, [ListOp.insert(2, row("a")), ListOp.remove(0)], 0, 2, "Insert repeats an existing key.");
  rejected(start, [ListOp.insert(0, row("x")), ListOp.insert(1, row("x"))], 1, 3, "Insert repeats an existing key.");
  // Removed first, the key is free again.
  assert.equal(keys(applyBatch(start, [ListOp.remove(0), ListOp.insert(1, row("a"))], keyOf)), "ba");
  assert.equal(keys(applyBatch(start, [ListOp.clear(), ListOp.insert(0, row("a"))], keyOf)), "a");
});

test("keys are compared by their code units, so distinct keys that look alike stay distinct", () => {
  // A composed and a decomposed e with acute accent, and two cases of one letter.
  const list = applyBatch(null, replay("\u00e9", "e\u0301", "k", "K"), keyOf);
  assert.equal(list.length, 4);
  rejected(list, [ListOp.replace(0, row("e\u0301"))], 0, 4, "Replace changes the row key.");
});

test("an insert's key is a valid row key", () => {
  rejected([], [ListOp.insert(0, row("a\u0000"))], 0, 0, "Insert has an invalid row key.");
  rejected([], [ListOp.insert(0, row("\ud800"))], 0, 0, "Insert has an invalid row key.");
  rejected([], [ListOp.insert(0, { key: 1 as unknown as string, text: "" })], 0, 0, "Insert has an invalid row key.");
  assert.equal(applyBatch([], [ListOp.insert(0, row(""))], keyOf).length, 1);
});

test("a replace keeps the row's key", () => {
  rejected(rows("a", "b"), [ListOp.replace(0, row("b"))], 0, 2, "Replace changes the row key.");
  rejected(rows("a", "b"), [ListOp.replace(0, row("c"))], 0, 2, "Replace changes the row key.");
});

test("a replay starts with a clear and inserts each row at the end", () => {
  assert.equal(keys(applyBatch(null, replay("a", "b", "c"), keyOf)), "abc");
  assert.equal(keys(applyBatch(null, [ListOp.clear()], keyOf)), "");
  rejected(null, [ListOp.insert(0, row("a"))], 0, 0, "Replay must start with Clear.");
  rejected(
    null,
    [ListOp.clear(), ListOp.insert(0, row("a")), ListOp.insert(0, row("b"))],
    2,
    1,
    "Replay must insert each row at the end.",
  );
  rejected(null, [ListOp.clear(), ListOp.clear()], 1, 0, "Replay must insert each row at the end.");
  rejected(
    null,
    [ListOp.clear(), ListOp.insert(0, row("a")), ListOp.remove(0)],
    2,
    1,
    "Replay must insert each row at the end.",
  );
  rejected(
    null,
    [ListOp.clear(), ListOp.insert(0, row("a")), ListOp.insert(1, row("a"))],
    2,
    1,
    "Insert repeats an existing key.",
  );
});

test("inserts at increasing indexes keep the rows between them, and a failing run reports the size it had reached", () => {
  const start = rows("a", "b", "c");
  assert.equal(
    keys(
      applyBatch(start, [ListOp.insert(0, row("x")), ListOp.insert(2, row("y")), ListOp.insert(5, row("z"))], keyOf),
    ),
    "xaybcz",
  );
  // Prepends, each at index 0, start a new run each time.
  assert.equal(
    keys(
      applyBatch(start, [ListOp.insert(0, row("x")), ListOp.insert(0, row("y")), ListOp.insert(0, row("z"))], keyOf),
    ),
    "zyxabc",
  );
  assert.equal(
    keys(applyBatch(start, [ListOp.insert(1, row("x")), ListOp.insert(2, row("y")), ListOp.remove(0)], keyOf)),
    "xybc",
  );
  rejected(
    start,
    [ListOp.insert(0, row("x")), ListOp.insert(2, row("y")), ListOp.insert(6, row("z"))],
    2,
    5,
    "Insert index 6 is out of range.",
  );
  rejected(start, [ListOp.insert(0, row("x")), ListOp.insert(2, row("x"))], 1, 4, "Insert repeats an existing key.");
});

// The rows a batch leaves, by the plainest reading of each operation, or null for a batch that is not valid.
function plainly(previous: readonly Row[], operations: readonly ListOp<Row>[]): Row[] | null {
  const list = [...previous];
  for (const operation of operations) {
    switch (operation.kind) {
      case "insert":
        if (
          operation.index < 0 ||
          operation.index > list.length ||
          list.some((other) => other.key === operation.item.key)
        )
          return null;
        list.splice(operation.index, 0, operation.item);
        break;
      case "remove":
        if (operation.index < 0 || operation.index >= list.length) return null;
        list.splice(operation.index, 1);
        break;
      case "move":
        if (operation.from < 0 || operation.from >= list.length || operation.to < 0 || operation.to >= list.length)
          return null;
        list.splice(operation.to, 0, ...list.splice(operation.from, 1));
        break;
      case "replace":
        if (operation.index < 0 || operation.index >= list.length || list[operation.index]!.key !== operation.item.key)
          return null;
        list[operation.index] = operation.item;
        break;
      case "clear":
        list.length = 0;
        break;
    }
  }
  return list;
}

test("random batches leave the rows the plainest reading of each operation leaves, or are rejected whole", () => {
  let state = 7;
  const next = (bound: number): number => {
    state = (Math.imul(state, 1664525) + 1013904223) >>> 0;
    return Math.floor((state / 0x100000000) * bound);
  };
  const alphabet = "abcdefghij";
  let accepted = 0;
  let refused = 0;
  for (let round = 0; round < 20_000; round++) {
    const previous = rows(...alphabet.split("").filter(() => next(3) === 0));
    const operations: ListOp<Row>[] = [];
    let size = previous.length;
    const count = 1 + next(7);
    for (let index = 0; index < count; index++) {
      // Mostly in range, and often an insert just after the one before, to build runs.
      const slack = next(12) === 0 ? 2 : 0;
      const last = operations[operations.length - 1];
      switch (next(10)) {
        case 0:
        case 1:
        case 2:
        case 3:
        case 4: {
          const at =
            last?.kind === "insert" && next(2) === 0
              ? Math.min(last.index + 1 + next(3), size + slack)
              : next(size + 1 + slack);
          operations.push(ListOp.insert(at, row(alphabet[next(alphabet.length)]!, `r${round}`)));
          size++;
          break;
        }
        case 5:
        case 6:
          operations.push(ListOp.remove(next(Math.max(size, 1) + slack)));
          size = Math.max(size - 1, 0);
          break;
        case 7:
          operations.push(ListOp.move(next(Math.max(size, 1) + slack), next(Math.max(size, 1) + slack)));
          break;
        case 8:
          operations.push(ListOp.replace(next(Math.max(size, 1)), row(alphabet[next(alphabet.length)]!, "replaced")));
          break;
        default:
          if (next(4) === 0) {
            operations.push(ListOp.clear());
            size = 0;
          }
      }
    }
    if (operations.length === 0) continue;
    const expected = plainly(previous, operations);
    const before = [...previous];
    let actual: Row[] | null;
    try {
      actual = applyBatch(previous, operations, keyOf);
    } catch (failure) {
      assert.ok(failure instanceof OahuBatchError, String(failure));
      actual = null;
    }
    assert.deepStrictEqual(actual, expected, JSON.stringify({ previous: keys(previous), operations }));
    assert.deepStrictEqual(previous, before);
    if (expected === null) refused++;
    else accepted++;
  }
  assert.ok(accepted > 3_000 && refused > 3_000, `${accepted} accepted and ${refused} refused`);
});

test("a list has its replayed rows when it is made, frozen, and each batch gives a new array", () => {
  const { port, list } = open("a", "b");
  const first = list.rows;
  assert.equal(keys(first), "ab");
  assert.equal(list.value, first);
  assert.ok(Object.isFrozen(first));
  let calls = 0;
  list.subscribe(() => calls++);
  port.send(4, batch([ListOp.insert(2, row("c")), ListOp.remove(0)]));
  assert.equal(calls, 1);
  assert.equal(keys(list.rows), "bc");
  assert.equal(keys(first), "ab");
  assert.notEqual(list.rows, first);
  assert.ok(Object.isFrozen(list.rows));
  assert.deepStrictEqual(port.faults, []);
});

test("an empty list replays as a clear alone", () => {
  const { list } = open();
  assert.deepStrictEqual([...list.rows], []);
});

test("a batch whose second operation is not valid reports once inside the delivery and publishes nothing", () => {
  const { port, list } = open("a", "b");
  const before = list.rows;
  let calls = 0;
  list.subscribe(() => calls++);
  list.onBatch(() => calls++);
  port.send(4, batch([ListOp.remove(0), ListOp.remove(5)]));
  assert.deepStrictEqual(port.faults, [
    "Stream 4 failed during delivery: Batch operation at position 1 failed with list size 1. Remove index 5 is out of range.",
  ]);
  assert.equal(list.rows, before);
  assert.equal(calls, 0);
  port.send(4, batch([ListOp.remove(0)]));
  assert.equal(list.rows, before);
});

test("a key that repeats is a fault that does not say the key", () => {
  const { port } = open("secret");
  port.send(4, batch([ListOp.insert(1, row("secret"))]));
  assert.deepStrictEqual(port.faults, [
    "Stream 4 failed during delivery: Batch operation at position 0 failed with list size 1. Insert repeats an existing key.",
  ]);
});

test("bytes that do not decode are reported before an operation that could not apply", () => {
  const { port } = open("a");
  // A remove out of range, then a tag no operation has.
  port.send(4, fromHex("02" + "0105" + "07"));
  assert.deepStrictEqual(port.faults, ["Stream 4 failed during delivery: tag-range at byte offset 3"]);
});

test("a batch listener receives each batch's operations with the rows they leave, also when the rows are equal", () => {
  const { port, list } = open("a");
  const seen: string[] = [];
  list.subscribe(() => seen.push(`rows ${keys(list.rows)}`));
  const remove = list.onBatch((operations, after) => {
    assert.equal(after, list.rows);
    seen.push(`${operations.map((operation) => operation.kind).join()} -> ${keys(after)}`);
  });
  port.send(4, batch([ListOp.remove(0), ListOp.insert(0, row("a"))]));
  port.send(4, batch([ListOp.insert(1, row("b"))]));
  remove();
  port.send(4, batch([ListOp.clear()]));
  assert.deepStrictEqual(seen, ["rows a", "remove,insert -> a", "rows ab", "insert -> ab", "rows "]);
});

test("a batch that arrives inside a listener is checked against the rows still waiting, and applied after it", () => {
  const { port, list } = open("a");
  const seen: string[] = [];
  list.subscribe(() => {
    const now = keys(list.rows);
    seen.push(`${now} starts`);
    if (now === "ab") {
      // Valid only against the rows of the batch before it, which has not been published yet.
      port.send(4, batch([ListOp.insert(2, row("c"))]));
      port.send(4, batch([ListOp.remove(2), ListOp.insert(0, row("d"))]));
      assert.equal(keys(list.rows), "ab");
    }
    seen.push(`${now} ends`);
  });
  port.send(4, batch([ListOp.insert(1, row("b"))]));
  assert.deepStrictEqual(seen, ["ab starts", "ab ends", "abc starts", "abc ends", "dab starts", "dab ends"]);
  assert.deepStrictEqual(port.faults, []);
});

test("a batch that is not valid against the rows still waiting faults inside its own sink call", () => {
  const { port, list } = open("a");
  const faultsInside: number[] = [];
  list.subscribe(() => {
    if (keys(list.rows) !== "ab") return;
    port.send(4, batch([ListOp.remove(1)]));
    // Index 1 is gone once the batch above is accepted.
    port.send(4, batch([ListOp.remove(1)]));
    faultsInside.push(port.faults.length);
  });
  port.send(4, batch([ListOp.insert(1, row("b"))]));
  assert.deepStrictEqual(faultsInside, [1]);
  assert.deepStrictEqual(port.faults, [
    "Stream 4 failed during delivery: Batch operation at position 0 failed with list size 1. Remove index 1 is out of range.",
  ]);
  // Nothing more is applied after a fault.
  assert.equal(keys(list.rows), "ab");
});

test("a listener of the rows that ends the subscription stops the batch listener", () => {
  const { port, connection, list } = open("a");
  list.subscribe(() => {
    connection.unsubscribe(4);
  });
  list.onBatch(() => assert.fail("heard"));
  port.send(4, batch([ListOp.insert(1, row("b"))]));
  assert.equal(keys(list.rows), "ab");
  assert.deepStrictEqual(port.faults, []);
});

test("a list whose replay is missing is a fault, and the port is called no more", () => {
  const port = new TestPort();
  const connection = new OahuConnection(port);
  assert.throws(
    () => subscribeKeyedList(connection, 4, keyOf, readRow),
    /Stream 4 received no current value during subscribe\./,
  );
  assert.deepStrictEqual(port.faults, ["Stream 4 received no current value during subscribe."]);
  assert.deepStrictEqual(port.log, ["subscribe 4"]);
});

test("a replay that is not a replay is a fault", () => {
  for (const [operations, reason] of [
    [
      [ListOp.insert(0, row("a"))],
      "Batch operation at position 0 failed with list size 0. Replay must start with Clear.",
    ],
    [
      [ListOp.clear(), ListOp.insert(0, row("a")), ListOp.insert(0, row("b"))],
      "Batch operation at position 2 failed with list size 1. Replay must insert each row at the end.",
    ],
  ] as const) {
    const port = new TestPort();
    port.onSubscribe = () => {
      port.send(4, batch(operations));
    };
    const connection = new OahuConnection(port);
    assert.throws(() => subscribeKeyedList(connection, 4, keyOf, readRow));
    assert.deepStrictEqual(port.faults, [`Stream 4 failed during delivery: ${reason}`]);
  }
});

test("a list keeps its rows once the screen has closed", () => {
  const { port, connection, list } = open("a");
  connection.close();
  port.send(4, batch([ListOp.clear()]));
  assert.equal(keys(list.rows), "a");
});

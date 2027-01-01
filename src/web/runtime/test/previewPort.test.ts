import assert from "node:assert/strict";
import { test } from "node:test";
import {
  ListOp,
  OahuConnection,
  OahuPreviewPort,
  subscribeEditable,
  subscribeEvents,
  subscribeKeyedList,
  subscribeState,
  type OahuReader,
  type OahuWriter,
} from "../src/index.js";
import { doubleFromBits, toHex } from "./support/files.js";
import { settle } from "./support/testPort.js";

const readInt = (reader: OahuReader): number => reader.readInt();
const writeInt = (writer: OahuWriter, value: number): void => {
  writer.writeInt(value);
};
const readDouble = (reader: OahuReader): number => reader.readDouble();
const int = (value: number) => (writer: OahuWriter) => {
  writer.writeInt(value);
};
const double = (value: number) => (writer: OahuWriter) => {
  writer.writeDouble(value);
};

interface Row {
  readonly key: string;
  readonly rank: number;
}

const keyOf = (row: Row): string => row.key;
const readRow = (reader: OahuReader): Row =>
  reader.nested(() => ({ key: reader.readString(), rank: reader.readInt() }));
const writeRow = (writer: OahuWriter, row: Row): void => {
  writer.nested(() => {
    writer.writeString(row.key);
    writer.writeInt(row.rank);
  });
};
const row = (key: string, rank = 0): Row => ({ key, rank });
const keys = (list: readonly Row[]): string => list.map(keyOf).join("");

test("a screen reads its seeds, edits and announces through the connection a host's port would have", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  port.setState(1, int(10));
  port.setList(4, [row("a"), row("b")], keyOf, readRow, writeRow);
  port.onEdit(0, 1, readInt, writeInt, (proposed) => Math.min(proposed, 99));
  port.onMethod(2, (reader) => {
    const by = reader.readInt();
    return () => {
      port.setState(0, int(1 + by));
      port.publish(2, int(by));
      port.updateList<Row>(4, [ListOp.insert(2, row("c", by))]);
    };
  });

  const connection = new OahuConnection(port);
  const level = subscribeState(connection, 0, readInt);
  const title = subscribeEditable(connection, 1, 0, readInt, writeInt);
  const notices = subscribeEvents(connection, 2, readInt);
  const entries = subscribeKeyedList(connection, 4, keyOf, readRow);
  assert.equal(port.liveSubscriptions, 4);
  assert.equal(level.value, 1);
  assert.equal(title.value, 10);
  assert.equal(keys(entries.rows), "ab");

  const heard: number[] = [];
  notices.listen((value) => heard.push(value));
  title.set(500);
  assert.equal(title.value, 99);
  connection.call(2, int(5));
  assert.equal(level.value, 6);
  assert.deepStrictEqual(heard, [5]);
  assert.deepStrictEqual([...entries.rows], [row("a"), row("b"), row("c", 5)]);
  assert.deepStrictEqual(
    port.calls.map((call) => `${call.member} ${toHex(call.argument)}`),
    ["0 e807", "2 0a"],
  );
  assert.equal(port.reportedFault, null);

  connection.close();
  assert.equal(port.liveSubscriptions, 0);
  assert.throws(() => {
    port.setState(0, int(2));
  }, /The preview screen is closed\./);
});

test("an edit member with no settle accepts the proposal, and returning the current value refuses it", () => {
  const port = new OahuPreviewPort();
  port.setState(1, int(10));
  port.onEdit(0, 1, readInt, writeInt);
  const connection = new OahuConnection(port);
  const title = subscribeEditable(connection, 1, 0, readInt, writeInt);
  let changes = 0;
  title.subscribe(() => changes++);
  title.set(11);
  assert.equal(title.value, 11);
  port.onEdit(0, 1, readInt, writeInt, () => 11);
  title.set(12);
  assert.equal(title.value, 11);
  assert.equal(changes, 1);
});

test("subscribing a state or a list that was never seeded is a fault of the screen", () => {
  const port = new OahuPreviewPort();
  const connection = new OahuConnection(port);
  assert.throws(() => subscribeState(connection, 0, readInt), /Stream 0 received no current value during subscribe\./);
  assert.equal(port.reportedFault, "Stream 0 received no current value during subscribe.");
  assert.ok(connection.isClosed);
  // The port then throws the fault from every call.
  assert.throws(() => {
    port.setState(0, int(1));
  }, /Stream 0 received no current value during subscribe\./);
});

test("an events stream no one subscribed can still be seeded as a state", () => {
  const port = new OahuPreviewPort();
  let wrote = 0;
  port.publish(0, () => wrote++);
  // An occurrence no one hears is not even written.
  assert.equal(wrote, 0);
  port.setState(0, int(3));
  const connection = new OahuConnection(port);
  assert.equal(subscribeState(connection, 0, readInt).value, 3);
});

test("a state set to its current value publishes nothing, and several changes in one call are one message", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  port.onMethod(1, () => () => {
    port.setState(0, int(2));
    port.setState(0, int(3));
  });
  port.onMethod(2, () => () => {
    port.setState(0, int(9));
    port.setState(0, int(3));
  });
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readInt);
  const seen: number[] = [];
  state.subscribe(() => seen.push(state.value));
  port.setState(0, int(1));
  assert.deepStrictEqual(seen, []);
  connection.call(1);
  assert.deepStrictEqual(seen, [3]);
  // A change and its reversal are none.
  connection.call(2);
  assert.deepStrictEqual(seen, [3]);
});

test("doubles compare as the contract compares them: a NaN equals every NaN, and the two zeros are equal", () => {
  const port = new OahuPreviewPort();
  port.setState(0, double(Number.NaN));
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readDouble);
  let changes = 0;
  state.subscribe(() => changes++);
  port.setState(0, double(doubleFromBits("fff8000000000001")));
  assert.equal(changes, 0);
  port.setState(0, double(-0));
  assert.equal(changes, 1);
  // The equal value publishes nothing, so the screen keeps the sign of the zero it was given.
  port.setState(0, double(0));
  assert.equal(changes, 1);
  assert.ok(Object.is(state.value, -0));
  port.setState(0, double(Number.MIN_VALUE));
  assert.equal(changes, 2);
});

test("a double inside a record compares the same way, and the bytes around it as bytes", () => {
  const port = new OahuPreviewPort();
  const pair = (label: string, ratio: number) => (writer: OahuWriter) => {
    writer.nested(() => {
      writer.writeString(label);
      writer.writeDouble(ratio);
      writer.writeInt(1);
    });
  };
  port.setState(0, pair("a", 0));
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, (reader) =>
    reader.nested(() => [reader.readString(), reader.readDouble(), reader.readInt()] as const),
  );
  let changes = 0;
  state.subscribe(() => changes++);
  port.setState(0, pair("a", -0));
  assert.equal(changes, 0);
  port.setState(0, pair("b", -0));
  assert.equal(changes, 1);
  assert.equal(state.value[0], "b");
  port.setState(0, pair("b", 1));
  assert.equal(changes, 2);
});

test("strings compare by the value written, so a lone surrogate and U+FFFD are different values with equal bytes", () => {
  const port = new OahuPreviewPort();
  const string = (value: string) => (writer: OahuWriter) => {
    writer.writeString(value);
  };
  port.setState(0, string("\ud800"));
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, (reader) => reader.readString());
  assert.equal(state.value, "\ufffd");
  let changes = 0;
  state.subscribe(() => changes++);
  port.setState(0, string("\ud800"));
  assert.equal(changes, 0);
  port.setState(0, string("\ufffd"));
  assert.equal(changes, 1);
  assert.equal(state.value, "\ufffd");
});

test("a member with no handler is recorded and does nothing", () => {
  const port = new OahuPreviewPort();
  const connection = new OahuConnection(port);
  connection.call(7, int(1));
  connection.call(8);
  const calls = port.calls;
  assert.deepStrictEqual(
    calls.map((call) => `${call.member} ${toHex(call.argument)}`),
    ["7 02", "8 "],
  );
});

test("what a handler throws is a reported failure, and the screen hears nothing of it", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  const failure = new Error("the view model's");
  port.onMethod(1, () => () => {
    port.setState(0, int(2));
    throw failure;
  });
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readInt);
  connection.call(1);
  // What the method changed before it threw still reaches the screen.
  assert.equal(state.value, 2);
  assert.deepStrictEqual(port.reportedFailures, [failure]);
  assert.equal(port.reportedFault, null);
});

test("an argument that does not decode stops the preview before the action", () => {
  const port = new OahuPreviewPort();
  port.onMethod(1, (reader) => {
    reader.readInt();
    return () => assert.fail("the action ran");
  });
  const connection = new OahuConnection(port);
  assert.throws(() => {
    connection.call(1);
  }, /Member 1 failed during argument decoding: varuint-truncated at byte offset 0/);
  assert.equal(port.reportedFault, "Member 1 failed during argument decoding: varuint-truncated at byte offset 0");
  assert.ok(connection.isClosed);
});

test("an argument reader cannot enter the port", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  port.onMethod(1, () => {
    try {
      port.setState(0, int(2));
    } catch {
      // A reader that catches the refusal still cannot go on.
    }
    return () => assert.fail("the action ran");
  });
  const connection = new OahuConnection(port);
  assert.throws(() => {
    connection.call(1);
  }, /Cannot enter the preview port while decoding member 1\./);
});

test("a writer of a published value cannot call a member", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  const connection = new OahuConnection(port);
  subscribeState(connection, 0, readInt);
  assert.throws(() => {
    port.setState(0, (writer) => {
      writer.writeInt(2);
      connection.call(1);
    });
  }, /Cannot enter the preview port while publishing stream 0\./);
});

test("an awaited call completes when its handler returns, and a cancel is ignored", async () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  port.onMethod(3, () => () => {
    port.setState(0, int(2));
  });
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readInt);
  const abort = new AbortController();
  const call = connection.callAwaited(3, undefined, abort.signal);
  assert.equal(state.value, 2);
  abort.abort();
  await call;
  await settle();
  port.cancel(1);
  assert.equal(port.reportedFault, null);
  assert.deepStrictEqual(
    port.calls.map((made) => made.member),
    [3],
  );
});

test("a fault is recorded inside the delivery, and a closed preview lets the screen go", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readInt);
  state.subscribe(() => {
    throw new TypeError("a listener's");
  });
  assert.throws(() => {
    port.setState(0, int(2));
  }, /Stream 0 failed during delivery: TypeError/);
  assert.equal(port.reportedFault, "Stream 0 failed during delivery: TypeError");
  assert.ok(connection.isClosed);
  connection.close();
  assert.equal(port.liveSubscriptions, 0);
});

test("a preview port belongs to one screen", () => {
  const port = new OahuPreviewPort();
  new OahuConnection(port);
  assert.throws(() => new OahuConnection(port), /A preview port belongs to one screen\./);
});

test("a list's replay reflects the changes made before, during and between subscriptions", () => {
  const port = new OahuPreviewPort();
  port.setList(4, [row("a")], keyOf, readRow, writeRow);
  port.updateList<Row>(4, [ListOp.insert(1, row("b"))]);
  const connection = new OahuConnection(port);
  const first = subscribeKeyedList(connection, 4, keyOf, readRow);
  assert.equal(keys(first.rows), "ab");
  port.updateList<Row>(4, [ListOp.move(0, 1)]);
  assert.equal(keys(first.rows), "ba");
  connection.unsubscribe(4);
  port.updateList<Row>(4, [ListOp.remove(0)]);
  assert.equal(keys(first.rows), "ba");
  assert.equal(keys(subscribeKeyedList(connection, 4, keyOf, readRow).rows), "a");
});

test("the list changes of one call reach the screen as one batch", () => {
  const port = new OahuPreviewPort();
  port.setList(4, [row("a")], keyOf, readRow, writeRow);
  port.onMethod(1, () => () => {
    port.updateList<Row>(4, [ListOp.insert(1, row("b"))]);
    port.updateList<Row>(4, [ListOp.insert(2, row("c")), ListOp.remove(0)]);
  });
  const connection = new OahuConnection(port);
  const list = subscribeKeyedList(connection, 4, keyOf, readRow);
  const batches: string[] = [];
  list.onBatch((operations, rows) =>
    batches.push(`${operations.map((operation) => operation.kind).join()} -> ${keys(rows)}`),
  );
  connection.call(1);
  assert.deepStrictEqual(batches, ["insert,insert,remove -> bc"]);
});

test("setting a subscribed list replaces its rows as one batch", () => {
  const port = new OahuPreviewPort();
  port.setList(4, [row("a")], keyOf, readRow, writeRow);
  const connection = new OahuConnection(port);
  const list = subscribeKeyedList(connection, 4, keyOf, readRow);
  const batches: string[] = [];
  list.onBatch((operations) => batches.push(operations.map((operation) => operation.kind).join()));
  port.setList(4, [row("x"), row("y")], keyOf, readRow, writeRow);
  assert.equal(keys(list.rows), "xy");
  assert.deepStrictEqual(batches, ["clear,insert,insert"]);
});

test("a batch that breaks a rule throws and changes nothing, here or in a later replay", () => {
  const port = new OahuPreviewPort();
  port.setList(4, [row("a")], keyOf, readRow, writeRow);
  const connection = new OahuConnection(port);
  const list = subscribeKeyedList(connection, 4, keyOf, readRow);
  assert.throws(() => {
    port.updateList<Row>(4, [ListOp.remove(3)]);
  }, /Remove index 3 is out of range\./);
  assert.throws(() => {
    port.updateList<Row>(4, [ListOp.insert(1, row("a"))]);
  }, /Insert repeats an existing key\./);
  assert.throws(() => {
    port.setList(4, [row("x"), row("x")], keyOf, readRow, writeRow);
  }, /Insert repeats an existing key\./);
  assert.equal(keys(list.rows), "a");
  assert.equal(port.reportedFault, null);
  port.updateList<Row>(4, []);
  connection.unsubscribe(4);
  assert.equal(keys(subscribeKeyedList(connection, 4, keyOf, readRow).rows), "a");
});

test("an update of a stream that is not a seeded list says what the stream is", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  const connection = new OahuConnection(port);
  subscribeEvents(connection, 2, readInt);
  const update = (stream: number) => () => {
    port.updateList<Row>(stream, [ListOp.clear()]);
  };
  assert.throws(update(0), /Stream 0 is a state, so it has a value, not rows\./);
  assert.throws(update(2), /Stream 2 is a subscribed events stream, so it has occurrences, not rows\./);
  assert.throws(update(4), /Stream 4 has no rows to update: give its rows with setList first\./);
  assert.throws(() => {
    port.setState(2, int(1));
  }, /Stream 2 is not state\./);
  assert.throws(() => {
    port.setList(0, [], keyOf, readRow, writeRow);
  }, /Stream 0 is not a list\./);
});

test("a method and a listener that feed each other without end stop at the limit of rounds", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(0));
  let next = 0;
  port.onMethod(1, () => () => {
    port.setState(0, int(++next));
  });
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readInt);
  state.subscribe(() => {
    connection.call(1);
  });
  assert.throws(() => {
    connection.call(1);
  }, /Preview feedback exceeded 100 rounds on stream 0\./);
  assert.equal(port.reportedFault, "Preview feedback exceeded 100 rounds on stream 0.");
});

test("a replay made while another message is applied waits, and the model still has its value", () => {
  const port = new OahuPreviewPort();
  port.setState(0, int(1));
  port.setState(1, int(5));
  const connection = new OahuConnection(port);
  const first = subscribeState(connection, 0, readInt);
  const opened: number[] = [];
  first.subscribe(() => {
    opened.push(subscribeState(connection, 1, readInt).value);
  });
  port.setState(0, int(2));
  assert.deepStrictEqual(opened, [5]);
  assert.equal(port.reportedFault, null);
});

import assert from "node:assert/strict";
import { test } from "node:test";
import {
  EVENT_CAPACITY,
  OahuConnection,
  subscribeEditable,
  subscribeEvents,
  subscribeState,
  type OahuReader,
  type OahuWriter,
} from "../src/index.js";
import { fromHex } from "./support/files.js";
import { TestPort } from "./support/testPort.js";

const readInt = (reader: OahuReader): number => reader.readInt();
const writeInt = (writer: OahuWriter, value: number): void => {
  writer.writeInt(value);
};
const readNullable = (reader: OahuReader): number | null => reader.readNullable(readInt);

function open(replay: Readonly<Record<number, number>> = {}): { port: TestPort; connection: OahuConnection } {
  const port = new TestPort();
  port.replayInts(replay);
  return { port, connection: new OahuConnection(port) };
}

test("a state has its replayed value when it is made, and each later value tells its listeners", () => {
  const { port, connection } = open({ 0: 5 });
  const state = subscribeState(connection, 0, readInt);
  assert.equal(state.value, 5);
  const seen: number[] = [];
  const remove = state.subscribe(() => seen.push(state.value));
  port.sendInt(0, 6);
  port.sendInt(0, 6);
  assert.deepStrictEqual(seen, [6, 6]);
  remove();
  remove();
  port.sendInt(0, 7);
  assert.deepStrictEqual(seen, [6, 6]);
  assert.equal(state.value, 7);
  connection.close();
  port.sendInt(0, 8);
  assert.equal(state.value, 7);
});

test("null is a real current value", () => {
  const port = new TestPort();
  port.onSubscribe = () => {
    port.send(0, fromHex("00"));
  };
  const connection = new OahuConnection(port);
  const state = subscribeState(connection, 0, readNullable);
  assert.equal(state.value, null);
  port.send(0, fromHex("0102"));
  assert.equal(state.value, 1);
  port.send(0, fromHex("00"));
  assert.equal(state.value, null);
  assert.deepStrictEqual(port.faults, []);
});

test("a state's subscribe can be passed on without the state", () => {
  const { port, connection } = open({ 0: 5 });
  const state = subscribeState(connection, 0, readInt);
  const { subscribe } = state;
  let calls = 0;
  subscribe(() => calls++);
  port.sendInt(0, 6);
  assert.equal(calls, 1);
});

test("a listener removed while the listeners are called is not called, and one added is first called next time", () => {
  const { port, connection } = open({ 0: 0 });
  const state = subscribeState(connection, 0, readInt);
  const seen: string[] = [];
  const removeSecond: { remove: () => void } = { remove: () => undefined };
  state.subscribe(() => {
    seen.push("first");
    removeSecond.remove();
    state.subscribe(() => seen.push("added"));
  });
  removeSecond.remove = state.subscribe(() => seen.push("second"));
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, ["first"]);
  port.sendInt(0, 2);
  assert.deepStrictEqual(seen, ["first", "first", "added"]);
});

test("a listener sees a value that arrives during its call only after it returns", () => {
  const { port, connection } = open({ 0: 0 });
  const state = subscribeState(connection, 0, readInt);
  const seen: string[] = [];
  state.subscribe(() => {
    const value = state.value;
    seen.push(`${value} starts`);
    if (value === 1) {
      port.sendInt(0, 2);
      assert.equal(state.value, 1);
    }
    seen.push(`${value} ends`);
  });
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, ["1 starts", "1 ends", "2 starts", "2 ends"]);
});

test("a state or an editable whose replay is missing is a fault, and the port is called no more", () => {
  for (const kind of ["state", "editable"] as const) {
    const { port, connection } = open({ 1: 1 });
    subscribeState(connection, 1, readInt);
    assert.throws(
      () =>
        kind === "state"
          ? subscribeState(connection, 0, readInt)
          : subscribeEditable(connection, 0, 2, readInt, writeInt),
      /Stream 0 received no current value during subscribe\./,
    );
    assert.deepStrictEqual(port.faults, ["Stream 0 received no current value during subscribe."]);
    assert.deepStrictEqual(port.log, ["subscribe 1", "subscribe 0"]);
  }
});

test("bad bytes cannot replace a value that was already replayed", () => {
  const { port, connection } = open({ 0: 5 });
  const state = subscribeState(connection, 0, readInt);
  let calls = 0;
  state.subscribe(() => calls++);
  port.send(0, fromHex("80"));
  assert.equal(state.value, 5);
  assert.equal(calls, 0);
  assert.equal(port.faults.length, 1);
});

test("a state listener that throws is a fault, and the state keeps the value it was given", () => {
  const { port, connection } = open({ 0: 5 });
  const state = subscribeState(connection, 0, readInt);
  state.subscribe(() => {
    throw new Error("a listener's");
  });
  port.sendInt(0, 6);
  assert.deepStrictEqual(port.faults, ["Stream 0 failed during delivery: Error"]);
  assert.equal(state.value, 6);
});

test("an editable sends every proposal, equal ones included, and only publishes the exporter's answer", () => {
  const { port, connection } = open({ 1: 5 });
  const editable = subscribeEditable(connection, 1, 0, readInt, writeInt);
  const seen: number[] = [];
  editable.subscribe(() => seen.push(editable.value));
  editable.set(5);
  editable.set(9);
  // The exporter has not answered, so the editable still gives what it last settled on.
  assert.equal(editable.value, 5);
  assert.deepStrictEqual(port.log, ["subscribe 1", "run 0 0a", "run 0 12"]);
  port.onRun = () => {
    port.sendInt(1, 8);
  };
  editable.set(9);
  // The answer was applied before set returned.
  assert.equal(editable.value, 8);
  assert.deepStrictEqual(seen, [8]);
});

test("a proposal made inside a listener keeps the old value until the enclosing delivery has applied", () => {
  const { port, connection } = open({ 1: 0 });
  const editable = subscribeEditable(connection, 1, 0, readInt, writeInt);
  port.onRun = () => {
    port.sendInt(1, 2);
  };
  const seen: string[] = [];
  editable.subscribe(() => {
    const value = editable.value;
    if (value === 1) {
      editable.set(2);
      seen.push(`inside: ${editable.value}`);
    }
    seen.push(`applied: ${value}`);
  });
  port.sendInt(1, 1);
  assert.deepStrictEqual(seen, ["inside: 1", "applied: 1", "applied: 2"]);
});

test("an editable's set can be passed on without the editable, and is ignored once the screen closed", () => {
  const { port, connection } = open({ 1: 5 });
  const { set } = subscribeEditable(connection, 1, 0, readInt, writeInt);
  set(1);
  connection.close();
  set(2);
  assert.deepStrictEqual(port.log, ["subscribe 1", "run 0 02", "unsubscribe 1"]);
});

test("a detached editable cannot propose, before or after its stream is opened again", () => {
  const { port, connection } = open({ 1: 5 });
  const old = subscribeEditable(connection, 1, 0, readInt, writeInt);
  connection.unsubscribe(1);
  old.set(1);
  const next = subscribeEditable(connection, 1, 0, readInt, writeInt);
  old.set(2);
  next.set(3);
  port.sendInt(1, 6);
  assert.equal(old.value, 5);
  assert.equal(next.value, 6);
  assert.deepStrictEqual(port.log, ["subscribe 1", "unsubscribe 1", "subscribe 1", "run 0 06"]);
});

test("the first listener of events receives what arrived since the subscribe, before listen returns", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  port.sendInt(2, 1);
  port.sendInt(2, 1);
  port.sendInt(2, 2);
  const first: number[] = [];
  events.listen((value) => first.push(value));
  assert.deepStrictEqual(first, [1, 1, 2]);
  // A later listener receives only what arrives after it started.
  const later: number[] = [];
  events.listen((value) => later.push(value));
  port.sendInt(2, 3);
  assert.deepStrictEqual(first, [1, 1, 2, 3]);
  assert.deepStrictEqual(later, [3]);
});

test("events keep the newest 64 for the first listener", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  for (let value = 0; value < EVENT_CAPACITY + 6; value++) port.sendInt(2, value);
  const seen: number[] = [];
  events.listen((value) => seen.push(value));
  assert.equal(seen.length, EVENT_CAPACITY);
  assert.equal(seen[0], 6);
  assert.equal(seen[EVENT_CAPACITY - 1], EVENT_CAPACITY + 5);
});

test("once the first listener has started, an occurrence no one listens to is dropped", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  const seen: number[] = [];
  const remove = events.listen((value) => seen.push(value));
  port.sendInt(2, 1);
  remove();
  port.sendInt(2, 2);
  events.listen((value) => seen.push(value));
  port.sendInt(2, 3);
  assert.deepStrictEqual(seen, [1, 3]);
});

test("an events stream of no value hands out undefined once for each occurrence", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 3, () => undefined);
  let count = 0;
  events.listen((value) => {
    assert.equal(value, undefined);
    count++;
  });
  port.send(3, new Uint8Array(0));
  port.send(3, new Uint8Array(0));
  assert.equal(count, 2);
  port.send(3, fromHex("00"));
  assert.deepStrictEqual(port.faults, ["Stream 3 failed during delivery: leftover-bytes at byte offset 0"]);
});

test("an occurrence that arrives during a listener waits for every listener, in the same order for both", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  const seen: string[] = [];
  events.listen((value) => {
    seen.push(`a${value}`);
    if (value === 1) port.sendInt(2, 2);
  });
  events.listen((value) => seen.push(`b${value}`));
  port.sendInt(2, 1);
  assert.deepStrictEqual(seen, ["a1", "b1", "a2", "b2"]);
});

test("a first listener that closes the screen hears no more of what was kept", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  for (const value of [1, 2, 3]) port.sendInt(2, value);
  const seen: number[] = [];
  events.listen((value) => {
    seen.push(value);
    connection.close();
  });
  assert.deepStrictEqual(seen, [1]);
  // An ended stream takes no listener.
  events.listen(() => assert.fail("heard"))();
});

test("closing the screen ends the events: what waits for a first listener is discarded", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  port.sendInt(2, 1);
  connection.close();
  events.listen(() => assert.fail("heard"));
});

test("closing from a listener finishes the occurrence being handed out", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  const seen: string[] = [];
  events.listen((value) => {
    seen.push(`a${value}`);
    connection.close();
  });
  events.listen((value) => seen.push(`b${value}`));
  port.sendInt(2, 1);
  port.sendInt(2, 2);
  assert.deepStrictEqual(seen, ["a1", "b1"]);
});

test("an events listener that throws while an occurrence is applied is a fault", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  events.listen(() => {
    throw new Error("a listener's");
  });
  port.sendInt(2, 1);
  assert.deepStrictEqual(port.faults, ["Stream 2 failed during delivery: Error"]);
});

test("a first listener that throws on what was kept is not left listening", () => {
  const { port, connection } = open();
  const events = subscribeEvents(connection, 2, readInt);
  port.sendInt(2, 1);
  const failure = new Error("a listener's");
  let calls = 0;
  assert.throws(
    () =>
      events.listen(() => {
        calls++;
        throw failure;
      }),
    (thrown) => thrown === failure,
  );
  port.sendInt(2, 2);
  assert.equal(calls, 1);
  assert.deepStrictEqual(port.faults, []);
});

test("unsubscribing events discards what was kept and lets the stream open afresh", () => {
  const { port, connection } = open();
  const old = subscribeEvents(connection, 2, readInt);
  port.sendInt(2, 1);
  connection.unsubscribe(2);
  old.listen(() => assert.fail("heard"));
  const next = subscribeEvents(connection, 2, readInt);
  port.sendInt(2, 2);
  const seen: number[] = [];
  next.listen((value) => seen.push(value));
  assert.deepStrictEqual(seen, [2]);
});

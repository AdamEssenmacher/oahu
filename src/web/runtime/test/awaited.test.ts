import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuConnection, type OahuReader } from "../src/index.js";
import { settle, TestPort } from "./support/testPort.js";

const readInt = (reader: OahuReader): number => reader.readInt();

function open(): { port: TestPort; connection: OahuConnection } {
  const port = new TestPort();
  return { port, connection: new OahuConnection(port) };
}

// "waiting", "fulfilled" or what the promise rejected with, once the microtasks queued now have run.
async function stateOf(promise: Promise<void>): Promise<unknown> {
  let state: unknown = "waiting";
  promise.then(
    () => {
      state = "fulfilled";
    },
    (failure: unknown) => {
      state = failure;
    },
  );
  await settle();
  return state;
}

test("a call the port answers true for returns without a completion", async () => {
  const { port, connection } = open();
  port.onRunAwaited = () => true;
  await connection.callAwaited(3, (writer) => {
    writer.writeInt(1);
  });
  assert.deepStrictEqual(port.log, ["await 3 #1 02"]);
  // The call is not waiting, so a completion for it is a fault.
  port.complete(1);
  assert.deepStrictEqual(port.faults, ["Call 1 completed, but no call with that id is waiting."]);
});

test("the member runs before callAwaited returns", () => {
  const { port, connection } = open();
  void connection.callAwaited(3);
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
});

test("a call the port answers false for waits for its own completion", async () => {
  const { port, connection } = open();
  const first = connection.callAwaited(3);
  const second = connection.callAwaited(3);
  assert.equal(await stateOf(first), "waiting");
  port.complete(2);
  assert.equal(await stateOf(second), "fulfilled");
  assert.equal(await stateOf(first), "waiting");
  port.complete(1);
  assert.equal(await stateOf(first), "fulfilled");
  assert.deepStrictEqual(port.faults, []);
});

test("what arrived before the completion is there when the call returns, and the awaiting code runs later", async () => {
  const { port, connection } = open();
  const seen: string[] = [];
  connection.subscribe(0, readInt, (value) => seen.push(`value ${value}`));
  const call = connection.callAwaited(3).then(() => seen.push("returned"));
  port.sendInt(0, 1);
  port.complete(1);
  seen.push("the completion's sink call returned");
  await call;
  assert.deepStrictEqual(seen, ["value 1", "the completion's sink call returned", "returned"]);
});

test("ids count from one and are never reused", async () => {
  const { port, connection } = open();
  port.onRunAwaited = (_member, call) => call !== 2;
  await connection.callAwaited(3);
  void connection.callAwaited(3);
  await connection.callAwaited(4);
  connection.call(4);
  await connection.callAwaited(3);
  assert.deepStrictEqual(port.log, ["await 3 #1", "await 3 #2", "await 4 #3", "run 4", "await 3 #4"]);
});

test("close returns every waiting call once, and a later completion is ignored", async () => {
  const { port, connection } = open();
  const order: number[] = [];
  const calls = [1, 2, 3].map((id) => connection.callAwaited(3).then(() => order.push(id)));
  connection.close();
  // The awaiting code goes on after the close has finished, in the order the calls were made.
  assert.deepStrictEqual(order, []);
  await Promise.all(calls);
  assert.deepStrictEqual(order, [1, 2, 3]);
  port.complete(1);
  assert.deepStrictEqual(port.faults, []);
});

test("a call after the close returns at once and does not reach the port", async () => {
  const { port, connection } = open();
  connection.close();
  await connection.callAwaited(3, () => assert.fail("the writer ran"));
  assert.deepStrictEqual(port.log, []);
});

test("a writer that is refused rejects the call before the port", async () => {
  const { port, connection } = open();
  await assert.rejects(
    connection.callAwaited(3, (writer) => {
      writer.writeInt(0.5);
    }),
    /not-an-integer/,
  );
  assert.deepStrictEqual(port.log, []);
  // The id was not used.
  void connection.callAwaited(3);
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
});

test("a writer that closes the screen sends nothing and the call returns", async () => {
  const { port, connection } = open();
  await connection.callAwaited(3, () => {
    connection.close();
  });
  assert.deepStrictEqual(port.log, []);
});

test("a second completion of one call is a fault", async () => {
  const { port, connection } = open();
  const call = connection.callAwaited(3);
  port.complete(1);
  port.complete(1);
  await call;
  assert.deepStrictEqual(port.faults, ["Call 1 completed, but no call with that id is waiting."]);
});

test("a completion for a call that was never made is a fault, and the waiting calls return", async () => {
  const { port, connection } = open();
  const call = connection.callAwaited(3);
  port.complete(7);
  assert.deepStrictEqual(port.faults, ["Call 7 completed, but no call with that id is waiting."]);
  assert.equal(await stateOf(call), "fulfilled");
});

test("the port may complete the call inside the call that runs it", async () => {
  const { port, connection } = open();
  port.onRunAwaited = (_member, call) => {
    port.complete(call);
    return false;
  };
  assert.equal(await stateOf(connection.callAwaited(3)), "fulfilled");
  assert.deepStrictEqual(port.faults, []);
});

test("the port may close the screen inside the call that runs it", async () => {
  const { port, connection } = open();
  port.onRunAwaited = () => {
    connection.close();
    return false;
  };
  assert.equal(await stateOf(connection.callAwaited(3)), "fulfilled");
});

test("a port that throws rejects the call, leaves nothing waiting and keeps the id used", async () => {
  const { port, connection } = open();
  const failure = new Error("the port's");
  port.onRunAwaited = () => {
    throw failure;
  };
  await assert.rejects(connection.callAwaited(3), (thrown) => thrown === failure);
  port.onRunAwaited = () => false;
  const next = connection.callAwaited(3);
  assert.deepStrictEqual(port.log, ["await 3 #1", "await 3 #2"]);
  port.complete(1);
  assert.deepStrictEqual(port.faults, ["Call 1 completed, but no call with that id is waiting."]);
  assert.equal(await stateOf(next), "fulfilled");
});

test("a port that throws something that is not an Error rejects with an Error that holds it", async () => {
  const { port, connection } = open();
  port.onRunAwaited = () => {
    // eslint-disable-next-line @typescript-eslint/only-throw-error -- A port may throw anything.
    throw "a string";
  };
  await assert.rejects(connection.callAwaited(3), (thrown) => thrown instanceof Error && thrown.cause === "a string");
});

test("aborting asks the port to cancel once, in a later turn, and the call goes on waiting", async () => {
  const { port, connection } = open();
  const abort = new AbortController();
  const call = connection.callAwaited(3, undefined, abort.signal);
  const reason = new Error("the user left");
  abort.abort(reason);
  // Not inside the abort.
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
  assert.equal(await stateOf(call), "waiting");
  assert.deepStrictEqual(port.log, ["await 3 #1", "cancel #1"]);
  abort.abort();
  await settle();
  assert.deepStrictEqual(port.log, ["await 3 #1", "cancel #1"]);
  // The view model decides when its work ends. The call then rejects with the signal's reason.
  port.complete(1);
  assert.equal(await stateOf(call), reason);
  assert.deepStrictEqual(port.faults, []);
});

test("a signal that was already aborted still runs the member, then cancels it", async () => {
  const { port, connection } = open();
  const call = connection.callAwaited(3, undefined, AbortSignal.abort());
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
  assert.equal(await stateOf(call), "waiting");
  assert.deepStrictEqual(port.log, ["await 3 #1", "cancel #1"]);
  connection.close();
  const state = await stateOf(call);
  assert.ok(state instanceof Error && state.name === "AbortError", String(state));
});

test("a call that did not wait has nothing to cancel and fulfils", async () => {
  const { port, connection } = open();
  port.onRunAwaited = () => true;
  const abort = new AbortController();
  const call = connection.callAwaited(3, undefined, abort.signal);
  abort.abort();
  assert.equal(await stateOf(call), "fulfilled");
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
});

test("a cancel whose call ended before its turn sends nothing", async () => {
  const { port, connection } = open();
  const abort = new AbortController();
  const call = connection.callAwaited(3, undefined, abort.signal);
  abort.abort();
  port.complete(1);
  assert.ok((await stateOf(call)) instanceof Error);
  assert.deepStrictEqual(port.log, ["await 3 #1"]);
});

test("an abort after the call ended, before its code went on, is ignored", async () => {
  for (const ending of ["complete", "close"] as const) {
    const { port, connection } = open();
    const abort = new AbortController();
    const call = connection.callAwaited(3, undefined, abort.signal);
    if (ending === "complete") port.complete(1);
    else connection.close();
    // In the same task: the code that awaits the call has not gone on yet.
    abort.abort(new Error("too late"));
    assert.equal(await stateOf(call), "fulfilled", ending);
    assert.deepStrictEqual(port.log, ["await 3 #1"], ending);
    assert.deepStrictEqual(port.faults, []);
  }
});

test("only the cancelled call's id is sent", async () => {
  const { port, connection } = open();
  const abort = new AbortController();
  void connection.callAwaited(3);
  const second = connection.callAwaited(3, undefined, abort.signal);
  void connection.callAwaited(3);
  abort.abort();
  await settle();
  assert.deepStrictEqual(port.log.slice(3), ["cancel #2"]);
  connection.close();
  await assert.rejects(second);
});

test("the port may complete the call, or close the screen, inside the cancel", async () => {
  for (const ending of ["complete", "close"] as const) {
    const { port, connection } = open();
    port.onCancel = (call) => {
      if (ending === "complete") port.complete(call);
      else connection.close();
    };
    const abort = new AbortController();
    const call = connection.callAwaited(3, undefined, abort.signal);
    abort.abort();
    assert.ok((await stateOf(call)) instanceof Error, ending);
    assert.deepStrictEqual(port.faults, []);
  }
});

test("a port whose cancel throws is a fault, and the waiting calls return", async () => {
  const { port, connection } = open();
  port.onCancel = () => {
    throw new TypeError("the port's");
  };
  const abort = new AbortController();
  const other = connection.callAwaited(3);
  const call = connection.callAwaited(3, undefined, abort.signal);
  abort.abort();
  assert.ok((await stateOf(call)) instanceof Error);
  assert.equal(await stateOf(other), "fulfilled");
  assert.deepStrictEqual(port.faults, ["Call 2 failed during cancel: TypeError"]);
});

test("a call that returned stops listening to its signal", async () => {
  const { port, connection } = open();
  let listeners = 0;
  const signal = {
    aborted: false,
    addEventListener: () => {
      listeners++;
    },
    removeEventListener: () => {
      listeners--;
    },
  };
  const call = connection.callAwaited(3, undefined, signal);
  assert.equal(listeners, 1);
  port.complete(1);
  await call;
  assert.equal(listeners, 0);
});

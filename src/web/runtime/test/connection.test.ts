import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuConnection, type OahuReader } from "../src/index.js";
import { fromHex, toHex } from "./support/files.js";
import { TestPort } from "./support/testPort.js";

const readInt = (reader: OahuReader): number => reader.readInt();

function open(): { port: TestPort; connection: OahuConnection } {
  const port = new TestPort();
  return { port, connection: new OahuConnection(port) };
}

test("one sink routes a replay and every occurrence, equal ones included", () => {
  const { port, connection } = open();
  port.replayInts({ 0: 5 });
  const seen: string[] = [];
  connection.subscribe(0, readInt, (value) => seen.push(`0:${value}`));
  connection.subscribe(1, readInt, (value) => seen.push(`1:${value}`));
  port.sendInt(1, 7);
  port.sendInt(1, 7);
  port.sendInt(0, 6);
  assert.deepStrictEqual(seen, ["0:5", "1:7", "1:7", "0:6"]);
  assert.deepStrictEqual(port.log, ["subscribe 0", "subscribe 1"]);
  assert.deepStrictEqual(port.faults, []);
});

test("a message for a stream that was never subscribed is one fault, and nothing is delivered afterwards", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  connection.subscribe(0, readInt, (value) => seen.push(value));
  port.sendInt(3, 1);
  port.sendInt(3, 1);
  port.sendInt(0, 1);
  assert.deepStrictEqual(port.faults, ["Received a message for unsubscribed stream 3."]);
  assert.deepStrictEqual(seen, []);
  assert.ok(connection.isClosed);
});

test("bytes that do not decode, or bytes left over, fault inside the sink call with the cause", () => {
  for (const [hex, cause] of [
    ["80", "varuint-truncated at byte offset 0"],
    ["0200", "leftover-bytes at byte offset 1"],
  ] as const) {
    const { port, connection } = open();
    const seen: number[] = [];
    connection.subscribe(0, readInt, (value) => seen.push(value));
    port.send(0, fromHex(hex));
    assert.deepStrictEqual(port.faults, [`Stream 0 failed during delivery: ${cause}`]);
    port.sendInt(0, 1);
    assert.deepStrictEqual(seen, []);
    connection.call(1);
    assert.deepStrictEqual(port.log, ["subscribe 0"]);
  }
});

test("a message that is not bytes faults before anything is applied", () => {
  const { port, connection } = open();
  connection.subscribe(0, readInt, () => assert.fail("applied"));
  port.send(0, null as unknown as Uint8Array);
  assert.deepStrictEqual(port.faults, ["Stream 0 arrived without its message's bytes."]);
});

test("a handler that throws is a fault that names the failure's kind and not its message", () => {
  const { port, connection } = open();
  connection.subscribe(0, readInt, () => {
    throw new RangeError("a row's private text");
  });
  // The failure does not unwind into the port.
  port.sendInt(0, 1);
  assert.deepStrictEqual(port.faults, ["Stream 0 failed during delivery: RangeError"]);
});

test("a handler that closes the screen and then throws still faults once", () => {
  const { port, connection } = open();
  connection.subscribe(0, readInt, () => {
    connection.close();
    throw new Error("after the close");
  });
  port.sendInt(0, 1);
  assert.equal(port.faults.length, 1);
  assert.deepStrictEqual(port.log, ["subscribe 0", "unsubscribe 0"]);
});

test("a message that arrives while another is applied waits for it, across streams", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  connection.subscribe(0, readInt, (value) => {
    seen.push(`0:${value} starts`);
    if (value === 1) {
      port.sendInt(1, 10);
      port.sendInt(0, 2);
    }
    seen.push(`0:${value} ends`);
  });
  connection.subscribe(1, readInt, (value) => {
    seen.push(`1:${value} starts`);
    if (value === 10) port.sendInt(1, 11);
    seen.push(`1:${value} ends`);
  });
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, [
    "0:1 starts",
    "0:1 ends",
    "1:10 starts",
    "1:10 ends",
    "0:2 starts",
    "0:2 ends",
    "1:11 starts",
    "1:11 ends",
  ]);
});

test("a member called while a message is applied runs at once, and what it changes waits", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  port.onRun = () => {
    seen.push("member runs");
    port.sendInt(0, 2);
  };
  connection.subscribe(0, readInt, (value) => {
    seen.push(`${value} starts`);
    if (value === 1) connection.call(4);
    seen.push(`${value} ends`);
  });
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, ["1 starts", "member runs", "1 ends", "2 starts", "2 ends"]);
});

test("what a member changes has been applied when the call returns", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  port.onRun = () => {
    port.sendInt(0, 1);
    port.sendInt(0, 2);
  };
  connection.subscribe(0, readInt, (value) => seen.push(value));
  connection.call(4);
  assert.deepStrictEqual(seen, [1, 2]);
});

test("closing inside an apply drops the messages that wait", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  connection.subscribe(0, readInt, (value) => {
    seen.push(value);
    port.sendInt(0, value + 1);
    port.sendInt(1, 100);
    connection.close();
  });
  connection.subscribe(1, readInt, (value) => seen.push(value));
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, [1]);
  assert.deepStrictEqual(port.faults, []);
});

test("unsubscribing inside an apply drops that stream's waiting messages only", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  connection.subscribe(0, readInt, (value) => {
    seen.push(`0:${value}`);
    port.sendInt(1, 100);
    port.sendInt(0, 2);
    port.sendInt(1, 101);
    connection.unsubscribe(0);
  });
  connection.subscribe(1, readInt, (value) => seen.push(`1:${value}`));
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, ["0:1", "1:100", "1:101"]);
  assert.deepStrictEqual(port.faults, []);
});

test("a stream opened again inside an apply gets its replay and not the old waiting message", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  connection.subscribe(0, readInt, (value) => {
    seen.push(`first:${value}`);
    port.sendInt(0, 2);
    connection.unsubscribe(0);
    port.onSubscribe = () => {
      port.sendInt(0, 3);
    };
    connection.subscribe(0, readInt, (again) => seen.push(`second:${again}`));
  });
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, ["first:1", "second:3"]);
});

test("a waiting apply that throws faults with its own stream", () => {
  const { port, connection } = open();
  connection.subscribe(0, readInt, () => {
    port.sendInt(1, 1);
  });
  connection.subscribe(1, readInt, () => {
    throw new Error("later");
  });
  port.sendInt(0, 1);
  assert.deepStrictEqual(port.faults, ["Stream 1 failed during delivery: Error"]);
});

test("a handler that sends to itself without end faults at the limit of one delivery", () => {
  const { port, connection } = open();
  let applied = 0;
  connection.subscribe(0, readInt, () => {
    applied++;
    port.sendInt(0, 1);
  });
  port.sendInt(0, 1);
  assert.equal(applied, 1_000_000);
  assert.deepStrictEqual(port.faults, ["Stream 0 exceeded the limit of 1,000,000 messages applied in one delivery."]);
});

test("a large nested burst below the limit is applied in arrival order", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  connection.subscribe(0, readInt, (value) => {
    seen.push(value);
    if (value === 0) for (let next = 1; next <= 50_000; next++) port.sendInt(0, next);
  });
  port.sendInt(0, 0);
  assert.equal(seen.length, 50_001);
  assert.ok(seen.every((value, index) => value === index));
  assert.deepStrictEqual(port.faults, []);
});

test("a second subscription of a stream is refused and leaves the first", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  connection.subscribe(0, readInt, (value) => seen.push(value));
  assert.throws(() => {
    connection.subscribe(0, readInt, () => assert.fail("replaced"));
  }, /Stream 0 already has a subscription\./);
  port.sendInt(0, 1);
  assert.deepStrictEqual(seen, [1]);
  assert.deepStrictEqual(port.log, ["subscribe 0"]);
});

test("a stream that promises a current value and gets none is a fault, and the port is called no more", () => {
  const { port, connection } = open();
  connection.subscribe(1, readInt, () => undefined);
  assert.throws(() => {
    connection.openSubscription(
      0,
      readInt,
      (value) => value,
      () => undefined,
      { requiresReplay: true },
    );
  }, /Stream 0 received no current value during subscribe\./);
  assert.deepStrictEqual(port.faults, ["Stream 0 received no current value during subscribe."]);
  // A faulted screen detaches nothing: a host ended the app inside the report.
  assert.deepStrictEqual(port.log, ["subscribe 1", "subscribe 0"]);
  assert.ok(connection.isClosed);
});

test("a port that throws from its subscribe closes the screen, and its failure is the one that leaves", () => {
  const { port, connection } = open();
  let ended = 0;
  connection.openSubscription(
    1,
    readInt,
    (value) => value,
    () => undefined,
    { finish: () => ended++ },
  );
  const failure = new Error("the port's");
  port.onSubscribe = () => {
    throw failure;
  };
  port.onUnsubscribe = (stream) => {
    if (stream === 1) throw new Error("a detach's");
  };
  assert.throws(
    () => {
      connection.subscribe(0, readInt, () => undefined);
    },
    (thrown) => thrown === failure,
  );
  assert.equal(ended, 1);
  assert.deepStrictEqual(port.log, ["subscribe 1", "subscribe 0", "unsubscribe 1", "unsubscribe 0"]);
  assert.ok(connection.isClosed);
});

test("a replay that replaces its own stream keeps the replacement and leaves the screen open", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  let replaced = false;
  port.onSubscribe = () => {
    port.sendInt(0, replaced ? 2 : 1);
  };
  assert.throws(() => {
    connection.openSubscription(
      0,
      readInt,
      (value) => value,
      (value) => {
        seen.push(`first:${value}`);
        replaced = true;
        connection.unsubscribe(0);
        connection.openSubscription(
          0,
          readInt,
          (again) => again,
          (again) => seen.push(`second:${again}`),
          { requiresReplay: true },
        );
      },
      { requiresReplay: true },
    );
  }, /Stream 0 was replaced during replay\./);
  assert.ok(!connection.isClosed);
  port.sendInt(0, 3);
  assert.deepStrictEqual(seen, ["first:1", "second:2", "second:3"]);
});

test("a replay that ends its stream, or closes the screen, fails the open and closes the screen", () => {
  for (const ending of ["unsubscribe", "close"] as const) {
    const { port, connection } = open();
    port.replayInts({ 0: 1 });
    assert.throws(
      () => {
        connection.openSubscription(
          0,
          readInt,
          (value) => value,
          () => {
            if (ending === "close") connection.close();
            else connection.unsubscribe(0);
          },
          { requiresReplay: true },
        );
      },
      ending === "close"
        ? /Stream 0 could not start\. The screen closed during replay\./
        : /Stream 0 could not start\. The subscription ended during replay\./,
    );
    assert.ok(connection.isClosed);
    assert.deepStrictEqual(port.faults, []);
    assert.deepStrictEqual(port.log, ["subscribe 0", "unsubscribe 0"]);
  }
});

test("a failed unsubscribe reserves the stream, stops its handler and its edits, and can be retried", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  let ended = 0;
  connection.openSubscription(
    0,
    readInt,
    (value) => value,
    (value) => seen.push(value),
    { finish: () => ended++ },
  );
  const propose = connection.bindEdit<number>(0, 2, (writer, value) => {
    writer.writeInt(value);
  });
  const failure = new Error("the port's");
  port.onUnsubscribe = () => {
    throw failure;
  };
  assert.throws(
    () => {
      connection.unsubscribe(0);
    },
    (thrown) => thrown === failure,
  );
  assert.equal(ended, 1);
  // A delivery for the reserved stream is dropped, and is no fault.
  port.sendInt(0, 1);
  propose(1);
  assert.equal(seen.length, 0);
  assert.equal(port.faults.length, 0);
  assert.throws(() => {
    connection.subscribe(0, readInt, () => undefined);
  }, /Stream 0 is pending detach\./);
  assert.throws(() => connection.bindEdit<number>(0, 2, () => undefined), /Stream 0 is pending detach\./);
  port.onUnsubscribe = () => undefined;
  connection.unsubscribe(0);
  assert.equal(ended, 1);
  connection.subscribe(0, readInt, (value) => seen.push(value));
  port.sendInt(0, 2);
  // The edit was bound to the subscription that ended.
  propose(3);
  assert.deepStrictEqual(seen, [2]);
  assert.deepStrictEqual(port.log, ["subscribe 0", "unsubscribe 0", "unsubscribe 0", "subscribe 0"]);
});

test("close ends every subscription and detaches every stream in order, even when some fail", () => {
  const { port, connection } = open();
  const ended: number[] = [];
  const failures = [new Error("finish 0"), new Error("detach 1")];
  for (const stream of [0, 1, 2]) {
    connection.openSubscription(
      stream,
      readInt,
      (value) => value,
      () => undefined,
      {
        finish: () => {
          ended.push(stream);
          if (stream === 0) throw failures[0]!;
        },
      },
    );
  }
  port.onUnsubscribe = (stream) => {
    if (stream === 1) throw failures[1]!;
  };
  assert.throws(
    () => {
      connection.close();
    },
    (thrown) =>
      thrown instanceof AggregateError &&
      thrown.errors.length === 2 &&
      thrown.errors[0] === failures[0] &&
      thrown.errors[1] === failures[1],
  );
  assert.deepStrictEqual(ended, [0, 1, 2]);
  assert.deepStrictEqual(port.log.slice(3), ["unsubscribe 0", "unsubscribe 1", "unsubscribe 2"]);
  assert.ok(connection.isClosed);
  // Another close retries only the stream still to detach, and ends nothing twice.
  port.onUnsubscribe = () => undefined;
  connection.close();
  assert.deepStrictEqual(port.log.slice(6), ["unsubscribe 1"]);
  connection.close();
  assert.deepStrictEqual(port.log.length, 7);
  assert.deepStrictEqual(ended, [0, 1, 2]);
});

test("a close with one failure throws that failure", () => {
  const { port, connection } = open();
  connection.subscribe(0, readInt, () => undefined);
  const failure = new Error("the port's");
  port.onUnsubscribe = () => {
    throw failure;
  };
  assert.throws(
    () => {
      connection.close();
    },
    (thrown) => thrown === failure,
  );
});

test("a close inside a close leaves the first in charge", () => {
  const { port, connection } = open();
  connection.openSubscription(
    0,
    readInt,
    (value) => value,
    () => undefined,
    {
      finish: () => {
        connection.close();
      },
    },
  );
  connection.subscribe(1, readInt, () => undefined);
  port.onUnsubscribe = () => {
    connection.close();
  };
  connection.close();
  assert.deepStrictEqual(port.log, ["subscribe 0", "subscribe 1", "unsubscribe 0", "unsubscribe 1"]);
});

test("after a close nothing is delivered, no member runs and nothing can subscribe", () => {
  const { port, connection } = open();
  const seen: number[] = [];
  connection.subscribe(0, readInt, (value) => seen.push(value));
  const propose = connection.bindEdit<number>(0, 2, (writer, value) => {
    writer.writeInt(value);
  });
  connection.close();
  port.sendInt(0, 1);
  port.sendInt(9, 1);
  port.complete(9);
  connection.call(1);
  propose(1);
  connection.unsubscribe(0);
  assert.deepStrictEqual(seen, []);
  assert.deepStrictEqual(port.faults, []);
  assert.deepStrictEqual(port.log, ["subscribe 0", "unsubscribe 0"]);
  assert.throws(() => {
    connection.subscribe(1, readInt, () => undefined);
  }, /Cannot subscribe after the screen closed\./);
});

test("an unsubscribe after a fault ends the subscription without calling the port", () => {
  const { port, connection } = open();
  let ended = 0;
  connection.openSubscription(
    0,
    readInt,
    (value) => value,
    () => undefined,
    { finish: () => ended++ },
  );
  port.sendInt(5, 1);
  assert.equal(port.faults.length, 1);
  connection.unsubscribe(0);
  connection.unsubscribe(0);
  connection.close();
  assert.equal(ended, 1);
  assert.deepStrictEqual(port.log, ["subscribe 0"]);
});

test("a member's argument is the bytes its writer wrote, and no bytes without one", () => {
  const { port, connection } = open();
  connection.call(1);
  connection.call(2, (writer) => {
    writer.writeInt(-1);
    writer.writeString("a");
  });
  assert.deepStrictEqual(port.log, ["run 1", "run 2 010161"]);
});

test("a writer that is refused, or that closes the screen, sends no call", () => {
  const { port, connection } = open();
  assert.throws(() => {
    connection.call(1, (writer) => {
      writer.writeInt(0.5);
    });
  });
  connection.call(1, (writer) => {
    writer.writeInt(1);
    connection.close();
  });
  assert.deepStrictEqual(port.log, []);
});

test("a nested call leaves the outer call's argument as it was", () => {
  const { port, connection } = open();
  const seen: string[] = [];
  port.onRun = (member, argument) => {
    const before = toHex(argument);
    if (member === 1)
      connection.call(2, (writer) => {
        writer.writeString("inner");
      });
    seen.push(`${member}: ${before} then ${toHex(argument)}`);
  };
  connection.call(1, (writer) => {
    writer.writeString("outer");
  });
  assert.deepStrictEqual(seen, ["2: 05696e6e6572 then 05696e6e6572", "1: 056f75746572 then 056f75746572"]);
});

test("a bound edit needs a subscription to bind to", () => {
  const { connection } = open();
  assert.throws(
    () => connection.bindEdit<number>(0, 2, () => undefined),
    /Stream 0 has no subscription to bind an edit to\./,
  );
});

import assert from "node:assert/strict";
import { readdirSync } from "node:fs";
import { test } from "node:test";
import { EVENT_CAPACITY, OahuWriter, type OahuPort, type OahuSink } from "@oahu/runtime";
import {
  array,
  conformance,
  fromHex,
  integer,
  object,
  readJson,
  text,
  toHex,
  type Json,
  type JsonObject,
} from "./support/files.js";
import { Entry } from "../generated/sessions/Entry.js";
import { Notice } from "../generated/sessions/Notice.js";
import { screens } from "../generated/sessions/oahu/screens.js";
import { Reading } from "../generated/sessions/Reading.js";
import { SessionViewModel } from "../generated/sessions/SessionViewModel.js";
import { Shade } from "../generated/sessions/Shade.js";
import { settle, TestPort } from "./support/testPort.js";
import { VectorCodec } from "./support/vectorCodec.js";

// Plays each recorded session of tests/conformance/sessions, read in place, through the model the TypeScript emitter
// generated of the sessions contract, which is checked in under generated/sessions,
// on a port that stands in for the exporter, as that folder's README says a player checks a file. The set of sessions
// is the folder's .json files: the run fails if it has none.
const known: Readonly<Record<string, readonly string[]>> = {
  "to-csharp": ["subscribe", "unsubscribe", "call", "close"],
  "to-native": ["message"],
  native: ["collect"],
  "view-model": ["change"],
};

const folder = conformance("sessions");
const names = readdirSync(folder)
  .filter((name) => name.endsWith(".json"))
  .sort();

test("the folder has sessions", () => {
  assert.ok(names.length > 0, `The folder ${folder} holds no session files.`);
});

for (const name of names) {
  const session = readSession(name);

  test(`${name}: the hash is the generated model's`, () => {
    // The model carries the hash of the signature it was generated from, which a host compares with the exporter's.
    assert.equal(SessionViewModel.contract, "SessionViewModel");
    assert.equal(SessionViewModel.contractHash, session.hash);
    assert.equal(screens.SessionViewModel, SessionViewModel);
  });

  test(`${name}: the model plays the session`, () => {
    new Player(session).play();
  });
}

interface Session {
  readonly name: string;
  readonly hash: string;
  readonly signature: readonly string[];
  readonly kinds: ReadonlyMap<number, string>;
  readonly codec: VectorCodec;
  readonly steps: readonly Step[];
}

interface Step {
  readonly index: number;
  readonly direction: string;
  readonly action: string;
  readonly inside: number | null;
  readonly stream: number | null;
  readonly member: number | null;
  readonly bytes: Uint8Array;
  readonly value: Json | undefined;
  // The rows a keyed list holds after the message.
  readonly rows: readonly Entry[] | null;
  // The index in the batch of the first operation a runtime refuses, for a batch it must refuse whole.
  readonly refused: number | null;
}

function readSession(name: string): Session {
  const root = object(readJson(conformance("sessions", name)), name);
  assert.equal(
    root["format"],
    1,
    `${name}: format ${JSON.stringify(root["format"])} is not 1, the one version this player knows.`,
  );
  assert.equal(root["contract"], "SessionViewModel", `${name}: the contract is another.`);
  const kinds = new Map<number, string>();
  for (const entry of array(root["streams"], "streams")) {
    const stream = object(entry, "a stream");
    kinds.set(integer(stream["number"], "a stream's number"), text(stream["kind"], "a stream's kind"));
  }
  const steps = array(root["steps"], "steps").map((entry, index) => {
    const step = readStep(object(entry, `step ${index}`));
    assert.equal(step.index, index, `${name}: step ${index} is numbered ${step.index}.`);
    return step;
  });
  return {
    name,
    hash: text(root["hash"], "hash"),
    signature: array(root["signature"], "signature").map((line) => text(line, "a signature line")),
    kinds,
    codec: new VectorCodec(root["types"]),
    steps,
  };
}

function readStep(json: JsonObject): Step {
  const index = integer(json["step"], "a step's index");
  const direction = text(json["direction"], `the direction of step ${index}`);
  const action = text(json["action"], `the action of step ${index}`);
  assert.ok(known[direction]?.includes(action), `Step ${index} has a kind no player knows: ${direction} ${action}.`);
  const optional = (field: string): number | null =>
    json[field] === undefined || json[field] === null ? null : integer(json[field], `${field} of step ${index}`);
  return {
    index,
    direction,
    action,
    inside: optional("inside"),
    stream: optional("stream"),
    member: optional("member"),
    bytes: fromHex(json["hex"] === undefined ? "" : text(json["hex"], `the hex of step ${index}`)),
    value: json["value"],
    rows: json["rows"] === undefined ? null : array(json["rows"], "rows").map(entry),
    refused:
      json["refused"] === undefined
        ? null
        : integer(object(json["refused"], "refused")["operation"], `the refused operation of step ${index}`),
  };
}

function entry(json: Json): Entry {
  const fields = object(json, "a row");
  return {
    key: text(fields["Key"], "Key"),
    text: text(fields["Text"], "Text"),
    rank: integer(fields["Rank"], "Rank"),
  };
}

// An enum's value is its name in lower camel case, which for the contract's two is the name in lower case.
function shade(name: string): Shade {
  const value = Shade.values.find((candidate) => candidate === name.toLowerCase());
  assert.ok(value !== undefined, `${name} is no Shade.`);
  return value;
}

function entryJson(row: Entry): Json {
  return { Key: row.key, Text: row.text, Rank: row.rank };
}

interface Collector {
  readonly step: Step;
  readonly first: boolean;
  readonly received: string[];
}

/**
 * Stands in for the exporter:
 * - The player drives each top-level step, which is inside nothing: it opens the model at the first subscribe,
 *   delivers a message, makes a call, starts a collector or closes the model.
 * - The port answers each port call the model makes by the step it expects next, and runs the steps inside it before
 *   it returns: a subscribe's or a call's messages, and a delivery's calls, which it makes the model run while the
 *   delivery is the running step.
 * - A message's value is checked as soon as the model has applied it, before any step inside it runs. During the
 *   opening the model is not built yet, so each stream's last value there is checked once the opening ends.
 * - A collector is a listener of an events stream. The first of a stream must receive every message of the stream
 *   since the subscribe, which holds while at most 64 of them come before its collect step, the newest 64 the runtime
 *   keeps for it. A later one must receive only the messages sent after its collect step.
 * - A fault the model reports fails the run, unless the step is a batch the file says a runtime refuses.
 */
class Player implements OahuPort {
  private readonly steps: readonly Step[];
  private next = 0;
  private readonly running: Step[] = [];
  private sink: OahuSink | null = null;
  private model: SessionViewModel | null = null;
  private close: () => void = () => undefined;
  // The checks of the opening's messages, the last of each stream, which run once the model is built.
  private readonly openingChecks = new Map<number, () => void>();
  private readonly faults: string[] = [];
  private faultsAllowed = 0;
  private readonly collectors: Collector[] = [];

  constructor(
    private readonly session: Session,
    private readonly probing = false,
  ) {
    this.steps = session.steps;
  }

  play(): void {
    for (let step = this.steps[this.next]; step !== undefined; step = this.steps[this.next]) {
      switch (step.action) {
        case "subscribe":
          // A model subscribes every stream as it opens, in the order of their numbers.
          assert.equal(this.model, null, `Step ${step.index} subscribes after the model opened.`);
          ({ model: this.model, close: this.close } = SessionViewModel.open(this));
          break;
        case "message":
          this.deliver(this.expect("message"));
          break;
        case "call":
          this.call(step);
          assert.ok(this.next > step.index, `The model did not run the call of step ${step.index}.`);
          break;
        case "close": {
          this.opened();
          this.within(this.expect("close"), () => {
            this.close();
          });
          break;
        }
        case "collect":
          this.collect(this.expect("collect"));
          break;
        case "change":
          this.expect("change");
          break;
        default:
          assert.fail(
            `Step ${step.index} is a ${step.direction} ${step.action} inside nothing, which the player does not drive.`,
          );
      }
      assert.equal(this.running.length, 0);
      for (const check of this.openingChecks.values()) check();
      this.openingChecks.clear();
      assert.ok(
        this.faults.length <= this.faultsAllowed,
        `The model reported a fault at step ${step.index}: ${this.faults[this.faults.length - 1] ?? ""}`,
      );
    }
    for (const collector of this.collectors) {
      const from = collector.step;
      const sent = this.steps
        .filter(
          (step) =>
            step.action === "message" && step.stream === from.stream && (collector.first || step.index > from.index),
        )
        .map((step) => toHex(step.bytes));
      assert.deepStrictEqual(
        collector.received,
        sent,
        `the events the ${collector.first ? "first" : "later"} collector of stream ${from.stream} from step ${from.index} received`,
      );
    }
  }

  private opened(): SessionViewModel {
    assert.ok(this.model !== null, "The model has not opened.");
    return this.model;
  }

  // The next step, which must be of this kind, of this stream or member if one is given, and inside the step running
  // now.
  private expect(action: string, stream: number | null = null, member: number | null = null): Step {
    const asked =
      action + (stream === null ? "" : ` of stream ${stream}`) + (member === null ? "" : ` of member ${member}`);
    const step = this.steps[this.next];
    assert.ok(step !== undefined, `The model made a port call (${asked}) after the session ended.`);
    assert.ok(
      step.action === action &&
        (stream === null || step.stream === stream) &&
        (member === null || step.member === member),
      `Step ${step.index} is ${described(step)}, but the model made a port call: ${asked}.`,
    );
    const inside = this.running[this.running.length - 1]?.index ?? null;
    assert.equal(step.inside, inside, `Step ${step.index} is inside ${step.inside}, but arrived inside ${inside}.`);
    this.next++;
    return step;
  }

  // Runs `action` as `step`, then each step inside it that the port does not answer, and checks none is left.
  private within(step: Step, action: () => void = () => undefined): void {
    this.running.push(step);
    try {
      action();
      for (let inner = this.steps[this.next]; inner?.inside === step.index; inner = this.steps[this.next]) {
        if (inner.action === "message") {
          this.deliver(this.expect("message"));
        } else if (inner.action === "call") {
          // A call inside a delivery: the port makes the model run it before the delivery returns.
          assert.equal(
            step.action,
            "message",
            `Step ${inner.index} is a call inside step ${step.index}, which is not a delivery.`,
          );
          this.call(inner);
          assert.ok(
            this.next > inner.index,
            `The model did not run the call of step ${inner.index} within step ${step.index}.`,
          );
        } else {
          assert.fail(
            `Step ${inner.index} is a ${inner.action} inside step ${step.index}, which the model did not make.`,
          );
        }
      }
    } finally {
      this.running.pop();
    }
  }

  private deliver(step: Step): void {
    assert.ok(step.stream !== null, `Step ${step.index}, a message, names no stream.`);
    assert.ok(this.sink !== null, "The model connected no sink.");
    const stream = step.stream;
    const sink = this.sink;
    const faultsBefore = this.faults.length;
    if (step.refused !== null) this.faultsAllowed++;
    const check = this.checkOf(step, stream);
    this.within(step, () => {
      sink.receive(stream, step.bytes);
      // The model applied the message before receive returned, as nothing else was being applied.
      if (check === null) return;
      if (this.model === null) this.openingChecks.set(stream, check);
      else check();
    });
    if (step.refused !== null) {
      assert.equal(this.faults.length, faultsBefore + 1, `faults reported for the refused batch of step ${step.index}`);
      if (!this.probing) this.refusedAt(step, step.refused);
    }
  }

  // What the model must hold once it has applied the message of `step`.
  private checkOf(step: Step, stream: number): (() => void) | null {
    const hex = toHex(step.bytes);
    switch (this.session.kinds.get(stream)) {
      case "state":
        // Writing the property again with the model's writer gives the same bytes.
        return () => {
          assert.equal(
            toHex(
              OahuWriter.encode((writer) => {
                Reading.write(writer, this.opened().level.value);
              }),
            ),
            hex,
            `step ${step.index}`,
          );
        };
      case "editable":
        return () => {
          assert.equal(
            toHex(
              OahuWriter.encode((writer) => {
                writer.writeString(this.opened().title.value);
              }),
            ),
            hex,
            `step ${step.index}`,
          );
        };
      case "list": {
        const rows = step.rows;
        assert.ok(rows !== null, `Step ${step.index}, a keyed list's message, has no rows.`);
        return () => {
          assert.deepStrictEqual([...this.opened().entries.rows], rows, `rows after step ${step.index}`);
        };
      }
      case "events":
        return null;
      default:
        return assert.fail(`Step ${step.index} names stream ${stream}, which the session does not have.`);
    }
  }

  // The batch is refused at the operation the file names: in a model that played the session to here, the operations
  // before it apply with no fault and leave the rows they make, and those up to it fault and leave the rows the file
  // gives, those before the batch.
  private refusedAt(step: Step, operation: number): void {
    const operations = array(step.value, `the batch of step ${step.index}`);
    const batch = (prefix: Json[]): Uint8Array =>
      OahuWriter.encode((writer) => {
        this.session.codec.write(writer, "batch<Entry>", prefix);
      });
    assert.equal(toHex(batch(operations)), toHex(step.bytes), `the batch of step ${step.index}, written again`);
    const before = this.steps.slice(0, step.index);
    const rows = before.filter((earlier) => earlier.action === "message" && earlier.stream === step.stream).pop()?.rows;
    assert.ok(rows, `Step ${step.index} refuses a batch on stream ${step.stream}, which has no rows before it.`);
    const probe = (bytes: Uint8Array, after: readonly Entry[], refused: number | null): void => {
      new Player({ ...this.session, steps: [...before, { ...step, bytes, rows: after, refused }] }, true).play();
    };
    if (operation > 0) {
      const prefix = operations.slice(0, operation);
      probe(batch(prefix), applied(rows, prefix), null);
    }
    assert.ok(step.rows !== null);
    probe(batch(operations.slice(0, operation + 1)), step.rows, operation);
  }

  // Makes the model run the member of a call step, with the step's value.
  private call(step: Step): void {
    const model = this.opened();
    const value = step.value;
    switch (step.member) {
      case 0:
        model.title.set(text(value, `the value of step ${step.index}`));
        break;
      case 1:
        model.reset();
        break;
      case 2:
        model.choose(value === null || value === undefined ? null : shade(text(value, "a shade")));
        break;
      case 3: {
        const query = object(value, `the value of step ${step.index}`);
        model.load({ text: text(query["Text"], "Text"), limit: integer(query["Limit"], "Limit") });
        break;
      }
      case 4:
        model.fail();
        break;
      default:
        assert.fail(`Step ${step.index} calls member ${step.member}, which the contract does not have.`);
    }
  }

  private collect(step: Step): void {
    const stream = step.stream;
    assert.ok(
      stream === 2 || stream === 3,
      `Step ${step.index} collects stream ${stream}, which is not an events stream.`,
    );
    const first = !this.collectors.some((collector) => collector.step.stream === stream);
    if (first) {
      const before = this.steps.filter(
        (earlier) => earlier.action === "message" && earlier.stream === stream && earlier.index < step.index,
      ).length;
      assert.ok(
        before <= EVENT_CAPACITY,
        `Step ${step.index} first collects stream ${stream} after ${before} of its messages, more than the newest ${EVENT_CAPACITY} the runtime keeps for a first listener.`,
      );
    }
    const received: string[] = [];
    this.collectors.push({ step, first, received });
    const model = this.opened();
    if (stream === 2) {
      model.notices.listen((notice) => {
        received.push(
          toHex(
            OahuWriter.encode((writer) => {
              Notice.write(writer, notice);
            }),
          ),
        );
      });
    } else {
      model.pings.listen(() => {
        received.push("");
      });
    }
  }

  connect(sink: OahuSink): void {
    this.sink = sink;
  }

  subscribe(stream: number): void {
    this.within(this.expect("subscribe", stream));
  }

  unsubscribe(stream: number): void {
    this.expect("unsubscribe", stream);
  }

  run(member: number, argument: Uint8Array): void {
    const step = this.expect("call", null, member);
    assert.equal(toHex(argument), toHex(step.bytes), `the bytes of the call of step ${step.index}`);
    this.within(step);
  }

  // A session records calls that return at once, and the player makes no other, so an awaited one fails the run.
  runAwaited(member: number): boolean {
    return assert.fail(`The model ran member ${member} awaited, which no session records.`);
  }

  cancel(call: number): void {
    assert.fail(`The model cancelled call ${call}, which no session records.`);
  }

  reportFault(message: string): void {
    this.faults.push(message);
  }
}

// A step's action and the stream or member it names.
function described(step: Step): string {
  if (step.stream !== null) return `${step.action} of stream ${step.stream}`;
  return step.member === null ? step.action : `${step.action} of member ${step.member}`;
}

// The rows `operations` leave when applied to `rows` in order, as the contracts' list operations say.
function applied(rows: readonly Entry[], operations: readonly Json[]): Entry[] {
  const list = [...rows];
  for (const operation of operations) {
    const [kind, body] = Object.entries(object(operation, "an operation"))[0] ?? ["", null];
    const fields = object(body, "an operation's fields");
    const at = (field: string): number => integer(fields[field], field);
    const item = (): Entry => entry(fields["item"] ?? null);
    if (kind === "insert") list.splice(at("index"), 0, item());
    else if (kind === "remove") list.splice(at("index"), 1);
    else if (kind === "move") list.splice(at("to"), 0, ...list.splice(at("from"), 1));
    else if (kind === "replace") list[at("index")] = item();
    else if (kind === "clear") list.length = 0;
    else assert.fail(`A batch has an operation no player knows: ${kind}.`);
  }
  return list;
}

// A row's codec is exercised for its own sake too: what the model read of a row writes back as the file's value.
test("a row read from a session's value writes back to the same JSON", () => {
  const row: Entry = { key: "k", text: "t", rank: -1 };
  const bytes = OahuWriter.encode((writer) => {
    Entry.write(writer, row);
  });
  assert.deepStrictEqual(entryJson(row), { Key: "k", Text: "t", Rank: -1 });
  assert.equal(toHex(bytes), "016b017401");
});

// The player is only worth its passes if it fails a session the model does not follow. Each change below is one a
// wrong runtime would show as: other rows, other bytes in a call, streams opened in another order, a detach left out.
test("the player fails a session that was changed", () => {
  const session = readSession("SessionViewModel.lifecycle.json");
  const changed = (edit: (steps: Step[]) => void): (() => void) => {
    const steps = session.steps.map((step) => ({ ...step }));
    edit(steps);
    return () => {
      new Player({ ...session, steps }).play();
    };
  };
  const indexOf = (matches: (step: Step) => boolean): number => {
    const index = session.steps.findIndex(matches);
    assert.ok(index >= 0, "The lifecycle session has no such step.");
    return index;
  };
  changed(() => undefined)();

  const list = indexOf((step) => step.action === "message" && step.rows !== null && step.rows.length > 0);
  assert.throws(
    changed((steps) => {
      steps[list] = { ...steps[list]!, rows: steps[list]!.rows!.slice(1) };
    }),
    /rows after step/,
  );

  const call = indexOf((step) => step.action === "call" && step.bytes.length > 0);
  assert.throws(
    changed((steps) => {
      steps[call] = { ...steps[call]!, bytes: Uint8Array.of(...steps[call]!.bytes, 0) };
    }),
    /the bytes of the call/,
  );

  const second = indexOf((step) => step.action === "subscribe" && step.stream === 1);
  assert.throws(
    changed((steps) => {
      steps[second] = { ...steps[second]!, stream: 4 };
    }),
    /the model made a port call: subscribe of stream 1/,
  );

  const last = session.steps[session.steps.length - 1]!;
  assert.equal(last.action, "unsubscribe");
  assert.throws(
    changed((steps) => {
      steps.pop();
    }),
    /after the session ended/,
  );
});

const reading: Reading = {
  count: -3,
  total: 9007199254740993n,
  ratio: 0.5,
  label: "level",
  at: 1762095600123n,
  took: -1n,
  due: 19782,
  opens: 333000000000n,
  content: Uint8Array.of(0, 255),
  tint: { red: 1, green: 2, blue: 3, alpha: 4 },
  on: true,
  shade: "dark",
  tags: ["a", ""],
};

// A port that replays, as an exporter does while the model opens, a state's value, an editable's, and a keyed list's
// rows, here none: a batch of one clear.
function replaying(): TestPort {
  const port = new TestPort();
  port.onSubscribe = (stream) => {
    if (stream === 0) {
      port.send(
        0,
        OahuWriter.encode((writer) => {
          Reading.write(writer, reading);
        }),
      );
    } else if (stream === 1) port.sendText(1, "untitled");
    else if (stream === 4) port.send(4, fromHex("0104"));
  };
  return port;
}

test("the generated model holds what its streams replayed as it opened", () => {
  const port = replaying();
  const { model, close } = SessionViewModel.open(port);

  assert.deepStrictEqual(port.log, ["subscribe 0", "subscribe 1", "subscribe 2", "subscribe 3", "subscribe 4"]);
  assert.deepStrictEqual(model.level.value, reading);
  assert.equal(model.title.value, "untitled");
  assert.deepStrictEqual(model.entries.value, []);

  close();
  assert.deepStrictEqual(
    port.log.slice(5).sort(),
    [0, 1, 2, 3, 4].map((stream) => `unsubscribe ${stream}`),
  );
  assert.deepStrictEqual(port.faults, []);
});

// A Task method's awaited form runs the member awaited, with the same bytes as its plain form, and its promise is
// fulfilled when the port says the call's work has ended.
test("the generated awaited form waits for the call's work to end", async () => {
  const port = replaying();
  const awaited: number[] = [];
  port.onRunAwaited = (_, call) => {
    awaited.push(call);
    // The work is still running: a completion follows.
    return false;
  };
  const { model, close } = SessionViewModel.open(port);
  port.log.length = 0;

  model.load({ text: "a", limit: 2 });
  let ended = false;
  const waiting = model.awaitLoad({ text: "a", limit: 2 }).then(() => {
    ended = true;
  });
  await settle();

  assert.equal(awaited.length, 1);
  assert.deepStrictEqual(port.log, ["run 3 016104", `await 3 #${awaited[0]} 016104`]);
  assert.equal(ended, false);
  port.complete(awaited[0]!);
  await waiting;
  assert.equal(ended, true);

  close();
  assert.deepStrictEqual(port.faults, []);
});

// A method is a property that holds a function, so it is passed on without its model.
test("a generated method runs without its model", () => {
  const port = replaying();
  const { model, close } = SessionViewModel.open(port);
  port.log.length = 0;
  const { reset, choose } = model;

  reset();
  choose("dark");
  choose(null);

  assert.deepStrictEqual(port.log, ["run 1", "run 2 0101", "run 2 00"]);
  close();
});

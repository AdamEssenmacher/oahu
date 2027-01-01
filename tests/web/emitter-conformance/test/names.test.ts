import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuReader, OahuWriter, type OahuCodec, type OahuScreenProvider } from "@oahu/runtime";
import { screens as models } from "../generated/models/oahu/screens.js";
import { Promise as PromiseModel } from "../generated/models/Promise.js";
import { Aux } from "../generated/names/Aux_.js";
import { Cases } from "../generated/names/Cases.js";
import { Keyword } from "../generated/names/Keyword.js";
import { Keywords } from "../generated/names/Keywords.js";
import { Members } from "../generated/names/Members.js";
import { Names } from "../generated/names/Names.js";
import { Nothing } from "../generated/names/Nothing.js";
import { screens as names } from "../generated/names/oahu/screens.js";
import { OahuCodec as OahuCodecRecord } from "../generated/names/OahuCodec.js";
import { OahuConnection } from "../generated/names/OahuConnection.js";
import { Object as ObjectEnum } from "../generated/names/Object.js";
import { Promise as PromiseRecord } from "../generated/names/Promise.js";
import { String as StringRecord } from "../generated/names/String.js";
import { Uint8Array as Uint8ArrayUnion } from "../generated/names/Uint8Array.js";
import { fromHex, toHex } from "./support/files.js";
import { settle, TestPort, int, text } from "./support/testPort.js";

// The folders generated/names and generated/models are the emitter's output for contracts whose names hide what a
// generated file refers to: the globals Promise, Uint8Array and Object, the runtime's own names, every word a module
// reserves, the members every object has, and the stems Windows reserves. That they compile, under the options of
// tsconfig.generated.json, is the first check. These tests run them: a value of each kind goes through its codec and
// back, and a model of hostile names opens, calls and closes on a test port.

function roundTrip<T>(codec: OahuCodec<T>, value: T): T {
  const bytes = OahuWriter.encode((writer) => {
    codec.write(writer, value);
  });
  return OahuReader.decode(bytes, codec.read);
}

test("types named as the globals a generated file writes go through their codecs", () => {
  const later: PromiseRecord = {
    value: "freeze",
    next: { value: "values", next: null, then: { kind: "none" } },
    then: { kind: "bytes", content: Uint8Array.of(1, 2), maybe: null, parts: [Uint8Array.of(), Uint8Array.of(3)] },
  };
  assert.deepStrictEqual(roundTrip(PromiseRecord, later), later);
  const nested: Uint8ArrayUnion = { kind: "later", promise: later };
  assert.deepStrictEqual(roundTrip(Uint8ArrayUnion, nested), nested);

  // The enum named Object froze its values with the global of its name.
  assert.deepStrictEqual(ObjectEnum.values, ["object", "freeze", "values"]);
  assert.ok(Object.isFrozen(ObjectEnum.values));

  const string: StringRecord = {
    value: "a",
    text: [{ value: "b", text: null, items: { items: [], nested: null } }],
    items: { items: [1], nested: [[null]] },
  };
  assert.deepStrictEqual(roundTrip(StringRecord, string), string);
});

test("types named as the runtime's own go through their codecs", () => {
  const record: OahuCodecRecord = {
    read: -1,
    write: "values",
    tint: { kind: "plain", fill: null, all: [{ red: 1, green: 2, blue: 3, alpha: 4 }] },
    fill: { red: 255, green: 0, blue: 0, alpha: 128 },
  };
  assert.deepStrictEqual(roundTrip(OahuCodecRecord, record), record);
});

test("every word a module reserves is a field, a value and a case", () => {
  const words = Keyword.values;
  assert.ok(words.includes("class") && words.includes("await") && words.includes("undefined"));

  const fields = Object.fromEntries(words.map((word, index) => [word, index])) as unknown as Keywords;
  const back = roundTrip(Keywords, fields);
  assert.deepStrictEqual(back, fields);
  assert.deepStrictEqual(Object.keys(back), [...words]);

  for (const [index, word] of words.entries()) {
    assert.equal(roundTrip(Keyword, word), word);
    const chosen = { kind: word, [word]: index } as unknown as Cases;
    assert.deepStrictEqual(roundTrip(Cases, chosen), chosen);
  }
});

test("a field named as a member every object has, or as kind, takes an underscore", () => {
  const kind: Members = { kind: "kind", kind_: "k", constructor_: 1, toString_: "s", valueOf_: 2 };
  const plain: Members = { kind: "plain", kind_: 3, hasOwnProperty_: true };
  assert.deepStrictEqual(roundTrip(Members, kind), kind);
  assert.deepStrictEqual(roundTrip(Members, plain), plain);
  // The value still has what every object has.
  assert.equal(typeof roundTrip(Members, kind).toString, "function");
});

test("a type whose file's stem Windows reserves is imported by the stem with its underscore", () => {
  const device: Aux = { con: "nul", nul: [null, "prn"] };
  assert.deepStrictEqual(roundTrip(Aux, device), device);
  assert.deepStrictEqual(roundTrip(Nothing, {}), {});
});

test("the screens of a run are its models, each by its contract's name", () => {
  assert.deepStrictEqual(Object.keys(names), ["Names", "OahuConnection"]);
  assert.equal(names.Names, Names);
  assert.equal(names.OahuConnection, OahuConnection);
  assert.deepStrictEqual(Object.keys(models), ["OahuScreen", "OahuScreenProvider", "Promise"]);
  const providers: readonly OahuScreenProvider<unknown>[] = [...Object.values(names), ...Object.values(models)];
  for (const provider of providers) {
    assert.match(provider.contractHash, /^[0-9a-f]{16}$/);
    assert.equal(typeof provider.open, "function");
  }
  assert.deepStrictEqual(
    providers.map((provider) => provider.contract),
    ["Names", "OahuConnection", "OahuScreen", "OahuScreenProvider", "Promise"],
  );
  assert.equal(new Set(providers.map((provider) => provider.contractHash)).size, providers.length);
});

// What an exporter replays as the model of hostile names opens: a value for each state and editable, and for the
// keyed list a batch of one clear.
function replaying(): TestPort {
  const port = new TestPort();
  const none = Uint8Array.of(0);
  const replay: Readonly<Record<number, Uint8Array>> = {
    0: int(7),
    1: text("settled"),
    3: fromHex("0104"),
    4: none,
    5: text("contract"),
    6: text("hash"),
    8: Uint8Array.of(2, 1, 0x61, 0),
    9: none,
    10: none,
  };
  port.onSubscribe = (stream) => {
    const message = replay[stream];
    if (message !== undefined) port.send(stream, message);
  };
  return port;
}

test("a model of hostile names opens its streams in order, runs its members and closes", async () => {
  const port = replaying();
  const awaited: number[] = [];
  port.onRunAwaited = (_, call) => {
    awaited.push(call);
    return false;
  };
  const { model, close } = OahuConnection.open(port);
  assert.deepStrictEqual(
    port.log,
    Array.from({ length: 12 }, (_, stream) => `subscribe ${stream}`),
  );
  port.log.length = 0;

  // A stream named as a member every object has takes an underscore; one named as a static member of the class does not.
  assert.equal(model.constructor_.value, 7);
  assert.equal(model.toString_.value, "settled");
  assert.deepStrictEqual(model.valueOf_.value, []);
  assert.equal(model.open.value, null);
  assert.equal(model.contract.value, "contract");
  assert.equal(model.contractHash.value, "hash");
  assert.deepStrictEqual(model.connection.value, ["a", ""]);
  assert.equal(model.model.value, null);
  assert.equal(model.lasts.value, null);
  // The model is no promise, though the contract has a stream named Then.
  assert.equal((model as unknown as { then?: unknown }).then, undefined);
  assert.equal(typeof model.then_.listen, "function");

  // The contract's own Close is a member as any other: it closes nothing of the model.
  model.close();
  model.toString_.set("next");
  model.connection.set(["b"]);
  model.lasts.set(-1n);
  model.delete(null);
  model.call("w");
  model.callAwaited(3);
  model.toJSON_(["there", "here"]);
  model.subscribe(Uint8Array.of(9));
  // A record's field named Then is then: a value that is no function makes no promise of the record.
  model.await({ value: 1, then: "there" });
  model.type({ red: 1, green: 2, blue: 3, alpha: 4 });
  const ended = model.awaitNew([null, 2n]);
  assert.ok(ended instanceof Promise);
  await settle();
  assert.deepStrictEqual(port.log, [
    "run 0",
    `run 1 ${toHex(text("next"))}`,
    "run 3 010162",
    "run 8 0101",
    "run 2 00",
    "run 4 0177",
    "run 5 06",
    "run 6 020100",
    "run 7 0109",
    "run 10 0201",
    "run 11 01020304",
    `await 9 #${awaited[0]} 0102000104`,
  ]);

  port.complete(awaited[0]!);
  await ended;
  close();
  assert.deepStrictEqual(port.faults, []);
});

test("a model named as the global its awaited forms return gives a promise", async () => {
  const port = new TestPort();
  port.onSubscribe = (stream) => {
    if (stream === 0) port.sendText(0, "title");
  };
  port.onRunAwaited = () => true;
  const { model, close } = models.Promise.open(port);
  assert.ok(model instanceof PromiseModel);
  assert.equal(model.title.value, "title");

  const saved = model.awaitSave();
  assert.ok(saved instanceof Promise);
  await saved;
  await model.awaitRename("other");
  assert.deepStrictEqual(port.log.slice(1), ["await 1 #1", `await 2 #2 ${toHex(text("other"))}`]);
  close();
  assert.deepStrictEqual(port.faults, []);
});

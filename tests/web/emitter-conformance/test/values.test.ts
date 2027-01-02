import assert from "node:assert/strict";
import { test } from "node:test";
import { OahuFormatError, OahuReader, OahuWriteError, OahuWriter, type OahuCodec } from "@oahu/runtime";
import { Attachment } from "../generated/values/Attachment.js";
import { DoublePoint } from "../generated/values/DoublePoint.js";
import { Empty } from "../generated/values/Empty.js";
import { Folder } from "../generated/values/Folder.js";
import { Item } from "../generated/values/Item.js";
import { KeyedTree } from "../generated/values/KeyedTree.js";
import { Link } from "../generated/values/Link.js";
import { Marked } from "../generated/values/Marked.js";
import { Node } from "../generated/values/Node.js";
import { Paint } from "../generated/values/Paint.js";
import { Pair } from "../generated/values/Pair.js";
import { Payload } from "../generated/values/Payload.js";
import { Point } from "../generated/values/Point.js";
import { Priority } from "../generated/values/Priority.js";
import { Row } from "../generated/values/Row.js";
import { Sampler } from "../generated/values/Sampler.js";
import { Schedule } from "../generated/values/Schedule.js";
import { Screen } from "../generated/values/Screen.js";
import { Shape } from "../generated/values/Shape.js";
import { Solo } from "../generated/values/Solo.js";
import { Steps } from "../generated/values/Steps.js";
import { Swatch } from "../generated/values/Swatch.js";
import { Tagged } from "../generated/values/Tagged.js";
import { TaskRow } from "../generated/values/TaskRow.js";
import { Tree } from "../generated/values/Tree.js";
import { Wide } from "../generated/values/Wide.js";
import { Wrapper } from "../generated/values/Wrapper.js";
import {
  array,
  bitsOfDouble,
  conformance,
  doubleFromBits,
  fromHex,
  integer,
  keepsNaNBits,
  object,
  readJson,
  text,
  toHex,
  type Json,
  type JsonObject,
} from "./support/files.js";

// Runs the vectors of the file every implementation of the wire format reads, in place in the checkout, through the
// codecs the TypeScript emitter generated of the file's records, unions and enums, which are checked in under
// generated/values. A vector is run when the innermost type of its type is one of those; the rest, of a type the
// runtime reads and writes itself, and the batches, which only the runtime's stores read, are the runtime's own tests'.
//
// A value of the file is turned into the value generated code holds by the emitter's rules, which this file states
// apart from the emitter: a field's name in lower camel case, an enum's value its name in lower camel case, a union's
// case an object whose kind is the case's name in lower camel case, a long a bigint, a double a number and so on. So
// a codec that read a field into another, or wrote two in the wrong order, fails a vector.

interface AnyCodec {
  readonly read: (reader: OahuReader) => unknown;
  readonly write: (writer: OahuWriter, value: unknown) => void;
}

// A table of codecs of different types holds each as one of any value: the value a test gives one is built for its type.
function codec<T>(generated: OahuCodec<T>): AnyCodec {
  return {
    read: generated.read,
    write: (writer, value) => {
      generated.write(writer, value as T);
    },
  };
}

const generated: Readonly<Record<string, AnyCodec>> = {
  Item: codec(Item),
  Empty: codec(Empty),
  Tagged: codec(Tagged),
  Pair: codec(Pair),
  Sampler: codec(Sampler),
  Swatch: codec(Swatch),
  Schedule: codec(Schedule),
  Attachment: codec(Attachment),
  Priority: codec(Priority),
  Solo: codec(Solo),
  Wide: codec(Wide),
  Point: codec(Point),
  Screen: codec(Screen),
  Wrapper: codec(Wrapper),
  Paint: codec(Paint),
  Payload: codec(Payload),
  Row: codec(Row),
  TaskRow: codec(TaskRow),
  Tree: codec(Tree),
  Link: codec(Link),
  Marked: codec(Marked),
  DoublePoint: codec(DoublePoint),
  Node: codec(Node),
  Folder: codec(Folder),
  Shape: codec(Shape),
  Steps: codec(Steps),
  KeyedTree: codec(KeyedTree),
};

interface Field {
  readonly name: string;
  readonly type: string;
}

type Declaration =
  | { readonly kind: "record"; readonly fields: readonly Field[] }
  | { readonly kind: "enum"; readonly names: readonly string[] }
  | {
      readonly kind: "union";
      readonly cases: readonly { readonly name: string; readonly fields: readonly Field[] }[];
    };

const file = object(readJson(conformance("wire-format", "vectors.json")), "vectors.json");
const declarations = new Map<string, Declaration>();
for (const entry of array(file["types"], "types")) {
  const type = object(entry, "a type");
  const name = text(type["name"], "a type's name");
  const fields = (list: Json | undefined): Field[] =>
    array(list, `the fields of ${name}`).map((each) => {
      const field = object(each, "a field");
      return { name: text(field["name"], "a field's name"), type: text(field["type"], "a field's type") };
    });
  if (type["record"] !== undefined) declarations.set(name, { kind: "record", fields: fields(type["record"]) });
  else if (type["enum"] !== undefined) {
    declarations.set(name, {
      kind: "enum",
      names: array(type["enum"], name).map((value) => text(value, "a name")),
    });
  } else {
    declarations.set(name, {
      kind: "union",
      cases: array(type["union"], name).map((each) => {
        const item = object(each, "a case");
        return { name: text(item["name"], "a case's name"), fields: fields(item["fields"]) };
      }),
    });
  }
}

// A name in lower camel case, as docs/contracts.md says every emitter spells one: the leading run of upper-case
// letters is lower-cased, all but its last letter when a lower-case letter follows a run of more than one.
function lowerCamel(name: string): string {
  let run = 0;
  while (run < name.length && /[A-Z]/.test(name[run]!)) run++;
  const lowered = run > 1 && run < name.length && /[a-z]/.test(name[run]!) ? run - 1 : run;
  return name.slice(0, lowered).toLowerCase() + name.slice(lowered);
}

function innermost(type: string): string {
  if (type.endsWith("?")) return innermost(type.slice(0, -1));
  if (type.startsWith("list<") || type.startsWith("batch<")) return innermost(type.slice(type.indexOf("<") + 1, -1));
  return type;
}

// The value generated code holds for a value of the file.
function toValue(type: string, json: Json): unknown {
  if (type.endsWith("?")) return json === null ? null : toValue(type.slice(0, -1), json);
  if (type.startsWith("list<")) return array(json, "a list").map((item) => toValue(type.slice(5, -1), item));
  switch (type) {
    case "bool":
      return json;
    case "int":
    case "day":
      return integer(json, `a value of ${type}`);
    case "long":
    case "instant":
    case "duration":
    case "time":
      return BigInt(text(json, `a value of ${type}`));
    case "double":
      return doubleFromBits(text(json, "a double"));
    case "string":
      return Array.isArray(json)
        ? String.fromCharCode(...json.map((unit) => integer(unit, "a code unit")))
        : text(json, "a string");
    case "bytes":
      return fromHex(text(json, "a bytes value"));
    case "color":
      return json;
    default: {
      const declared = declarations.get(type);
      assert.ok(declared !== undefined, `The type ${type} is not declared.`);
      switch (declared.kind) {
        case "enum":
          return lowerCamel(text(json, "an enum's value"));
        case "record":
          return fieldValues(declared.fields, object(json, "a record"));
        case "union": {
          const [name, payload] = Object.entries(object(json, "a union"))[0] ?? ["", null];
          const chosen = declared.cases.find((candidate) => candidate.name === name);
          assert.ok(chosen !== undefined, `The union ${type} has no case ${name}.`);
          return {
            kind: lowerCamel(name),
            ...fieldValues(chosen.fields, object(payload, "a case's fields")),
          };
        }
      }
    }
  }
}

function fieldValues(fields: readonly Field[], json: JsonObject): Record<string, unknown> {
  const values: Record<string, unknown> = {};
  for (const field of fields) {
    const value = json[field.name];
    assert.ok(value !== undefined, `The field ${field.name} has no value.`);
    values[lowerCamel(field.name)] = toValue(field.type, value);
  }
  return values;
}

// The file's value for what generated code read. A property the type does not declare fails the comparison, as the
// JSON of a record or a case is of its declared fields only when the value has no others.
function toJson(type: string, value: unknown): Json {
  if (type.endsWith("?")) return value === null ? null : toJson(type.slice(0, -1), value);
  if (type.startsWith("list<")) {
    assert.ok(Array.isArray(value), `A value of ${type} is not an array.`);
    return value.map((item: unknown) => toJson(type.slice(5, -1), item));
  }
  switch (type) {
    case "bool":
      assert.equal(typeof value, "boolean");
      return value as boolean;
    case "int":
    case "day":
      assert.equal(typeof value, "number");
      return value as number;
    case "long":
    case "instant":
    case "duration":
    case "time":
      assert.equal(typeof value, "bigint");
      return (value as bigint).toString();
    case "double":
      assert.equal(typeof value, "number");
      return bitsOfDouble(value as number);
    case "string": {
      assert.equal(typeof value, "string");
      return value as string;
    }
    case "bytes":
      assert.ok(value instanceof Uint8Array);
      return toHex(value);
    case "color": {
      const color = value as Record<string, number>;
      return { red: color["red"]!, green: color["green"]!, blue: color["blue"]!, alpha: color["alpha"]! };
    }
    default: {
      const declared = declarations.get(type);
      assert.ok(declared !== undefined, `The type ${type} is not declared.`);
      switch (declared.kind) {
        case "enum": {
          const name = declared.names.find((candidate) => lowerCamel(candidate) === value);
          assert.ok(name !== undefined, `${String(value)} is no value of ${type}.`);
          return name;
        }
        case "record":
          return fieldJson(declared.fields, value as Record<string, unknown>, []);
        case "union": {
          const fields = value as Record<string, unknown>;
          const chosen = declared.cases.find((candidate) => lowerCamel(candidate.name) === fields["kind"]);
          assert.ok(chosen !== undefined, `${String(fields["kind"])} is no case of ${type}.`);
          return { [chosen.name]: fieldJson(chosen.fields, fields, ["kind"]) };
        }
      }
    }
  }
}

function fieldJson(fields: readonly Field[], value: Record<string, unknown>, others: readonly string[]): JsonObject {
  assert.deepStrictEqual(Object.keys(value), [...others, ...fields.map((field) => lowerCamel(field.name))]);
  const json: JsonObject = {};
  for (const field of fields) json[field.name] = toJson(field.type, value[lowerCamel(field.name)]);
  return json;
}

// Reads or writes a value of a type whose innermost type is generated, with the runtime's nullable and list around it.
function read(reader: OahuReader, type: string): unknown {
  if (type.endsWith("?")) return reader.readNullable((inner) => read(inner, type.slice(0, -1)));
  if (type.startsWith("list<")) return reader.readList((inner) => read(inner, type.slice(5, -1)));
  return generated[type]!.read(reader);
}

function write(writer: OahuWriter, type: string, value: unknown): void {
  if (type.endsWith("?")) {
    writer.writeNullable(value, (inner, present) => {
      write(inner, type.slice(0, -1), present);
    });
  } else if (type.startsWith("list<")) {
    writer.writeList(value as readonly unknown[], (inner, item) => {
      write(inner, type.slice(5, -1), item);
    });
  } else generated[type]!.write(writer, value);
}

test("every record, union and enum of the file has a generated codec, and no other has", () => {
  assert.deepStrictEqual(Object.keys(generated).sort(), [...declarations.keys()].sort());
});

// A NaN's bits, in the JSON a double is written as: all ones in the exponent and a fraction that is not zero.
const nanBits = /"[7f]ff(?!0{13})[0-9a-f]{13}"/;

const all = array(file["vectors"], "vectors").map((entry) => object(entry, "a vector"));
const ofGenerated = all.filter((vector) => declarations.has(innermost(text(vector["type"], "a vector's type"))));
const vectors = ofGenerated.filter((vector) => !text(vector["type"], "a vector's type").startsWith("batch<"));

// The rows of the batches the file round-trips: each row an insert or a replace carries, with the type of the batch's
// rows. A batch is the runtime's to read, and each of its rows a generated codec's.
const rows = ofGenerated
  .filter((vector) => text(vector["type"], "a vector's type").startsWith("batch<") && vector["kind"] === "round-trip")
  .flatMap((vector) => {
    const type = innermost(text(vector["type"], "a vector's type"));
    return array(vector["value"], "a batch")
      .map((operation) => object(Object.values(object(operation, "an operation"))[0], "an operation's fields")["item"])
      .filter((item) => item !== undefined)
      .map((item) => ({ name: text(vector["name"], "a vector's name"), type, item }));
  });

test("every generated codec runs a vector or a batch's row, but one that only other types hold", () => {
  const run = new Set([
    ...vectors.map((vector) => innermost(text(vector["type"], "a vector's type"))),
    ...rows.map((row) => row.type),
  ]);
  // No vector is of a DoublePoint: the vectors of Node and of Shape, which hold one, read and write it.
  assert.deepStrictEqual(
    [...declarations.keys()].filter((name) => !run.has(name)),
    ["DoublePoint"],
  );
});

test("a generated codec writes each row of the file's batches and reads it back", () => {
  assert.ok(rows.length > 0);
  for (const row of rows) {
    const bytes = OahuWriter.encode((writer) => {
      write(writer, row.type, toValue(row.type, row.item));
    });
    const back = OahuReader.decode(bytes, (reader) => read(reader, row.type));
    assert.deepStrictEqual(toJson(row.type, back), row.item, row.name);
  }
});

for (const vector of vectors) {
  const name = text(vector["name"], "a vector's name");
  const type = text(vector["type"], `the type of ${name}`);
  const kind = text(vector["kind"], `the kind of ${name}`);
  const value = (field: string): Json => {
    const found = vector[field];
    if (found === undefined) throw new Error(`${name} has no ${field}.`);
    return found;
  };
  const decode = (): Json =>
    toJson(
      type,
      OahuReader.decode(fromHex(text(vector["hex"], `the hex of ${name}`)), (reader) => read(reader, type)),
    );
  const encode = (): string => {
    const held = toValue(type, value("value"));
    return toHex(
      OahuWriter.encode((writer) => {
        write(writer, type, held);
      }),
    );
  };

  test(`generated ${name}`, (context) => {
    switch (kind) {
      case "round-trip":
      case "decode-only":
      case "encode-only": {
        const expected = value(kind === "encode-only" ? "reads" : "value");
        // An engine that does not keep a NaN's bits cannot be held to them, and this says so instead of passing.
        if (!keepsNaNBits && nanBits.test(JSON.stringify(expected))) {
          context.skip("This JavaScript engine does not keep a NaN's sign and payload.");
          return;
        }
        assert.deepStrictEqual(decode(), expected);
        if (kind === "decode-only" && vector["writes"] === undefined) return;
        assert.equal(encode(), text(value(kind === "decode-only" ? "writes" : "hex"), "the bytes to write"));
        return;
      }
      case "reject":
        assert.throws(decode, (failure) => {
          assert.ok(failure instanceof OahuFormatError, `rejected with ${String(failure)}`);
          assert.equal(failure.reason, vector["reason"]);
          return true;
        });
        return;
      case "refuse":
        assert.throws(encode, (failure) => {
          assert.ok(failure instanceof OahuWriteError, `refused with ${String(failure)}`);
          assert.equal(failure.reason, vector["reason"]);
          return true;
        });
        return;
      default:
        assert.fail(`${name} is of a kind no harness knows: ${kind}.`);
    }
  });
}

// JavaScript can pass a codec a value its type does not have. An enum's codec and a union's refuse one, with the
// runtime's own error, and write nothing of it.
test("a generated codec refuses a value that is none of its type's", () => {
  const refused = (write: (writer: OahuWriter) => void): void => {
    assert.throws(
      () => OahuWriter.encode(write),
      (failure) => failure instanceof OahuWriteError && failure.reason === "wrong-type",
    );
  };
  refused((writer) => {
    Priority.write(writer, "urgent" as Priority);
  });
  refused((writer) => {
    Screen.write(writer, { kind: "gone" } as unknown as Screen);
  });
  refused((writer) => {
    Point.write(writer, { x: 1 } as unknown as Point);
  });
});

test("an enum's codec lists its values in the contract's order, and the list cannot change", () => {
  assert.deepStrictEqual(Priority.values, ["high", "low", "normal"]);
  assert.ok(Object.isFrozen(Priority.values));
  assert.equal(Wide.values.length, 129);
});

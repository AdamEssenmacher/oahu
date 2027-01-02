import { ListOp, type OahuRead, type OahuReader, type OahuWrite, type OahuWriter } from "@oahu/runtime";
import {
  array,
  bitsOfDouble,
  doubleFromBits,
  fromHex,
  integer,
  object,
  text,
  toHex,
  type Json,
  type JsonObject,
} from "./files.js";

interface Field {
  readonly name: string;
  readonly type: string;
}

// The parts of the runtime's reader and writer that its stores call and its declarations leave out, as no generated
// file calls them: a batch, and a count outside a list. This codec reaches them to write the bytes a session expects.
interface OwnReader {
  readBatch<T>(readRow: OahuRead<T>): ListOp<T>[];
  readVarUint(): bigint;
  readCount(): number;
}

interface OwnWriter {
  writeBatch<T>(operations: readonly ListOp<T>[], keyOf: (row: T) => string, writeRow: OahuWrite<T>): void;
  writeVarUint(value: bigint): void;
  writeCount(value: number): void;
}

function own(reader: OahuReader): OwnReader {
  return reader as unknown as OwnReader;
}

function owned(writer: OahuWriter): OwnWriter {
  return writer as unknown as OwnWriter;
}

type Declaration =
  | { readonly kind: "record"; readonly fields: readonly Field[] }
  | { readonly kind: "enum"; readonly names: readonly string[] }
  | {
      readonly kind: "union";
      readonly cases: readonly { readonly name: string; readonly fields: readonly Field[] }[];
    };

/**
 * Writes and reads a value by following the type declarations of vectors.json or of a session file, with no generated
 * code: the session player writes with it the bytes a session's JSON says, to compare with what the generated model
 * wrote. It is the runtime's own test codec, kept the same here. A value is the JSON the conformance files write it as:
 * a long a decimal string, a double its bits, and so on.
 */
export class VectorCodec {
  private readonly declarations = new Map<string, Declaration>();

  constructor(types: Json | undefined) {
    for (const entry of array(types, "types")) {
      const type = object(entry, "a type");
      const name = text(type["name"], "a type's name");
      if (this.declarations.has(name)) throw new Error(`The type ${name} is declared twice.`);
      this.declarations.set(name, declaration(name, type));
    }
  }

  read(reader: OahuReader, type: string): Json {
    if (type.endsWith("?")) return reader.readNullable(() => this.read(reader, type.slice(0, -1)));
    if (type.startsWith("list<")) return reader.readList(() => this.read(reader, inner(type, "list<")));
    if (type.startsWith("batch<")) {
      const rowType = inner(type, "batch<");
      return own(reader)
        .readBatch(() => this.read(reader, rowType))
        .map(operationJson);
    }
    switch (type) {
      case "varuint":
        return own(reader).readVarUint().toString();
      case "count":
        return own(reader).readCount();
      case "bool":
        return reader.readBool();
      case "int":
        return reader.readInt();
      case "long":
        return reader.readLong().toString();
      case "double":
        return bitsOfDouble(reader.readDouble());
      case "string":
        return reader.readString();
      case "bytes":
        return toHex(reader.readBytes());
      case "instant":
        return reader.readInstant().toString();
      case "duration":
        return reader.readDuration().toString();
      case "day":
        return reader.readDay();
      case "time":
        return reader.readTime().toString();
      case "color": {
        const color = reader.readColor();
        return { red: color.red, green: color.green, blue: color.blue, alpha: color.alpha };
      }
      case "unit":
        return null;
      default:
        return this.readDeclared(reader, this.declared(type));
    }
  }

  private readDeclared(reader: OahuReader, declared: Declaration): Json {
    switch (declared.kind) {
      case "enum":
        return declared.names[reader.readIndex(declared.names.length)]!;
      case "record":
        return reader.nested(() => this.readFields(reader, declared.fields));
      case "union":
        return reader.nested(() => {
          const chosen = declared.cases[reader.readIndex(declared.cases.length)]!;
          return { [chosen.name]: this.readFields(reader, chosen.fields) };
        });
    }
  }

  private readFields(reader: OahuReader, fields: readonly Field[]): JsonObject {
    const values: JsonObject = {};
    for (const field of fields) values[field.name] = this.read(reader, field.type);
    return values;
  }

  write(writer: OahuWriter, type: string, value: Json): void {
    if (type.endsWith("?")) {
      writer.writeNullable(value, (_, present) => {
        this.write(writer, type.slice(0, -1), present);
      });
      return;
    }
    if (type.startsWith("list<")) {
      const itemType = inner(type, "list<");
      writer.writeList(array(value, "a list"), (_, item) => {
        this.write(writer, itemType, item);
      });
      return;
    }
    if (type.startsWith("batch<")) {
      const rowType = inner(type, "batch<");
      const union = this.declared(rowType).kind === "union";
      const keyOf = (row: Json): string => {
        const fields = object(row, "a row");
        return string(object(union ? Object.values(fields)[0] : fields, "a row's fields")["Key"]);
      };
      owned(writer).writeBatch(array(value, "a batch").map(operation), keyOf, (_, row) => {
        this.write(writer, rowType, row);
      });
      return;
    }
    switch (type) {
      case "varuint":
        owned(writer).writeVarUint(BigInt(text(value, "a varuint")));
        return;
      case "count":
        owned(writer).writeCount(integer(value, "a count"));
        return;
      case "bool":
        writer.writeBool(value as boolean);
        return;
      case "int":
        writer.writeInt(integer(value, "an int"));
        return;
      case "long":
        writer.writeLong(BigInt(text(value, "a long")));
        return;
      case "double":
        writer.writeDouble(doubleFromBits(text(value, "a double")));
        return;
      case "string":
        writer.writeString(string(value));
        return;
      case "bytes":
        writer.writeBytes(fromHex(text(value, "a bytes value")));
        return;
      case "instant":
        writer.writeInstant(BigInt(text(value, "an instant")));
        return;
      case "duration":
        writer.writeDuration(BigInt(text(value, "a duration")));
        return;
      case "day":
        writer.writeDay(integer(value, "a day"));
        return;
      case "time":
        writer.writeTime(BigInt(text(value, "a time")));
        return;
      case "color": {
        const color = object(value, "a color");
        writer.writeColor({
          red: integer(color["red"], "red"),
          green: integer(color["green"], "green"),
          blue: integer(color["blue"], "blue"),
          alpha: integer(color["alpha"], "alpha"),
        });
        return;
      }
      case "unit":
        if (value !== null) throw new Error("The no-value type's one value is null.");
        return;
      default:
        this.writeDeclared(writer, this.declared(type), value);
    }
  }

  private writeDeclared(writer: OahuWriter, declared: Declaration, value: Json): void {
    switch (declared.kind) {
      case "enum":
        writer.writeIndex(declared.names.indexOf(text(value, "an enum's value")), declared.names.length);
        return;
      case "record":
        writer.nested(() => {
          this.writeFields(writer, declared.fields, object(value, "a record"));
        });
        return;
      case "union":
        writer.nested(() => {
          const [name, payload] = Object.entries(object(value, "a union"))[0] ?? ["", null];
          const index = declared.cases.findIndex((candidate) => candidate.name === name);
          writer.writeIndex(index, declared.cases.length);
          this.writeFields(writer, declared.cases[index]!.fields, object(payload, "a case's fields"));
        });
    }
  }

  private writeFields(writer: OahuWriter, fields: readonly Field[], values: JsonObject): void {
    for (const field of fields) {
      const value = values[field.name];
      if (value === undefined) throw new Error(`The field ${field.name} has no value.`);
      this.write(writer, field.type, value);
    }
  }

  private declared(name: string): Declaration {
    const found = this.declarations.get(name);
    if (found === undefined) throw new Error(`The type ${name} is not declared.`);
    return found;
  }
}

function declaration(name: string, type: JsonObject): Declaration {
  const fields = (list: Json | undefined): Field[] =>
    array(list, `the fields of ${name}`).map((entry) => {
      const field = object(entry, "a field");
      return { name: text(field["name"], "a field's name"), type: text(field["type"], "a field's type") };
    });
  if (type["record"] !== undefined) return { kind: "record", fields: fields(type["record"]) };
  if (type["enum"] !== undefined) {
    return { kind: "enum", names: array(type["enum"], name).map((value) => text(value, "an enum's name")) };
  }
  return {
    kind: "union",
    cases: array(type["union"], name).map((entry) => {
      const item = object(entry, "a case");
      return { name: text(item["name"], "a case's name"), fields: fields(item["fields"]) };
    }),
  };
}

function inner(type: string, prefix: string): string {
  if (!type.endsWith(">")) throw new Error(`The type ${type} is not closed.`);
  return type.slice(prefix.length, -1);
}

// A string that is not well-formed UTF-16 is an array of its code units, which keeps a lone surrogate through JSON.
function string(value: Json | undefined): string {
  if (Array.isArray(value)) return String.fromCharCode(...value.map((unit) => integer(unit, "a code unit")));
  return text(value, "a string");
}

/** An operation of a batch, from the JSON the conformance files write it as. */
export function operation(value: Json): ListOp<Json> {
  const [name, body] = Object.entries(object(value, "an operation"))[0] ?? ["", null];
  const fields = object(body, "an operation's fields");
  const item = (): Json => {
    if (fields["item"] === undefined) throw new Error("An insert or a replace has no item.");
    return fields["item"];
  };
  switch (name) {
    case "insert":
      return ListOp.insert(integer(fields["index"], "index"), item());
    case "remove":
      return ListOp.remove(integer(fields["index"], "index"));
    case "move":
      return ListOp.move(integer(fields["from"], "from"), integer(fields["to"], "to"));
    case "replace":
      return ListOp.replace(integer(fields["index"], "index"), item());
    case "clear":
      return ListOp.clear();
    default:
      throw new Error(`A batch has an operation no harness knows: ${name}.`);
  }
}

function operationJson(op: ListOp<Json>): Json {
  switch (op.kind) {
    case "insert":
      return { insert: { index: op.index, item: op.item } };
    case "remove":
      return { remove: { index: op.index } };
    case "move":
      return { move: { from: op.from, to: op.to } };
    case "replace":
      return { replace: { index: op.index, item: op.item } };
    case "clear":
      return { clear: {} };
  }
}

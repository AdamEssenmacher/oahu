// A model of the contract of tests/conformance/sessions/Contract.cs, written by hand in the shape a generated model
// takes: value types with their codecs, and a class that subscribes each stream in the order of their numbers and
// runs each member. It keeps the runtime's own tests free of the TypeScript emitter, whose output for this contract
// tests/web/emitter-conformance plays the same sessions through. The signature below is the one it was written from,
// and the session player fails when a session's contract is another.
import {
  OahuConnection,
  subscribeEditable,
  subscribeEvents,
  subscribeKeyedList,
  subscribeState,
  type OahuAbortSignal,
  type OahuColor,
  type OahuEditable,
  type OahuEvents,
  type OahuKeyedList,
  type OahuPort,
  type OahuReader,
  type OahuState,
  type OahuWriter,
} from "../../src/index.js";

export const signature: readonly string[] = [
  "oahu 4 contract SessionViewModel",
  "stream 0 state Level: Reading",
  "stream 1 editable Title: string",
  "stream 2 events Notices: Notice",
  "stream 3 events Pings: unit",
  "stream 4 list Entries: Entry",
  "member 0 edit Title: stream 1",
  "member 1 method Reset()",
  "member 2 method Choose(shade: Shade?)",
  "member 3 method Load(query: Query) task",
  "member 4 method Fail()",
  "type Reading = record {Count: int, Total: long, Ratio: double, Label: string, At: instant, Took: duration, Due: day, Opens: time, Content: bytes, Tint: color, On: bool, Shade: Shade?, Tags: list<string>}",
  "type Shade = enum {Light, Dark}",
  "type Notice = union {Saved {Name: string, Size: int}, Lost {}}",
  "type Entry = keyed record {Key: string, Text: string, Rank: int}",
  "type Query = record {Text: string, Limit: int}",
];

export type Shade = "Light" | "Dark";

const shades: readonly Shade[] = ["Light", "Dark"];

export const ShadeCodec = {
  read: (reader: OahuReader): Shade => {
    return shades[reader.readIndex(shades.length)]!;
  },
  write: (writer: OahuWriter, value: Shade): void => {
    writer.writeIndex(shades.indexOf(value), shades.length);
  },
};

export interface Reading {
  readonly count: number;
  readonly total: bigint;
  readonly ratio: number;
  readonly label: string;
  readonly at: bigint;
  readonly took: bigint;
  readonly due: number;
  readonly opens: bigint;
  readonly content: Uint8Array;
  readonly tint: OahuColor;
  readonly on: boolean;
  readonly shade: Shade | null;
  readonly tags: readonly string[];
}

export const ReadingCodec = {
  read: (reader: OahuReader): Reading => {
    return reader.nested(() => ({
      count: reader.readInt(),
      total: reader.readLong(),
      ratio: reader.readDouble(),
      label: reader.readString(),
      at: reader.readInstant(),
      took: reader.readDuration(),
      due: reader.readDay(),
      opens: reader.readTime(),
      content: reader.readBytes(),
      tint: reader.readColor(),
      on: reader.readBool(),
      shade: reader.readNullable(ShadeCodec.read),
      tags: reader.readList((item) => item.readString()),
    }));
  },
  write: (writer: OahuWriter, value: Reading): void => {
    writer.nested(() => {
      writer.writeInt(value.count);
      writer.writeLong(value.total);
      writer.writeDouble(value.ratio);
      writer.writeString(value.label);
      writer.writeInstant(value.at);
      writer.writeDuration(value.took);
      writer.writeDay(value.due);
      writer.writeTime(value.opens);
      writer.writeBytes(value.content);
      writer.writeColor(value.tint);
      writer.writeBool(value.on);
      writer.writeNullable(value.shade, ShadeCodec.write);
      writer.writeList(value.tags, (item, tag) => {
        item.writeString(tag);
      });
    });
  },
};

export type Notice =
  { readonly kind: "Saved"; readonly name: string; readonly size: number } | { readonly kind: "Lost" };

export const NoticeCodec = {
  read: (reader: OahuReader): Notice => {
    return reader.nested((): Notice => {
      switch (reader.readIndex(2)) {
        case 0:
          return { kind: "Saved", name: reader.readString(), size: reader.readInt() };
        default:
          return { kind: "Lost" };
      }
    });
  },
  write: (writer: OahuWriter, value: Notice): void => {
    writer.nested(() => {
      switch (value.kind) {
        case "Saved":
          writer.writeIndex(0, 2);
          writer.writeString(value.name);
          writer.writeInt(value.size);
          break;
        case "Lost":
          writer.writeIndex(1, 2);
          break;
      }
    });
  },
};

export interface Entry {
  readonly key: string;
  readonly text: string;
  readonly rank: number;
}

export const EntryCodec = {
  read: (reader: OahuReader): Entry => {
    return reader.nested(() => ({ key: reader.readString(), text: reader.readString(), rank: reader.readInt() }));
  },
  write: (writer: OahuWriter, value: Entry): void => {
    writer.nested(() => {
      writer.writeString(value.key);
      writer.writeString(value.text);
      writer.writeInt(value.rank);
    });
  },
};

export interface Query {
  readonly text: string;
  readonly limit: number;
}

export const QueryCodec = {
  read: (reader: OahuReader): Query => {
    return reader.nested(() => ({ text: reader.readString(), limit: reader.readInt() }));
  },
  write: (writer: OahuWriter, value: Query): void => {
    writer.nested(() => {
      writer.writeString(value.text);
      writer.writeInt(value.limit);
    });
  },
};

/** The model of the contract SessionViewModel, over the port of its exporter. Close it with `close`. */
export class SessionViewModel {
  private readonly connection: OahuConnection;

  /** The state Level: the value the exporter last published. */
  readonly level: OahuState<Reading>;
  /** The editable Title: the value the exporter last settled on; `set` proposes another. */
  readonly title: OahuEditable<string>;
  /** The events Notices. */
  readonly notices: OahuEvents<Notice>;
  /** The events Pings, which carry no value. */
  readonly pings: OahuEvents<undefined>;
  /** The keyed list Entries. */
  readonly entries: OahuKeyedList<Entry>;

  constructor(port: OahuPort) {
    this.connection = new OahuConnection(port);
    this.level = subscribeState(this.connection, 0, ReadingCodec.read);
    this.title = subscribeEditable(
      this.connection,
      1,
      0,
      (reader) => reader.readString(),
      (writer, value) => {
        writer.writeString(value);
      },
    );
    this.notices = subscribeEvents(this.connection, 2, NoticeCodec.read);
    this.pings = subscribeEvents(this.connection, 3, () => undefined);
    this.entries = subscribeKeyedList(this.connection, 4, (row) => row.key, EntryCodec.read);
  }

  /** Calls Reset on the view model. */
  reset(): void {
    this.connection.call(1);
  }

  /** Calls Choose on the view model. */
  choose(shade: Shade | null): void {
    this.connection.call(2, (writer) => {
      writer.writeNullable(shade, ShadeCodec.write);
    });
  }

  /** Calls Load on the view model without waiting for its work to end. */
  load(query: Query): void {
    this.connection.call(3, (writer) => {
      QueryCodec.write(writer, query);
    });
  }

  /** Calls Load on the view model and waits until the call's work has ended, or the screen closes. */
  awaitLoad(query: Query, signal?: OahuAbortSignal): Promise<void> {
    return this.connection.callAwaited(
      3,
      (writer) => {
        QueryCodec.write(writer, query);
      },
      signal,
    );
  }

  /** Calls Fail on the view model. */
  fail(): void {
    this.connection.call(4);
  }

  /** Closes the model: every stream ends, and no call reaches the port after it. */
  close(): void {
    this.connection.close();
  }
}

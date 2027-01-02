// Compiled against the built package, by its own name, as an application's code is: with no DOM and no Node types,
// and with the declarations checked. It is never run. It holds the published declarations to two things: they stand
// on their own, and what is internal to the runtime is not in them.
import {
  ListOp,
  OahuConnection,
  OahuPreviewPort,
  OahuReader,
  OahuWebHost,
  OahuWriter,
  subscribeEditable,
  subscribeEvents,
  subscribeKeyedList,
  subscribeState,
  type OahuCodec,
  type OahuDotnetRuntime,
  type OahuEnumCodec,
  type OahuPort,
  type OahuReadable,
  type OahuScreen,
  type OahuScreenProvider,
  type OahuScreens,
  type OahuSink,
} from "@oahu/runtime";

interface Row {
  readonly key: string;
  readonly rank: number;
}

const readRow = (reader: OahuReader): Row =>
  reader.nested(() => ({ key: reader.readString(), rank: reader.readInt() }));
const writeRow = (writer: OahuWriter, row: Row): void => {
  writer.nested(() => {
    writer.writeString(row.key);
    writer.writeInt(row.rank);
  });
};

export function open(port: OahuPort): readonly OahuReadable<unknown>[] {
  const connection = new OahuConnection(port);
  const level = subscribeState(connection, 0, (reader) => reader.readLong());
  const title = subscribeEditable(
    connection,
    1,
    0,
    (reader) => reader.readString(),
    (writer, value) => {
      writer.writeString(value);
    },
  );
  const notices = subscribeEvents(connection, 2, (reader) => reader.readNullable((inner) => inner.readColor()));
  const entries = subscribeKeyedList(connection, 4, (row: Row) => row.key, readRow);
  const total: bigint = level.value;
  title.set(`${title.value} ${total}`);
  notices.listen((color) => color?.alpha);
  entries.onBatch((operations, rows) => operations.length + rows.length);
  void connection.callAwaited(3, (writer) => {
    writer.writeInstant(0n);
  });
  return [level, title, entries];
}

export function preview(): OahuPreviewPort {
  const port = new OahuPreviewPort();
  port.setList(4, [{ key: "a", rank: 1 }], (row) => row.key, readRow, writeRow);
  port.updateList<Row>(4, [ListOp.insert(1, { key: "b", rank: 2 }), ListOp.move(0, 1), ListOp.clear()]);
  return port;
}

// What generated code declares: a codec beside its type, and a model's class as its screen's provider.
type Shade = "light" | "dark";

export const shade: OahuEnumCodec<Shade> = {
  values: ["light", "dark"],
  read: (reader) => (reader.readIndex(2) === 0 ? "light" : "dark"),
  write: (writer, value) => {
    switch (value) {
      case "light":
        writer.writeIndex(0, 2);
        break;
      case "dark":
        writer.writeIndex(1, 2);
        break;
      default:
        writer.refuseValue();
    }
  },
};

export const row: OahuCodec<Row> = { read: readRow, write: writeRow };

export function show<TModel>(provider: OahuScreenProvider<TModel>, port: OahuPort): OahuScreen<TModel> {
  return provider.open(port);
}

// What a host's port is given.
export function deliver(sink: OahuSink, bytes: Uint8Array): void {
  sink.receive(0, bytes);
  sink.complete(1);
}

// A page's start, with the runtime that dotnet.create() resolves to.
export async function start(runtime: OahuDotnetRuntime, screens: OahuScreens): Promise<number | null> {
  const host = await OahuWebHost.start(runtime, screens);
  const root: OahuReadable<number | null> = host.root;
  // @ts-expect-error A host is made by OahuWebHost.start.
  new OahuWebHost(runtime, screens);
  return root.value;
}

export function internals(reader: OahuReader, writer: OahuWriter, connection: OahuConnection): void {
  // @ts-expect-error A generated codec never reads a bare varuint.
  reader.readVarUint();
  // @ts-expect-error A generated codec never reads a batch: a keyed list's subscription does.
  reader.readBatch(readRow);
  // @ts-expect-error Only a message's decode ends a reader.
  reader.ensureEnd();
  // @ts-expect-error A generated codec never writes a batch: a preview port does.
  writer.writeBatch([], (row: Row) => row.key, writeRow);
  // @ts-expect-error A reader is made by OahuReader.decode.
  new OahuReader(new Uint8Array(0));
  // @ts-expect-error A writer is made by OahuWriter.encode.
  new OahuWriter();
  // @ts-expect-error The connection's table of subscriptions is its own.
  connection.subscriptions.clear();
}

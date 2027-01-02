// Compiled against the built package, by its own name, as an application's code is: with no DOM and no Node types,
// and with the declarations checked. It is never run. It holds the published declarations to two things: they stand
// on their own, and what is internal to the runtime is not in them.
import {
  ListOp,
  OahuConnection,
  OahuPreviewPort,
  OahuReader,
  OahuWriter,
  subscribeEditable,
  subscribeEvents,
  subscribeKeyedList,
  subscribeState,
  type OahuPort,
  type OahuReadable,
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

// What a host's port is given.
export function deliver(sink: OahuSink, bytes: Uint8Array): void {
  sink.receive(0, bytes);
  sink.complete(1);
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

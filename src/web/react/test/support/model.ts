import {
  ListOp,
  OahuConnection,
  OahuPreviewPort,
  subscribeEditable,
  subscribeEvents,
  subscribeKeyedList,
  subscribeState,
  type OahuAbortSignal,
  type OahuEditable,
  type OahuEvents,
  type OahuKeyedList,
  type OahuPort,
  type OahuReadable,
  type OahuReader,
  type OahuScreen,
  type OahuSink,
  type OahuState,
  type OahuWriter,
} from "@oahu/runtime";

export interface Row {
  readonly key: string;
  readonly label: string;
}

const keyOf = (row: Row): string => row.key;
const readRow = (reader: OahuReader): Row =>
  reader.nested(() => ({ key: reader.readString(), label: reader.readString() }));
const writeRow = (writer: OahuWriter, row: Row): void => {
  writer.nested(() => {
    writer.writeString(row.key);
    writer.writeString(row.label);
  });
};
const readText = (reader: OahuReader): string => reader.readString();
const writeText = (writer: OahuWriter, value: string): void => {
  writer.writeString(value);
};

/**
 * The port of a test's screen: the runtime's preview port, which plays the exporter in memory, with one difference.
 * The preview port ends every awaited call at once, and this one leaves the calls of member 2 waiting, as a C# method
 * whose task has not ended does, until the test completes them.
 */
class WaitingPort implements OahuPort {
  readonly preview = new OahuPreviewPort();
  readonly waiting: number[] = [];
  readonly cancelled: number[] = [];
  private sink: OahuSink | null = null;

  connect(sink: OahuSink): void {
    this.sink = sink;
    this.preview.connect(sink);
  }

  subscribe(stream: number): void {
    this.preview.subscribe(stream);
  }

  unsubscribe(stream: number): void {
    this.preview.unsubscribe(stream);
  }

  run(member: number, argument: Uint8Array): void {
    this.preview.run(member, argument);
  }

  runAwaited(member: number, call: number, argument: Uint8Array): boolean {
    if (member !== 2) return this.preview.runAwaited(member, call, argument);
    this.waiting.push(call);
    return false;
  }

  cancel(call: number): void {
    this.cancelled.push(call);
  }

  reportFault(message: string): void {
    this.preview.reportFault(message);
  }

  /** Ends the oldest call that waits. */
  complete(): void {
    const call = this.waiting.shift();
    if (call === undefined) throw new Error("No call waits.");
    this.sink?.complete(call);
  }
}

/**
 * A model written as the emitter generates one, over the port above: a state, a text editable, events, a keyed list,
 * a method and a method with a task.
 */
export class TestModel {
  static readonly contract = "TestViewModel";
  static readonly contractHash = "00000000000000aa";
  static readonly open = (_port: OahuPort): OahuScreen<TestModel> => {
    throw new Error("A test makes its model itself.");
  };

  readonly port = new WaitingPort();
  readonly count: OahuState<number>;
  readonly title: OahuEditable<string>;
  readonly notices: OahuEvents<string>;
  readonly rows: OahuKeyedList<Row>;
  readonly #connection: OahuConnection;

  /** `settle` is the view model's answer to a proposed title: what it settles on. It accepts by default. */
  constructor(settle: (proposed: string, held: string) => string = (proposed) => proposed) {
    const preview = this.port.preview;
    let held = "";
    let count = 0;
    preview.setState(0, (writer) => {
      writer.writeInt(count);
    });
    preview.setState(1, (writer) => {
      writeText(writer, held);
    });
    preview.setList(3, [], keyOf, readRow, writeRow);
    preview.onEdit(0, 1, readText, writeText, (proposed) => (held = settle(proposed, held)));
    preview.onMethod(1, () => () => {
      count++;
      preview.setState(0, (writer) => {
        writer.writeInt(count);
      });
    });
    this.#connection = new OahuConnection(this.port);
    this.count = subscribeState(this.#connection, 0, (reader) => reader.readInt());
    this.title = subscribeEditable(this.#connection, 1, 0, readText, writeText);
    this.notices = subscribeEvents(this.#connection, 2, readText);
    this.rows = subscribeKeyedList(this.#connection, 3, keyOf, readRow);
    // What the view model does on its own: it sets the title.
    this.setTitle = (text) => {
      held = text;
      preview.setState(1, (writer) => {
        writeText(writer, text);
      });
    };
  }

  readonly setTitle: (text: string) => void;

  readonly increment = (): void => {
    this.#connection.call(1);
  };

  readonly awaitWork = (signal?: OahuAbortSignal): Promise<void> => this.#connection.callAwaited(2, undefined, signal);

  /** Publishes one occurrence of the events. */
  announce(text: string): void {
    this.port.preview.publish(2, (writer) => {
      writeText(writer, text);
    });
  }

  setRows(...rows: Row[]): void {
    this.port.preview.setList(3, rows, keyOf, readRow, writeRow);
  }

  updateRows(...operations: ListOp<Row>[]): void {
    this.port.preview.updateList(3, operations);
  }

  close(): void {
    this.#connection.close();
  }
}

/** A readable that counts the listeners it has, over another. */
export class Counted<T> implements OahuReadable<T> {
  listeners = 0;
  subscribed = 0;

  constructor(private readonly inner: OahuReadable<T>) {}

  get value(): T {
    return this.inner.value;
  }

  readonly subscribe = (listener: () => void): (() => void) => {
    this.listeners++;
    this.subscribed++;
    const remove = this.inner.subscribe(listener);
    let removed = false;
    return () => {
      if (removed) return;
      removed = true;
      this.listeners--;
      remove();
    };
  };
}

/** A value a test sets, as a readable: a host's root in a test. */
export class Value<T> implements OahuReadable<T> {
  private readonly listeners = new Set<() => void>();

  constructor(private current: T) {}

  get value(): T {
    return this.current;
  }

  readonly subscribe = (listener: () => void): (() => void) => {
    // A wrapper, so the same function added twice is two listeners.
    const entry = (): void => {
      listener();
    };
    this.listeners.add(entry);
    return () => this.listeners.delete(entry);
  };

  publish(value: T): void {
    this.current = value;
    for (const listener of [...this.listeners]) listener();
  }
}

export { ListOp };

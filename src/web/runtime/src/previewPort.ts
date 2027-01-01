import { OahuCodecError, OahuFormatError } from "./errors.js";
import { applyBatch } from "./keyedList.js";
import { ListOp } from "./listOp.js";
import { previewHooks, type OahuPort, type OahuPreviewHooks, type OahuSink } from "./port.js";
import { OahuReader, type OahuRead } from "./reader.js";
import { OahuWriter, type OahuWrite, type PreviewField } from "./writer.js";

/** One member call a screen made, with a copy of its argument's bytes. */
export interface OahuPreviewCall {
  readonly member: number;
  readonly argument: Uint8Array;
}

const MAX_PER_TURN = 1_000_000;
const MAX_ROUNDS = 100;

/** A message, with the fields whose contract equality is not that of their bytes. */
interface PreviewMessage {
  readonly bytes: Uint8Array;
  readonly fields: readonly PreviewField[];
}

function sameValue(message: PreviewMessage, other: PreviewMessage | null): boolean {
  if (other?.bytes.length !== message.bytes.length || other.fields.length !== message.fields.length) return false;
  // The fields compare by value. The bytes between them, such as tags, lengths and other values, compare as bytes.
  let start = 0;
  for (let index = 0; index < message.fields.length; index++) {
    const field = message.fields[index]!;
    const match = other.fields[index]!;
    if (field.start !== match.start || field.end !== match.end || !Object.is(field.value, match.value)) return false;
    if (!sameBytes(message.bytes, other.bytes, start, field.start)) return false;
    start = field.end;
  }
  return sameBytes(message.bytes, other.bytes, start, message.bytes.length);
}

function sameBytes(bytes: Uint8Array, other: Uint8Array, start: number, end: number): boolean {
  for (let index = start; index < end; index++) if (bytes[index] !== other[index]) return false;
  return true;
}

/** The port checks the observer and the delivery limit before it asks for the message's bytes. */
type Deliver = (encode: () => Uint8Array) => void;

/** What a stream of the preview holds. A preview port belongs to one screen, so each has at most one subscriber. */
interface PreviewStream {
  readonly kind: "state" | "events" | "rows";
  /** Takes a published message and returns how many list operations it queued, or null if nothing changed. */
  publish(message: PreviewMessage, subscribed: boolean): number | null;
  replay(deliver: Deliver): void;
  drain(deliver: Deliver): void;
  discardPending(): void;
}

class PreviewEvents implements PreviewStream {
  readonly kind = "events";
  private pending: Uint8Array[] = [];

  publish(message: PreviewMessage, subscribed: boolean): number {
    if (subscribed) this.pending.push(message.bytes);
    return 0;
  }

  replay(): void {
    // Events replay nothing.
  }

  drain(deliver: Deliver): void {
    const batch = this.pending;
    this.pending = [];
    for (const bytes of batch) deliver(() => bytes);
  }

  discardPending(): void {
    this.pending = [];
  }
}

class PreviewState implements PreviewStream {
  readonly kind = "state";
  private current: PreviewMessage | null = null;
  private delivered: PreviewMessage | null = null;

  publish(message: PreviewMessage): number | null {
    // Setting a state to its current value publishes nothing.
    if (sameValue(message, this.current)) return null;
    this.current = message;
    return 0;
  }

  replay(deliver: Deliver): void {
    const value = this.current;
    if (value === null) return;
    this.delivered = value;
    deliver(() => value.bytes);
  }

  drain(deliver: Deliver): void {
    // Several changes are one message. A change and its reversal are none.
    if (this.current !== null && !sameValue(this.current, this.delivered)) this.replay(deliver);
  }

  discardPending(): void {
    this.delivered = null;
  }
}

interface BatchPart {
  readonly size: number;
  readonly write: (writer: OahuWriter) => void;
}

class PreviewRows<T> implements PreviewStream {
  readonly kind = "rows";
  private rows: readonly T[] | null = null;
  // A new seed keeps the observer's queue. Each part writes its rows with the codec it was made with.
  readonly pending: BatchPart[];

  constructor(
    private readonly keyOf: (row: T) => string,
    private readonly readRow: OahuRead<T>,
    private readonly writeRow: OahuWrite<T>,
    previous: PreviewRows<unknown> | null,
  ) {
    this.pending = previous?.pending ?? [];
  }

  publish(message: PreviewMessage, subscribed: boolean): number {
    const operations = OahuReader.decode(message.bytes, (reader) => reader.readBatch(this.readRow));
    this.rows = applyBatch(this.rows, operations, this.keyOf);
    if (!subscribed) return 0;
    this.pending.push({
      size: operations.length,
      write: (writer) => {
        writer.writeOperations(operations, this.keyOf, this.writeRow);
      },
    });
    return operations.length;
  }

  writeBatch(writer: OahuWriter, operations: readonly ListOp<T>[]): void {
    writer.writeBatch(operations, this.keyOf, this.writeRow);
  }

  replay(deliver: Deliver): void {
    const snapshot = this.rows;
    if (snapshot === null) return;
    deliver(() =>
      OahuWriter.encode((writer) => {
        writer.writeBatch(replayOperations(snapshot), this.keyOf, this.writeRow);
      }),
    );
  }

  drain(deliver: Deliver): void {
    if (this.pending.length === 0) return;
    // Several batches before a delivery are one message, the operations of the first followed by the next.
    const batch = this.pending.splice(0);
    deliver(() =>
      OahuWriter.encode((writer) => {
        writer.writeCount(batch.reduce((total, part) => total + part.size, 0));
        for (const part of batch) part.write(writer);
      }),
    );
  }

  discardPending(): void {
    this.pending.length = 0;
  }
}

function replayOperations<T>(rows: readonly T[]): ListOp<T>[] {
  return [ListOp.clear(), ...rows.map((row, index) => ListOp.insert(index, row))];
}

// A new identity on every subscribe keeps a pending event from reaching the observer that replaces this one. A list's
// seed replaces the source, codecs included, under the same observer.
interface Observer {
  readonly stream: number;
  source: PreviewStream;
}

type Phase = "idle" | "call" | "replay" | "drain";

/** The first fault a preview port recorded, which it throws to whoever drives it. */
class PreviewFault extends Error {
  override readonly name = "OahuPreviewFault";
}

/**
 * A port with no C# behind it: it plays the exporter of one screen in memory, for a test of a model or a screen and
 * for a preview of one. Seed each state, editable and keyed list, answer edits and methods, then make the model over
 * it. It delivers as the exporter does: a subscribe replays the current value or rows before it returns, a state that
 * is set to its current value publishes nothing, several changes to a state are one message, several batches of a
 * list are one batch, and what a member changes has reached the screen when the outermost call returns.
 *
 * A fault the screen's connection reports is recorded in {@link OahuPreviewPort.reportedFault}, and nothing ends: the
 * port then throws it from every call. Streams and members are named by their numbers, as on any port; a generated
 * model's preview gives them names.
 */
export class OahuPreviewPort implements OahuPort {
  private readonly streams = new Map<number, PreviewStream>();
  private readonly observers = new Map<number, Observer>();
  private readonly queued = new Set<number>();
  private readonly methods = new Map<number, OahuRead<() => void>>();
  private readonly history: OahuPreviewCall[] = [];
  private readonly failures: unknown[] = [];
  private fault: PreviewFault | null = null;
  private sink: OahuSink | null = null;
  private closed = false;
  private phase: Phase = "idle";
  private readingMember: number | null = null;
  private publishingStream: number | null = null;
  private encodingStream: number | null = null;
  private deliveries = 0;
  private listOperations = 0;

  /** @internal */
  readonly [previewHooks]: OahuPreviewHooks;

  constructor() {
    // eslint-disable-next-line @typescript-eslint/no-this-alias -- The hooks are the port's own, under a key only the connection knows.
    const port = this;
    this[previewHooks] = {
      get reportedFault(): string | null {
        return port.reportedFault;
      },
      checkOutsideValueCode: () => {
        this.checkOutsideValueCode();
      },
      disconnect: () => {
        this.disconnect();
      },
    };
  }

  /** Every member call the screen made, in order. */
  get calls(): readonly OahuPreviewCall[] {
    return this.history.slice();
  }

  /** What the handlers of {@link OahuPreviewPort.onMethod} and {@link OahuPreviewPort.onEdit} threw, as a host hears a method's failure. */
  get reportedFailures(): readonly unknown[] {
    return this.failures.slice();
  }

  /** The number of streams the screen is subscribed to now, so a test can check that a close leaves none. */
  get liveSubscriptions(): number {
    return this.observers.size;
  }

  /** The first fault reported to the port, or null. */
  get reportedFault(): string | null {
    return this.fault?.message ?? null;
  }

  /** Seeds a state's or an editable's value, or publishes it once the screen has subscribed. */
  setState(stream: number, write: (writer: OahuWriter) => void): void {
    this.turn(() => {
      const source = this.seedable(stream) ?? new PreviewState();
      if (source.kind !== "state") throw new Error(`Stream ${stream} is not state.`);
      this.publishTo(stream, source, write);
    });
  }

  /**
   * Seeds a keyed list's rows, or replaces its rows with these, as one batch, once the screen has subscribed. Both row
   * codecs are given, so later batches also change the rows a later subscribe replays. A seed that fails leaves the
   * rows and their codecs unchanged.
   */
  setList<T>(
    stream: number,
    rows: readonly T[],
    keyOf: (row: T) => string,
    readRow: OahuRead<T>,
    writeRow: OahuWrite<T>,
  ): void {
    this.turn(() => {
      const previous = this.seedable(stream) ?? null;
      if (previous !== null && !(previous instanceof PreviewRows)) throw new Error(`Stream ${stream} is not a list.`);
      const source = new PreviewRows(keyOf, readRow, writeRow, previous as PreviewRows<unknown> | null);
      this.publishTo(stream, source, (writer) => {
        writer.writeBatch(replayOperations(rows), keyOf, writeRow);
      });
    });
  }

  /**
   * Changes a keyed list that {@link OahuPreviewPort.setList} seeded by one batch of operations, written with the
   * seed's row codecs. The batch is checked against the rows as a screen checks one: a batch that breaks a rule throws
   * and leaves the rows unchanged. An empty batch does nothing.
   */
  updateList<T>(stream: number, operations: readonly ListOp<T>[]): void {
    this.turn(() => {
      if (operations.length === 0) return;
      const source = this.seedable(stream);
      if (!(source instanceof PreviewRows)) {
        throw new Error(
          source === undefined
            ? `Stream ${stream} has no rows to update: give its rows with setList first.`
            : source.kind === "state"
              ? `Stream ${stream} is a state, so it has a value, not rows.`
              : `Stream ${stream} is a subscribed events stream, so it has occurrences, not rows.`,
        );
      }
      // Rows of another type than the seed's fail in its key accessor or its row writer, which the publish reports.
      const rows = source as PreviewRows<T>;
      this.publishTo(stream, rows, (writer) => {
        rows.writeBatch(writer, operations);
      });
    });
  }

  // An events stream with no observer holds nothing, so a seed may still make it a state or a list.
  private seedable(stream: number): PreviewStream | undefined {
    const source = this.streams.get(stream);
    return source?.kind === "events" && !this.observers.has(stream) ? undefined : source;
  }

  /**
   * Publishes one message on a stream. A stream never seeded is events: the message is one occurrence, which reaches
   * the screen if it is subscribed and no one otherwise. On a seeded state or list, it also changes what a later
   * subscribe replays.
   */
  publish(stream: number, write: (writer: OahuWriter) => void = nothing): void {
    this.turn(() => {
      let source = this.streams.get(stream);
      if (source === undefined) {
        source = new PreviewEvents();
        this.streams.set(stream, source);
      }
      this.publishTo(stream, source, write);
    });
  }

  private publishTo(stream: number, source: PreviewStream, write: (writer: OahuWriter) => void): void {
    const subscribed = this.observers.has(stream);
    if (source.kind === "events" && !subscribed) return;
    this.publishingStream = stream;
    let added: number | null;
    try {
      const message = OahuWriter.encodePreview(write);
      // A writer may have caught a refused call and finished the message.
      this.throwIfFaulted();
      added = source.publish(message, subscribed);
    } finally {
      this.publishingStream = null;
    }
    // Row readers and key accessors also ran during the publication.
    this.throwIfFaulted();
    if (added === null) return;
    // A list's new source is kept only once its seed has succeeded.
    this.streams.set(stream, source);
    const observer = this.observers.get(stream);
    if (observer !== undefined) observer.source = source;
    if (this.phase === "replay" || this.phase === "drain") {
      this.listOperations += added;
      if (this.listOperations > MAX_PER_TURN)
        this.stop(`Preview exceeded the list operation limit on stream ${stream}.`);
    }
    if (subscribed) this.queued.add(stream);
  }

  /**
   * Answers a member: `read` decodes the argument and returns the action to take once the whole argument has been
   * checked. A member with no handler is recorded in {@link OahuPreviewPort.calls} and does nothing. What the action
   * throws is a failure, kept in {@link OahuPreviewPort.reportedFailures}, and the screen hears nothing of it.
   */
  onMethod(member: number, read: OahuRead<() => void>): void {
    this.checkOpen();
    this.methods.set(member, read);
  }

  /**
   * Answers an editable's edit member: what `settle` returns for the proposed value is published as the settled value
   * of `stream`. By default the proposal is accepted. Return the current value to refuse it, which publishes nothing.
   */
  onEdit<T>(
    member: number,
    stream: number,
    read: OahuRead<T>,
    write: OahuWrite<T>,
    settle: (proposed: T) => T = (proposed) => proposed,
  ): void {
    this.onMethod(member, (reader) => {
      const proposed = read(reader);
      return () => {
        const settled = settle(proposed);
        this.setState(stream, (writer) => {
          write(writer, settled);
        });
      };
    });
  }

  connect(sink: OahuSink): void {
    this.checkOpen();
    if (this.sink !== null) throw new Error("A preview port belongs to one screen.");
    this.sink = sink;
  }

  subscribe(stream: number): void {
    this.turn(() => {
      if (this.sink === null || this.observers.has(stream)) throw new Error(`Stream ${stream} cannot subscribe.`);
      let source = this.streams.get(stream);
      if (source === undefined) {
        source = new PreviewEvents();
        this.streams.set(stream, source);
      }
      const observer: Observer = { stream, source };
      this.observers.set(stream, observer);
      try {
        source.replay((encode) => {
          this.deliver(observer, encode);
        });
      } catch (failure) {
        if (this.observers.get(stream) === observer) this.detach(observer);
        throw failure;
      }
    });
  }

  unsubscribe(stream: number): void {
    this.checkOutsideValueCode();
    const observer = this.observers.get(stream);
    if (observer !== undefined) this.detach(observer);
  }

  private detach(observer: Observer): void {
    this.observers.delete(observer.stream);
    // A queued source keeps its place if another observer subscribes before the drain.
    observer.source.discardPending();
  }

  run(member: number, argument: Uint8Array): void {
    this.turn(() => {
      if (this.sink === null) throw new Error("Connect the screen before calling a member.");
      const bytes = argument.slice();
      this.history.push({ member, argument: bytes });
      const read = this.methods.get(member);
      if (read === undefined) return;
      const action = this.readAction(member, bytes, read);
      // A reader can catch a refused call and still return an action.
      this.checkOpen();
      try {
        action();
      } catch (failure) {
        if (failure !== this.fault) this.failures.push(failure);
      }
      // The action may have caught a fault from a nested call.
      this.throwIfFaulted();
    });
  }

  /**
   * Runs the member as `run` does and answers true: a preview never completes a call later, so a call the screen
   * awaits returns once the member's handler has returned.
   */
  runAwaited(member: number, _call: number, argument: Uint8Array): boolean {
    this.run(member, argument);
    return true;
  }

  /** Ignored: a preview never leaves a call waiting, so the screen never has one to cancel. */
  cancel(_call: number): void {
    // Nothing waits.
  }

  private readAction(member: number, bytes: Uint8Array, read: OahuRead<() => void>): () => void {
    this.readingMember = member;
    try {
      return OahuReader.decode(bytes, read);
    } catch (failure) {
      this.stop(`Member ${member} failed during argument decoding: ${describe(failure)}`);
    } finally {
      this.readingMember = null;
    }
  }

  /** Records the first fault and returns: a preview has no app to end. */
  reportFault(message: string): void {
    this.fault ??= new PreviewFault(message);
  }

  private stop(message: string): never {
    this.reportFault(message);
    throw this.fault ?? new PreviewFault(message);
  }

  private encodeDelivery(stream: number, encode: () => Uint8Array): Uint8Array {
    this.encodingStream = stream;
    try {
      const message = encode();
      // A row codec may have caught a refused call and finished writing.
      this.throwIfFaulted();
      return message;
    } catch (failure) {
      this.stop(`Stream ${stream} failed during delivery encoding: ${describe(failure)}`);
    } finally {
      this.encodingStream = null;
    }
  }

  private deliver(observer: Observer, encode: () => Uint8Array): void {
    if (this.observers.get(observer.stream) !== observer) return;
    if (this.phase === "drain" && ++this.deliveries > MAX_PER_TURN) {
      this.stop(`Preview exceeded the delivery limit on stream ${observer.stream}.`);
    }
    const bytes = this.encodeDelivery(observer.stream, encode);
    // A replay can nest before the drain, and shares the drain's allowance of list operations.
    const previous = this.phase;
    if (this.phase === "call") this.phase = "replay";
    try {
      this.sink?.receive(observer.stream, bytes);
    } finally {
      this.phase = previous;
    }
    this.throwIfFaulted();
  }

  // One outermost call into the port: what it changes is delivered before it returns.
  private turn(action: () => void): void {
    this.checkOpen();
    if (this.phase !== "idle") {
      action();
      return;
    }
    this.phase = "call";
    this.deliveries = 0;
    this.listOperations = 0;
    try {
      // An action can change state before it throws. Those changes settle in this turn too.
      let failed = false;
      let failure: unknown;
      try {
        action();
      } catch (thrown) {
        failed = true;
        failure = thrown;
      }
      try {
        this.drain();
      } catch (drainFailure) {
        // The action's failure is the one the driver sees.
        if (!failed) throw drainFailure;
      }
      // What the action threw leaves as it was thrown.
      if (failed) throw failure;
    } finally {
      this.phase = "idle";
    }
  }

  private drain(): void {
    this.phase = "drain";
    let rounds = 0;
    while (this.queued.size > 0 && !this.closed && this.fault === null) {
      const streams = [...this.queued];
      if (++rounds > MAX_ROUNDS) this.stop(`Preview feedback exceeded 100 rounds on stream ${streams[0] ?? 0}.`);
      for (const stream of streams) {
        this.queued.delete(stream);
        const observer = this.observers.get(stream);
        if (observer === undefined) continue;
        observer.source.drain((encode) => {
          this.deliver(observer, encode);
        });
      }
    }
  }

  // Called by the screen's connection as it closes, also after a fault.
  private disconnect(): void {
    this.checkOutsideValueCode();
    this.closed = true;
    this.sink = null;
    this.queued.clear();
    this.observers.clear();
    this.streams.clear();
    this.methods.clear();
  }

  private checkOpen(): void {
    this.throwIfFaulted();
    if (this.closed) throw new Error("The preview screen is closed.");
    this.checkOutsideValueCode();
  }

  // A codec the port runs must not call back into the port.
  private checkOutsideValueCode(): void {
    if (this.readingMember !== null)
      this.stop(`Cannot enter the preview port while decoding member ${this.readingMember}.`);
    if (this.publishingStream !== null) {
      this.stop(`Cannot enter the preview port while publishing stream ${this.publishingStream}.`);
    }
    if (this.encodingStream !== null) {
      this.stop(`Cannot enter the preview port while encoding stream ${this.encodingStream}.`);
    }
  }

  private throwIfFaulted(): void {
    if (this.fault !== null) throw this.fault;
  }
}

function nothing(): void {
  // An occurrence of an events stream of no value has no bytes.
}

// Only the messages this runtime wrote are passed on; any other failure is named by its kind.
function describe(failure: unknown): string {
  if (failure instanceof OahuFormatError || failure instanceof OahuCodecError) return failure.message;
  return failure instanceof Error ? failure.constructor.name || "Error" : typeof failure;
}

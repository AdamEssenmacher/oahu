import type { OahuConnection } from "./connection.js";
import type { OahuRead } from "./reader.js";
import type { OahuWrite } from "./writer.js";

/**
 * A value that changes, in the shape React's `useSyncExternalStore` takes: `subscribe` registers a listener that is
 * called, with no argument, after `value` has changed, and returns the function that removes it. `value` is the same
 * object until it changes, and a value it gave never changes afterwards.
 */
export interface OahuReadable<T> {
  readonly value: T;
  /** A function of its own, so it can be passed on without the store. */
  readonly subscribe: (listener: () => void) => () => void;
}

/**
 * The listeners of a store. A listener is called in the order it was added, and never after it was removed, also when
 * it is removed while the others are being called. One added meanwhile is first called for the next change.
 *
 * @internal
 */
export class Listeners<L extends (...parameters: never[]) => void> {
  private entries: { readonly listener: L; active: boolean }[] = [];

  get isEmpty(): boolean {
    return this.entries.length === 0;
  }

  add(listener: L): () => void {
    const entry = { listener, active: true };
    // A new array each time, so a call in progress keeps the listeners it started with.
    this.entries = [...this.entries, entry];
    return () => {
      if (!entry.active) return;
      entry.active = false;
      this.entries = this.entries.filter((other) => other !== entry);
    };
  }

  call(...parameters: Parameters<L>): void {
    for (const entry of this.entries) {
      if (entry.active) (entry.listener as (...values: Parameters<L>) => void)(...parameters);
    }
  }

  clear(): void {
    for (const entry of this.entries) entry.active = false;
    this.entries = [];
  }
}

/**
 * A state of a contract: the value the exporter last published. It has a value from the moment its model is made,
 * because a state replays its current value while it is subscribed. Once its stream ends, at the screen's close, it
 * keeps its last value and its listeners hear nothing more.
 */
export class OahuState<T> implements OahuReadable<T> {
  private current: T;
  private readonly listeners = new Listeners<() => void>();

  /** @internal */
  constructor(initial: T) {
    this.current = initial;
  }

  /** The value now. */
  get value(): T {
    return this.current;
  }

  /**
   * Registers a listener for each later value, and returns the function that removes it. It is a function of its
   * own, so a component can pass it on without the state.
   */
  readonly subscribe = (listener: () => void): (() => void) => this.listeners.add(listener);

  /**
   * Gives the state its next value and tells its listeners.
   *
   * @internal
   */
  publish(value: T): void {
    this.current = value;
    this.listeners.call();
  }
}

/**
 * An editable of a contract: the value the exporter last settled on, and {@link OahuEditable.set}, which proposes
 * another. A proposal stores nothing here: the view model accepts it, changes it or refuses it, and the editable gives
 * what the exporter then publishes, which has been applied when `set` returns, unless `set` was called while another
 * message was being applied.
 */
export class OahuEditable<T> extends OahuState<T> {
  /**
   * Proposes a value through the editable's edit member. Ignored once the editable's stream has ended. It is a
   * function of its own, so a component can pass it on without the editable.
   */
  readonly set: (value: T) => void;

  /** @internal */
  constructor(initial: T, propose: (value: T) => void) {
    super(initial);
    this.set = (value) => {
      propose(value);
    };
  }
}

/**
 * Subscribes a state and returns it with its replayed value. A port that delivers no current value during the
 * subscribe has broken the seam: the connection faults and this throws.
 */
export function subscribeState<T>(connection: OahuConnection, stream: number, read: OahuRead<T>): OahuState<T> {
  return open(connection, stream, read, (value) => new OahuState(value));
}

/** Subscribes an editable, as {@link subscribeState} subscribes a state, and binds its edit member. */
export function subscribeEditable<T>(
  connection: OahuConnection,
  stream: number,
  member: number,
  read: OahuRead<T>,
  write: OahuWrite<T>,
): OahuEditable<T> {
  // The edit is bound once the subscription is open, which is after the store is made at the replay.
  let propose: ((value: T) => void) | null = null;
  const editable = open(connection, stream, read, (value) => new OahuEditable(value, (next) => propose?.(next)));
  propose = connection.bindEdit(stream, member, write);
  return editable;
}

// The store is made when the replay is accepted, so it holds the value even when the replay is applied after a
// message that is being applied now.
function open<T, S extends OahuState<T>>(
  connection: OahuConnection,
  stream: number,
  read: OahuRead<T>,
  create: (value: T) => S,
): S {
  // A holder, as the compiler does not follow an assignment made in a callback.
  const made: { state: S | null } = { state: null };
  connection.openSubscription(
    stream,
    read,
    (value) => {
      made.state ??= create(value);
      return value;
    },
    (value) => {
      made.state?.publish(value);
    },
    { requiresReplay: true },
  );
  if (made.state === null) throw new Error(`Stream ${stream} opened without a current value.`);
  return made.state;
}

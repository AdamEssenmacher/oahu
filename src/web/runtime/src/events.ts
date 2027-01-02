import type { OahuConnection } from "./connection.js";
import type { OahuRead } from "./reader.js";
import { Listeners } from "./state.js";

/** How many occurrences an events stream keeps for its first listener. */
export const EVENT_CAPACITY = 64;

/**
 * The events of a contract: occurrences with no current value. A model subscribes the stream when it is made, and a
 * screen often starts to listen a little later, so the stream keeps what arrives meanwhile:
 *
 * - The first listener receives, before {@link OahuEvents.listen} returns, the newest 64 occurrences that arrived
 *   since the model subscribed, in order.
 * - Each listener then receives each occurrence once, while it is being applied, consecutive equal ones included.
 * - Once the first listener has started, an occurrence that arrives while no one listens is dropped, so a screen that
 *   comes back does not repeat an old announcement.
 * - When the stream ends, at the screen's close, what still waits for a first listener is discarded, and a listener
 *   hears nothing more.
 *
 * A listener that throws while an occurrence is applied is a fault of the screen's connection. What the first listener
 * throws on an occurrence that was kept is not: the screen's own code called {@link OahuEvents.listen}, so the failure
 * leaves `listen` to that code, and the listener is removed.
 */
export class OahuEvents<T> {
  // The occurrences kept for the first listener, until it comes.
  private startup: T[] | null = [];
  private readonly listeners = new Listeners<(value: T) => void>();
  // Set when the stream's end is asked for, which can be while an occurrence is handed out, and once it has ended.
  private ending = false;
  private ended = false;
  // Work that arrived while an occurrence was being handed out, which waits behind it.
  private readonly pending: (() => void)[] = [];
  private broadcasting = false;

  /**
   * Registers a listener for each occurrence, and returns the function that removes it. It is a function of its own,
   * so a component can pass it on without the events.
   */
  readonly listen = (listener: (value: T) => void): (() => void) => {
    if (this.ending) return nothing;
    const kept = this.startup;
    this.startup = null;
    const remove = this.listeners.add(listener);
    if (kept !== null && kept.length > 0) {
      let listening = true;
      const stop = (): void => {
        listening = false;
        remove();
      };
      try {
        this.inOrder(() => {
          for (const value of kept) {
            // A listener that closes the screen hears no more of what was kept.
            if (!listening || this.ending) return;
            listener(value);
          }
        });
      } catch (failure) {
        // Its caller gets no function to remove it with.
        stop();
        throw failure;
      }
      return stop;
    }
    return remove;
  };

  /**
   * Hands one occurrence to the listeners, or keeps it for the first.
   *
   * @internal
   */
  publish(value: T): void {
    if (this.ended) return;
    if (this.startup !== null) {
      if (this.startup.length === EVENT_CAPACITY) this.startup.shift();
      this.startup.push(value);
      return;
    }
    // A listener can call a member, whose events then wait behind this one.
    this.inOrder(() => {
      this.listeners.call(value);
    });
  }

  /**
   * Ends the stream: after the occurrence being handed out, no listener hears more.
   *
   * @internal
   */
  finish(): void {
    this.ending = true;
    this.inOrder(() => {
      this.ended = true;
      this.startup = null;
      this.listeners.clear();
    });
  }

  private inOrder(action: () => void): void {
    if (this.broadcasting) {
      this.pending.push(action);
      return;
    }
    // Everything that waits still runs, in order, if a listener throws; the first failure then leaves.
    const failures: unknown[] = [];
    this.broadcasting = true;
    for (let next: (() => void) | undefined = action; next !== undefined; next = this.pending.shift()) {
      try {
        next();
      } catch (failure) {
        failures.push(failure);
      }
    }
    this.broadcasting = false;
    // What a listener threw leaves as it was thrown.
    if (failures.length > 0) throw failures[0];
  }
}

function nothing(): void {
  // Removing a listener that was never added.
}

/**
 * Subscribes an events stream once, for the life of its model: listeners come and go without another subscribe. For
 * an events stream of no value, `read` reads nothing and returns `undefined`.
 */
export function subscribeEvents<T>(connection: OahuConnection, stream: number, read: OahuRead<T>): OahuEvents<T> {
  const events = new OahuEvents<T>();
  connection.openSubscription(
    stream,
    read,
    (value) => value,
    (value) => {
      events.publish(value);
    },
    {
      finish: () => {
        events.finish();
      },
    },
  );
  return events;
}

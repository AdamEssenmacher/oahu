import { OahuBatchError, OahuCodecError, OahuFormatError } from "./errors.js";
import { previewHooks, type OahuPort, type OahuPreviewHooks, type OahuSink } from "./port.js";
import { OahuReader, type OahuRead } from "./reader.js";
import { OahuWriter, type OahuWrite } from "./writer.js";

/**
 * What {@link OahuConnection.callAwaited} takes to cancel a call: the part of a DOM `AbortSignal` it uses, so an
 * `AbortController`'s signal is one.
 */
export interface OahuAbortSignal {
  readonly aborted: boolean;
  readonly reason?: unknown;
  addEventListener(type: "abort", listener: () => void, options?: { once?: boolean }): void;
  removeEventListener(type: "abort", listener: () => void): void;
}

/** How a subscription that {@link OahuConnection.openSubscription} opens behaves. */
export interface OahuSubscriptionOptions {
  /**
   * Whether the stream promises a current value: a state, an editable or a keyed list. The port must then deliver a
   * message for the stream during its subscribe, or the connection faults.
   */
  readonly requiresReplay?: boolean;
  /** Runs once when the subscription ends: at an unsubscribe, at the screen's close or when its open fails. */
  readonly finish?: () => void;
}

// The managed loop's limit on observer deliveries in one turn.
const MAX_APPLIES_PER_DRAIN = 1_000_000;
const NO_BYTES = new Uint8Array(0);

/** A decoded message waiting for the messages that arrived before it. */
interface Pending {
  readonly stream: number;
  readonly apply: () => void;
}

/** A call run awaited. */
interface Waiter {
  // Set once the port has answered false and the call waits, never after the waiter has left the table.
  release: (() => void) | null;
}

interface Subscription {
  // Whether a message has been accepted: a stream that promises a current value must have one after its subscribe.
  received: boolean;
  readonly finish: () => void;
  // Whether this is still the stream's subscription on an open screen.
  readonly isActive: () => boolean;
  // Decodes and accepts a message inside the sink call that delivered it.
  readonly decode: (message: Uint8Array) => Pending;
}

/**
 * One screen's side of the fixed interface: the sink its port delivers to, and what a generated model calls to
 * subscribe its streams and run its members. A generated model makes one over the port its host gives it and closes it
 * with the screen. A hand-written screen uses its generated model, not the connection.
 *
 * Every message is decoded whole, and a keyed list's batch checked, inside the sink call that delivers it, and is
 * applied only then, so a model is never left half-updated. A message that arrives while another is being applied is
 * applied afterwards, in arrival order, for every kind of stream.
 *
 * A broken rule of the seam is a fault: bytes that do not decode, a batch that is not valid, a handler that throws, a
 * missing current value. The connection reports it to the port once, applies nothing more and calls the port no
 * more. A host ends the app inside the report; a test port returns.
 */
export class OahuConnection implements OahuSink {
  private port: OahuPort | null;
  private preview: OahuPreviewHooks | null;
  // A null entry reserves the stream until the port confirms its detach by returning.
  private readonly subscriptions = new Map<number, Subscription | null>();
  private readonly detaching = new Set<number>();
  private closing = false;
  private closed = false;
  private faulted = false;
  // The decoded messages of the outermost sink call, and how many of them have been applied.
  private queue: Pending[] = [];
  private applied = 0;
  private applying = false;
  // The id of the last call run awaited. Ids start at 1 and are never reused.
  private lastCall = 0;
  // Calls run awaited that have not returned, in id order.
  private readonly waiters = new Map<number, Waiter>();

  /** Connects the screen to its port, as its one sink. */
  constructor(port: OahuPort) {
    this.port = port;
    this.preview = (port as { [previewHooks]?: OahuPreviewHooks })[previewHooks] ?? null;
    port.connect(this);
  }

  /** Whether the screen has closed or faulted. Nothing is delivered and no member runs then. */
  get isClosed(): boolean {
    return this.isOver();
  }

  // A method, and not the getter, inside the class: what the connection calls out to can close the screen between two
  // reads, and the compiler takes a property it has read once as still having that value.
  private isOver(): boolean {
    return this.closed || this.faulted || (this.preview !== null && this.preview.reportedFault !== null);
  }

  /** Subscribes an events stream: `apply` runs once for each occurrence, consecutive equal ones included. */
  subscribe<T>(stream: number, read: OahuRead<T>, apply: (value: T) => void): void {
    this.openSubscription(stream, read, identity, apply);
  }

  /**
   * Installs a stream's handler and subscribes the stream. `accept` runs inside the sink call that delivered a
   * message, after the whole message decoded, and may refuse it by throwing, which is a fault. `apply` runs once no
   * other message is being applied, in arrival order, and only while this subscription is still the stream's; its
   * second argument answers whether it still is, since what `apply` calls can end it.
   *
   * An open that fails once its handler is installed closes the connection before its error leaves: the port threw
   * from its subscribe, or a current value the stream requires is missing, which is reported as a fault first, or the
   * subscription ended or the screen closed during the replay. What that close throws is dropped. One failure leaves
   * the connection open: a handler replaced this stream's subscription during its replay, and the replacement keeps
   * the stream.
   */
  openSubscription<T, A>(
    stream: number,
    read: OahuRead<T>,
    accept: (value: T) => A,
    apply: (accepted: A, isActive: () => boolean) => void,
    options: OahuSubscriptionOptions = {},
  ): void {
    if (this.isOver()) throw new Error("Cannot subscribe after the screen closed.");
    const port = this.port;
    if (port === null) throw new Error("The screen no longer has a port.");
    if (this.subscriptions.has(stream)) {
      throw new Error(
        this.subscriptions.get(stream) === null
          ? pendingDetach(stream)
          : `Stream ${stream} already has a subscription.`,
      );
    }

    // A replay can call back into any member, end this subscription or close the screen.
    const subscription: Subscription = {
      received: false,
      finish: options.finish ?? nothing,
      isActive: () => !this.isOver() && this.subscriptions.get(stream) === subscription,
      decode: (message) => {
        const accepted = accept(OahuReader.decode(message, read));
        subscription.received = true;
        // Dropped if the stream ends or the screen closes before its turn.
        return {
          stream,
          apply: () => {
            if (subscription.isActive()) apply(accepted, subscription.isActive);
          },
        };
      },
    };
    this.subscriptions.set(stream, subscription);
    try {
      port.subscribe(stream);
    } catch (failure) {
      // Whatever the port attached before it threw is detached with the other streams.
      this.closeAfterFailedOpen(failure);
    }

    if (options.requiresReplay !== true) return;
    const current = this.subscriptions.get(stream) ?? null;
    let reason: string | null = null;
    if (this.isOver()) reason = "The screen closed during replay.";
    else if (current === null) reason = "The subscription ended during replay.";
    else if (current !== subscription) throw new Error(`Stream ${stream} was replaced during replay.`);
    else if (subscription.received) return;
    if (reason !== null) this.closeAfterFailedOpen(new Error(`Stream ${stream} could not start. ${reason}`));

    // The port broke the contract. A host ends the app inside the report; a test port can return.
    const message = `Stream ${stream} received no current value during subscribe.`;
    this.fault(port, message);
    this.closeAfterFailedOpen(new Error(message));
  }

  private closeAfterFailedOpen(failure: unknown): never {
    try {
      this.close();
    } catch {
      // The open's failure is the one that leaves.
    }
    throw failure;
  }

  /**
   * Ends a stream's subscription: its handler and its bound edits stop at once, and the port detaches the stream. If
   * the port throws, the stream stays reserved and ignores deliveries until another unsubscribe, or the close,
   * succeeds.
   */
  unsubscribe(stream: number): void {
    if (this.isOver()) {
      // A faulted screen stops calling the port, but its subscriptions still end here.
      const subscription = this.subscriptions.get(stream) ?? null;
      if (subscription !== null) {
        this.subscriptions.set(stream, null);
        subscription.finish();
      }
      return;
    }
    this.preview?.checkOutsideValueCode();
    if (!this.subscriptions.has(stream)) return;
    this.detach(stream, this.port);
  }

  private detach(stream: number, port: OahuPort | null): void {
    if (this.detaching.has(stream)) return;
    this.detaching.add(stream);
    const subscription = this.subscriptions.get(stream) ?? null;
    this.subscriptions.set(stream, null);
    const failures: unknown[] = [];
    try {
      port?.unsubscribe(stream);
      this.subscriptions.delete(stream);
      if (this.closed && this.subscriptions.size === 0) this.port = null;
    } catch (failure) {
      failures.push(failure);
    } finally {
      this.detaching.delete(stream);
    }
    // The subscription ends even if the port threw. Its callback's failure follows the port's.
    if (subscription !== null) collect(failures, subscription.finish);
    throwCollected(failures, `Stream ${stream} failed to detach.`);
  }

  /**
   * Binds an editable's edit member to its stream's subscription and returns the function that proposes a value. Each
   * proposal is a member call. Proposals are ignored once this subscription of the stream ends, even if the stream is
   * subscribed again.
   */
  bindEdit<T>(stream: number, member: number, write: OahuWrite<T>): (value: T) => void {
    const subscription = this.subscriptions.get(stream) ?? null;
    if (subscription === null) {
      throw new Error(
        this.subscriptions.has(stream)
          ? pendingDetach(stream)
          : `Stream ${stream} has no subscription to bind an edit to.`,
      );
    }
    const isActive = subscription.isActive;
    return (value) => {
      this.callWhile(member, isActive, (writer) => {
        write(writer, value);
      });
    };
  }

  /**
   * Runs a member with the argument `write` writes, or with no bytes. What the member changes before it returns has
   * been applied when this returns, unless it is called while a message is being applied, which then goes first.
   * Ignored once the screen has closed. A value the writer refuses throws, and the member does not run.
   */
  call(member: number, write?: (writer: OahuWriter) => void): void {
    this.callWhile(member, () => !this.isOver(), write);
  }

  private callWhile(member: number, isActive: () => boolean, write: ((writer: OahuWriter) => void) | undefined): void {
    if (!isActive() || this.port === null) return;
    const bytes = write === undefined ? NO_BYTES : OahuWriter.encode(write);
    // The writer may have closed the screen.
    if (!isActive()) return;
    this.currentPort()?.run(member, bytes);
  }

  // The port now: code the connection called since it last looked may have closed the screen.
  private currentPort(): OahuPort | null {
    return this.port;
  }

  /**
   * Runs a member as {@link OahuConnection.call} does, and returns a promise that settles once the member's work has
   * completed. The member runs before this returns.
   *
   * The work is over when the port says so: at once for a method that returns nothing, an edit, a method that threw
   * and a `Task` that had already ended, and otherwise when the method's `Task` ends, after what it changed before
   * then has been applied. The promise also fulfils, without the member having completed, when the screen closes while
   * it waits and when a fault's report returns, and at once wherever `call` does nothing. It says nothing of the
   * outcome: a method that failed has completed too, and its failure is the host's to hear. Code that awaits it goes
   * on in a later microtask, never inside the sink call that completed it or the close that ended it.
   *
   * The promise rejects with what the writer or the port's `runAwaited` threw; the call's id stays used.
   *
   * Aborting `signal` while the call waits asks the port to cancel the call, once, in a later microtask. The call goes
   * on waiting until it completes or the screen closes, and then rejects with the signal's reason: a C# method that
   * takes a cancellation token sees its token cancelled and decides when its `Task` ends. A signal already aborted
   * still runs the member, and the cancel follows if the call waits. A call that did not wait fulfils, and so does one
   * whose signal is aborted only after it completed or the screen closed.
   */
  callAwaited(member: number, write?: (writer: OahuWriter) => void, signal?: OahuAbortSignal): Promise<void> {
    try {
      return this.runAwaited(member, write, signal);
    } catch (failure) {
      return Promise.reject(toError(failure));
    }
  }

  private runAwaited(
    member: number,
    write: ((writer: OahuWriter) => void) | undefined,
    signal: OahuAbortSignal | undefined,
  ): Promise<void> {
    if (this.isOver() || this.port === null) return Promise.resolve();
    const bytes = write === undefined ? NO_BYTES : OahuWriter.encode(write);
    // The writer may have closed the screen.
    const port = this.currentPort();
    if (this.isOver() || port === null) return Promise.resolve();
    const call = ++this.lastCall;
    const waiter: Waiter = { release: null };
    // Registered before the port is called, so a close, a fault or a completion during the call finds it.
    this.waiters.set(call, waiter);
    let completed: boolean;
    try {
      completed = port.runAwaited(member, call, bytes);
    } catch (failure) {
      // The call never waits, and its id stays used: a later completion for it is a fault.
      if (this.waiters.get(call) === waiter) this.waiters.delete(call);
      throw failure;
    }
    // A completion, a close or a fault inside the port's call let it go before it could wait.
    if (this.waiters.get(call) !== waiter) return Promise.resolve();
    if (completed) {
      this.waiters.delete(call);
      return Promise.resolve();
    }
    const released = new Promise<void>((resolve) => {
      waiter.release = resolve;
    });
    if (signal === undefined) return released;

    let cancelled = false;
    const cancel = (): void => {
      // An abort that comes once the call has ended, before the code that awaits it has gone on, cancels nothing.
      if (this.waiters.get(call) !== waiter) return;
      cancelled = true;
      // Only a microtask, so the port is never called inside the abort, a delivery or the port's own call.
      void Promise.resolve().then(() => {
        this.cancelIfWaiting(call);
      });
    };
    if (signal.aborted) cancel();
    else signal.addEventListener("abort", cancel, { once: true });
    return released.then(() => {
      signal.removeEventListener("abort", cancel);
      if (cancelled) throw toError(signal.reason ?? new Error("The call was cancelled."));
    });
  }

  // Asks the port to cancel a call if it still waits: not after it has completed or returned, on a closed screen, after
  // a fault, or once the port is gone. The call goes on waiting. No caller is on the stack, so a port that throws is a
  // fault.
  private cancelIfWaiting(call: number): void {
    if (this.isOver() || this.port === null || !this.waiters.has(call)) return;
    const port = this.port;
    try {
      port.cancel(call);
    } catch (failure) {
      this.fault(port, `Call ${call} failed during cancel: ${describe(failure)}`);
    }
  }

  /**
   * Is told that a call run awaited has completed, and lets it go. Ignored on a closed screen, as a late message is. A
   * completion for an id that is not waiting is a fault.
   */
  complete(call: number): void {
    if (this.isOver() || this.port === null) return;
    const waiter = this.waiters.get(call);
    if (waiter === undefined) {
      this.fault(this.port, `Call ${call} completed, but no call with that id is waiting.`);
      return;
    }
    this.waiters.delete(call);
    waiter.release?.();
  }

  // Lets every waiting call go, in the order the calls were made. One still inside the port's call has no promise
  // yet, and returns when the port does.
  private releaseWaiters(): void {
    const taken = [...this.waiters.values()];
    this.waiters.clear();
    for (const waiter of taken) waiter.release?.();
  }

  /**
   * Receives one message of a stream: decodes it, and checks a keyed list's batch, before this returns, and applies
   * it once no other message is being applied. Ignored on a closed screen. A message for a stream that was never
   * subscribed is a fault; one for a stream that is detaching is dropped.
   */
  receive(stream: number, message: Uint8Array): void {
    if (this.isOver() || this.port === null) return;
    const port = this.port;
    if (!((message as unknown) instanceof Uint8Array)) {
      this.fault(port, `Stream ${stream} arrived without its message's bytes.`);
      return;
    }
    const subscription = this.subscriptions.get(stream) ?? null;
    if (subscription === null) {
      if (!this.subscriptions.has(stream)) this.fault(port, `Received a message for unsubscribed stream ${stream}.`);
      return;
    }
    try {
      // The bytes are only valid during this call, so decode and check the message now.
      this.queue.push(subscription.decode(message));
    } catch (failure) {
      this.fault(port, `Stream ${stream} failed during delivery: ${describe(failure)}`);
      return;
    }
    // A message that arrives while another is being applied waits for it, in arrival order.
    if (this.applying) return;
    this.applying = true;
    try {
      while (!this.isOver()) {
        const next = this.queue[this.applied];
        if (next === undefined) break;
        // Bounds feedback, such as a handler that reopens its stream on every replay, as a delivery turn does.
        if (++this.applied > MAX_APPLIES_PER_DRAIN) {
          this.fault(port, `Stream ${next.stream} exceeded the limit of 1,000,000 messages applied in one delivery.`);
          break;
        }
        try {
          next.apply();
        } catch (failure) {
          this.fault(port, `Stream ${next.stream} failed during delivery: ${describe(failure)}`);
        }
      }
    } finally {
      this.applying = false;
      this.queue = [];
      this.applied = 0;
    }
  }

  private fault(port: OahuPort, message: string): void {
    // Stop before calling out. A reporting hook can reenter the sink, or return in a test.
    if (this.faulted) return;
    this.faulted = true;
    try {
      port.reportFault(message);
    } catch (failure) {
      // A broken reporter must not unwind through the port's caller, and a fault is never swallowed: what it threw
      // leaves as an unhandled rejection, outside every caller.
      void Promise.reject(toError(failure));
    }
    // A host ends the app inside the report. A test port returns, and the calls still waiting return.
    this.releaseWaiters();
  }

  /**
   * Closes the screen: every subscription ends once, every stream detaches, and the calls still waiting are let go.
   * Nothing is delivered and no member runs afterwards. If a subscription's end or a detach throws, the others still
   * run, the screen stays closed, and the failure is thrown: the one, or an `AggregateError` of several. Another close
   * then retries the streams still to detach. A close inside a close does nothing.
   */
  close(): void {
    // A reentrant close leaves the current pass in charge. A later close retries failed detaches.
    if (this.closing) return;
    // May refuse teardown while a preview's codec is running.
    this.preview?.disconnect();
    const previewed = this.preview !== null;
    this.closed = true;
    this.preview = null;
    const port = this.port;
    const ending: Subscription[] = [];
    for (const [stream, subscription] of this.subscriptions) {
      if (subscription === null) continue;
      ending.push(subscription);
      this.subscriptions.set(stream, null);
    }
    const failures: unknown[] = [];
    this.closing = true;
    try {
      // Every subscription ends once, and every stream detaches, even if a callback throws.
      for (const subscription of ending) collect(failures, subscription.finish);
      if (this.subscriptions.size === 0 || previewed || this.faulted || port === null) {
        this.subscriptions.clear();
        this.port = null;
      } else {
        for (const stream of [...this.subscriptions.keys()]) {
          collect(failures, () => {
            this.detach(stream, port);
          });
        }
      }
    } finally {
      this.closing = false;
    }
    // Code that awaits a call goes on in a later microtask, so this close has finished by then.
    this.releaseWaiters();
    throwCollected(failures, "The screen closed with more than one failure.");
  }
}

function identity<T>(value: T): T {
  return value;
}

function nothing(): void {
  // A subscription with nothing to do when it ends.
}

function pendingDetach(stream: number): string {
  return `Stream ${stream} is pending detach. If unsubscribe failed, retry it before subscribing again.`;
}

function collect(failures: unknown[], action: () => void): void {
  try {
    action();
  } catch (failure) {
    if (!failures.includes(failure)) failures.push(failure);
  }
}

function throwCollected(failures: unknown[], message: string): void {
  if (failures.length === 0) return;
  if (failures.length === 1) throw failures[0];
  throw new AggregateError(failures, message);
}

function toError(failure: unknown): Error {
  return failure instanceof Error ? failure : new Error("A value that is not an Error was thrown.", { cause: failure });
}

// Only the messages this runtime wrote are passed on. Any other failure is named by its kind: its message can hold a
// row's content, which stays on the device.
function describe(failure: unknown): string {
  if (failure instanceof OahuFormatError || failure instanceof OahuBatchError || failure instanceof OahuCodecError) {
    return failure.message;
  }
  if (!(failure instanceof Error)) return typeof failure;
  try {
    return failure.constructor.name || "Error";
  } catch {
    return "Error";
  }
}

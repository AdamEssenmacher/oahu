/**
 * The fixed interface between one screen and the C# exporter of its view model. The host gives a screen its port after
 * it has checked the contract hash. Every call is made on the page's one thread.
 *
 * A port never throws for a fault of the C# side: the host reports it and ends the app there. Streams and members are
 * named by their numbers in the contract, counting from 0.
 */
export interface OahuPort {
  /** Attaches the screen's one sink, before any stream is subscribed. */
  connect(sink: OahuSink): void;

  /**
   * Subscribes a stream. The current value of a state or an editable, and the rows of a keyed list, are delivered
   * through the sink within this call. Events replay nothing.
   */
  subscribe(stream: number): void;

  /** Detaches the stream. A retry after an exception must succeed if the stream is already detached. */
  unsubscribe(stream: number): void;

  /**
   * Runs a member with the bytes of its argument, which the port reads before it returns and does not keep. What the
   * member changes before it returns is delivered through the sink within an outermost call.
   */
  run(member: number, argument: Uint8Array): void;

  /**
   * Runs the member as {@link OahuPort.run} does, for a call the screen awaits, and answers whether its work was over
   * when this returns. True: no completion follows. False: the method's `Task` is still running, and the sink's
   * {@link OahuSink.complete} follows once with `call`, never inside this call, unless the screen's close begins
   * first. The screen gives each call its own `call`, a whole number that counts from 1, and never gives it again.
   */
  runAwaited(member: number, call: number, argument: Uint8Array): boolean;

  /**
   * Asks to cancel a call {@link OahuPort.runAwaited} answered false for, which the screen still waits for. The
   * completion still follows when the method's `Task` ends. An id that names no call that can be cancelled is ignored,
   * since a cancel can cross the call's completion.
   */
  cancel(call: number): void;

  /**
   * Reports a fault, a broken rule of the seam. The host ends the app inside this call. A test port can record the
   * fault and return. No implementation may throw.
   */
  reportFault(message: string): void;
}

/** What a port calls on the screen's side: the screen's connection. */
export interface OahuSink {
  /**
   * Delivers one message of a stream. The bytes are valid only during this call: the sink reads them before it returns
   * and keeps none, so a port may pass a view of memory it reuses.
   */
  receive(stream: number, message: Uint8Array): void;

  /**
   * Says that the call {@link OahuPort.runAwaited} ran with this id, and answered false for, has completed, after the
   * messages that carry what the method changed before its `Task` ended.
   */
  complete(call: number): void;
}

/**
 * What the in-memory port gives its connection beyond the fixed interface. The connection finds it by this key, so it
 * does not import the preview port, and an app's bundle does not carry it.
 *
 * @internal
 */
export const previewHooks: unique symbol = Symbol("OahuPreviewPort");

/** @internal */
export interface OahuPreviewHooks {
  /** The first fault reported to the port, or null. */
  readonly reportedFault: string | null;
  /** Faults when the port is entered while one of its codecs runs. */
  checkOutsideValueCode(): void;
  /** Ends the port with its screen. */
  disconnect(): void;
}

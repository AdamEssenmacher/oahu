import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";

/** What {@link useOahuCall} gives. `run` and `cancel` are the same functions on every render. */
export interface OahuCall<TParameters extends readonly unknown[]> {
  /**
   * Starts the call. The promise is fulfilled once the call's work has ended in C#, also when it was cancelled, and is
   * rejected only with what the call itself was rejected with for another reason, as a value the model cannot write.
   */
  readonly run: (...parameters: TParameters) => Promise<void>;
  /** True while a call this component started waits for its work to end. */
  readonly pending: boolean;
  /** Cancels every call this component started that still waits. Does nothing when none does. */
  readonly cancel: () => void;
}

/**
 * A method of a model whose work the component waits for: a contract method that returns a `Task`, by its generated
 * `await…` function.
 *
 * ```tsx
 * const save = useOahuCall((signal, title: string) => model.awaitSave(title, signal));
 * <button disabled={save.pending} onClick={() => void save.run("Draft")}>Save</button>
 * ```
 *
 * `call` is given a signal to pass on, and then what `run` was given. `cancel` aborts the signal, which cancels the
 * cancellation token of the C# method, and so does the component leaving the page. A cancelled call still waits for
 * its work to end, as the view model decides when that is, and `pending` stays true until then.
 */
export function useOahuCall<TParameters extends readonly unknown[]>(
  call: (signal: AbortSignal, ...parameters: TParameters) => Promise<void>,
): OahuCall<TParameters> {
  const latest = useRef(call);
  useLayoutEffect(() => {
    latest.current = call;
  });
  const waiting = useRef(new Set<AbortController>());
  const shown = useRef(false);
  const [pending, setPending] = useState(false);

  useEffect(() => {
    const controllers = waiting.current;
    // Set here and not where the ref is made: StrictMode, in development, runs this effect, its cleanup and this
    // effect again.
    shown.current = true;
    return () => {
      shown.current = false;
      for (const controller of controllers) controller.abort(new OahuCallLeft());
    };
  }, []);

  const run = useCallback((...parameters: TParameters): Promise<void> => {
    const controller = new AbortController();
    const controllers = waiting.current;
    const ended = (): void => {
      controllers.delete(controller);
      if (shown.current) setPending(controllers.size > 0);
    };
    let work: Promise<void>;
    try {
      work = latest.current(controller.signal, ...parameters);
    } catch (failure) {
      return Promise.reject(failure instanceof Error ? failure : new Error(String(failure)));
    }
    controllers.add(controller);
    setPending(true);
    return work.then(ended, (reason: unknown) => {
      ended();
      // A cancelled call is rejected with its signal's reason, which is no failure of the call.
      if (!controller.signal.aborted || reason !== controller.signal.reason) throw reason;
    });
  }, []);

  const cancel = useCallback(() => {
    for (const controller of waiting.current) controller.abort(new OahuCallCancelled());
  }, []);

  return { run, pending, cancel };
}

/** The reason a call's signal is aborted with by `cancel`. */
export class OahuCallCancelled extends Error {
  override readonly name = "OahuCallCancelled";

  constructor() {
    super("The call was cancelled by the component that started it.");
  }
}

/** The reason a call's signal is aborted with when its component leaves the page. */
export class OahuCallLeft extends Error {
  override readonly name = "OahuCallLeft";

  constructor() {
    super("The component that started the call left the page.");
  }
}

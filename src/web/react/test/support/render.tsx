import { page, view } from "./dom.js";
import { act, type ReactNode } from "react";
import { createRoot } from "react-dom/client";

/** What a test drew: its container, and the functions that draw it again and take it off the page. */
export interface Drawn {
  readonly container: HTMLElement;
  readonly text: () => string;
  readonly draw: (node: ReactNode) => void;
  readonly leave: () => void;
}

/** Draws a node in a container of its own on the page, and waits for its effects. */
export function draw(node: ReactNode): Drawn {
  const container = page.createElement("div");
  page.body.appendChild(container);
  const root = createRoot(container);
  const redraw = (next: ReactNode): void => {
    act(() => {
      root.render(next);
    });
  };
  redraw(node);
  return {
    container,
    text: () => container.textContent,
    draw: redraw,
    leave: () => {
      act(() => {
        root.unmount();
      });
      container.remove();
    },
  };
}

/** Runs code that changes what components show, as React asks of a test. */
export function change(action: () => void): void {
  act(action);
}

/** As {@link change}, for code that ends in a later microtask. */
export async function settle(action: () => void | Promise<void> = () => undefined): Promise<void> {
  await act(async () => {
    await action();
    for (let turn = 0; turn < 10; turn++) await Promise.resolve();
  });
}

/**
 * Types into a control as a browser does for a key: the control's text and caret change, and then it raises `input`.
 * The text is set past React's own record of it, which is how React knows the user changed it.
 */
export function type(control: HTMLInputElement, text: string, caret: number, composing = false): void {
  const value = Object.getOwnPropertyDescriptor(view.HTMLInputElement.prototype, "value");
  if (value === undefined) throw new Error("The document has no input value to set.");
  act(() => {
    Reflect.set(view.HTMLInputElement.prototype, "value", text, control);
    control.setSelectionRange(caret, caret);
    control.dispatchEvent(new view.InputEvent("input", { bubbles: true, isComposing: composing }));
  });
}

/** Raises a composition event on a control. */
export function compose(control: HTMLInputElement, event: "compositionstart" | "compositionend"): void {
  act(() => {
    control.dispatchEvent(new view.CompositionEvent(event, { bubbles: true }));
  });
}

/** Keeps what is written to the console's errors in `written`, and returns the function that puts the console back. */
export function muteConsole(written: unknown[]): () => void {
  /* eslint-disable no-console -- The one place a test takes the console's errors, which React writes to. */
  const errors = console.error;
  console.error = (...parts: unknown[]) => {
    written.push(parts);
  };
  return () => {
    console.error = errors;
  };
  /* eslint-enable no-console */
}

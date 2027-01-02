import { useEffect, useLayoutEffect, useRef } from "react";
import type { OahuEvents } from "@oahu/runtime";

/**
 * Listens to the events of a model while the component is on the page: `handler` is called with each occurrence, once,
 * while it is applied. The handler of the latest render is the one called, so it can use what the component has now.
 *
 * The events keep what arrives before their first listener, so a component that starts to listen a little after its
 * model was made hears the newest of those first, as soon as it is on the page. Under `StrictMode`, which in
 * development starts every effect twice, they are still heard once: the first listener takes them, and the second
 * hears what comes after.
 *
 * A handler that throws while an occurrence is applied is a fault of the screen, which ends the app: the occurrence
 * came from the view model, with none of the component's code on the stack. What a handler throws on an occurrence
 * that was kept for the first listener is not a fault. The component's own effect hears those, as it starts, so React
 * has the failure, as for any effect that throws: the nearest error boundary draws in the component's place.
 */
export function useOahuEvents<T>(events: OahuEvents<T>, handler: (value: T) => void): void {
  const latest = useRef(handler);
  // Before the effect below on the first draw, and before any occurrence after a later one.
  useLayoutEffect(() => {
    latest.current = handler;
  });
  useEffect(
    () =>
      events.listen((value) => {
        latest.current(value);
      }),
    [events],
  );
}

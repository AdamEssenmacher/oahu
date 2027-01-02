import { useSyncExternalStore } from "react";
import type { OahuReadable } from "@oahu/runtime";

/**
 * The value of a state of a model, now. The component renders again when the view model publishes another value, and
 * at no other time: the value is the same object until it changes.
 *
 * It takes any {@link OahuReadable}: a state, an editable, a keyed list, and the root of a host.
 */
export function useOahuState<T>(state: OahuReadable<T>): T {
  const read = (): T => state.value;
  return useSyncExternalStore(state.subscribe, read, read);
}

/**
 * The rows of a keyed list of a model, now, in order. The array is the same object until a batch changes the list, and
 * a row that a batch left alone is the same object in the next array, so a row's component that is given its row, and
 * is keyed by the row's key, renders again only when its own row changed.
 */
export function useOahuList<T>(list: OahuReadable<readonly T[]>): readonly T[] {
  return useOahuState(list);
}

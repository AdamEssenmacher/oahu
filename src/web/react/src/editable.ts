import type { OahuEditable } from "@oahu/runtime";
import { useOahuState } from "./state.js";

/**
 * An editable of a model, as a value and the function that proposes another. The value is what the view model settled
 * on, never what was proposed: the view model accepts a proposal, changes it or refuses it, and the component renders
 * what it then publishes.
 *
 * It suits a control that has no caret, such as a checkbox, a select or a slider. A text field takes
 * {@link useOahuText}, which keeps the caret in place when the view model settles on another text than was typed.
 */
export function useOahuEditable<T>(editable: OahuEditable<T>): readonly [value: T, set: (value: T) => void] {
  return [useOahuState(editable), editable.set];
}

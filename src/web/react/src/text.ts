import { useCallback, useEffect, useLayoutEffect, useRef, useState } from "react";
import type { OahuEditable } from "@oahu/runtime";
import { useOahuState } from "./state.js";

/** A text control: an `input` whose type has a caret, or a `textarea`. */
export type OahuTextElement = HTMLInputElement | HTMLTextAreaElement;

/** What a handler of {@link OahuTextProps} uses of the event React gives it. */
export interface OahuTextEvent {
  readonly currentTarget: OahuTextElement;
  readonly nativeEvent: Event;
}

/**
 * What {@link useOahuText} gives: the properties of the text control, all of them. Spread them on it. They are written
 * without React's own types, so they fit an `input` and a `textarea` of any version of React's declarations.
 */
export interface OahuTextProps {
  readonly ref: (control: OahuTextElement | null) => void;
  readonly value: string;
  readonly onChange: (event: OahuTextEvent) => void;
  readonly onCompositionStart: (event: OahuTextEvent) => void;
  readonly onCompositionEnd: (event: OahuTextEvent) => void;
}

/**
 * Where the caret goes when a text control that showed `shown`, with its caret at `caret`, is given `next`. Indexes
 * count UTF-16 code units, as a control's `selectionStart` does.
 *
 * - When the text after the caret is as it was, the caret stays in front of it. That is every edit the user typed and
 *   the view model changed or refused, because typing leaves the caret behind what it put in: a refused character
 *   leaves the caret where it was typed, also in a run of equal characters.
 * - Otherwise a caret in the text before the first difference stays where it is, and a caret behind it goes to the end
 *   of what changed.
 */
export function settledCaret(shown: string, next: string, caret: number): number {
  const at = Math.min(Math.max(caret, 0), shown.length);
  const limit = Math.min(shown.length, next.length);
  const after = shown.length - at;
  let suffix = 0;
  while (
    suffix < Math.min(after, limit) &&
    shown.charCodeAt(shown.length - 1 - suffix) === next.charCodeAt(next.length - 1 - suffix)
  ) {
    suffix++;
  }
  let place: number;
  if (suffix === after) {
    place = next.length - after;
  } else {
    let prefix = 0;
    while (prefix < limit - suffix && shown.charCodeAt(prefix) === next.charCodeAt(prefix)) prefix++;
    place = at <= prefix ? at : next.length - suffix;
  }
  // Never between the two halves of one character.
  const before = next.charCodeAt(place - 1);
  const behind = next.charCodeAt(place);
  if (before >= 0xd800 && before <= 0xdbff && behind >= 0xdc00 && behind <= 0xdfff) place++;
  return place;
}

/**
 * A text editable of a model, as the properties of an `input` or a `textarea`:
 *
 * ```tsx
 * <input type="text" {...useOahuText(model.title)} />
 * ```
 *
 * Each distinct text the user types is proposed to the view model, and the control shows what the view model settles
 * on, with the caret kept in place:
 *
 * - An edit the view model settles as typed leaves the control as it is.
 * - An edit the view model changes or refuses shows the settled text at once, with the caret where
 *   {@link settledCaret} puts it, and not at the end, where a browser puts the caret of a control whose text is set.
 * - A change that comes from the view model while the control has the focus keeps the caret by the same rule, and a
 *   selection by the same rule for each of its ends, with its direction.
 * - While the user composes a character, with an input method, nothing is proposed and the control keeps its own
 *   text, because setting a control's text ends its composition. The text is proposed when the composition ends, and
 *   the control then shows what the view model holds.
 *
 * The control's type must be one that has a caret: `text`, `search`, `url`, `tel` or `password`, or a `textarea`. On
 * any other, the text settles and the caret is the browser's.
 */
export function useOahuText(editable: OahuEditable<string>): OahuTextProps {
  const settled = useOahuState(editable);
  // What the control shows in place of the settled text, during a composition, and for which editable.
  const [draft, setDraft] = useState<{ readonly of: OahuEditable<string>; readonly text: string } | null>(null);
  const [, setSettles] = useState(0);
  const element = useRef<OahuTextElement | null>(null);
  const composing = useRef(false);
  // The selection to place once the control shows the text it was worked out for. A caret is an empty one.
  const caret = useRef<(Selection & { readonly text: string }) | null>(null);

  // A change the view model publishes is heard here before React draws it, while the control still shows the text
  // before it and its caret.
  useEffect(
    () =>
      editable.subscribe(() => {
        const control = element.current;
        if (control === null || composing.current || control.ownerDocument.activeElement !== control) return;
        const shown = control.value;
        const next = editable.value;
        if (shown !== next) caret.current = { text: next, ...settledSelection(shown, next, selectionOf(control)) };
      }),
    [editable],
  );

  // After each draw: the control has the settled text, and the browser has put its caret at the end if the text was set.
  useLayoutEffect(() => {
    const control = element.current;
    const wanted = caret.current;
    if (control === null || wanted === null) return;
    caret.current = null;
    if (control.value !== wanted.text || control.ownerDocument.activeElement !== control) return;
    try {
      control.setSelectionRange(wanted.start, wanted.end, wanted.direction);
    } catch {
      // A control whose type has no caret.
    }
  });

  const propose = useCallback(
    (control: OahuTextElement) => {
      const typed = control.value;
      // The control shows the model's text: there is no other text to propose.
      if (typed !== editable.value) {
        const selection = selectionOf(control);
        editable.set(typed);
        const now = editable.value;
        if (now !== typed) {
          // Also for a refused edit, which publishes nothing: the control still shows what was typed.
          caret.current = { text: now, ...settledSelection(typed, now, selection) };
          setSettles((count) => count + 1);
        }
      }
      setDraft(null);
    },
    [editable],
  );

  const onChange = useCallback(
    (event: OahuTextEvent) => {
      const control = event.currentTarget;
      if (composing.current || (event.nativeEvent as { isComposing?: boolean }).isComposing === true) {
        setDraft({ of: editable, text: control.value });
      } else {
        propose(control);
      }
    },
    [editable, propose],
  );
  const onCompositionStart = useCallback((_event: OahuTextEvent) => {
    composing.current = true;
  }, []);
  const onCompositionEnd = useCallback(
    (event: OahuTextEvent) => {
      composing.current = false;
      propose(event.currentTarget);
    },
    [propose],
  );
  const ref = useCallback((control: OahuTextElement | null) => {
    element.current = control;
    if (control === null) composing.current = false;
  }, []);

  return { ref, value: draft?.of === editable ? draft.text : settled, onChange, onCompositionStart, onCompositionEnd };
}

// What a control has selected: its two ends, which are one place for a caret, and the end that moves.
interface Selection {
  readonly start: number;
  readonly end: number;
  readonly direction: "forward" | "backward" | "none";
}

function selectionOf(control: OahuTextElement): Selection {
  const last = control.value.length;
  try {
    const start = control.selectionStart ?? last;
    return { start, end: control.selectionEnd ?? start, direction: control.selectionDirection ?? "none" };
  } catch {
    // A control whose type has no caret.
    return { start: last, end: last, direction: "none" };
  }
}

// Where a selection goes: each end where settledCaret puts a caret there, and never the end in front of the start.
function settledSelection(shown: string, next: string, selection: Selection): Selection {
  const start = settledCaret(shown, next, selection.start);
  const end = selection.end === selection.start ? start : Math.max(start, settledCaret(shown, next, selection.end));
  return { start, end, direction: selection.direction };
}

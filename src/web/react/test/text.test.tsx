import { page } from "./support/dom.js";
import assert from "node:assert/strict";
import { test } from "node:test";
import { StrictMode, type ReactElement } from "react";
import { settledCaret, useOahuText } from "../src/index.js";
import { TestModel } from "./support/model.js";
import { change, compose, draw, type, type Drawn } from "./support/render.js";

function Title(props: { readonly model: TestModel }): ReactElement {
  return <input type="text" {...useOahuText(props.model.title)} />;
}

// The view model of most tests: a title has no digit and at most eight characters, and it refuses any other.
const noDigits = (proposed: string, held: string): string =>
  /\d/.test(proposed) || proposed.length > 8 ? held : proposed;

function open(model: TestModel, strict = false): { drawn: Drawn; input: HTMLInputElement } {
  const title = <Title model={model} />;
  const drawn = draw(strict ? <StrictMode>{title}</StrictMode> : title);
  const input = drawn.container.querySelector("input")!;
  input.focus();
  assert.equal(page.activeElement, input);
  return { drawn, input };
}

const shows = (input: HTMLInputElement): string =>
  `${input.value.slice(0, input.selectionStart ?? 0)}|${input.value.slice(input.selectionStart ?? 0)}`;
const proposed = (model: TestModel): string[] =>
  model.port.preview.calls.map((call) => new TextDecoder().decode(call.argument.subarray(1)));

test("the caret stays in front of the text behind it when that text is as it was", () => {
  // A refused character, at the end, in the middle, at the start, and in a run of equal characters.
  assert.equal(settledCaret("ab1", "ab", 3), 2);
  assert.equal(settledCaret("a1b", "ab", 2), 1);
  assert.equal(settledCaret("1ab", "ab", 1), 0);
  assert.equal(settledCaret("aaab", "aab", 2), 1);
  assert.equal(settledCaret("aaa", "aa", 1), 0);
  // A selection that was typed over, and refused: the caret is behind what came back.
  assert.equal(settledCaret("a1d", "abcd", 2), 3);
  // Text the view model took from, or added to, what was typed.
  assert.equal(settledCaret("  milk", "milk", 6), 4);
  assert.equal(settledCaret("ab cd", "ab-cd", 3), 3);
  assert.equal(settledCaret("abc", "ABC", 3), 3);
  assert.equal(settledCaret("ab", "ab (2)", 2), 6);
});

test("when the text behind the caret changed, a caret before the change stays and one behind it goes to its end", () => {
  assert.equal(settledCaret("abc", "abcXYZ", 1), 1);
  assert.equal(settledCaret("hello world", "hello there", 3), 3);
  assert.equal(settledCaret("hello world", "hello there", 6), 6);
  assert.equal(settledCaret("hello world", "jello world!", 5), 12);
  assert.equal(settledCaret("abcdef", "abXdYf", 4), 5);
  assert.equal(settledCaret("abc", "", 2), 0);
  assert.equal(settledCaret("", "abc", 0), 3);
});

test("a caret out of range is taken as the nearest end, and never lands inside a character", () => {
  assert.equal(settledCaret("ab", "ab", 9), 2);
  assert.equal(settledCaret("ab", "abc", -1), 0);
  // The view model replaced the first half's character by another with the same second half.
  assert.equal(settledCaret("x\u{1f600}", "\u{1f300}", 1), 2);
});

test("an edit the view model settles as typed leaves the text and the caret as they are", () => {
  const model = new TestModel(noDigits);
  const { drawn, input } = open(model);
  type(input, "a", 1);
  type(input, "ab", 2);
  type(input, "aXb", 2);
  assert.equal(shows(input), "aX|b");
  assert.equal(model.title.value, "aXb");
  assert.deepEqual(proposed(model), ["a", "ab", "aXb"]);
  drawn.leave();
});

for (const strict of [false, true]) {
  test(`an edit the view model refuses shows the text it holds, with the caret where the key was typed${strict ? ", under StrictMode" : ""}`, () => {
    const model = new TestModel(noDigits);
    model.setTitle("abcd");
    const { drawn, input } = open(model, strict);
    type(input, "ab1cd", 3);
    assert.equal(shows(input), "ab|cd");
    assert.equal(model.title.value, "abcd");
    // The same key again is another edit, and is refused again.
    type(input, "ab1cd", 3);
    assert.equal(shows(input), "ab|cd");
    type(input, "abcd1", 5);
    assert.equal(shows(input), "abcd|");
    type(input, "1abcd", 1);
    assert.equal(shows(input), "|abcd");
    assert.deepEqual(proposed(model), ["ab1cd", "ab1cd", "abcd1", "1abcd"]);
    drawn.leave();
  });
}

test("an edit the view model changes shows what it settled on, with the caret behind what was typed", () => {
  // The view model takes the spaces from the start and writes the rest in capitals.
  const model = new TestModel((text) => text.trimStart().toUpperCase());
  const { drawn, input } = open(model);
  type(input, "  m", 3);
  assert.equal(shows(input), "M|");
  type(input, "MILK", 4);
  type(input, "MIxLK", 3);
  assert.equal(shows(input), "MIX|LK");
  type(input, " MIXLK", 1);
  assert.equal(shows(input), "|MIXLK");
  assert.equal(model.title.value, "MIXLK");
  drawn.leave();
});

test("text that shows the model's own value is not proposed", () => {
  const model = new TestModel(noDigits);
  model.setTitle("abc");
  const { drawn, input } = open(model);
  type(input, "abc", 1);
  assert.deepEqual(proposed(model), []);
  drawn.leave();
});

test("a change from the view model keeps the caret of a control that has the focus", () => {
  const model = new TestModel();
  model.setTitle("hello world");
  const { drawn, input } = open(model);
  input.setSelectionRange(3, 3);
  change(() => {
    model.setTitle("hello wide world");
  });
  assert.equal(shows(input), "hel|lo wide world");
  change(() => {
    model.setTitle("oh, hello wide world");
  });
  assert.equal(shows(input), "oh, hel|lo wide world");
  // Text added exactly at the caret goes in front of it.
  change(() => {
    model.setTitle("oh, hel-lo wide world");
  });
  assert.equal(shows(input), "oh, hel-|lo wide world");
  change(() => {
    model.setTitle("hi");
  });
  assert.equal(shows(input), "hi|");
  drawn.leave();
});

test("a change from the view model keeps the selection of a control that has the focus, and its direction", () => {
  const model = new TestModel();
  model.setTitle("hello world");
  const { drawn, input } = open(model);
  const selected = (): string =>
    `${input.selectionStart}-${input.selectionEnd} ${input.selectionDirection} "${input.value.slice(input.selectionStart ?? 0, input.selectionEnd ?? 0)}"`;
  input.setSelectionRange(0, 5, "backward");
  change(() => {
    model.setTitle("hello world!");
  });
  assert.equal(selected(), '0-5 backward "hello"');
  // Each end keeps its place by the caret's rule: the text behind the selection is as it was.
  input.setSelectionRange(6, 11, "forward");
  change(() => {
    model.setTitle("oh, hello world!");
  });
  assert.equal(selected(), '10-15 forward "world"');
  // Text that goes away inside the selection leaves what is left of it selected.
  change(() => {
    model.setTitle("oh, hello wd!");
  });
  assert.equal(selected(), '10-12 forward "wd"');
  // Text that is replaced whole leaves a caret at its end.
  change(() => {
    model.setTitle("hi");
  });
  assert.equal(selected(), '2-2 forward ""');
  drawn.leave();
});

test("a control without the focus is given the text and no caret", () => {
  const model = new TestModel();
  const { drawn, input } = open(model);
  input.blur();
  change(() => {
    model.setTitle("abc");
  });
  assert.equal(input.value, "abc");
  assert.notEqual(page.activeElement, input);
  drawn.leave();
});

test("during a composition nothing is proposed and the control keeps its text; its end proposes the text once", () => {
  const model = new TestModel(noDigits);
  model.setTitle("ab");
  const { drawn, input } = open(model);
  compose(input, "compositionstart");
  type(input, "abk", 3, true);
  type(input, "abか", 3, true);
  assert.deepEqual(proposed(model), []);
  // A change from the view model is not pushed into the composition.
  change(() => {
    model.setTitle("xy");
  });
  assert.equal(shows(input), "abか|");
  compose(input, "compositionend");
  assert.deepEqual(proposed(model), ["abか"]);
  assert.equal(model.title.value, "abか");
  assert.equal(shows(input), "abか|");
  // The input event a browser raises behind the composition's end proposes nothing more.
  type(input, "abか", 3);
  assert.deepEqual(proposed(model), ["abか"]);
  drawn.leave();
});

test("a composition whose text the view model refuses ends with the text the view model holds", () => {
  const model = new TestModel(noDigits);
  model.setTitle("ab");
  const { drawn, input } = open(model);
  compose(input, "compositionstart");
  type(input, "a1b", 2, true);
  assert.equal(shows(input), "a1|b");
  compose(input, "compositionend");
  assert.equal(shows(input), "a|b");
  drawn.leave();
});

test("a control given another editable shows that one and proposes to it", () => {
  const first = new TestModel(noDigits);
  const second = new TestModel(noDigits);
  first.setTitle("one");
  second.setTitle("two");
  const drawn = draw(<Title model={first} />);
  const input = drawn.container.querySelector("input")!;
  input.focus();
  compose(input, "compositionstart");
  type(input, "onex", 4, true);
  drawn.draw(<Title model={second} />);
  // The text of the composition belonged to the first.
  assert.equal(input.value, "two");
  compose(input, "compositionend");
  type(input, "two!", 4);
  assert.deepEqual([first.title.value, second.title.value], ["one", "two!"]);
  drawn.leave();
});

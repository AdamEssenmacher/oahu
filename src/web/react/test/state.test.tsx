import { page } from "./support/dom.js";
import assert from "node:assert/strict";
import { test } from "node:test";
import { memo, StrictMode, type ReactElement } from "react";
import type { OahuReadable } from "@oahu/runtime";
import { useOahuEditable, useOahuList, useOahuState } from "../src/index.js";
import { Counted, ListOp, TestModel, type Row } from "./support/model.js";
import { change, draw } from "./support/render.js";

function Count(props: { readonly count: OahuReadable<number>; readonly renders?: { count: number } }): ReactElement {
  if (props.renders !== undefined) props.renders.count++;
  return <p>count {useOahuState(props.count)}</p>;
}

test("a state is drawn with its value, and again when the view model publishes another", () => {
  const model = new TestModel();
  const drawn = draw(<Count count={model.count} />);
  assert.equal(drawn.text(), "count 0");
  change(model.increment);
  assert.equal(drawn.text(), "count 1");
  drawn.leave();
});

test("a component draws once for each value, and not for another state's", () => {
  const model = new TestModel();
  const renders = { count: 0 };
  const drawn = draw(<Count count={model.count} renders={renders} />);
  assert.equal(renders.count, 1);
  change(() => {
    model.setTitle("another state");
    model.announce("an event");
  });
  assert.equal(renders.count, 1);
  change(model.increment);
  assert.equal(renders.count, 2);
  drawn.leave();
});

test("a component that left the page listens no more", () => {
  const model = new TestModel();
  const count = new Counted(model.count);
  const drawn = draw(<Count count={count} />);
  assert.equal(count.listeners, 1);
  drawn.leave();
  assert.equal(count.listeners, 0);
  // Nothing is drawn, and React warns of nothing, for a change after it.
  model.increment();
});

test("under StrictMode, which subscribes twice, one listener is left, and none after the component left", () => {
  const model = new TestModel();
  const count = new Counted(model.count);
  const drawn = draw(
    <StrictMode>
      <Count count={count} />
    </StrictMode>,
  );
  assert.ok(count.subscribed >= 2, `StrictMode subscribed ${count.subscribed} times`);
  assert.equal(count.listeners, 1);
  change(model.increment);
  assert.equal(drawn.text(), "count 1");
  drawn.leave();
  assert.equal(count.listeners, 0);
});

test("a component given another state listens to that one", () => {
  const first = new TestModel();
  const second = new TestModel();
  second.increment();
  const counts = [new Counted(first.count), new Counted(second.count)] as const;
  const drawn = draw(<Count count={counts[0]} />);
  drawn.draw(<Count count={counts[1]} />);
  assert.equal(drawn.text(), "count 1");
  assert.deepEqual([counts[0].listeners, counts[1].listeners], [0, 1]);
  change(first.increment);
  assert.equal(drawn.text(), "count 1");
  drawn.leave();
});

test("a value that a closed screen's state kept is still drawn", () => {
  const model = new TestModel();
  model.increment();
  model.close();
  const drawn = draw(<Count count={model.count} />);
  assert.equal(drawn.text(), "count 1");
  drawn.leave();
});

const rowRenders = new Map<string, number>();
const RowItem = memo(function RowItem(props: { readonly row: Row }): ReactElement {
  rowRenders.set(props.row.key, (rowRenders.get(props.row.key) ?? 0) + 1);
  return <li data-key={props.row.key}>{props.row.label}</li>;
});

function Rows(props: { readonly model: TestModel }): ReactElement {
  const rows = useOahuList(props.model.rows);
  return (
    <ul>
      {rows.map((row) => (
        <RowItem key={row.key} row={row} />
      ))}
    </ul>
  );
}

const items = (container: HTMLElement): HTMLElement[] => [...container.querySelectorAll("li")];
const labels = (container: HTMLElement): string =>
  items(container)
    .map((item) => item.textContent)
    .join(", ");

test("a keyed list is drawn in order, and a batch moves a row's element and draws only the rows it changed", () => {
  const model = new TestModel();
  model.setRows({ key: "a", label: "first" }, { key: "b", label: "second" }, { key: "c", label: "third" });
  rowRenders.clear();
  const drawn = draw(<Rows model={model} />);
  assert.equal(labels(drawn.container), "first, second, third");
  const before = items(drawn.container);

  change(() => {
    model.updateRows(ListOp.move(2, 0), ListOp.replace(2, { key: "b", label: "second, changed" }));
  });

  assert.equal(labels(drawn.container), "third, first, second, changed");
  const after = items(drawn.container);
  // The same elements, in their new places: a row is keyed by its key.
  assert.deepEqual(
    after.map((item) => before.indexOf(item)),
    [2, 0, 1],
  );
  assert.deepEqual(
    [...rowRenders],
    [
      ["a", 1],
      ["b", 2],
      ["c", 1],
    ],
  );

  change(() => {
    model.updateRows(ListOp.remove(1), ListOp.insert(0, { key: "d", label: "fourth" }));
  });
  assert.equal(labels(drawn.container), "fourth, third, second, changed");
  assert.equal(items(drawn.container)[1], after[0]);
  drawn.leave();
});

test("several batches before a draw are drawn once, as the rows they leave", () => {
  const model = new TestModel();
  const drawn = draw(<Rows model={model} />);
  change(() => {
    model.setRows({ key: "a", label: "first" });
    model.updateRows(ListOp.insert(1, { key: "b", label: "second" }));
    model.updateRows(ListOp.clear(), ListOp.insert(0, { key: "c", label: "third" }));
  });
  assert.equal(labels(drawn.container), "third");
  drawn.leave();
});

function Limit(props: { readonly model: TestModel }): ReactElement {
  const [title, setTitle] = useOahuEditable(props.model.title);
  return (
    <button
      onClick={() => {
        setTitle(title + "!");
      }}
    >
      {title}
    </button>
  );
}

test("an editable draws what the view model settles on, which is not always what was proposed", () => {
  // The view model holds at most two marks.
  const model = new TestModel((proposed, held) => (proposed.length > 2 ? held : proposed));
  const drawn = draw(<Limit model={model} />);
  const button = drawn.container.querySelector("button")!;
  for (const expected of ["!", "!!", "!!", "!!"]) {
    change(() => {
      button.dispatchEvent(new page.defaultView!.MouseEvent("click", { bubbles: true }));
    });
    assert.equal(drawn.text(), expected);
  }
  assert.equal(model.port.preview.calls.length, 4);
  drawn.leave();
});

import { page } from "./support/dom.js";
import assert from "node:assert/strict";
import { test } from "node:test";
import { StrictMode, type ReactElement } from "react";
import { OahuCallCancelled, OahuCallLeft, useOahuCall, type OahuCall } from "../src/index.js";
import { TestModel } from "./support/model.js";
import { change, draw, settle } from "./support/render.js";

let call: OahuCall<[]> | null = null;
const reasons: unknown[] = [];

function Work(props: { readonly model: TestModel }): ReactElement {
  const work = useOahuCall((signal) => {
    signal.addEventListener("abort", () => reasons.push(signal.reason));
    return props.model.awaitWork(signal);
  });
  call = work;
  return (
    <button disabled={work.pending} onClick={() => void work.run()}>
      {work.pending ? "working" : "idle"}
    </button>
  );
}

function open(strict = false): { model: TestModel; text: () => string; leave: () => void; click: () => void } {
  const model = new TestModel();
  reasons.length = 0;
  const work = <Work model={model} />;
  const drawn = draw(strict ? <StrictMode>{work}</StrictMode> : work);
  return {
    model,
    text: drawn.text,
    leave: drawn.leave,
    click: () => {
      change(() => {
        drawn.container
          .querySelector("button")!
          .dispatchEvent(new page.defaultView!.MouseEvent("click", { bubbles: true }));
      });
    },
  };
}

for (const strict of [false, true]) {
  test(`a call is pending from its start until its work ends${strict ? ", under StrictMode" : ""}`, async () => {
    const { model, text, leave, click } = open(strict);
    assert.equal(text(), "idle");
    click();
    assert.equal(text(), "working");
    assert.deepEqual(model.port.waiting, [1]);
    await settle(() => {
      model.port.complete();
    });
    assert.equal(text(), "idle");
    assert.deepEqual(reasons, []);
    // And again: the component is as it was.
    click();
    assert.equal(text(), "working");
    await settle(() => {
      model.port.complete();
    });
    assert.equal(text(), "idle");
    leave();
  });
}

test("run and cancel are the same functions on every draw", () => {
  const { click, leave } = open();
  const before = call;
  click();
  assert.notEqual(call, before);
  assert.equal(call?.run, before?.run);
  assert.equal(call?.cancel, before?.cancel);
  leave();
});

test("cancel asks the view model to cancel, and the call is pending until its work ends", async () => {
  const { model, text, leave } = open();
  let outcome = "waits";
  change(() => {
    void call?.run().then(
      () => (outcome = "fulfilled"),
      () => (outcome = "rejected"),
    );
  });
  await settle(() => {
    call?.cancel();
  });
  assert.ok(reasons[0] instanceof OahuCallCancelled);
  assert.deepEqual(model.port.cancelled, [1]);
  assert.equal(text(), "working");
  assert.equal(outcome, "waits");
  await settle(() => {
    model.port.complete();
  });
  assert.equal(text(), "idle");
  // A cancelled call is no failure of run.
  assert.equal(outcome, "fulfilled");
  leave();
});

test("two calls are pending until both have ended", async () => {
  const { model, text, leave } = open();
  change(() => {
    void call?.run();
    void call?.run();
  });
  await settle(() => {
    model.port.complete();
  });
  assert.equal(text(), "working");
  await settle(() => {
    model.port.complete();
  });
  assert.equal(text(), "idle");
  leave();
});

test("a component that leaves the page cancels the calls it started", async () => {
  const { model, leave, click } = open();
  click();
  leave();
  await settle();
  assert.ok(reasons[0] instanceof OahuCallLeft);
  assert.deepEqual(model.port.cancelled, [1]);
  // Its work ends later, and nothing is drawn for it.
  await settle(() => {
    model.port.complete();
  });
});

test("cancel with no call waiting does nothing, and a call on a closed screen ends at once", async () => {
  const { model, text, leave, click } = open();
  call?.cancel();
  assert.deepEqual(reasons, []);
  model.close();
  click();
  await settle();
  assert.equal(text(), "idle");
  leave();
});

test("what the call itself is rejected with is what run is rejected with", async () => {
  const failure = new Error("The model could not write the value.");
  let work: OahuCall<[text: string]> | null = null;
  function Failing(): ReactElement {
    work = useOahuCall((_signal, text: string) => Promise.reject(text === "" ? failure : new Error(text)));
    return <p>{work.pending ? "working" : "idle"}</p>;
  }
  const drawn = draw(<Failing />);
  let rejected: unknown = null;
  await settle(async () => {
    await work?.run("").catch((reason: unknown) => (rejected = reason));
  });
  assert.equal(rejected, failure);
  assert.equal(drawn.text(), "idle");
  drawn.leave();
});

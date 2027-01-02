import "./support/dom.js";
import assert from "node:assert/strict";
import { test } from "node:test";
import { StrictMode, useState, type ReactElement } from "react";
import type { OahuReadable, OahuScreenProvider } from "@oahu/runtime";
import { OahuHostProvider, OahuMount, useOahuMount, useOahuRoot, useOahuState, type OahuMounts } from "../src/index.js";
import { TestModel, Value } from "./support/model.js";
import { change, draw, muteConsole } from "./support/render.js";

const Other: OahuScreenProvider<{ readonly other: true }> = {
  contract: "OtherViewModel",
  contractHash: "00000000000000bb",
  open: () => {
    throw new Error("A test makes its model itself.");
  },
};

/** Plays the host: the mounts a test registers, each a model, and the root. */
class Mounts implements OahuMounts {
  readonly models = new Map<number, TestModel>();
  readonly shown = new Value<number | null>(null);
  resolved = 0;

  get root(): OahuReadable<number | null> {
    return this.shown;
  }

  resolve<TModel>(provider: OahuScreenProvider<TModel>, id: number | bigint): TModel | null {
    this.resolved++;
    const model = this.models.get(Number(id));
    return model === undefined || provider.contract !== TestModel.contract ? null : (model as TModel);
  }

  mount(id: number): TestModel {
    const model = new TestModel();
    for (let count = 0; count < id; count++) model.increment();
    this.models.set(id, model);
    return model;
  }
}

function Screen(props: { readonly model: TestModel }): ReactElement {
  const [local, setLocal] = useState(0);
  return (
    <p
      onClick={() => {
        setLocal(local + 1);
      }}
    >
      count {useOahuState(props.model.count)}, local {local}
    </p>
  );
}

function app(host: OahuMounts, id?: number | bigint | null): ReactElement {
  return (
    <OahuHostProvider host={host}>
      <OahuMount provider={TestModel} fallback="nothing mounted" {...(id === undefined ? {} : { id })}>
        {(model) => <Screen model={model} />}
      </OahuMount>
    </OahuHostProvider>
  );
}

test("with no ID, a mount draws the root: the fallback until C# names it and after it closed", () => {
  const host = new Mounts();
  const drawn = draw(app(host));
  assert.equal(drawn.text(), "nothing mounted");
  host.mount(1);
  change(() => {
    host.shown.publish(1);
  });
  assert.equal(drawn.text(), "count 1, local 0");
  change(() => {
    host.models.delete(1);
    host.shown.publish(null);
  });
  assert.equal(drawn.text(), "nothing mounted");
  drawn.leave();
});

test("an ID is taken as a number and as the bigint a state carries, and zero and null name no mount", () => {
  const host = new Mounts();
  host.mount(3);
  const drawn = draw(app(host, 3));
  assert.equal(drawn.text(), "count 3, local 0");
  drawn.draw(app(host, 3n));
  assert.equal(drawn.text(), "count 3, local 0");
  drawn.draw(app(host, 0n));
  assert.equal(drawn.text(), "nothing mounted");
  drawn.draw(app(host, null));
  assert.equal(drawn.text(), "nothing mounted");
  drawn.leave();
});

test("a model is resolved once for an ID, and stays drawn after the ID stopped resolving", () => {
  const host = new Mounts();
  const model = host.mount(2);
  const drawn = draw(app(host, 2));
  const resolved = host.resolved;
  // C# asked for the close: the ID names no mount any more, and the screen is still drawn until its parent drops it.
  host.models.delete(2);
  change(model.increment);
  drawn.draw(app(host, 2));
  assert.equal(drawn.text(), "count 3, local 0");
  assert.equal(host.resolved, resolved);
  drawn.draw(app(host, 0));
  assert.equal(drawn.text(), "nothing mounted");
  // The ID is not used again, so it names nothing when it comes back.
  drawn.draw(app(host, 2));
  assert.equal(drawn.text(), "nothing mounted");
  drawn.leave();
});

test("another ID draws another screen, whose components start anew", () => {
  const host = new Mounts();
  host.mount(1);
  host.mount(2);
  const drawn = draw(app(host, 1));
  change(() => {
    drawn.container.querySelector("p")!.click();
  });
  assert.equal(drawn.text(), "count 1, local 1");
  drawn.draw(app(host, 2));
  assert.equal(drawn.text(), "count 2, local 0");
  drawn.leave();
});

test("a mount of another contract than the provider's is not drawn", () => {
  const host = new Mounts();
  host.mount(1);
  function Wrong(): ReactElement {
    return <p>{useOahuMount(Other, 1) === null ? "no model" : "a model"}</p>;
  }
  const drawn = draw(
    <OahuHostProvider host={host}>
      <Wrong />
    </OahuHostProvider>,
  );
  assert.equal(drawn.text(), "no model");
  drawn.leave();
});

test("under StrictMode a mount draws the same model", () => {
  const host = new Mounts();
  const model = host.mount(1);
  host.shown.publish(1);
  const drawn = draw(<StrictMode>{app(host)}</StrictMode>);
  change(model.increment);
  assert.equal(drawn.text(), "count 2, local 0");
  drawn.leave();
});

test("a hook with no host above it says what is missing", () => {
  function Root(): ReactElement {
    return <p>{useOahuRoot()}</p>;
  }
  const written: unknown[] = [];
  // React writes what a component threw to the console as well.
  const restore = muteConsole(written);
  try {
    assert.throws(
      () => draw(<Root />),
      /put an OahuHostProvider, with the host OahuWebHost\.start gave, around the app/,
    );
  } finally {
    restore();
  }
});

import "./support/dom.js";
import assert from "node:assert/strict";
import { test } from "node:test";
import { Component, StrictMode, useState, type ReactElement, type ReactNode } from "react";
import { useOahuEvents } from "../src/index.js";
import { TestModel } from "./support/model.js";
import { change, draw, muteConsole } from "./support/render.js";

function Notices(props: { readonly model: TestModel; readonly prefix?: string }): ReactElement {
  const [heard, setHeard] = useState<readonly string[]>([]);
  useOahuEvents(props.model.notices, (notice) => {
    setHeard((before) => [...before, `${props.prefix ?? ""}${notice}`]);
  });
  return <p>{heard.join(", ")}</p>;
}

test("an occurrence is heard once, while the component is on the page", () => {
  const model = new TestModel();
  const drawn = draw(<Notices model={model} />);
  change(() => {
    model.announce("saved");
    model.announce("saved");
  });
  assert.equal(drawn.text(), "saved, saved");
  drawn.leave();
  model.announce("unheard");
});

for (const strict of [false, true]) {
  test(`what arrived before the component listens is heard once, in order${strict ? ", under StrictMode" : ""}`, () => {
    const model = new TestModel();
    model.announce("first");
    model.announce("second");
    const notices = <Notices model={model} />;
    const drawn = draw(strict ? <StrictMode>{notices}</StrictMode> : notices);
    assert.equal(drawn.text(), "first, second");
    change(() => {
      model.announce("third");
    });
    assert.equal(drawn.text(), "first, second, third");
    drawn.leave();
  });
}

test("the handler of the latest draw is the one called", () => {
  const model = new TestModel();
  const drawn = draw(<Notices model={model} prefix="a:" />);
  change(() => {
    model.announce("one");
  });
  drawn.draw(<Notices model={model} prefix="b:" />);
  change(() => {
    model.announce("two");
  });
  assert.equal(drawn.text(), "a:one, b:two");
  drawn.leave();
});

test("a component given other events listens to those", () => {
  const first = new TestModel();
  const second = new TestModel();
  const drawn = draw(<Notices model={first} />);
  drawn.draw(<Notices model={second} />);
  change(() => {
    first.announce("from the first");
    second.announce("from the second");
  });
  assert.equal(drawn.text(), "from the second");
  drawn.leave();
});

test("nothing is heard from a screen that closed", () => {
  const model = new TestModel();
  const drawn = draw(<Notices model={model} />);
  model.close();
  assert.equal(drawn.text(), "");
  drawn.leave();
});

// Draws what a component below it threw, in its place.
class Boundary extends Component<{ readonly children: ReactNode }, { readonly caught: string | null }> {
  override state: { readonly caught: string | null } = { caught: null };

  static getDerivedStateFromError(failure: unknown): { caught: string } {
    return { caught: failure instanceof Error ? failure.message : String(failure) };
  }

  override render(): ReactNode {
    return this.state.caught === null ? this.props.children : <p>caught {this.state.caught}</p>;
  }
}

function Refuses(props: { readonly model: TestModel }): ReactElement {
  useOahuEvents(props.model.notices, (notice) => {
    throw new Error(`the handler's, for ${notice}`);
  });
  return <p>listening</p>;
}

test("a handler that throws while an occurrence is applied is a fault of the screen", () => {
  const model = new TestModel();
  const drawn = draw(
    <Boundary>
      <Refuses model={model} />
    </Boundary>,
  );
  // The preview port throws the fault it is told of to the test that published, where a host ends the app.
  assert.throws(() => {
    change(() => {
      model.announce("now");
    });
  }, /Stream 2 failed during delivery: Error/);
  // No code of the component's called the handler, so React had nothing to catch.
  assert.equal(drawn.text(), "listening");
  assert.equal(model.port.preview.reportedFault, "Stream 2 failed during delivery: Error");
  drawn.leave();
});

test("a handler that throws on an occurrence that was kept is the component's failure, and no fault", () => {
  const model = new TestModel();
  model.announce("kept");
  model.announce("unheard");
  const written: unknown[] = [];
  const restore = muteConsole(written);
  try {
    const drawn = draw(
      <Boundary>
        <Refuses model={model} />
      </Boundary>,
    );
    // The effect that started to listen threw, so the boundary drew in the component's place.
    assert.equal(drawn.text(), "caught the handler's, for kept");
    assert.equal(model.port.preview.reportedFault, null);
    // The handler is not left listening, and the screen goes on.
    model.announce("later");
    assert.equal(model.port.preview.reportedFault, null);
    drawn.leave();
  } finally {
    restore();
  }
});

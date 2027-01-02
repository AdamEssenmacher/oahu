import assert from "node:assert/strict";
import { test } from "node:test";
import {
  OahuConnection,
  OahuPreviewPort,
  subscribeEvents,
  subscribeState,
  type OahuEvents,
  type OahuPort,
  type OahuState,
} from "../src/index.js";

// The model and the preview of the package's README, so that what it shows compiles and does what it says.
class CounterModel {
  private readonly connection: OahuConnection;
  readonly count: OahuState<number>;
  readonly announcements: OahuEvents<string>;

  constructor(port: OahuPort) {
    this.connection = new OahuConnection(port);
    // Streams are subscribed in the order of their numbers.
    this.count = subscribeState(this.connection, 0, (reader) => reader.readInt());
    this.announcements = subscribeEvents(this.connection, 1, (reader) => reader.readString());
  }

  increment(by: number): void {
    this.connection.call(0, (writer) => {
      writer.writeInt(by);
    });
  }

  close(): void {
    this.connection.close();
  }
}

test("the README's model runs over the README's preview", () => {
  const port = new OahuPreviewPort();
  port.setState(0, (writer) => {
    writer.writeInt(1);
  });
  port.onMethod(0, (reader) => {
    const by = reader.readInt();
    return () => {
      port.setState(0, (writer) => {
        writer.writeInt(1 + by);
      });
      port.publish(1, (writer) => {
        writer.writeString(`Added ${by}.`);
      });
    };
  });
  const model = new CounterModel(port);
  let changes = 0;
  model.count.subscribe(() => changes++);
  model.increment(2);
  assert.equal(model.count.value, 3);
  assert.equal(changes, 1);
  assert.equal(port.calls.length, 1);
  const heard: string[] = [];
  model.announcements.listen((text) => heard.push(text));
  assert.deepStrictEqual(heard, ["Added 2."]);
  model.close();
  assert.equal(port.liveSubscriptions, 0);
});

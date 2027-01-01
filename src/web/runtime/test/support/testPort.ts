import { OahuWriter, type OahuPort, type OahuSink } from "../../src/index.js";
import { toHex } from "./files.js";

/**
 * A port a test scripts: it records each call the connection makes, as a line of `log`, and answers it with the
 * function the test set. A fault is recorded and the report returns, as a test port may.
 */
export class TestPort implements OahuPort {
  sink: OahuSink | null = null;
  readonly log: string[] = [];
  readonly faults: string[] = [];
  onSubscribe: (stream: number) => void = () => undefined;
  onUnsubscribe: (stream: number) => void = () => undefined;
  onRun: (member: number, argument: Uint8Array) => void = () => undefined;
  onRunAwaited: (member: number, call: number, argument: Uint8Array) => boolean = () => false;
  onCancel: (call: number) => void = () => undefined;
  onFault: (message: string) => void = () => undefined;

  connect(sink: OahuSink): void {
    this.sink = sink;
  }

  subscribe(stream: number): void {
    this.log.push(`subscribe ${stream}`);
    this.onSubscribe(stream);
  }

  unsubscribe(stream: number): void {
    this.log.push(`unsubscribe ${stream}`);
    this.onUnsubscribe(stream);
  }

  run(member: number, argument: Uint8Array): void {
    this.log.push(`run ${member} ${toHex(argument)}`.trimEnd());
    this.onRun(member, argument);
  }

  runAwaited(member: number, call: number, argument: Uint8Array): boolean {
    this.log.push(`await ${member} #${call} ${toHex(argument)}`.trimEnd());
    return this.onRunAwaited(member, call, argument);
  }

  cancel(call: number): void {
    this.log.push(`cancel #${call}`);
    this.onCancel(call);
  }

  reportFault(message: string): void {
    this.faults.push(message);
    this.onFault(message);
  }

  /** Delivers a message to the connected sink. */
  send(stream: number, message: Uint8Array): void {
    if (this.sink === null) throw new Error("No screen is connected.");
    this.sink.receive(stream, message);
  }

  /** Delivers an int, the value most tests send. */
  sendInt(stream: number, value: number): void {
    this.send(stream, int(value));
  }

  /** Delivers a string. */
  sendText(stream: number, value: string): void {
    this.send(stream, text(value));
  }

  complete(call: number): void {
    if (this.sink === null) throw new Error("No screen is connected.");
    this.sink.complete(call);
  }

  /** Makes each subscribe of these streams replay the int given for it. */
  replayInts(values: Readonly<Record<number, number>>): void {
    this.onSubscribe = (stream) => {
      const value = values[stream];
      if (value !== undefined) this.sendInt(stream, value);
    };
  }
}

export function int(value: number): Uint8Array {
  return OahuWriter.encode((writer) => {
    writer.writeInt(value);
  });
}

export function text(value: string): Uint8Array {
  return OahuWriter.encode((writer) => {
    writer.writeString(value);
  });
}

/** Lets every microtask that is queued now, and those they queue, run. */
export async function settle(): Promise<void> {
  for (let turn = 0; turn < 10; turn++) await Promise.resolve();
}

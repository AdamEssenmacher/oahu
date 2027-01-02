import assert from "node:assert/strict";
import { test } from "node:test";
import {
  OahuConnection,
  OahuWebHost,
  OahuWriter,
  subscribeState,
  type OahuDotnetRuntime,
  type OahuPort,
  type OahuScreen,
  type OahuScreenProvider,
  type OahuState,
} from "../src/index.js";

// The page's side of the web host, with a stand-in for .NET: the functions the C# host exports, which log each call
// and answer as an exporter does, and the functions the host registers, which the stand-in calls as the C# host does.

class CounterModel {
  static readonly contract = "CounterViewModel";
  static readonly contractHash = "00000000000000aa";
  static readonly open = (port: OahuPort): OahuScreen<CounterModel> => {
    const model = new CounterModel(port);
    return {
      model,
      close: () => {
        model.connection.close();
      },
    };
  };

  readonly connection: OahuConnection;
  readonly count: OahuState<number>;

  private constructor(port: OahuPort) {
    this.connection = new OahuConnection(port);
    this.count = subscribeState(this.connection, 0, (reader) => reader.readInt());
  }

  readonly increment = (): void => {
    this.connection.call(0);
  };

  readonly wait = (): Promise<void> => this.connection.callAwaited(1);
}

// A model that never opens: a provider as a plain object, which is all the host asks of one.
const OtherModel: OahuScreenProvider<{ readonly other: true }> = {
  contract: "OtherViewModel",
  contractHash: "00000000000000bb",
  open: () => {
    throw new Error("The other model does not open.");
  },
};

const screens = { CounterViewModel: CounterModel, OtherViewModel: OtherModel };

interface Imports {
  contractHash(contract: string): string | null;
  open(screen: number, contract: string): void;
  close(screen: number): void;
  register(screen: number): number;
  unregister(mount: number): void;
  showRoot(mount: number): void;
  receive(screen: number, stream: number, message: { slice(): Uint8Array }): void;
  complete(screen: number, call: number): void;
}

const int = (value: number): Uint8Array =>
  OahuWriter.encode((writer) => {
    writer.writeInt(value);
  });

class FakeDotnet implements OahuDotnetRuntime {
  readonly log: string[] = [];
  readonly modules = new Map<string, object>();
  readonly counts = new Map<number, number>();
  faultThrows = false;
  exported = true;

  get imports(): Imports {
    return this.modules.get("oahu") as Imports;
  }

  setModuleImports(moduleName: string, moduleImports: object): void {
    this.modules.set(moduleName, moduleImports);
  }

  getAssemblyExports(assemblyName: string): Promise<unknown> {
    this.log.push(`exports of ${assemblyName}`);
    return Promise.resolve(this.exported ? { AdamE: { Oahu: { Web: { OahuPort: this.port() } } } } : { AdamE: {} });
  }

  /** Delivers an int on the screen's stream 0, as a span of memory that is reused once the call returns. */
  send(screen: number, value: number): void {
    const memory = int(value);
    this.imports.receive(screen, 0, { slice: () => memory.slice() });
    memory.fill(0xff);
  }

  /** Mounts a view model as the C# host does: the model opens, and then the page issues its ID. */
  mount(screen: number, contract = "CounterViewModel"): number {
    this.counts.set(screen, 0);
    this.imports.open(screen, contract);
    return this.imports.register(screen);
  }

  private port(): object {
    return {
      Connect: (screen: number) => this.log.push(`connect ${screen}`),
      Subscribe: (screen: number, stream: number) => {
        this.log.push(`subscribe ${screen} ${stream}`);
        this.send(screen, this.counts.get(screen) ?? 0);
      },
      Unsubscribe: (screen: number, stream: number) => this.log.push(`unsubscribe ${screen} ${stream}`),
      Run: (screen: number, member: number, argument: Uint8Array) => {
        this.log.push(`run ${screen} ${member} ${argument.length}`);
        const next = (this.counts.get(screen) ?? 0) + 1;
        this.counts.set(screen, next);
        this.send(screen, next);
      },
      RunAwaited: (screen: number, member: number, call: number, argument: Uint8Array) => {
        this.log.push(`await ${screen} ${member} #${call} ${argument.length}`);
        return false;
      },
      Cancel: (screen: number, call: number) => this.log.push(`cancel ${screen} #${call}`),
      ReportFault: (screen: number, message: string) => {
        this.log.push(`fault ${screen} ${message}`);
        if (this.faultThrows) throw new Error("The .NET runtime exited.");
      },
      Close: (screen: number) => {
        this.log.push(`close ${screen}`);
        // The core's teardown: the ID goes, then the page's model.
        this.imports.close(screen);
      },
    };
  }
}

async function start(): Promise<{ dotnet: FakeDotnet; host: OahuWebHost }> {
  const dotnet = new FakeDotnet();
  return { dotnet, host: await OahuWebHost.start(dotnet, screens) };
}

test("start finds the port the C# host exports and registers the page's functions as the module oahu", async () => {
  const { dotnet } = await start();
  assert.deepEqual(dotnet.log, ["exports of AdamE.Oahu.Web"]);
  assert.deepEqual([...dotnet.modules.keys()], ["oahu"]);
  assert.deepEqual(Object.keys(dotnet.imports).sort(), [
    "close",
    "complete",
    "contractHash",
    "open",
    "receive",
    "register",
    "showRoot",
    "unregister",
  ]);
});

test("start rejects when the assembly exports no port, and registers nothing", async () => {
  const dotnet = new FakeDotnet();
  dotnet.exported = false;
  await assert.rejects(OahuWebHost.start(dotnet, screens), /AdamE\.Oahu\.Web exports no Oahu port/);
  assert.equal(dotnet.modules.size, 0);
});

test("two models of one contract are refused", async () => {
  await assert.rejects(
    OahuWebHost.start(new FakeDotnet(), { First: CounterModel, Second: CounterModel }),
    /Two of the page's screens are models of the contract CounterViewModel/,
  );
});

test("a contract's hash is its model's, and null for a contract the page has no model of", async () => {
  const { dotnet } = await start();
  assert.equal(dotnet.imports.contractHash("CounterViewModel"), "00000000000000aa");
  assert.equal(dotnet.imports.contractHash("AbsentViewModel"), null);
  // A name every object has is no contract.
  assert.equal(dotnet.imports.contractHash("constructor"), null);
});

test("a mount's model is open over the screen's port, with its replay", async () => {
  const { dotnet, host } = await start();
  dotnet.counts.set(7, 5);
  dotnet.imports.open(7, "CounterViewModel");
  const id = dotnet.imports.register(7);
  assert.equal(id, 1);
  assert.deepEqual(dotnet.log.slice(1), ["connect 7", "subscribe 7 0"]);
  const model = host.resolve(CounterModel, id);
  assert.ok(model !== null);
  // The bytes were copied before the call returned, which overwrote them.
  assert.equal(model.count.value, 5);
});

test("a model's calls reach .NET under its screen's number, and what they change is back before they return", async () => {
  const { dotnet, host } = await start();
  const first = host.resolve(CounterModel, dotnet.mount(3));
  const second = host.resolve(CounterModel, dotnet.mount(4));
  assert.ok(first !== null && second !== null);
  dotnet.log.length = 0;
  second.increment();
  assert.deepEqual(dotnet.log, ["run 4 0 0"]);
  assert.deepEqual([first.count.value, second.count.value], [0, 1]);
});

test("an awaited call ends when .NET completes it", async () => {
  const { dotnet, host } = await start();
  const model = host.resolve(CounterModel, dotnet.mount(3));
  assert.ok(model !== null);
  let ended = false;
  const waiting = model.wait().then(() => {
    ended = true;
  });
  assert.equal(dotnet.log.at(-1), "await 3 1 #1 0");
  await Promise.resolve();
  assert.equal(ended, false);
  dotnet.imports.complete(3, 1);
  await waiting;
  assert.equal(ended, true);
});

test("an ID is issued once, resolves only as its own contract, and is taken as a bigint too", async () => {
  const { dotnet, host } = await start();
  const first = dotnet.mount(3);
  const second = dotnet.mount(4);
  assert.deepEqual([first, second], [1, 2]);
  assert.ok(host.resolve(CounterModel, first) !== null);
  assert.equal(host.resolve(CounterModel, 2n), host.resolve(CounterModel, second));
  assert.notEqual(host.resolve(CounterModel, first), host.resolve(CounterModel, second));
  assert.equal(host.resolve(OtherModel, first), null);
  assert.equal(host.resolve(CounterModel, 3), null);
  assert.equal(host.resolve(CounterModel, 0), null);
  dotnet.imports.unregister(first);
  assert.equal(dotnet.mount(5), 3);
});

test("a model of the same contract and hash from another copy of the generated module resolves", async () => {
  const { dotnet, host } = await start();
  const id = dotnet.mount(3);
  const copy = { contract: CounterModel.contract, contractHash: CounterModel.contractHash, open: CounterModel.open };
  assert.equal(host.resolve(copy, id), host.resolve(CounterModel, id));
  assert.equal(host.resolve({ ...copy, contractHash: "00000000000000ab" }, id), null);
});

test("an unregistered ID stops resolving, and the model resolved before stays live until its screen closes", async () => {
  const { dotnet, host } = await start();
  const id = dotnet.mount(3);
  const model = host.resolve(CounterModel, id);
  assert.ok(model !== null);
  dotnet.imports.unregister(id);
  assert.equal(host.resolve(CounterModel, id), null);
  dotnet.send(3, 9);
  assert.equal(model.count.value, 9);
  dotnet.log.length = 0;
  dotnet.imports.close(3);
  // The model unsubscribed through its port while the page still knew the screen.
  assert.deepEqual(dotnet.log, ["unsubscribe 3 0"]);
  assert.equal(model.connection.isClosed, true);
  assert.equal(model.count.value, 9);
  assert.throws(() => {
    dotnet.send(3, 10);
  }, /Screen 3 is not open in the page/);
  assert.throws(() => {
    dotnet.imports.close(3);
  }, /Screen 3 is not open in the page/);
});

test("the root is the mount .NET names, and is empty again once that mount is unregistered", async () => {
  const { dotnet, host } = await start();
  const heard: (number | null)[] = [];
  host.root.subscribe(() => heard.push(host.root.value));
  assert.equal(host.root.value, null);
  const first = dotnet.mount(3);
  const second = dotnet.mount(4);
  dotnet.imports.showRoot(first);
  dotnet.imports.showRoot(first);
  dotnet.imports.unregister(second);
  dotnet.imports.showRoot(second);
  dotnet.imports.showRoot(first);
  dotnet.imports.unregister(first);
  assert.deepEqual(heard, [first, null, first, null]);
});

test("a contract the page has no model of does not open, and a model that fails to open leaves no screen", async () => {
  const { dotnet } = await start();
  assert.throws(() => {
    dotnet.imports.open(3, "AbsentViewModel");
  }, /The page has no screen of the contract AbsentViewModel/);
  assert.throws(() => {
    dotnet.imports.open(4, "OtherViewModel");
  }, /The other model does not open/);
  assert.throws(() => dotnet.imports.register(4), /Screen 4 is not open in the page/);
});

test("close asks .NET to close the mount's screen, and does nothing for an ID that names none", async () => {
  const { dotnet, host } = await start();
  const id = dotnet.mount(3);
  dotnet.log.length = 0;
  host.close(99);
  host.close(BigInt(id));
  assert.deepEqual(dotnet.log, ["close 3", "unsubscribe 3 0"]);
});

test("a fault is reported to .NET under the screen's number, and the report never throws", async () => {
  const { dotnet, host } = await start();
  const model = host.resolve(CounterModel, dotnet.mount(3));
  assert.ok(model !== null);
  dotnet.faultThrows = true;
  dotnet.log.length = 0;
  // A message that is no int: the connection reports a fault to its port.
  dotnet.imports.receive(3, 0, { slice: () => new Uint8Array([0x80]) });
  assert.equal(dotnet.log.length, 1);
  assert.match(dotnet.log[0] ?? "", /^fault 3 /);
  assert.equal(model.connection.isClosed, true);
});

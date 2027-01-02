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

  readonly wait = (signal?: AbortSignal): Promise<void> => this.connection.callAwaited(1, undefined, signal);
}

// A model whose close throws once it has closed its connection. It keeps its port, and counts its closes.
const closeFailure = new Error("The model's close threw.");
const broken: { port: OahuPort | null; closes: number } = { port: null, closes: 0 };
const BrokenModel: OahuScreenProvider<{ readonly broken: true }> = {
  contract: "BrokenViewModel",
  contractHash: "00000000000000cc",
  open: (port) => {
    broken.port = port;
    const connection = new OahuConnection(port);
    return {
      model: { broken: true },
      close: () => {
        broken.closes++;
        connection.close();
        throw closeFailure;
      },
    };
  },
};

// A model that never opens: a provider as a plain object, which is all the host asks of one.
const OtherModel: OahuScreenProvider<{ readonly other: true }> = {
  contract: "OtherViewModel",
  contractHash: "00000000000000bb",
  open: () => {
    throw new Error("The other model does not open.");
  },
};

const screens = { CounterViewModel: CounterModel, OtherViewModel: OtherModel, BrokenViewModel: BrokenModel };

interface Imports {
  contractHash(contract: string): string | null;
  open(screen: number, contract: string): void;
  close(screen: number): void;
  register(screen: number): number;
  unregister(mount: number): void;
  showRoot(mount: number): void;
  receive(screen: number, stream: number, message: { slice(): Uint8Array }): void;
  complete(screen: number, call: number): void;
  end(): void;
}

// What a call into .NET throws when the runtime exits inside it, which is Emscripten's and no Error, and what the
// runtime says to a call made after the exit.
function exitStatus(): never {
  // eslint-disable-next-line @typescript-eslint/only-throw-error -- As the runtime throws it.
  throw { name: "ExitStatus", message: "Program terminated with exit(1)", status: 1 };
}
const refusal =
  "Assert failed: .NET runtime already exited with 1 undefined. You can use dotnet.runMain() which doesn't exit the runtime.";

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
  /** The port function .NET exits in, as for a fault that C# raises inside that call. */
  endsIn: string | null = null;
  /** Whether the C# host tells the page before .NET exits, as the host of this version does. */
  tells = true;
  /** What the port functions throw in place of answering, as for an exception of the C# code's own. */
  throws: Error | null = null;
  exited = false;
  /** How many calls reached .NET after it had exited, each of which it refused. */
  refused = 0;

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

  /** Ends .NET as a fault does: the C# host tells the page, and the runtime exits. */
  exit(): void {
    if (this.tells) this.imports.end();
    this.exited = true;
  }

  // What every port function does first: it logs the call, unless .NET has exited, which it then refuses; it exits
  // in the call if the test says so; and it throws what the test gave it.
  private enter(name: string, entry: string): void {
    if (this.exited) {
      this.refused++;
      throw new Error(refusal);
    }
    this.log.push(entry);
    if (this.endsIn === name) {
      this.exit();
      exitStatus();
    }
    if (this.throws !== null) throw this.throws;
  }

  private port(): object {
    return {
      Connect: (screen: number) => {
        this.enter("Connect", `connect ${screen}`);
      },
      Subscribe: (screen: number, stream: number) => {
        this.enter("Subscribe", `subscribe ${screen} ${stream}`);
        this.send(screen, this.counts.get(screen) ?? 0);
      },
      Unsubscribe: (screen: number, stream: number) => {
        this.enter("Unsubscribe", `unsubscribe ${screen} ${stream}`);
      },
      Run: (screen: number, member: number, argument: Uint8Array) => {
        this.enter("Run", `run ${screen} ${member} ${argument.length}`);
        const next = (this.counts.get(screen) ?? 0) + 1;
        this.counts.set(screen, next);
        this.send(screen, next);
      },
      RunAwaited: (screen: number, member: number, call: number, argument: Uint8Array) => {
        this.enter("RunAwaited", `await ${screen} ${member} #${call} ${argument.length}`);
        return false;
      },
      Cancel: (screen: number, call: number) => {
        this.enter("Cancel", `cancel ${screen} #${call}`);
      },
      ReportFault: (screen: number, message: string) => {
        this.enter("ReportFault", `fault ${screen} ${message}`);
        if (this.faultThrows) {
          this.exit();
          exitStatus();
        }
      },
      Close: (screen: number) => {
        this.enter("Close", `close ${screen}`);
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
    "end",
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

test("a model whose close throws is forgotten all the same, and .NET hears what it threw", async () => {
  const { dotnet } = await start();
  dotnet.imports.open(3, "BrokenViewModel");
  assert.throws(
    () => {
      dotnet.imports.close(3);
    },
    (thrown) => thrown === closeFailure,
  );
  // The screen is gone: .NET takes no call for it from here on, and the page keeps none for it.
  assert.throws(() => {
    dotnet.send(3, 1);
  }, /Screen 3 is not open in the page/);
  assert.throws(() => dotnet.imports.register(3), /Screen 3 is not open in the page/);
});

test("a fault is reported to .NET under the screen's number, the report never throws, and .NET has ended", async () => {
  for (const tells of [true, false]) {
    const { dotnet, host } = await start();
    dotnet.tells = tells;
    const model = host.resolve(CounterModel, dotnet.mount(3));
    assert.ok(model !== null);
    dotnet.faultThrows = true;
    dotnet.log.length = 0;
    // A message that is no int: the connection reports a fault to its port.
    dotnet.imports.receive(3, 0, { slice: () => new Uint8Array([0x80]) });
    assert.equal(dotnet.log.length, 1);
    assert.match(dotnet.log[0] ?? "", /^fault 3 /);
    assert.equal(model.connection.isClosed, true);
    assert.equal(host.ended.value, true, `tells ${tells}`);
  }
});

// What left as unhandled rejections while `action` ran and in the task after it. The test runner fails a test for an
// unhandled rejection, so its listeners are set aside meanwhile.
async function unhandledRejections(action: () => void): Promise<unknown[]> {
  const others = process.listeners("unhandledRejection");
  const heard: unknown[] = [];
  const hear = (reason: unknown): void => {
    heard.push(reason);
  };
  process.removeAllListeners("unhandledRejection");
  process.on("unhandledRejection", hear);
  try {
    action();
    await new Promise((resolve) => setImmediate(resolve));
  } finally {
    process.off("unhandledRejection", hear);
    for (const other of others) process.on("unhandledRejection", other);
  }
  return heard;
}

// The state of a promise once the microtasks queued now have run.
async function stateOf(promise: Promise<void>): Promise<string> {
  let state = "waiting";
  promise.then(
    () => (state = "fulfilled"),
    () => (state = "rejected"),
  );
  for (let turn = 0; turn < 10; turn++) await Promise.resolve();
  return state;
}

test("when .NET tells of its end, the models close, nothing resolves, the root empties and no port calls it again", async () => {
  const { dotnet, host } = await start();
  const first = dotnet.mount(3);
  const second = dotnet.mount(4);
  dotnet.imports.showRoot(first);
  const model = host.resolve(CounterModel, first);
  const other = host.resolve(CounterModel, second);
  assert.ok(model !== null && other !== null);
  const waiting = model.wait();
  const heard: string[] = [];
  host.ended.subscribe(() =>
    heard.push(`ended ${host.ended.value}, root ${host.root.value}, closed ${model.connection.isClosed}`),
  );
  host.root.subscribe(() => heard.push(`root ${host.root.value}, ended ${host.ended.value}`));
  assert.equal(host.ended.value, false);
  assert.equal(await stateOf(waiting), "waiting");
  dotnet.log.length = 0;

  // A fault that C# raised in a task of its own: no call of the page's is on the stack. Told twice, it ends once.
  dotnet.exit();
  dotnet.imports.end();

  // The models had closed when the page heard, and each value was told once.
  assert.deepEqual(heard, [`ended true, root ${first}, closed true`, "root null, ended true"]);
  assert.deepEqual([host.ended.value, host.root.value], [true, null]);
  assert.deepEqual([host.resolve(CounterModel, first), host.resolve(CounterModel, second)], [null, null]);
  assert.deepEqual([model.connection.isClosed, other.connection.isClosed], [true, true]);
  // The call that waited returns, and the models keep what they last received.
  assert.equal(await stateOf(waiting), "fulfilled");
  assert.equal(model.count.value, 0);
  // Nothing reaches .NET, which would refuse it, and nothing throws.
  model.increment();
  await model.wait();
  host.close(first);
  assert.deepEqual(dotnet.log, []);
  assert.equal(dotnet.refused, 0);
});

for (const tells of [true, false]) {
  const how = tells ? "" : ", also when the C# host does not tell of it";
  test(`.NET that exits inside a port's call ends the host, and the call returns${how}`, async () => {
    for (const call of ["Run", "RunAwaited", "Cancel", "Unsubscribe", "Close"]) {
      const { dotnet, host } = await start();
      dotnet.tells = tells;
      const id = dotnet.mount(3);
      const model = host.resolve(CounterModel, id);
      assert.ok(model !== null);
      const abort = new AbortController();
      const waiting = call === "Cancel" ? model.wait(abort.signal) : null;
      dotnet.endsIn = call;
      dotnet.log.length = 0;

      if (call === "Run") model.increment();
      else if (call === "RunAwaited") assert.equal(await stateOf(model.wait()), "fulfilled", call);
      else if (call === "Cancel") abort.abort();
      else if (call === "Unsubscribe") model.connection.unsubscribe(0);
      else host.close(id);
      // The cancel is sent in a later microtask.
      if (waiting !== null) assert.equal(await stateOf(waiting), "rejected", call);

      assert.equal(dotnet.log.length, 1, call);
      assert.equal(host.ended.value, true, call);
      assert.equal(model.connection.isClosed, true, call);
      assert.equal(host.resolve(CounterModel, id), null, call);
      model.increment();
      assert.equal(dotnet.log.length, 1, call);
      // Told of the end, the host made no call that .NET had to refuse, as the models closed.
      if (tells) assert.equal(dotnet.refused, 0, call);
    }
  });
}

test(".NET that exits while a model opens leaves no screen, and the model is closed", async () => {
  for (const call of ["Connect", "Subscribe"]) {
    const { dotnet, host } = await start();
    dotnet.endsIn = call;
    // A subscribe that .NET did not answer brought no current value, so the model does not open.
    if (call === "Subscribe") {
      assert.throws(() => {
        dotnet.imports.open(3, "CounterViewModel");
      }, /received no current value/);
    } else {
      broken.closes = 0;
      dotnet.imports.open(3, "BrokenViewModel");
      // The end came before the host had the model, so the host closed it once it did. What its close threw is dropped.
      assert.equal(broken.closes, 1);
    }
    assert.equal(host.ended.value, true, call);
    assert.throws(() => dotnet.imports.register(3), /Screen 3 is not open in the page/, call);
  }
});

test("once .NET has ended, a port answers as for a call that is over, and calls .NET no more", async () => {
  const { dotnet, host } = await start();
  dotnet.imports.open(3, "BrokenViewModel");
  const port = broken.port;
  assert.ok(port !== null);
  dotnet.exit();
  assert.equal(host.ended.value, true);
  dotnet.log.length = 0;

  port.subscribe(0);
  port.run(0, new Uint8Array(0));
  // True: no completion follows.
  assert.equal(port.runAwaited(0, 1, new Uint8Array(0)), true);
  port.cancel(1);
  port.unsubscribe(0);
  port.reportFault("The page broke a rule.");

  assert.deepEqual(dotnet.log, []);
  assert.equal(dotnet.refused, 0);
});

test("a call that .NET refuses because it has exited ends the host and does not throw", async () => {
  const { dotnet, host } = await start();
  const model = host.resolve(CounterModel, dotnet.mount(3));
  assert.ok(model !== null);
  // An end the C# host did not see, so the page was told nothing.
  dotnet.exited = true;
  assert.equal(host.ended.value, false);
  model.increment();
  assert.equal(host.ended.value, true);
  assert.equal(model.connection.isClosed, true);
});

test("an exception of the C# code's own leaves a port's call as it is, and ends nothing", async () => {
  const { dotnet, host } = await start();
  const model = host.resolve(CounterModel, dotnet.mount(3));
  assert.ok(model !== null);
  dotnet.throws = new Error("The page called the port of screen 3, which is not open.");
  assert.throws(() => {
    model.increment();
  }, /which is not open/);
  await assert.rejects(model.wait(), /which is not open/);
  dotnet.throws = null;
  assert.equal(host.ended.value, false);
  model.increment();
  assert.equal(model.count.value, 1);
});

test("a listener of the end that throws keeps nothing of the end from happening", async () => {
  const { dotnet, host } = await start();
  const id = dotnet.mount(3);
  dotnet.imports.showRoot(id);
  const failure = new Error("a listener's");
  host.ended.subscribe(() => {
    throw failure;
  });
  const rejected = await unhandledRejections(() => {
    dotnet.exit();
  });
  assert.deepEqual(rejected, [failure]);
  assert.deepEqual([host.ended.value, host.root.value], [true, null]);
});

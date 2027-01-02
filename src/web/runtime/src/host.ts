import type { OahuPort, OahuSink } from "./port.js";
import type { OahuScreen, OahuScreenProvider } from "./screen.js";
import { OahuState, type OahuReadable } from "./state.js";

/**
 * What the host uses of the .NET runtime: two functions of the object that `dotnet.create()`, of the published
 * `_framework/dotnet.js`, resolves to.
 */
export interface OahuDotnetRuntime {
  setModuleImports(moduleName: string, moduleImports: object): void;
  getAssemblyExports(assemblyName: string): Promise<unknown>;
}

/** The screens a page can show: each contract's generated model, as the generated `oahu/screens.ts` lists them. */
export type OahuScreens = Readonly<Record<string, OahuScreenProvider<unknown>>>;

// The name the C# host imports the page's functions under, and the assembly and class that export the port.
const importsModule = "oahu";
const hostAssembly = "AdamE.Oahu.Web";
const portNames = [
  "Connect",
  "Subscribe",
  "Unsubscribe",
  "Run",
  "RunAwaited",
  "Cancel",
  "ReportFault",
  "Close",
] as const;

// The port of every screen, as the C# host exports it: each function names its screen by number.
interface DotnetPort {
  Connect(screen: number): void;
  Subscribe(screen: number, stream: number): void;
  Unsubscribe(screen: number, stream: number): void;
  Run(screen: number, member: number, argument: Uint8Array): void;
  RunAwaited(screen: number, member: number, call: number, argument: Uint8Array): boolean;
  Cancel(screen: number, call: number): void;
  ReportFault(screen: number, message: string): void;
  Close(screen: number): void;
}

// A span of .NET's memory, as the runtime passes one: valid during the call, and `slice` copies it.
interface DotnetMemoryView {
  slice(): Uint8Array;
}

// One screen .NET opened: the number .NET gave it, its model's provider, its sink once the model has connected, and
// the model once it is open.
interface Entry {
  readonly screen: number;
  readonly provider: OahuScreenProvider<unknown>;
  sink: OahuSink | null;
  opened: OahuScreen<unknown> | null;
}

/**
 * The page's side of the web host: it joins the .NET runtime, where the C# view models run as WebAssembly, to the
 * generated models of the page's screens. The C# side is the package `AdamE.Oahu.Web`.
 *
 * Start it once, after the runtime is created and before the app's `Main` runs, and keep it for the life of the page:
 *
 * ```ts
 * const runtime = await dotnet.create();
 * const host = await OahuWebHost.start(runtime, screens);
 * await runtime.runMain();
 * ```
 *
 * When C# mounts a view model, the host finds the contract's model among `screens` by its name, gives .NET the hash
 * the model was generated from, which .NET compares with its exporter's, and opens the model over a port that calls
 * .NET. It issues each mount's ID, and {@link OahuWebHost.resolve} gives a mount's model by that ID.
 *
 * A fault ends .NET and leaves the page. {@link OahuWebHost.ended} says so, and the models stop as closed ones do.
 */
export class OahuWebHost {
  private readonly providers = new Map<string, OahuScreenProvider<unknown>>();
  private readonly entries = new Map<number, Entry>();
  private readonly mounts = new Map<number, Entry>();
  private readonly rootState = new OahuState<number | null>(null);
  private readonly endedState = new OahuState(false);
  // Set as the end begins, before anything hears of it: from then on no port calls .NET.
  private over = false;
  private lastMount = 0;

  private constructor(
    private readonly exports: DotnetPort,
    screens: OahuScreens,
  ) {
    for (const provider of Object.values(screens)) {
      if (this.providers.has(provider.contract)) {
        throw new Error(`Two of the page's screens are models of the contract ${provider.contract}.`);
      }
      this.providers.set(provider.contract, provider);
    }
  }

  /**
   * Registers the page's functions with the .NET runtime and finds the port the C# host exports. Call it before the
   * app's `Main` runs, which mounts the first screen.
   *
   * `screens` is the constant of the generated `oahu/screens.ts`, or any object whose values are generated models.
   * Rejects when the app does not reference `AdamE.Oahu.Web`.
   */
  static async start(runtime: OahuDotnetRuntime, screens: OahuScreens): Promise<OahuWebHost> {
    const host = new OahuWebHost(findPort(await runtime.getAssemblyExports(hostAssembly)), screens);
    runtime.setModuleImports(importsModule, host.imports());
    return host;
  }

  /**
   * The ID of the mount C# named with `OahuScreens.ShowRoot`, the app's first screen, or null when it has named none,
   * that mount has closed, or .NET has ended. Its `subscribe` tells a listener of each change.
   */
  get root(): OahuReadable<number | null> {
    return this.rootState;
  }

  /**
   * Whether .NET has ended: false, and then true for the rest of the page's life. A fault, a broken rule of the seam,
   * ends the .NET runtime, and the page stays. The C# host tells the page as it ends, whichever side raised the fault,
   * and the host also ends when .NET exits inside a call a port makes.
   *
   * When .NET ends, every model the page has open closes, as at its screen's close: it keeps what it last received,
   * its calls do nothing, and a call that waits returns. No ID resolves, the root is null, and no port calls .NET
   * again, so a port never throws for the end. A page that wants to say the app has stopped, or to offer a reload,
   * reads this. A function the app itself exports from C# still throws once .NET has ended.
   */
  get ended(): OahuReadable<boolean> {
    return this.endedState;
  }

  /**
   * The model of the mount with this ID, or null when no mount has it, never or no longer, or when the mount is a
   * screen of another contract than the provider's, which is the model's class.
   *
   * A mount's ID stops resolving as soon as its close is requested in C#. A model resolved before that stays as it
   * is, showing what it last received, so a view that is leaving can finish with it. An ID crosses in a contract as a
   * `long`, which is a `bigint` here; a `number` is taken as well.
   */
  resolve<TModel>(provider: OahuScreenProvider<TModel>, id: number | bigint): TModel | null {
    const entry = this.mounts.get(Number(id));
    if (entry === undefined || entry.opened === null) return null;
    const found = entry.provider;
    if (found !== provider && (found.contract !== provider.contract || found.contractHash !== provider.contractHash)) {
      return null;
    }
    return entry.opened.model as TModel;
  }

  /**
   * Asks C# to close the mounted screen, as disposing its `OahuMount` does there. Does nothing for an ID that names no
   * mount. A screen is usually closed by its view model's owner instead, in C#.
   */
  close(id: number | bigint): void {
    const entry = this.mounts.get(Number(id));
    if (entry === undefined) return;
    const screen = entry.screen;
    this.call(() => {
      this.exports.Close(screen);
    }, undefined);
  }

  // What the C# host imports as the module "oahu".
  private imports(): object {
    return {
      contractHash: (contract: string): string | null => this.providers.get(contract)?.contractHash ?? null,
      open: (screen: number, contract: string): void => {
        this.open(screen, contract);
      },
      close: (screen: number): void => {
        this.closeScreen(screen);
      },
      register: (screen: number): number => {
        const id = ++this.lastMount;
        this.mounts.set(id, this.find(screen));
        return id;
      },
      unregister: (mount: number): void => {
        this.mounts.delete(mount);
        if (this.rootState.value === mount) this.rootState.publish(null);
      },
      showRoot: (mount: number): void => {
        const next = this.mounts.has(mount) ? mount : null;
        if (this.rootState.value !== next) this.rootState.publish(next);
      },
      receive: (screen: number, stream: number, message: DotnetMemoryView): void => {
        // A copy, which the sink decodes before it returns: the view is of memory .NET reuses.
        this.sinkOf(screen).receive(stream, message.slice());
      },
      complete: (screen: number, call: number): void => {
        this.sinkOf(screen).complete(call);
      },
      end: (): void => {
        this.end();
      },
    };
  }

  private open(screen: number, contract: string): void {
    const provider = this.providers.get(contract);
    if (provider === undefined) throw new Error(`The page has no screen of the contract ${contract}.`);
    const entry: Entry = { screen, provider, sink: null, opened: null };
    this.entries.set(screen, entry);
    let opened: OahuScreen<unknown>;
    try {
      opened = provider.open(this.port(entry));
    } catch (failure) {
      // The model closed its connection as its open failed. .NET hears the failure and disposes the exporter.
      this.entries.delete(screen);
      throw failure;
    }
    if (this.isOver()) {
      // .NET ended while the model opened, and the end did not have the model to close.
      dropFailure(() => {
        opened.close();
      });
      return;
    }
    entry.opened = opened;
  }

  private closeScreen(screen: number): void {
    const entry = this.find(screen);
    try {
      // The model unsubscribes each stream through its port, so the entry stays until it has.
      entry.opened?.close();
    } finally {
      this.entries.delete(screen);
    }
  }

  private find(screen: number): Entry {
    const entry = this.entries.get(screen);
    if (entry === undefined) throw new Error(`Screen ${screen} is not open in the page.`);
    return entry;
  }

  private sinkOf(screen: number): OahuSink {
    const sink = this.find(screen).sink;
    if (sink === null) throw new Error(`Screen ${screen} has connected no sink.`);
    return sink;
  }

  // A method, so that the compiler does not take the field, once read, as unchanged by a call into .NET.
  private isOver(): boolean {
    return this.over;
  }

  // The end of .NET: the page's models close, which lets their waiting calls return, and then the page hears of it.
  // Never throws, into the C# host that tells of the end or into a port's caller.
  private end(): void {
    if (this.over) return;
    this.over = true;
    this.mounts.clear();
    const open = [...this.entries.values()];
    this.entries.clear();
    // A close unsubscribes through the model's port, which calls .NET no more. What a close throws has no one to go to.
    for (const entry of open) {
      dropFailure(() => {
        entry.opened?.close();
      });
    }
    tell(() => {
      this.endedState.publish(true);
    });
    if (this.rootState.value !== null) {
      tell(() => {
        this.rootState.publish(null);
      });
    }
  }

  // Calls .NET for a port, unless .NET has ended, and answers `otherwise` in place of a call that was not made or that
  // .NET ended in. A call that .NET ends in leaves as an exception, which is the end and no failure of the caller's.
  private call<T>(run: () => T, otherwise: T): T {
    if (this.over) return otherwise;
    try {
      return run();
    } catch (failure) {
      // The C# host told of the end inside the call, or the exception is the runtime's exit.
      if (!this.isOver() && !isExit(failure)) throw failure;
      this.end();
      return otherwise;
    }
  }

  private port(entry: Entry): OahuPort {
    const exports = this.exports;
    const screen = entry.screen;
    return {
      connect: (sink) => {
        entry.sink = sink;
        this.call(() => {
          exports.Connect(screen);
        }, undefined);
      },
      subscribe: (stream) => {
        this.call(() => {
          exports.Subscribe(screen, stream);
        }, undefined);
      },
      unsubscribe: (stream) => {
        this.call(() => {
          exports.Unsubscribe(screen, stream);
        }, undefined);
      },
      run: (member, argument) => {
        this.call(() => {
          exports.Run(screen, member, argument);
        }, undefined);
      },
      // True, for no completion follows a call that .NET did not take or ended in.
      runAwaited: (member, call, argument) => this.call(() => exports.RunAwaited(screen, member, call, argument), true),
      cancel: (call) => {
        this.call(() => {
          exports.Cancel(screen, call);
        }, undefined);
      },
      reportFault: (message) => {
        if (this.over) return;
        try {
          exports.ReportFault(screen, message);
        } catch {
          // .NET ends its runtime inside the call, which leaves it as an exception. A port's report never throws.
        }
        // A fault ends .NET whatever the report did, and the C# host has told so unless it is of an older version.
        this.end();
      },
    };
  }
}

// Whether what a call into .NET threw says that the runtime has exited: the exit itself, which leaves the call it
// happens in as Emscripten's `ExitStatus`, or the .NET runtime's refusal of a call made after it. An exception of the
// C# code's is neither. The C# host tells the page of a fault's end itself, so this is for an end it does not see.
function isExit(failure: unknown): boolean {
  if (typeof failure !== "object" || failure === null) return false;
  const { name, message } = failure as { readonly name?: unknown; readonly message?: unknown };
  return name === "ExitStatus" || (typeof message === "string" && message.includes(".NET runtime already exited"));
}

// Tells the listeners of a value. One that throws must not keep the rest of the end from happening, and has no caller
// to throw to: what it threw leaves as an unhandled rejection.
function tell(publish: () => void): void {
  try {
    publish();
  } catch (failure) {
    void Promise.reject(failure instanceof Error ? failure : new Error("A listener threw.", { cause: failure }));
  }
}

function dropFailure(action: () => void): void {
  try {
    action();
  } catch {
    // Nothing is left to hear of it.
  }
}

// The exported class, by its namespace: AdamE.Oahu.Web.OahuPort.
function findPort(exports: unknown): DotnetPort {
  let found = exports;
  for (const name of ["AdamE", "Oahu", "Web", "OahuPort"]) found = member(found, name);
  if (portNames.some((name) => typeof member(found, name) !== "function")) {
    throw new Error(
      `The .NET assembly ${hostAssembly} exports no Oahu port. The app's project must reference the package ` +
        `${hostAssembly}, of the same version as @oahu/runtime.`,
    );
  }
  return found as DotnetPort;
}

function member(value: unknown, name: string): unknown {
  return typeof value === "object" && value !== null ? (value as Readonly<Record<string, unknown>>)[name] : undefined;
}

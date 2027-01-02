import { OahuWebHost, type OahuDotnetRuntime, type OahuScreenProvider } from "@oahu/runtime";
import { ProbeViewModel } from "../generated/ProbeViewModel.js";
import { SessionViewModel } from "../generated/SessionViewModel.js";
import { runEndProbe, runHostProbes, type FaultPlace, type ProbeExports } from "./probes.js";
import { playSession, type SessionExports, type SessionResult } from "./session.js";
import { Tracer } from "./trace.js";

// The page of the web host's conformance app. It starts .NET and the host as an app's page does, and gives the driver,
// which loads it in a browser, the functions of globalThis.conformance.

interface AppExports extends SessionExports, ProbeExports {
  RunLoopProbes(): Promise<string>;
  Call(): number;
}

interface Conformance {
  /** True once .NET has started and Main has returned. */
  ready: boolean;
  /** What failed as the page started, if anything did. */
  failure: string | null;
  /** What the app's C# told the page. */
  readonly notes: string[];
  query(): string;
  note(text: string): void;
  turn(change: () => void, heard: () => number): Promise<string>;
  loopProbes?(): Promise<string[]>;
  hostProbes?(): Promise<string[]>;
  session?(name: string): Promise<SessionResult>;
  /** Calls the app's C#, and says whether it answered. */
  call?(): string;
  raiseFault?(): void;
  /** Raises a fault with a screen open, and answers what the page saw of the end of .NET. */
  endProbe?(place: FaultPlace): Promise<string[]>;
}

const task = (): Promise<void> => new Promise((resolve) => setTimeout(resolve));

const conformance: Conformance = {
  ready: false,
  failure: null,
  notes: [],
  query: () => location.search,
  note: (text) => {
    conformance.notes.push(text);
  },
  // Calls `change` from a browser task with no C# on its stack. Answers what `heard` says inside that call's task, in
  // the microtasks after it, and in a later task, which it waits for.
  turn: async (change, heard) => {
    await task();
    change();
    const inside = heard();
    for (let index = 0; index < 10; index++) await Promise.resolve();
    const microtasks = heard();
    const end = performance.now() + 5000;
    while (heard() === 0 && performance.now() < end) await task();
    return `${inside} in the change's task, ${microtasks} in its microtasks, ${heard()} in a later task`;
  },
};
(globalThis as { conformance?: Conformance }).conformance = conformance;

// A model of the contract that was generated from another version of it: its hash is not the exporter's.
const stale: OahuScreenProvider<never> = {
  contract: "StaleViewModel",
  contractHash: "0123456789abcdef",
  open: () => {
    throw new Error("The host opened a model whose hash is not the exporter's.");
  },
};

interface Dotnet extends OahuDotnetRuntime {
  runMain(): Promise<number>;
}

try {
  const module = (await import(new URL("_framework/dotnet.js", document.baseURI).href)) as {
    dotnet: { create(): Promise<Dotnet> };
  };
  const runtime = await module.dotnet.create();
  const tracer = new Tracer(runtime);
  // The page has no model of AbsentViewModel.
  const host = await OahuWebHost.start(tracer.runtime, { ProbeViewModel, SessionViewModel, StaleViewModel: stale });
  const exit = await runtime.runMain();
  if (exit !== 0) throw new Error(`Main returned ${exit}.`);
  const exports = ((await runtime.getAssemblyExports("AdamE.Oahu.Web.Conformance")) as { Conformance: AppExports })
    .Conformance;

  conformance.loopProbes = async () => (await exports.RunLoopProbes()).split("\n");
  conformance.hostProbes = () => runHostProbes(host, exports);
  conformance.session = (name) => playSession(name, host, tracer, exports);
  conformance.call = () => {
    try {
      return `returned ${exports.Call()}`;
    } catch (failure) {
      return `threw ${String(failure)}`;
    }
  };
  conformance.raiseFault = () => {
    exports.RaiseFaultInTurn();
  };
  conformance.endProbe = (place) => runEndProbe(host, exports, place);
  conformance.ready = true;
} catch (failure) {
  conformance.failure = failure instanceof Error ? `${failure.message}\n${failure.stack ?? ""}` : String(failure);
}
const status = document.getElementById("status");
if (status !== null) status.textContent = conformance.failure ?? "Ready";

import type { OahuWebHost } from "@oahu/runtime";
import { ProbeViewModel } from "../generated/ProbeViewModel.js";
import { SessionViewModel } from "../generated/SessionViewModel.js";

/** The app's own C# that the probes need, which the page's exports give. */
export interface ProbeExports {
  ShowProbe(): void;
  CloseProbe(): void;
  ProbeReport(): string;
  RaiseFaultInTurn(): void;
}

/** Where a fault is raised: in a delivery turn of C#'s own, in C# inside a call from the page, or by the page. */
export type FaultPlace = "turn" | "call" | "page";

function expect(expected: string, steps: readonly unknown[]): string {
  const saw = steps.join(", ");
  if (saw !== expected) throw new Error(`Expected "${expected}" and saw "${saw}".`);
  return saw;
}

const task = (milliseconds = 0): Promise<void> => new Promise((resolve) => setTimeout(resolve, milliseconds));

/**
 * The probes of screens, run from the page through the generated model of the probe contract, in order: each builds on
 * the one before. Answers a line for each: PASS or FAIL, its name, and what it saw.
 */
export async function runHostProbes(host: OahuWebHost, exports: ProbeExports): Promise<string[]> {
  let model: ProbeViewModel | null = null;
  let root = 0;
  const probes: (readonly [string, () => string | Promise<string>])[] = [
    [
      "root-names-the-mount-csharp-shows-first",
      () => {
        const steps: unknown[] = [`root ${host.root.value}`];
        const remove = host.root.subscribe(() => steps.push("root changed"));
        exports.ShowProbe();
        remove();
        root = host.root.value ?? 0;
        model = host.resolve(ProbeViewModel, root);
        steps.push(root > 0 ? "a positive ID" : `ID ${root}`);
        steps.push(model === null ? "no model" : `count ${model.count.value}`);
        steps.push(`as another contract ${host.resolve(SessionViewModel, root)}`);
        return expect("root null, root changed, a positive ID, count 0, as another contract null", steps);
      },
    ],
    [
      "a-call-delivers-its-change-before-it-returns",
      () => {
        const heard: number[] = [];
        const remove = model?.count.subscribe(() => heard.push(model?.count.value ?? -1));
        model?.increment();
        const steps = [`heard ${heard.join(" ")} inside the call`, `count ${model?.count.value}`];
        remove?.();
        return expect("heard 1 inside the call, count 1", steps);
      },
    ],
    [
      "an-awaited-call-ends-when-its-task-ends",
      async () => {
        const steps: unknown[] = [];
        const work = model?.awaitWork(20).then(() => steps.push(`ended with count ${model?.count.value}`));
        steps.push(`returned with count ${model?.count.value}`);
        await work;
        return expect("returned with count 1, ended with count 11", steps);
      },
    ],
    [
      "aborting-an-awaited-call-cancels-its-token",
      async () => {
        const steps: unknown[] = [];
        const controller = new AbortController();
        const work = model?.awaitWork(600000, controller.signal).then(
          () => steps.push("ended"),
          (reason: unknown) => steps.push(`rejected with ${String(reason)}`),
        );
        await task(20);
        controller.abort(new Error("the page's reason"));
        await work;
        steps.push(`count ${model?.count.value}`, exports.ProbeReport().split(",")[0]);
        return expect("rejected with Error: the page's reason, count 11, works done cancelled", steps);
      },
    ],
    [
      "a-child-mount-resolves-by-the-id-a-state-carries",
      async () => {
        const steps: unknown[] = [`child ${model?.child.value}`];
        model?.openChild();
        const id = model?.child.value ?? 0n;
        const child = host.resolve(ProbeViewModel, id);
        steps.push(typeof id === "bigint" && id > 0n && Number(id) !== root ? "an ID of its own" : `ID ${id}`);
        steps.push(`count ${child?.count.value}`);
        child?.increment();
        steps.push(`count ${child?.count.value}`);
        // The view model closes the child inside a call from the page. The ID stops resolving at once, and the rest of
        // the close waits for a later pass of the loop: until then the screen is live.
        model?.closeChild();
        steps.push(`child ${model?.child.value}`, `resolves to ${host.resolve(ProbeViewModel, id)}`);
        child?.increment();
        steps.push(`count ${child?.count.value}`);
        await task(50);
        // The model that was resolved stays as it is, and its calls no longer reach C#.
        child?.increment();
        steps.push(`count ${child?.count.value} once closed`);
        return expect(
          "child 0, an ID of its own, count 1, count 2, child 0, resolves to null, count 3, count 3 once closed",
          steps,
        );
      },
    ],
    [
      "a-close-in-csharp-empties-the-root",
      () => {
        const steps: unknown[] = [];
        const remove = host.root.subscribe(() => steps.push(`root ${host.root.value}`));
        exports.CloseProbe();
        remove();
        steps.push(
          `resolves to ${host.resolve(ProbeViewModel, root)}`,
          exports.ProbeReport().split(", ").slice(1).join(", "),
        );
        return expect("root null, resolves to null, mount Closed, open screens 0", steps);
      },
    ],
  ];

  const lines: string[] = [];
  for (const [name, run] of probes) {
    // Written before it runs, so a probe that ends the app, or never gives the thread back, is named.
    console.log(`RUNNING ${name}`);
    try {
      lines.push(`PASS ${name}: ${await run()}`);
    } catch (failure) {
      lines.push(`FAIL ${name}: ${String(failure)}`);
    }
  }
  return lines;
}

/**
 * Raises a fault with the probe screen open and a call waiting, and answers what the page saw of the end of .NET, in
 * order, and what its host and the model then did.
 */
export async function runEndProbe(host: OahuWebHost, exports: ProbeExports, place: FaultPlace): Promise<string[]> {
  exports.ShowProbe();
  const id = host.root.value ?? 0;
  const model = host.resolve(ProbeViewModel, id);
  if (model === null) throw new Error("The probe screen did not open.");
  const steps: string[] = [`ended ${host.ended.value}`];
  const waiting = model.awaitWork(600000).then(
    () => steps.push("the call that waited returned"),
    (reason: unknown) => steps.push(`the call that waited was rejected with ${String(reason)}`),
  );
  host.ended.subscribe(() => steps.push(`heard ended ${host.ended.value} with the root ${host.root.value === id}`));
  host.root.subscribe(() => steps.push(`heard root ${host.root.value}`));
  try {
    if (place === "turn") {
      exports.RaiseFaultInTurn();
      steps.push(`the change returned with ended ${host.ended.value}`);
    } else if (place === "call") {
      model.break();
      steps.push("the call the fault was raised in returned");
    } else {
      // A listener that throws while a message is applied is a fault, which the page's connection reports.
      model.count.subscribe(() => {
        throw new Error("a listener's");
      });
      model.increment();
      steps.push("the call the fault was raised in returned");
    }
  } catch (failure) {
    steps.push(`threw ${String(failure)}`);
  }
  const limit = performance.now() + 5000;
  while (!host.ended.value && performance.now() < limit) await task();
  await Promise.race([waiting, task(5000)]);
  try {
    model.increment();
    await model.awaitWork(1);
    model.openChild();
    host.close(id);
    steps.push("later calls returned");
  } catch (failure) {
    steps.push(`a later call threw ${String(failure)}`);
  }
  steps.push(`ended ${host.ended.value}`, `root ${host.root.value}`, `resolves to ${host.resolve(ProbeViewModel, id)}`);
  return steps;
}

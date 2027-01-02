import { OahuWriter, type OahuWebHost } from "@oahu/runtime";
import { Reading } from "../generated/Reading.js";
import { SessionViewModel } from "../generated/SessionViewModel.js";
import { Shade } from "../generated/Shade.js";
import { toHex, type Crossing, type Tracer } from "./trace.js";

interface Step {
  readonly step: number;
  readonly direction: string;
  readonly action: string;
  readonly inside?: number | null;
  readonly stream?: number;
  readonly member?: number;
  readonly hex?: string;
  readonly value?: unknown;
  readonly rows?: readonly { readonly Key: string; readonly Text: string; readonly Rank: number }[];
  readonly refused?: unknown;
}

interface SessionFile {
  readonly format: number;
  readonly contract: string;
  readonly hash: string;
  readonly steps: readonly Step[];
}

/** The app's own C# that a session needs, which the page's exports give. */
export interface SessionExports {
  OpenSession(session: string): number;
  Change(index: number): void;
  SessionReport(): string;
}

export interface SessionResult {
  /** What differed from the file. Empty when the session played as recorded. */
  readonly problems: string[];
  /** What crossed, a line for each crossing. */
  readonly crossed: string[];
  /** What the C# side reports at the end, or the error of asking it. */
  readonly report: string;
}

const streams = { level: 0, notices: 2, pings: 3, entries: 4 } as const;

const crosses = (step: Step): boolean => step.direction === "to-csharp" || step.direction === "to-native";

function line(crossing: Crossing): string {
  const what =
    crossing.stream !== null
      ? ` stream ${crossing.stream}`
      : crossing.member !== null
        ? ` member ${crossing.member}`
        : "";
  return `${crossing.direction} ${crossing.action}${what} hex "${crossing.hex}" inside ${crossing.inside}`;
}

const task = (milliseconds = 0): Promise<void> => new Promise((resolve) => setTimeout(resolve, milliseconds));

/**
 * Plays a recorded session through the real host: C# mounts the session's view model and makes its changes, the
 * generated model makes the native side's calls, and every crossing is compared with the file's steps, with its bytes
 * and with what it was inside.
 */
export async function playSession(
  name: string,
  host: OahuWebHost,
  tracer: Tracer,
  exports: SessionExports,
): Promise<SessionResult> {
  const response = await fetch(`sessions/SessionViewModel.${name}.json`);
  const file = (await response.json()) as SessionFile;
  const problems: string[] = [];
  if (file.format !== 1) problems.push(`The file's format is ${file.format}, and this player knows 1.`);
  if (file.hash !== SessionViewModel.contractHash) {
    problems.push(`The file's hash is ${file.hash} and the generated model's is ${SessionViewModel.contractHash}.`);
  }

  // The crossings the file expects, in order, and where each step is among them.
  const crossing = file.steps.filter(crosses);
  const position = new Map(crossing.map((step, index) => [step.step, index]));
  const expected: Crossing[] = crossing.map((step) => ({
    direction: step.direction as Crossing["direction"],
    action: step.action,
    stream: step.stream ?? null,
    member: step.member ?? null,
    hex: step.hex ?? "",
    inside: step.inside === null || step.inside === undefined ? null : (position.get(step.inside) ?? -1),
  }));
  // A runtime refuses the batch and reports a fault, inside the delivery of the message.
  for (const step of crossing) {
    if (step.refused !== undefined) {
      expected.push({
        direction: "to-csharp",
        action: "fault",
        stream: null,
        member: null,
        hex: "",
        inside: position.get(step.step) ?? -1,
      });
    }
  }

  const first = tracer.crossings.length;
  const crossed = (): Crossing[] =>
    tracer.crossings
      .slice(first)
      .map((each) => ({ ...each, inside: each.inside === null ? null : each.inside - first }));
  const until = async (count: number): Promise<void> => {
    for (let waited = 0; crossed().length < count && waited < 5000; waited += 5) await task(5);
  };

  let model: SessionViewModel | null = null;
  let mount = 0;
  let changes = 0;
  const call = (step: Step): void => {
    if (model === null) return;
    const value = step.value;
    switch (step.member) {
      case 0:
        model.title.set(value as string);
        break;
      case 1:
        model.reset();
        break;
      case 2:
        model.choose(
          value === null ? null : (Shade.values.find((shade) => shade === (value as string).toLowerCase()) ?? null),
        );
        break;
      case 3: {
        const query = value as { Text: string; Limit: number };
        void model.load({ text: query.Text, limit: query.Limit });
        break;
      }
      case 4:
        model.fail();
        break;
      default:
        problems.push(`Step ${step.step} calls member ${step.member}, which this player does not know.`);
    }
  };
  // The calls a delivery makes: the listener of an events stream makes them while the message is being delivered.
  const duringDelivery = (): void => {
    const running = tracer.current;
    if (running === null) return;
    const delivered = crossing[running - first];
    for (const step of file.steps) {
      if (step.action === "call" && step.inside === delivered?.step) call(step);
    }
  };

  for (const step of file.steps) {
    if (step.inside !== null && step.inside !== undefined) continue;
    switch (`${step.direction} ${step.action}`) {
      case "to-csharp subscribe":
        // The model subscribes every stream as it opens, when C# mounts the view model.
        if (model === null) {
          mount = exports.OpenSession(name);
          model = host.resolve(SessionViewModel, mount);
          if (model === null) problems.push(`Mount ${mount} did not resolve to the session's model.`);
        }
        break;
      case "view-model change":
        exports.Change(changes++);
        break;
      case "to-native message":
        // Sent in a later pass of the C# loop.
        await until((position.get(step.step) ?? 0) + 1);
        break;
      case "native collect":
        if (step.stream === streams.notices) model?.notices.listen(duringDelivery);
        if (step.stream === streams.pings) model?.pings.listen(duringDelivery);
        break;
      case "to-csharp call":
        call(step);
        break;
      case "to-csharp close":
        host.close(mount);
        break;
      default:
        problems.push(`Step ${step.step} is of a kind this player does not know: ${step.direction} ${step.action}.`);
    }

    // The keyed list holds the rows of its last message.
    const rows = crossing.slice(0, crossed().length).findLast((each) => each.rows !== undefined)?.rows;
    if (model !== null && rows !== undefined) {
      const held = model.entries.rows.map((row) => ({ Key: row.key, Text: row.text, Rank: row.rank }));
      if (JSON.stringify(held) !== JSON.stringify(rows)) {
        problems.push(
          `After step ${step.step} the list holds ${JSON.stringify(held)}, and the file ${JSON.stringify(rows)}.`,
        );
      }
    }
  }

  // Long enough for a crossing the file does not have.
  await until(expected.length);
  await task(100);

  const actual = crossed();
  for (let index = 0; index < Math.max(actual.length, expected.length); index++) {
    const saw = actual[index];
    const wants = expected[index];
    if (saw === undefined || wants === undefined || line(saw) !== line(wants)) {
      problems.push(
        `Crossing ${index}: expected ${wants === undefined ? "nothing" : line(wants)}, saw ${saw === undefined ? "nothing" : line(saw)}.`,
      );
    }
  }

  // The state holds the value of its last message: written again by the generated codec, it is the same bytes.
  const level = actual.findLast((each) => each.action === "message" && each.stream === streams.level);
  if (model !== null && level !== undefined) {
    const held = model.level.value;
    const written = toHex(
      OahuWriter.encode((writer) => {
        Reading.write(writer, held);
      }),
    );
    if (written !== level.hex) problems.push(`The state holds ${written}, and its last message was ${level.hex}.`);
  }

  let report: string;
  try {
    report = exports.SessionReport();
  } catch (failure) {
    report = `threw ${String(failure)}`;
  }
  return { problems, crossed: actual.map(line), report };
}

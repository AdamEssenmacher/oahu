import type { OahuDotnetRuntime } from "@oahu/runtime";

/** One call across the seam, as a step of a recorded session writes it. */
export interface Crossing {
  readonly direction: "to-csharp" | "to-native";
  readonly action: string;
  readonly stream: number | null;
  readonly member: number | null;
  readonly hex: string;
  /** The index of the crossing that was still running when this one happened, or null. */
  readonly inside: number | null;
}

type Fn = (...values: never[]) => unknown;
type Functions = Readonly<Record<string, Fn>>;

export function toHex(bytes: Uint8Array): string {
  return Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
}

/**
 * Records what crosses between .NET and the page, at the functions themselves: it stands between the .NET runtime and
 * the host, which is given {@link Tracer.runtime} in the runtime's place. Nothing of the host or of a model is changed
 * for it, so what it records is what an app's page exchanges.
 */
export class Tracer {
  readonly crossings: Crossing[] = [];
  private readonly running: number[] = [];

  constructor(private readonly dotnet: OahuDotnetRuntime) {}

  /** The index of the crossing that is running now, or null. */
  get current(): number | null {
    return this.running.at(-1) ?? null;
  }

  /** The runtime as the host is to see it. */
  get runtime(): OahuDotnetRuntime {
    return {
      setModuleImports: (name, imports) => {
        this.dotnet.setModuleImports(name, name === "oahu" ? this.imports(imports as Functions) : imports);
      },
      getAssemblyExports: async (name) => {
        const exports = await this.dotnet.getAssemblyExports(name);
        if (name !== "AdamE.Oahu.Web") return exports;
        const port = (exports as { AdamE: { Oahu: { Web: { OahuPort: Functions } } } }).AdamE.Oahu.Web.OahuPort;
        return { AdamE: { Oahu: { Web: { OahuPort: this.exports(port) } } } };
      },
    };
  }

  // The sink's two functions are recorded. The others are the host's own, which a session does not write down.
  private imports(imports: Functions): Functions {
    const receive = imports["receive"] as (screen: number, stream: number, view: { slice(): Uint8Array }) => void;
    const complete = imports["complete"] as (screen: number, call: number) => void;
    return {
      ...imports,
      receive: (screen: number, stream: number, view: { slice(): Uint8Array }): void => {
        this.record(
          { direction: "to-native", action: "message", stream, member: null, hex: toHex(view.slice()) },
          () => {
            receive(screen, stream, view);
          },
        );
      },
      complete: (screen: number, call: number): void => {
        this.record({ direction: "to-native", action: "complete", stream: null, member: null, hex: "" }, () => {
          complete(screen, call);
        });
      },
    };
  }

  private exports(port: Functions): Functions {
    const to = (
      action: string,
      name: string,
      describe: (values: readonly unknown[]) => { stream?: number; member?: number; hex?: string },
    ): Fn => {
      const call = port[name] as (...values: unknown[]) => unknown;
      return ((...values: unknown[]) => {
        const described = describe(values);
        return this.record(
          {
            direction: "to-csharp",
            action,
            stream: described.stream ?? null,
            member: described.member ?? null,
            hex: described.hex ?? "",
          },
          () => call(...values),
        );
      }) as Fn;
    };
    return {
      // Connecting the sink is the host's own step, before the first subscribe.
      Connect: port["Connect"] as Fn,
      Subscribe: to("subscribe", "Subscribe", (values) => ({ stream: values[1] as number })),
      Unsubscribe: to("unsubscribe", "Unsubscribe", (values) => ({ stream: values[1] as number })),
      Run: to("call", "Run", (values) => ({ member: values[1] as number, hex: toHex(values[2] as Uint8Array) })),
      RunAwaited: to("call", "RunAwaited", (values) => ({
        member: values[1] as number,
        hex: toHex(values[3] as Uint8Array),
      })),
      Cancel: to("cancel", "Cancel", () => ({})),
      ReportFault: to("fault", "ReportFault", () => ({})),
      Close: to("close", "Close", () => ({})),
    };
  }

  private record<T>(crossing: Omit<Crossing, "inside">, run: () => T): T {
    const index = this.crossings.push({ ...crossing, inside: this.current }) - 1;
    this.running.push(index);
    try {
      return run();
    } finally {
      this.running.pop();
    }
  }
}

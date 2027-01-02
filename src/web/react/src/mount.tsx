import { createContext, Fragment, useContext, useRef, type ReactElement, type ReactNode } from "react";
import type { OahuScreenProvider, OahuWebHost } from "@oahu/runtime";
import { useOahuState } from "./state.js";

/**
 * What the components use of a host: the root's ID and the model of a mount. An `OahuWebHost` is one. A test or a
 * preview gives an object of its own, with models it made over an `OahuPreviewPort`.
 */
export type OahuMounts = Pick<OahuWebHost, "root" | "resolve">;

const HostContext = createContext<OahuMounts | null>(null);

/** Gives the host to every {@link OahuMount} and hook below it. Put one around the app, with the started host. */
export function OahuHostProvider(props: { readonly host: OahuMounts; readonly children?: ReactNode }): ReactElement {
  return <HostContext.Provider value={props.host}>{props.children}</HostContext.Provider>;
}

/** The host of the nearest {@link OahuHostProvider}. Throws when the component has none above it. */
export function useOahuHost(): OahuMounts {
  const host = useContext(HostContext);
  if (host === null) {
    throw new Error("No Oahu host: put an OahuHostProvider, with the host OahuWebHost.start gave, around the app.");
  }
  return host;
}

/**
 * The ID of the mount C# named with `OahuScreens.ShowRoot`, the app's first screen, or null when it has named none or
 * that mount has closed.
 */
export function useOahuRoot(): number | null {
  return useOahuState(useOahuHost().root);
}

/**
 * The model of the mount with this ID, or null when no mount has it or it is a screen of another contract than
 * `provider`'s, which is the generated model's class. An ID is a `bigint` where a state of a contract carries it, as a
 * `long`, and a `number` where the host gives it.
 *
 * The model is resolved once for an ID and then kept. A mount's ID stops resolving as soon as C# asks for its close,
 * and the model stays as it is, showing what it last received, so the component that shows it can finish with it
 * until its parent stops drawing it.
 */
export function useOahuMount<TModel>(
  provider: OahuScreenProvider<TModel>,
  id: number | bigint | null | undefined,
): TModel | null {
  const host = useOahuHost();
  const key = id === null || id === undefined ? null : Number(id);
  const kept = useRef<{
    readonly host: OahuMounts;
    readonly provider: OahuScreenProvider<unknown>;
    readonly id: number;
    readonly model: unknown;
  } | null>(null);
  if (key === null) return null;
  const found = kept.current;
  if (found?.host === host && found.provider === provider && found.id === key) return found.model as TModel;
  // Resolving twice gives the same model, so a render React throws away, or runs twice, changes nothing.
  const model = host.resolve(provider, key);
  kept.current = model === null ? null : { host, provider, id: key, model };
  return model;
}

/** The properties of {@link OahuMount}. */
export interface OahuMountProps<TModel> {
  /** The contract's generated model, which is the class itself. */
  readonly provider: OahuScreenProvider<TModel>;
  /** The mount's ID. Leave it out for the root, the mount C# named with `OahuScreens.ShowRoot`. */
  readonly id?: number | bigint | null;
  /** Draws the screen from its model. */
  readonly children: (model: TModel) => ReactNode;
  /** What to draw while the ID names no mount of this contract. Nothing by default. */
  readonly fallback?: ReactNode;
}

/**
 * Draws a screen that C# mounted: it finds the mount's model, as {@link useOahuMount} does, and gives it to
 * `children`.
 *
 * ```tsx
 * <OahuMount provider={CounterViewModel}>{(model) => <Counter model={model} />}</OahuMount>
 * ```
 *
 * What `children` draws is keyed by the ID, so a component below starts anew when the ID names another mount.
 */
export function OahuMount<TModel>(props: OahuMountProps<TModel>): ReactElement {
  const root = useOahuRoot();
  const id = props.id === undefined ? root : props.id;
  const model = useOahuMount(props.provider, id);
  if (model === null) return <>{props.fallback}</>;
  return <Fragment key={String(id)}>{props.children(model)}</Fragment>;
}

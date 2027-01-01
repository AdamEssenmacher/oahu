import type { OahuPort } from "./port.js";

/** A screen's model, open over a port, with what closes it. */
export interface OahuScreen<TModel> {
  /** The model: its streams are subscribed, and its methods reach the port. */
  readonly model: TModel;
  /**
   * Closes the model's connection: every stream ends, in the order of their numbers, and no call reaches the port
   * after it. A second close does nothing.
   */
  readonly close: () => void;
}

/**
 * What a host opens a contract's screen with. The class of a generated model is one: its static members are these. A
 * host finds the provider by `contract`, compares `contractHash` with the hash of the C# exporter before it gives
 * the screen a port, and opens the model with `open`.
 */
export interface OahuScreenProvider<TModel> {
  /** The contract's native name, such as `DownloadViewModel`. */
  readonly contract: string;
  /** The contract hash the model was generated from, as 16 lower-case hexadecimal digits. */
  readonly contractHash: string;
  /**
   * Opens the model over the port: it subscribes every stream, in the order of their numbers. When a stream fails to
   * open, the connection is closed and the failure leaves.
   */
  readonly open: (port: OahuPort) => OahuScreen<TModel>;
}

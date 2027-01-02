import type { OahuConnection } from "./connection.js";
import { OahuBatchError } from "./errors.js";
import type { ListOp } from "./listOp.js";
import type { OahuRead } from "./reader.js";
import { Listeners, type OahuReadable } from "./state.js";
import { isValidRowKey } from "./utf8.js";

/** Hears of one accepted batch: its operations, in order, and the rows they leave. */
export type OahuBatchListener<T> = (operations: readonly ListOp<T>[], rows: readonly T[]) => void;

/**
 * A keyed list of a contract: its rows, which each accepted batch replaces as one change. It has its rows from the
 * moment its model is made, because a keyed list replays them while it is subscribed.
 *
 * `value`, which is also `rows`, is a frozen array that never changes: a batch gives a new one, and a listener of
 * {@link OahuKeyedList.subscribe} never sees the list between two operations of a batch. A batch that is not valid
 * against the rows changes nothing and is a fault of the screen's connection.
 */
export class OahuKeyedList<T> implements OahuReadable<readonly T[]> {
  private current: readonly T[];
  private readonly listeners = new Listeners<() => void>();
  private readonly batchListeners = new Listeners<OahuBatchListener<T>>();

  /** @internal */
  constructor(rows: readonly T[]) {
    this.current = rows;
  }

  /** The rows now, in order. */
  get value(): readonly T[] {
    return this.current;
  }

  /** The rows now, in order: the same array as `value`. */
  get rows(): readonly T[] {
    return this.current;
  }

  /**
   * Registers a listener that is called after each batch has replaced the rows, and returns the function that removes
   * it. It is a function of its own, so a component can pass it on without the list.
   */
  readonly subscribe = (listener: () => void): (() => void) => this.listeners.add(listener);

  /**
   * Registers a listener for the operations of each later batch, with the rows they leave, such as to animate each
   * change. It is called after the listeners of {@link OahuKeyedList.subscribe}. Removing a row and inserting it again
   * at the same index leaves equal rows, and the listener still receives both operations.
   */
  readonly onBatch = (listener: OahuBatchListener<T>): (() => void) => this.batchListeners.add(listener);

  /**
   * Replaces the rows and tells the listeners.
   *
   * @internal
   */
  publish(operations: readonly ListOp<T>[], rows: readonly T[], isActive: () => boolean): void {
    this.current = rows;
    this.listeners.call();
    // A listener of the new rows can end this subscription.
    if (isActive()) this.batchListeners.call(operations, rows);
  }
}

/**
 * Subscribes a keyed list and returns it with its replayed rows. Each batch is checked inside the sink call that
 * delivered it, against the rows after every batch accepted before it, and its rows are published in its turn.
 * `keyOf` gives a row's key.
 */
export function subscribeKeyedList<T>(
  connection: OahuConnection,
  stream: number,
  keyOf: (row: T) => string,
  readRow: OahuRead<T>,
): OahuKeyedList<T> {
  // A holder, as the compiler does not follow an assignment made in a callback.
  const made: { list: OahuKeyedList<T> | null } = { list: null };
  // The rows after the last accepted batch, which may still wait to be published.
  let accepted: readonly T[] | null = null;
  connection.openSubscription(
    stream,
    (reader) => reader.readBatch(readRow),
    (operations) => {
      const rows = Object.freeze(applyBatch(accepted, operations, keyOf));
      accepted = rows;
      // A replay that waits behind another message still gives the list its rows.
      made.list ??= new OahuKeyedList(rows);
      return { operations, rows };
    },
    ({ operations, rows }, isActive) => {
      made.list?.publish(operations, rows, isActive);
    },
    { requiresReplay: true },
  );
  if (made.list === null) throw new Error(`Stream ${stream} opened without its rows.`);
  return made.list;
}

/**
 * The rows a batch leaves when it is applied to `previous`, or throws {@link OahuBatchError} for the first operation
 * that is not valid where it applies. Each operation is checked against the rows as the operations before it leave
 * them, and `previous` is never changed. With no rows yet, `previous` is null and the batch must be a replay: a clear,
 * then an insert of each row at the end.
 *
 * @internal
 */
export function applyBatch<T>(
  previous: readonly T[] | null,
  operations: readonly ListOp<T>[],
  keyOf: (row: T) => string,
): T[] {
  // A batch that starts with a clear needs no copy of the old rows.
  let rows: T[] = previous !== null && operations[0]?.kind !== "clear" ? previous.slice() : [];
  // The keys of the rows, made when the first insert needs them.
  let keys: Set<string> | null = null;
  // Inserts at increasing indexes that wait to be placed together: a later one leaves the earlier ones where they are.
  let staged: { readonly index: number; readonly item: T }[] = [];

  const place = (): void => {
    if (staged.length === 0) return;
    if (staged.length === 1) {
      const only = staged[0]!;
      rows.splice(only.index, 0, only.item);
    } else {
      // One pass: each insert takes its index, and the rows it found fill the places between, in order.
      const merged = new Array<T>(rows.length + staged.length);
      let kept = 0;
      let next = 0;
      for (let index = 0; index < merged.length; index++) {
        const insert = staged[next];
        if (insert?.index === index) {
          merged[index] = insert.item;
          next++;
        } else {
          merged[index] = rows[kept++]!;
        }
      }
      rows = merged;
    }
    staged = [];
  };

  for (let position = 0; position < operations.length; position++) {
    const operation = operations[position]!;
    const last = staged[staged.length - 1];
    if (last !== undefined && (operation.kind !== "insert" || operation.index <= last.index)) place();
    const size = rows.length + staged.length;
    const reject = (reason: string): never => refuse(position, size, reason);

    // A replay is exactly a clear followed by inserts at the end.
    if (previous === null) {
      if (position === 0 && operation.kind !== "clear") reject("Replay must start with Clear.");
      if (position > 0 && (operation.kind !== "insert" || operation.index !== size)) {
        reject("Replay must insert each row at the end.");
      }
    }

    switch (operation.kind) {
      case "insert": {
        if (!isIndex(operation.index, size + 1)) reject(`Insert index ${describe(operation.index)} is out of range.`);
        const key = keyOf(operation.item);
        if (typeof (key as unknown) !== "string" || !isValidRowKey(key)) reject("Insert has an invalid row key.");
        // Only an insert needs the keys of the whole list. The first sees every row, as none is staged before it.
        keys ??= new Set(rows.map(keyOf));
        if (keys.has(key)) reject("Insert repeats an existing key.");
        keys.add(key);
        if (staged.length === 0 && operation.index === size) rows.push(operation.item);
        else staged.push(operation);
        break;
      }
      case "remove": {
        if (!isIndex(operation.index, size)) reject(`Remove index ${describe(operation.index)} is out of range.`);
        const [removed] = rows.splice(operation.index, 1);
        keys?.delete(keyOf(removed!));
        break;
      }
      case "move": {
        if (!isIndex(operation.from, size)) reject(`Move source ${describe(operation.from)} is out of range.`);
        if (!isIndex(operation.to, size)) reject(`Move destination ${describe(operation.to)} is out of range.`);
        const [moved] = rows.splice(operation.from, 1);
        rows.splice(operation.to, 0, moved!);
        break;
      }
      case "replace": {
        if (!isIndex(operation.index, size)) reject(`Replace index ${describe(operation.index)} is out of range.`);
        // Keys compare by their UTF-16 code units, as JavaScript compares strings.
        if (keyOf(operation.item) !== keyOf(rows[operation.index]!)) reject("Replace changes the row key.");
        rows[operation.index] = operation.item;
        break;
      }
      case "clear":
        rows = [];
        keys?.clear();
        break;
      default:
        reject("The operation is not one of the five.");
    }
  }
  place();
  return rows;
}

function refuse(position: number, size: number, reason: string): never {
  throw new OahuBatchError(position, size, reason);
}

function isIndex(index: number, count: number): boolean {
  return Number.isInteger(index) && index >= 0 && index < count;
}

// An index from a decoded batch is a whole number. One a preview made by hand can be anything, and is not echoed.
function describe(index: number): string {
  return Number.isInteger(index) ? String(index) : "given";
}

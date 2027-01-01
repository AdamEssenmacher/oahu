/**
 * One operation of a batch on a keyed list, as the wire carries it. An index refers to the list as it is when that
 * operation applies. Nothing is checked when an operation is made: its indexes and its row's key are checked against
 * the list when the batch is applied.
 */
export type ListOp<T> =
  | { readonly kind: "insert"; readonly index: number; readonly item: T }
  | { readonly kind: "remove"; readonly index: number }
  | { readonly kind: "move"; readonly from: number; readonly to: number }
  | { readonly kind: "replace"; readonly index: number; readonly item: T }
  | { readonly kind: "clear" };

/**
 * The one clear operation: it has no fields, so every clear is this object.
 *
 * @internal
 */
export const CLEAR: ListOp<never> = Object.freeze({ kind: "clear" });

/** Makes the operations of a keyed list, such as for a preview that changes a list by a batch. */
export const ListOp = Object.freeze({
  /** Inserts a row so that it ends up at `index`; the rows from there on move one place later. */
  insert<T>(index: number, item: T): ListOp<T> {
    return { kind: "insert", index, item };
  },
  /** Removes the row at `index`; the rows after it move one place earlier. */
  remove(index: number): ListOp<never> {
    return { kind: "remove", index };
  },
  /** Removes the row at `from`, then inserts it at `to`, so `to` is the row's index afterwards. */
  move(from: number, to: number): ListOp<never> {
    return { kind: "move", from, to };
  },
  /** Gives the row at `index` a new value with the same key; it is the same row. */
  replace<T>(index: number, item: T): ListOp<T> {
    return { kind: "replace", index, item };
  },
  /** Removes every row. */
  clear(): ListOp<never> {
    return CLEAR;
  },
});

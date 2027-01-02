// A document for React to draw in, under Node. Import this module before react-dom, which looks for a window as it
// loads.
import { JSDOM } from "jsdom";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { pretendToBeVisual: true });
const target = globalThis as Record<string, unknown>;
for (const name of ["window", "document", "navigator"]) {
  Object.defineProperty(target, name, {
    configurable: true,
    writable: true,
    value: (dom.window as unknown as Record<string, unknown>)[name],
  });
}
// React checks it before it lets a test change a component outside act.
target["IS_REACT_ACT_ENVIRONMENT"] = true;

export const page = dom.window.document;
export const view = dom.window;

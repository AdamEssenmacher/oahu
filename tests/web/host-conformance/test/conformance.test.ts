import assert from "node:assert/strict";
import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import type { Browser } from "playwright-core";
import { launch, Loaded } from "./support/browser.js";
import { serve, type StaticServer } from "./support/server.js";

// What the web host does in a browser, as the published conformance app shows it. The site is build/site, which
// scripts/assemble.mjs writes; run-conformance.sh does every step.

interface SessionResult {
  readonly problems: string[];
  readonly crossed: string[];
  readonly report: string;
}

interface Conformance {
  readonly ready: boolean;
  readonly failure: string | null;
  readonly notes: string[];
  loopProbes(): Promise<string[]>;
  hostProbes(): Promise<string[]>;
  session(name: string): Promise<SessionResult>;
  call(): string;
  raiseFault(): void;
  endProbe(place: "turn" | "call" | "page"): Promise<string[]>;
}

declare const conformance: Conformance;

const site = join(dirname(fileURLToPath(import.meta.url)), "..", "site");
const limit = 120_000;

// What the host writes to standard error for a fault, and what ends the process.
const faultLine = "An Oahu fault ends the app: ";
const endText = "An Oahu fault ended the app: ";

let server: StaticServer;
let browser: Browser;

before(async () => {
  assert.ok(
    existsSync(join(site, "_framework", "dotnet.js")),
    `${site} is not assembled. Run tests/web/host-conformance/run-conformance.sh.`,
  );
  server = await serve(site);
  browser = await launch();
  console.log(`Browser version ${browser.version()}`);
});

after(async () => {
  await browser.close();
  await server.close();
});

async function load(query: string): Promise<Loaded> {
  const loaded = await Loaded.load(browser, server.address + query, limit);
  try {
    await loaded.page.waitForFunction(() => conformance.ready || conformance.failure !== null);
    assert.equal(await loaded.page.evaluate(() => conformance.failure), null, "The page did not start.");
    return loaded;
  } catch (failure) {
    console.log(loaded.describe());
    await loaded.close();
    throw failure;
  }
}

// A probe that ended the app, or never answered, has no line of its own: the page wrote its name as it started it.
function failures(lines: readonly string[], loaded: Loaded): string[] {
  const started = loaded.consoleLogs
    .filter((text) => text.startsWith("RUNNING "))
    .map((text) => text.slice("RUNNING ".length));
  return [
    ...lines.filter((line) => !line.startsWith("PASS ")),
    ...started
      .filter((name) => !lines.some((line) => line.startsWith(`PASS ${name}: `) || line.startsWith(`FAIL ${name}: `)))
      .map((name) => `FAIL ${name}: the app ended, or stopped answering, as it ran`),
  ];
}

test("the loop and screen lookup pass their probes, written in C#", async () => {
  const loaded = await load("");
  try {
    const lines = await loaded.page.evaluate(() => conformance.loopProbes());
    console.log(lines.join("\n"));
    assert.deepEqual(failures(lines, loaded), []);
    assert.ok(lines.length > 0);
    assert.deepEqual(loaded.pageErrors, []);
    assert.deepEqual(loaded.consoleErrors, []);
  } finally {
    await loaded.close();
  }
});

test("screens pass their probes, written against the generated model", async () => {
  const loaded = await load("");
  try {
    const lines = await loaded.page.evaluate(() => conformance.hostProbes());
    console.log(lines.join("\n"));
    assert.deepEqual(failures(lines, loaded), []);
    assert.ok(lines.length > 0);
    assert.deepEqual(loaded.pageErrors, []);
    assert.deepEqual(loaded.consoleErrors, []);
  } finally {
    await loaded.close();
  }
});

test("the lifecycle session crosses between .NET and the page as it was recorded", async () => {
  const loaded = await load("");
  try {
    const result = await loaded.page.evaluate(() => conformance.session("lifecycle"));
    console.log(result.crossed.join("\n"));
    assert.deepEqual(result.problems, []);
    assert.ok(result.crossed.length > 0);
    // The method that was running saw its token cancelled at the close, and the screen is closed.
    assert.equal(result.report, "started 1, cancelled 1, mount Closed, open screens 0");
    // The default of OnFailure, for the session's method that throws: a plain log, and the app goes on.
    assert.deepEqual(
      loaded.consoleLogs.filter((text) => text.includes(" failed: ")),
      ["SessionViewModel.fail failed: System.InvalidOperationException"],
    );
    assert.match(await loaded.page.evaluate(() => conformance.call()), /^returned /);
    assert.deepEqual(loaded.pageErrors, []);
    assert.deepEqual(loaded.consoleErrors, []);
  } finally {
    await loaded.close();
  }
});

test("a batch the runtime refuses is a fault, which ends .NET and leaves the page", async () => {
  const loaded = await load("");
  try {
    const result = await loaded.page.evaluate(() => conformance.session("refused-batch"));
    console.log(result.crossed.join("\n"));
    console.log(loaded.describe());
    assert.deepEqual(result.problems, []);
    // The host wrote the fault to standard error, and ended the process itself.
    assert.equal(loaded.consoleErrors.filter((text) => text.startsWith(faultLine)).length, 1);
    assert.ok(loaded.consoleTexts.some((text) => text.includes(endText)));
    assert.ok(!loaded.consoleTexts.some((text) => text.includes("The fault sink threw")));
    // No C# of the app runs afterwards, and the page still answers.
    assert.match(result.report, /^threw /);
    assert.match(await loaded.page.evaluate(() => conformance.call()), /^threw /);
    assert.equal(await loaded.page.evaluate(() => document.getElementById("status")?.textContent), "Ready");
  } finally {
    await loaded.close();
  }
});

for (const query of ["?fault", ""]) {
  test(`a fault in a delivery turn ends .NET ${query === "" ? "with the defaults" : "after OnFault"}`, async () => {
    const loaded = await load(query);
    try {
      assert.match(await loaded.page.evaluate(() => conformance.call()), /^returned 1$/);
      await loaded.page.evaluate(() => {
        conformance.raiseFault();
      });
      await loaded.page.waitForFunction(() => conformance.call().startsWith("threw "));
      console.log(loaded.describe());

      const fault = faultLine + "System.TimeZoneNotFoundException";
      assert.deepEqual(
        loaded.consoleErrors.filter((text) => text.startsWith(faultLine)),
        [fault],
      );
      assert.ok(loaded.consoleTexts.some((text) => text.includes(endText + "System.TimeZoneNotFoundException")));
      assert.ok(!loaded.consoleTexts.some((text) => text.includes("The fault sink threw")));
      const notes = await loaded.page.evaluate(() => conformance.notes);
      if (query === "?fault") {
        // OnFault ran after the host's own line, and could still call the page.
        assert.deepEqual(notes, ["OnFault had System.TimeZoneNotFoundException"]);
        const texts = loaded.consoleTexts;
        assert.ok(texts.indexOf("OnFault ran") > texts.indexOf(fault));
      } else {
        assert.deepEqual(notes, []);
      }
      assert.equal(await loaded.page.evaluate(() => document.getElementById("status")?.textContent), "Ready");
    } finally {
      await loaded.close();
    }
  });
}

// What the page sees of the end of .NET, by where the fault was raised. The page hears of the end inside the C# call
// that ends .NET, with the root still named, and then that the root is empty.
const heardEnd = ["heard ended true with the root true", "heard root null"];
const afterEnd = ["later calls returned", "ended true", "root null", "resolves to null"];
const ends = {
  // In a later task of C#'s own, with no call of the page's on the stack.
  turn: ["ended false", "the change returned with ended false", ...heardEnd, "the call that waited returned"],
  // Inside a call a port made, which returns although .NET ended in it.
  call: ["ended false", ...heardEnd, "the call the fault was raised in returned", "the call that waited returned"],
  // By the page's connection, inside a delivery that a call of the page's caused.
  page: ["ended false", ...heardEnd, "the call the fault was raised in returned", "the call that waited returned"],
} as const;

for (const place of ["turn", "call", "page"] as const) {
  const where = { turn: "in a delivery turn", call: "in C# inside a call from the page", page: "by the page" }[place];
  test(`after a fault raised ${where}, the page's host has ended and its ports answer without .NET`, async () => {
    const loaded = await load("?fault");
    try {
      const steps = await loaded.page.evaluate((place) => conformance.endProbe(place), place);
      console.log(steps.join("\n"));
      console.log(loaded.describe());
      assert.deepEqual(steps, [...ends[place], ...afterEnd]);
      // The host wrote the fault once, OnFault ran once, and the process ended.
      assert.equal(loaded.consoleErrors.filter((text) => text.startsWith(faultLine)).length, 1);
      assert.equal((await loaded.page.evaluate(() => conformance.notes)).length, 1);
      assert.ok(loaded.consoleTexts.some((text) => text.includes(endText)));
      // The runtime writes each call it refuses once it has exited to the console's errors: the host made none.
      assert.ok(!loaded.consoleTexts.some((text) => text.includes("already exited")));
      assert.deepEqual(loaded.pageErrors, []);
      // The app's own exports are not the host's: they still throw.
      assert.match(await loaded.page.evaluate(() => conformance.call()), /^threw /);
    } finally {
      await loaded.close();
    }
  });
}

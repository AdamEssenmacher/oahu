// Loads the built page, dist/, in headless Google Chrome and works it as a user does: what it then shows came from the
// C# view model, which runs as WebAssembly. OAHU_CHROME names another Chromium executable to use.
//
//   npm run dotnet && npm run build && npm run test:e2e
import assert from "node:assert/strict";
import { existsSync } from "node:fs";
import { dirname, join } from "node:path";
import { after, before, test } from "node:test";
import { fileURLToPath } from "node:url";
import { chromium } from "playwright-core";
import { serve } from "./serve.mjs";

const site = join(dirname(fileURLToPath(import.meta.url)), "..", "dist");
let server;
let browser;
let page;
const problems = [];

before(async () => {
  assert.ok(existsSync(join(site, "_framework", "dotnet.js")), `${site} is not built: npm run dotnet && npm run build`);
  server = await serve(site);
  const executable = process.env.OAHU_CHROME;
  browser = await chromium.launch(executable ? { executablePath: executable } : { channel: "chrome" });
  page = await browser.newPage();
  page.setDefaultTimeout(60_000);
  page.on("console", (message) => {
    if (message.type() === "error" || message.type() === "warning") problems.push(message.text());
  });
  page.on("pageerror", (error) => problems.push(error.message));
  await page.goto(server.address);
  await page.getByRole("heading", { name: "Counter" }).waitFor();
});

after(async () => {
  await browser?.close();
  await server?.close();
});

const count = () => page.getByTestId("count").textContent();
const marks = () => page.getByTestId("marks").getByRole("listitem").locator("span").allTextContents();
const label = () => page.getByLabel("Label");
const shows = () =>
  label().evaluate(
    (input) => `${input.value.slice(0, input.selectionStart)}|${input.value.slice(input.selectionStart)}`,
  );

test("the count is the C# view model's, and a click goes through C# and back", async () => {
  // 41 is written nowhere in the page: it is the view model's first value.
  assert.equal(await count(), "41");
  await page.getByRole("button", { name: "Increment" }).click();
  assert.equal(await count(), "42");
  await page.getByRole("button", { name: "Increment" }).click();
  await page.getByRole("button", { name: "Increment" }).click();
  assert.equal(await count(), "44");
  await page.getByRole("button", { name: "Reset" }).click();
  assert.equal(await count(), "41");
});

test("a typed label is what the view model settles on, with the caret kept where the user typed", async () => {
  await label().click();
  // The view model takes the spaces from the start.
  await page.keyboard.type("  lap");
  assert.equal(await shows(), "lap|");
  await page.keyboard.press("ArrowLeft");
  await page.keyboard.press("ArrowLeft");
  await page.keyboard.type("ong c");
  assert.equal(await shows(), "long c|ap");
  // A label of more than twenty characters is refused: the text stays, and the caret stays where the key was typed.
  await page.keyboard.press("End");
  await page.keyboard.type(" of the circuit");
  assert.equal(await shows(), "long cap of the circ|");
  await page.keyboard.press("Home");
  await page.keyboard.press("ArrowRight");
  await page.keyboard.type("x");
  assert.equal(await shows(), "l|ong cap of the circ");
});

test("marks are rows the view model adds and removes, and a row that stays keeps its element", async () => {
  await label().fill("first");
  await page.getByRole("button", { name: "Add mark" }).click();
  // The view model emptied the label, and the mark carries its count.
  assert.equal(await shows(), "|");
  assert.deepEqual(await marks(), ["first at 41"]);
  await page.getByRole("button", { name: "Increment" }).click();
  await label().fill("second");
  await label().press("Enter");
  await page.getByRole("button", { name: "Add mark" }).click();
  assert.deepEqual(await marks(), ["Mark 3 at 42", "second at 42", "first at 41"]);

  const items = page.getByTestId("marks").getByRole("listitem");
  await items.nth(2).evaluate((element) => (element.dataset.seen = "kept"));
  await page.getByRole("button", { name: "Remove second" }).click();
  assert.deepEqual(await marks(), ["Mark 3 at 42", "first at 41"]);
  assert.equal(await items.nth(1).getAttribute("data-seen"), "kept");
  assert.equal(await items.nth(1).getAttribute("data-key"), "1");
});

test("the page wrote no error and no warning", () => {
  assert.deepEqual(problems, []);
});

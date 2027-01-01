// Runs every compiled test file with Node's own test runner. The files are listed here and passed by name, because
// Node 20 takes no pattern after --test, and later versions no folder.
import { spawnSync } from "node:child_process";
import { readdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..", "build", "test", "test");
const files = readdirSync(root, { recursive: true, encoding: "utf8" })
  .filter((name) => name.endsWith(".test.js"))
  .sort()
  .map((name) => join(root, name));
if (files.length === 0) {
  console.error(`No test files under ${root}: compile them first with tsc -p tsconfig.test.json.`);
  process.exit(1);
}
const run = spawnSync(process.execPath, ["--test", ...process.argv.slice(2), ...files], { stdio: "inherit" });
process.exit(run.status ?? 1);

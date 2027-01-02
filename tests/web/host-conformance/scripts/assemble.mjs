// Puts the site the driver serves together, in build/site: the published app, the runtime as built, the page and its
// generated models as compiled, and the recorded sessions.
//
//   node scripts/assemble.mjs <the published app's wwwroot>
import { cpSync, existsSync, mkdirSync, readdirSync, rmSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const here = join(dirname(fileURLToPath(import.meta.url)), "..");
const repository = join(here, "..", "..", "..");
const published = process.argv[2];
if (published === undefined || !existsSync(join(published, "_framework", "dotnet.js"))) {
  console.error("Give the wwwroot folder of the published conformance app, which has _framework/dotnet.js.");
  process.exit(1);
}

const parts = [
  [resolve(published), ""],
  [join(repository, "src", "web", "runtime", "dist"), "runtime"],
  [join(here, "build", "page"), "page"],
  [join(repository, "tests", "conformance", "sessions"), "sessions"],
];
for (const [from] of parts) {
  if (!existsSync(from)) {
    console.error(`${from} is missing. tests/web/host-conformance/run-conformance.sh builds it.`);
    process.exit(1);
  }
}

const site = join(here, "build", "site");
rmSync(site, { recursive: true, force: true });
mkdirSync(site, { recursive: true });
for (const [from, to] of parts) {
  // The server compresses nothing, so the publish's compressed copies stay behind.
  cpSync(from, join(site, to), { recursive: true, filter: (path) => !/\.(br|gz)$/.test(path) });
}
console.log(`Assembled ${site}: ${readdirSync(site).join(", ")}`);

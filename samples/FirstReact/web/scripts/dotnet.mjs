// Publishes the .NET app, which also generates the models of src/generated, and copies what the page loads of it,
// the _framework folder, into public/, from where Vite serves it and copies it into the built site.
//
//   node scripts/dotnet.mjs [Debug|Release]
import { spawnSync } from "node:child_process";
import { cpSync, existsSync, mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const web = join(dirname(fileURLToPath(import.meta.url)), "..");
const configuration = process.argv[2] ?? "Release";
const publish = mkdtempSync(join(tmpdir(), "first-react-"));
try {
  const run = spawnSync("dotnet", ["publish", join(web, "..", "App"), "-c", configuration, "-o", publish], {
    stdio: "inherit",
  });
  if (run.status !== 0) process.exit(run.status ?? 1);
  const framework = join(publish, "wwwroot", "_framework");
  if (!existsSync(join(framework, "dotnet.js"))) {
    console.error(`The publish wrote no ${join(framework, "dotnet.js")}.`);
    process.exit(1);
  }
  const target = join(web, "public", "_framework");
  // A publish leaves nothing of an earlier one.
  rmSync(target, { recursive: true, force: true });
  // Vite's server and most static hosts compress as they serve, so the publish's compressed copies stay behind.
  cpSync(framework, target, { recursive: true, filter: (path) => !/\.(br|gz)$/.test(path) });
  console.log(`Copied _framework to ${target}`);
} finally {
  rmSync(publish, { recursive: true, force: true });
}

import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { OahuHostProvider } from "@oahu/react";
import { OahuWebHost, type OahuDotnetRuntime } from "@oahu/runtime";
import { App } from "./App.js";
import { screens } from "./generated/oahu/screens.js";
import "./style.css";

// The .NET runtime, as the app's publish wrote it. Vite serves it from public/_framework and does not bundle it.
interface Dotnet {
  readonly dotnet: { create(): Promise<OahuDotnetRuntime & { runMain(): Promise<number> }> };
}
const { dotnet } = (await import(/* @vite-ignore */ new URL("_framework/dotnet.js", document.baseURI).href)) as Dotnet;

const runtime = await dotnet.create();
// The host joins .NET to the generated models. It starts before Main, which mounts the first screen.
const host = await OahuWebHost.start(runtime, screens);
await runtime.runMain();

const root = document.getElementById("root");
if (root === null) throw new Error("The page has no element with the id root.");
root.textContent = "";
createRoot(root).render(
  <StrictMode>
    <OahuHostProvider host={host}>
      <App />
    </OahuHostProvider>
  </StrictMode>,
);

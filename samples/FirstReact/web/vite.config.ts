import react from "@vitejs/plugin-react";
import { defineConfig } from "vite";

export default defineConfig({
  plugins: [react()],
  // The built page finds _framework beside it, wherever it is served from.
  base: "./",
  // Needed only while the Oahu packages are linked from a checkout, where @oahu/react has the React of its own tests:
  // the page and the hooks must use one React.
  resolve: { dedupe: ["react", "react-dom"] },
  // The page awaits the .NET runtime at the top of its module.
  build: { target: "es2022" },
});

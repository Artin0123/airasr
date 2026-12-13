import { existsSync, mkdirSync } from "node:fs";
import { dirname, resolve } from "node:path";
import * as esbuild from "esbuild";

const root = process.cwd();
const workerEntry = resolve(root, "src/index.ts");
const workerOut = resolve(root, "public/_worker.js");
const frontendEntry = resolve(root, "frontend/main.tsx");
const frontendOut = resolve(root, "public/dist/bundle.js");
const loginEntry = resolve(root, "frontend/login.ts");
const loginOut = resolve(root, "public/dist/login.js");

const builds = [];

if (existsSync(workerEntry)) {
  mkdirSync(dirname(workerOut), { recursive: true });
  builds.push(
    esbuild.build({
      entryPoints: [workerEntry],
      outfile: workerOut,
      bundle: true,
      format: "esm",
      platform: "neutral",
      target: "es2022",
      mainFields: ["module", "main"],
      conditions: ["workerd", "worker", "browser"],
      minify: false,
      sourcemap: false,
    }),
  );
}

if (existsSync(frontendEntry)) {
  mkdirSync(dirname(frontendOut), { recursive: true });
  builds.push(
    esbuild.build({
      entryPoints: [frontendEntry],
      outfile: frontendOut,
      bundle: true,
      format: "esm",
      platform: "browser",
      target: "es2022",
      jsx: "automatic",
      jsxImportSource: "preact",
      minify: false,
      sourcemap: false,
    }),
  );
}

if (existsSync(loginEntry)) {
  mkdirSync(dirname(loginOut), { recursive: true });
  builds.push(
    esbuild.build({
      entryPoints: [loginEntry],
      outfile: loginOut,
      bundle: true,
      format: "esm",
      platform: "browser",
      target: "es2022",
      minify: false,
      sourcemap: false,
    }),
  );
}

await Promise.all(builds);
console.log("Build completed.");

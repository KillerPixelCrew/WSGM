// Checks that WSGM keeps finding its bindings when Steam's UI bundle changes under it.
//
//   node --test eng/steam-esm-bindings.test.mjs
//
// It takes the installed client, or the newest snapshot under artifacts/, and changes a copy in memory
// the way an update does. Without any client there is nothing to change, and the test is skipped.
import assert from "node:assert/strict";
import { existsSync, readFileSync, readdirSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";
import { derivePlan } from "./build-steam-esm-bindings.mjs";
import { readClient, resolveClientRoot } from "./steam-clients.mjs";

const root = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const artifacts = join(root, "artifacts");
const candidates = [
  "C:/Program Files (x86)/Steam",
  ...(existsSync(artifacts) ? readdirSync(artifacts) : [])
    .filter((name) => /^steam-channel-\d{8}$/u.test(name))
    .sort()
    .reverse()
    .flatMap((name) => ["stable", "beta"].map((channel) => join(artifacts, name, channel))),
];
const client = candidates
  .map((path) => existsSync(path) && resolveClientRoot(path))
  .filter(Boolean)
  .map(readClient)
  .find(({ format }) => format === "esm");
const options = client ? {} : { skip: "no Steam client with an ES module bundle" };

/** The client with every chunk renamed and re-hashed, and `change` applied to every source. */
const updated = (change = (source) => source) => {
  const names = new Map(
    [...client.chunks.keys()].map((name, index) => [name, `part-${index.toString(36)}.js`]),
  );
  const chunks = new Map();
  const urls = new Map();
  for (const [name, source] of client.chunks) {
    const renamed = source.replace(/\.\/([\w~.-]+\.js)\?contenthash=[\w-]+/gu, (whole, file) =>
      names.has(file) ? `./${names.get(file)}?contenthash=next` : whole,
    );
    chunks.set(names.get(name), change(renamed));
    urls.set(names.get(name), `/${names.get(name)}?contenthash=next`);
  }
  return { format: "esm", chunks, urls, entries: [[names.get(client.entries[0][0]), "next"]] };
};
const shape = (plan) => plan.groups.map(({ tokens, keys }) => ({ tokens, keys }));

test("an update that renames and re-hashes every chunk costs nothing", options, () => {
  const before = derivePlan(client);
  const after = derivePlan(updated());
  assert.deepEqual(before.missing, []);
  assert.deepEqual(after.missing, []);
  assert.deepEqual(shape(after), shape(before));
  assert.ok(after.chunks.every(({ url }) => url.startsWith("/part-")));
});

test("a changed feature costs only its own bindings", options, () => {
  const before = derivePlan(client);
  // Each of these is a name one section looks for. Losing it must not reach another section.
  for (const [token, lost] of [
    ["is_display_brightness_available", []],
    ["m_flDisplayBrightness", ["brightness"]],
    ["BluetoothManager.GetState#1", ["bluetoothService"]],
    ["QuickAccessMenuBrowserView", ["quickAccess"]],
    ["#QuickAccess_Tab_Perf_RefreshRate", ["performanceRows"]],
  ]) {
    const after = derivePlan(updated((source) => source.replaceAll(token, "renamedByValve")));
    assert.deepEqual(
      after.missing.map(({ section }) => section),
      lost,
      token,
    );
    assert.ok(after.groups.length >= before.groups.length - 1, token);
    // React and its JSX runtime are found through Quick Access, or without it by how they are used.
    const names = (plan, source) =>
      plan.chunks
        .flatMap(({ url, bindings }) => bindings.map((binding) => ({ url, ...binding })))
        .filter(({ key }) => key === "react" || key === "jsx")
        .map(({ url, key, range }) => [
          key,
          source(url.slice(1).split("?")[0]).slice(range[0], range[0] + range[1]),
        ]);
    const changed = updated((source) => source.replaceAll(token, "renamedByValve"));
    assert.deepEqual(
      names(after, (file) => changed.chunks.get(file)),
      names(before, (file) => client.chunks.get(file)),
      token,
    );
  }
});

test("the worker script the page runs finds the same plan", options, () => {
  const script = readFileSync(join(root, "src/WSGM/Core/SteamUiAssets/SteamEsmDeriver.js"), "utf8");
  const self = {};
  // The published parser is a UMD script: without a module system it registers on its global.
  new Function("self", "globalThis", "module", "exports", "define", script)(self, self);
  const plan = self.deriveSteamEsmPlan({
    entry: client.entries[0][0],
    chunks: client.chunks,
    urls: client.urls,
  });
  const expected = derivePlan(client);
  for (const chunk of expected.chunks) delete chunk.sha256;
  assert.deepEqual(plan, expected);
});

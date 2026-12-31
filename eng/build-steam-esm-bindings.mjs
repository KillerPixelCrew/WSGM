// Derives a binding plan from the files of one installed Steam ESM client and prints it, for
// inspecting what WSGM finds in a client. WSGM derives the same plan itself, on the user's device.
//
//   node eng/build-steam-esm-bindings.mjs <client>
import { createHash } from "node:crypto";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import * as meriyah from "prettier/plugins/meriyah";
import { deriveSteamEsmBindings } from "../src/WSGM/Core/SteamUiAssets/Esm/derive-bindings.mjs";
import { readClient } from "./steam-clients.mjs";

const parser = (meriyah.parsers ?? meriyah.default.parsers).meriyah;

/** The plan SteamUiToolkit's worker produces for a client that `readClient` read. */
export const derivePlan = (client) => {
  if (client.format !== "esm" || client.entries.length !== 1) {
    throw new Error("Expected a Steam client with one ESM entry.");
  }
  const plan = deriveSteamEsmBindings(
    { entry: client.entries[0][0], chunks: client.chunks, urls: client.urls },
    parser,
  );
  for (const chunk of plan.chunks) {
    const file = chunk.url.slice(1).split("?")[0];
    chunk.sha256 = createHash("sha256").update(client.chunks.get(file)).digest("hex");
  }
  return plan;
};

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const plan = derivePlan(readClient(resolve(process.argv[2])));
  process.stdout.write(JSON.stringify(plan, null, 2) + "\n");
}

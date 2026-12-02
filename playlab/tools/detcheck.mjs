// SPDX-License-Identifier: Apache-2.0
// Usage: node detcheck.mjs <playlab_detcheck.wasm> <detcheck-native.json>
// Calls the wasm32 `detcheck(seed)` export for every seed in the native file and compares.
import { readFile } from "node:fs/promises";

const [wasmPath, nativePath] = process.argv.slice(2);
if (!wasmPath || !nativePath) {
  console.error("usage: node detcheck.mjs <playlab_detcheck.wasm> <detcheck-native.json>");
  process.exit(2);
}

const { instance } = await WebAssembly.instantiate(await readFile(wasmPath), {});
const native = JSON.parse(await readFile(nativePath, "utf8"));
if (!Array.isArray(native) || native.length === 0) {
  console.error(`no native results in ${nativePath}`);
  process.exit(2);
}

let failures = 0;
for (const { seed, hash } of native) {
  // i64 in/out: BigInt, reinterpreted as u64.
  const wasm = BigInt.asUintN(64, instance.exports.detcheck(BigInt(seed)));
  const ok = wasm === BigInt(`0x${hash}`);
  if (!ok) failures++;
  console.log(`${ok ? "ok  " : "FAIL"} seed=${seed} native=${hash} wasm=${wasm.toString(16).padStart(16, "0")}`);
}
console.log(failures ? `detcheck FAILED: ${failures}/${native.length} mismatched` : `detcheck OK: ${native.length} seeds match`);
process.exit(failures ? 1 : 0);

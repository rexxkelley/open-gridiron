// SPDX-License-Identifier: Apache-2.0
// Usage: node detcheck.mjs <playlab_detcheck.wasm> <detcheck-native.json>
// For every seed in the native file, runs the wasm32 workload, copies its canonical bytes out of
// linear memory and compares them byte for byte with the native buffer (D-040). On a mismatch it
// reports the first differing offset and the operation that wrote it, using the native op table.
import { readFile } from "node:fs/promises";
import { dirname, join } from "node:path";

const [wasmPath, nativePath] = process.argv.slice(2);
if (!wasmPath || !nativePath) {
  console.error("usage: node detcheck.mjs <playlab_detcheck.wasm> <detcheck-native.json>");
  process.exit(2);
}

const { instance } = await WebAssembly.instantiate(await readFile(wasmPath), {});
const { detcheck, detcheck_bytes, detcheck_ptr, memory } = instance.exports;
const native = JSON.parse(await readFile(nativePath, "utf8"));
if (!Array.isArray(native.seeds) || native.seeds.length === 0 || !Array.isArray(native.ops)) {
  console.error(`no native results in ${nativePath}`);
  process.exit(2);
}

// ops[i] = [offset, row, label]; returns the index of the op containing `offset`.
function opAt(offset) {
  let lo = 0, hi = native.ops.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (native.ops[mid][0] <= offset) lo = mid + 1; else hi = mid;
  }
  return Math.max(lo - 1, 0);
}

const hex = (bytes) => Buffer.from(bytes).toString("hex");

let failures = 0;
for (const { seed, hash, bin } of native.seeds) {
  const expected = await readFile(join(dirname(nativePath), bin));
  // i64 in: BigInt. usize/pointer out: i32, reinterpreted as u32.
  const len = detcheck_bytes(BigInt(seed)) >>> 0;
  const ptr = detcheck_ptr() >>> 0;
  const actual = new Uint8Array(memory.buffer, ptr, len).slice();
  const wasmHash = BigInt.asUintN(64, detcheck(BigInt(seed))).toString(16).padStart(16, "0");

  let diff = -1;
  const n = Math.min(actual.length, expected.length);
  for (let i = 0; i < n; i++) {
    if (actual[i] !== expected[i]) { diff = i; break; }
  }
  if (diff < 0 && actual.length !== expected.length) diff = n;

  if (diff < 0) {
    console.log(`ok   seed=${seed} bytes=${len} native=${hash} wasm=${wasmHash}`);
    continue;
  }
  failures++;
  const op = opAt(diff);
  const [start, row, label] = native.ops[op];
  const end = op + 1 < native.ops.length ? native.ops[op + 1][0] : Math.max(expected.length, actual.length);
  console.log(
    `FAIL seed=${seed} first differing byte offset=${diff} op=${op} (row ${row}, ${label}) ` +
      `native=${hex(expected.subarray(start, end))} wasm=${hex(actual.subarray(start, end))} ` +
      `lengths native=${expected.length} wasm=${actual.length} digests native=${hash} wasm=${wasmHash}`,
  );
}
console.log(
  failures
    ? `detcheck FAILED: ${failures}/${native.seeds.length} seeds differ`
    : `detcheck OK: ${native.seeds.length} seeds byte-identical (${native.ops.length} ops each)`,
);
process.exit(failures ? 1 : 0);

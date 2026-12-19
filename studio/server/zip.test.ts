import assert from "node:assert/strict";
import { test } from "node:test";
import { crc32, inflateRawSync } from "node:zlib";
import { zip } from "./zip.js";

/** Reads a ZIP back from its central directory, the way unzip does. */
function unzip(buf: Buffer): Map<string, string> {
  const end = buf.lastIndexOf(Buffer.from([0x50, 0x4b, 0x05, 0x06]));
  const count = buf.readUInt16LE(end + 10);
  let p = buf.readUInt32LE(end + 16);
  const out = new Map<string, string>();
  for (let i = 0; i < count; i++) {
    assert.equal(buf.readUInt32LE(p), 0x02014b50);
    const size = buf.readUInt32LE(p + 20), nameLen = buf.readUInt16LE(p + 28), at = buf.readUInt32LE(p + 42), crc = buf.readUInt32LE(p + 16);
    const name = buf.subarray(p + 46, p + 46 + nameLen).toString("utf8");
    const localName = buf.readUInt16LE(at + 26), extra = buf.readUInt16LE(at + 28);
    const raw = inflateRawSync(buf.subarray(at + 30 + localName + extra, at + 30 + localName + extra + size));
    assert.equal(crc32(raw), crc);
    out.set(name, raw.toString("utf8"));
    p += 46 + nameLen;
  }
  return out;
}

test("a proof export zips and reads back exactly", () => {
  const files = [{ name: "records/PR-0001.json", content: '{"signed_text":"{\\"a\\":1}"}' }, { name: "README.txt", content: "Proof records for Démo ✓" }];
  const back = unzip(zip(files, new Date("2026-12-19T10:00:00Z")));
  assert.deepEqual([...back.entries()], files.map((f) => [f.name, f.content]));
});

test("file names can't climb out of the folder they're unpacked in", () => {
  assert.throws(() => zip([{ name: "../evil.txt", content: "x" }]));
  assert.throws(() => zip([{ name: "/etc/passwd", content: "x" }]));
});

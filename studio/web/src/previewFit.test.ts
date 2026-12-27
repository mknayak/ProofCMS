import assert from "node:assert/strict";
import { test } from "node:test";
import { autoDevice, fitPreview } from "./previewFit";

test("a laptop-sized page shrinks to the stage's width and fills its height", () => {
  const f = fitPreview(668, 700, "desktop");
  assert.equal(f.scale, 0.5);
  assert.equal(f.frameWidth, 320 * 2);
  assert.equal(f.height, 1340);
  assert.ok(f.frameHeight <= 700 - 28);
});

test("a phone-sized page is never drawn bigger than it is, and a short stage still gets a 900 pixel page", () => {
  const f = fitPreview(1000, 300, "mobile");
  assert.equal(f.scale, 1);
  assert.equal(f.frameWidth, 390);
  assert.equal(f.height, 900);
});

test("a stage that isn't measured yet, or is hidden, keeps a sane size", () => {
  assert.equal(fitPreview(0, 0, "desktop").scale, 0.5);
  assert.ok(fitPreview(10, 10, "mobile").frameWidth > 0);
});

test("a narrow stage shows a phone-sized page unless there's room to read a laptop-sized one", () => {
  assert.equal(autoDevice(370, 1400, 720), "mobile");
  assert.equal(autoDevice(700, 1400, 720), "desktop");
  assert.equal(autoDevice(0, 390, 720), "mobile");
  assert.equal(autoDevice(0, 1400, 720), "desktop");
});

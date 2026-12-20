import assert from "node:assert/strict";
import { test } from "node:test";
import { jobInstruction, ordered, tone, type HealthCheck } from "./health";

const c = (key: string, count: number): HealthCheck => ({ key, label: key, why: "", count, items: [] });

test("checks with work come first, biggest first", () => {
  assert.deepEqual(ordered([c("a", 0), c("b", 3), c("c", 9), c("d", 0)]).map((x) => x.key), ["c", "b", "a", "d"]);
  assert.equal(tone(c("a", 0)), "ok");
  assert.equal(tone(c("a", 2)), "warn");
});

test("a fix plans an AI Job with a plain instruction", () => {
  assert.match(jobInstruction("description"), /search description/);
  assert.match(jobInstruction("field:summary"), /the summary/);
});

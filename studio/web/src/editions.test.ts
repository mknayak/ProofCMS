import assert from "node:assert/strict";
import { test } from "node:test";
import { EDITIONS, editionOf, packageRows, switchLine } from "./editions";

test("a site is on Proof unless whoami says lite", () => {
  const sites = [{ site: "demo", edition: "lite" }, { site: "docs" }, { site: "old", edition: "proof" }];
  assert.equal(editionOf(sites, "demo"), "lite");
  assert.equal(editionOf(sites, "docs"), "proof");
  assert.equal(editionOf(sites, "missing"), "proof");
});

test("each edition is worded for the switch", () => {
  assert.match(EDITIONS.lite.lines.join(" "), /advice, scored 0 to 10/);
  assert.match(switchLine("lite"), /go live straight away/);
  assert.match(switchLine("proof"), /Approver role/);
});

test("installed packages come first with the built-in description, then the rest once", () => {
  const rows = packageRows({
    installed: [{ name: "blog", version: "1.0.0" }, { name: "starter", version: "1.1.0" }],
    builtIn: [{ name: "starter", version: "1.1.0", description: "Basics" }, { name: "blog", version: "1.0.0", description: "Posts" }, { name: "learning", version: "1.0.0", description: "Quizzes" }],
  });
  assert.deepEqual(rows.map((r) => [r.name, r.installed]), [["blog", true], ["starter", true], ["learning", false]]);
  assert.equal(rows[0].description, "Posts");
  assert.deepEqual(packageRows(null), []);
});

import assert from "node:assert/strict";
import { test } from "node:test";
import { selectSite } from "./siteSelection";

test("uses a saved site only when it is available to the signed-in user", () => {
  const sites = [{ site: "creekworm" }, { site: "other" }];
  assert.equal(selectSite(sites, "other"), "other");
  assert.equal(selectSite(sites, ""), "creekworm");
  assert.equal(selectSite(sites, "removed"), "creekworm");
  assert.equal(selectSite(sites, null), "creekworm");
});

test("does not select an unavailable site when there are no accessible sites", () => {
  assert.equal(selectSite([], "creekworm"), "");
});

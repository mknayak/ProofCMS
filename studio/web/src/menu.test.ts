import assert from "node:assert/strict";
import { test } from "node:test";
import { areaForPath, menuItems, workCount } from "./menu";

test("everyone gets Home, Pages and Shared content; Reviews and Admin follow roles", () => {
  const author = menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0 }).map((m) => m.area);
  assert.deepEqual(author, ["home", "pages", "shared"]);
  const admin = menuItems({ canApprove: true, isSiteAdmin: true, mine: 0, queue: 0 }).map((m) => m.area);
  assert.deepEqual(admin, ["home", "pages", "shared", "reviews", "admin"]);
});

test("counts show only when something waits", () => {
  const items = menuItems({ canApprove: true, isSiteAdmin: false, mine: 3, queue: 0 });
  assert.equal(items.find((m) => m.area === "home")?.count, 3);
  assert.equal(items.find((m) => m.area === "reviews")?.count, undefined);
});

test("work count adds the My work groups", () => {
  assert.equal(workCount(null), 0);
  assert.equal(workCount({ drafts: [1, 2], rejected: [1], pending: undefined }), 3);
});

test("the menu follows an opened item into its tree", () => {
  assert.equal(areaForPath("pages", "/data/footer"), "shared");
  assert.equal(areaForPath("shared", "/web/blog/a"), "pages");
  assert.equal(areaForPath("pages", "/web/blog/a"), "pages");
  assert.equal(areaForPath("home", "/data/footer"), "home");
});

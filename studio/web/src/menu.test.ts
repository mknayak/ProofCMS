import assert from "node:assert/strict";
import { test } from "node:test";
import { areaForPath, defaultDevice, defaultTab, firstName, homeFor, importsFor, isAuditorOnly, menuItems, readsProof, workCount, workspaceTabs } from "./menu";

test("everyone gets Home, Pages and Shared content; Reviews and Admin follow roles", () => {
  const author = menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0 }).map((m) => m.area);
  assert.deepEqual(author, ["home", "pages", "shared", "media", "forms"]);
  const admin = menuItems({ canApprove: true, isSiteAdmin: true, mine: 0, queue: 0 }).map((m) => m.area);
  assert.deepEqual(admin, ["home", "pages", "shared", "media", "forms", "reviews", "trust", "audit", "admin"]);
});

test("Proof shows for those who may read records, and an Auditor sees only that", () => {
  const author = menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0, canReadProof: true }).map((m) => m.area);
  assert.deepEqual(author, ["home", "pages", "shared", "media", "forms", "proof"]);
  assert.deepEqual(menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0, auditorOnly: true }).map((m) => m.area), ["proof", "trust", "audit"]);
  assert.ok(isAuditorOnly(["auditor"]));
  assert.ok(!isAuditorOnly(["auditor", "author"]));
  assert.ok(readsProof(["approver"]));
  assert.ok(!readsProof(["developer"]));
});

test("Lite hides Trust, and Reviews until something from before a switch waits", () => {
  const lite = menuItems({ canApprove: true, isSiteAdmin: true, mine: 0, queue: 0, lite: true, canReadProof: true }).map((m) => m.area);
  assert.deepEqual(lite, ["home", "pages", "shared", "media", "forms", "proof", "audit", "admin"]);
  const waiting = menuItems({ canApprove: true, isSiteAdmin: true, mine: 0, queue: 2, lite: true }).map((m) => m.area);
  assert.ok(waiting.includes("reviews"));
  assert.ok(!waiting.includes("trust"));
});

test("Content health and AI Jobs show for people who write or approve", () => {
  assert.deepEqual(menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0, jobs: true }).map((m) => m.area), ["home", "pages", "shared", "media", "forms", "health", "jobs"]);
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

test("a page opens on itself, with Fields, Changes, History and Checks beside it", () => {
  assert.equal(defaultTab("page"), "preview");
  assert.deepEqual(workspaceTabs("page", true).main, ["preview", "edit", "changes", "history", "checks", "proof"]);
  assert.deepEqual(workspaceTabs("page", true).more, ["submit", "review", "brief", "blocks", "json"]);
  assert.deepEqual(workspaceTabs("page", true, true).main, ["preview", "edit", "write", "changes", "history", "checks", "proof"]);
});

test("shared content opens on its fields, and Submit shows only when it can be submitted", () => {
  assert.equal(defaultTab("content"), "edit");
  const t = workspaceTabs("content", false);
  assert.ok(!t.main.includes("preview"));
  assert.ok(!t.more.includes("submit"));
  assert.ok(t.more.includes("preview"));
});

test("each role lands on its own Home", () => {
  assert.equal(homeFor(["author"]), "author");
  assert.equal(homeFor(["approver"]), "approver");
  assert.equal(homeFor(["author", "approver"]), "author");
  assert.equal(homeFor(["admin", "author", "approver"]), "admin");
  assert.equal(homeFor(["auditor"]), "none");
});

test("the greeting uses the first name", () => {
  assert.equal(firstName("Manas Kumar Nayak", "m@x.com"), "Manas");
  assert.equal(firstName("", "dana@audit.example"), "dana");
  assert.equal(firstName(null, null), "there");
});

test("CoPilot shows only when the AI is ready, right after Home", () => {
  const on = menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0, copilot: true }).map((m) => m.area);
  assert.deepEqual(on.slice(0, 2), ["home", "copilot"]);
  assert.ok(!menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0 }).some((m) => m.area === "copilot"));
  assert.ok(!menuItems({ canApprove: false, isSiteAdmin: false, mine: 0, queue: 0, copilot: true, auditorOnly: true }).some((m) => m.area === "copilot"));
});

test("a phone opens the preview on the mobile page", () => {
  assert.equal(defaultDevice(390), "mobile");
  assert.equal(defaultDevice(719), "mobile");
  assert.equal(defaultDevice(720), "desktop");
  assert.equal(defaultDevice(1440), "desktop");
});

test("Import shows for Developers who can also write drafts, before Audit log and Admin", () => {
  assert.ok(importsFor(["developer", "author"]));
  assert.ok(!importsFor(["developer"]));
  assert.ok(!importsFor(["author", "admin"]));
  const areas = menuItems({ canApprove: true, isSiteAdmin: true, mine: 0, queue: 0, imports: true }).map((m) => m.area);
  assert.deepEqual(areas.slice(-3), ["import", "audit", "admin"]);
});

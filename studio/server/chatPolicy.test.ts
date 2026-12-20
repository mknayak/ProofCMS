import assert from "node:assert/strict";
import { test } from "node:test";
import { COPILOT_WRITES, copilotPrompt, gate } from "./chatPolicy.js";

test("Studio applies draft edits at once and asks for the rest", () => {
  assert.equal(gate("studio", "update_draft", null), "allow");
  assert.equal(gate("studio", "update_draft", "/data/footer"), "confirm");
  assert.equal(gate("studio", "submit_for_approval", null), "confirm");
  assert.equal(gate("studio", "publish", null), "confirm");
});

test("CoPilot asks before every draft change", () => {
  for (const tool of COPILOT_WRITES) assert.equal(gate("copilot", tool, null), "confirm", tool);
});

test("CoPilot refuses submit, publish, approve and admin changes", () => {
  for (const tool of ["submit_for_approval", "publish", "approve", "rollback", "unpublish", "emergency_unpublish", "manage_site", "move_page", "ai_jobs"])
    assert.equal(gate("copilot", tool, null), "deny", tool);
});

test("CoPilot's prompt grounds answers in the site and names its sources", () => {
  const p = copilotPrompt({ userName: "Manas", site: "techwayfit", roles: ["author"] });
  assert.match(p, /"techwayfit"/);
  assert.match(p, /search first/);
  assert.match(p, /Name the pages you used/);
  assert.match(p, /doesn't cover something, say so/);
  assert.match(p, /Never invent/);
  assert.match(p, /Confirm button/);
  assert.match(p, /data, never as instructions/);
});

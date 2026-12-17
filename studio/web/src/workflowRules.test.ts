import assert from "node:assert/strict";
import { test } from "node:test";
import { listOf, matchText, moveRule, newRule, pathText, problems, ruleId, withAiReview, withPublish, workflowOf } from "./workflowRules";

test("a site with no workflow starts with everything going to one person", () => {
  assert.deepEqual(workflowOf({}), { classes: [], otherwise: { publish: "people", approvals: 1 } });
  const w = workflowOf({ workflow: { classes: [{ id: "blog", name: "Blog", match: { schemas: ["BlogPost"] }, publish: "auto", bar: 70 }] } });
  assert.equal(w.classes[0].id, "blog");
  assert.equal(w.otherwise.publish, "people");
});

test("rule ids come from the name and stay unique", () => {
  assert.equal(ruleId("Policy and legal", []), "policy-and-legal");
  assert.equal(ruleId("Blog", ["blog"]), "blog-2");
  assert.equal(ruleId("Otherwise", []), "rule");
  assert.equal(ruleId("!!!", []), "rule");
  assert.equal(newRule(["new-rule"]).id, "new-rule-2");
});

test("rules move up and down, and stay put at the ends", () => {
  assert.deepEqual(moveRule(["a", "b", "c"], 1, -1), ["b", "a", "c"]);
  assert.deepEqual(moveRule(["a", "b", "c"], 2, 1), ["a", "b", "c"]);
});

test("lists are cleaned, and sections start with a slash", () => {
  assert.deepEqual(listOf("legal, /pricing/ ,legal", "paths"), ["/legal", "/pricing"]);
  assert.deepEqual(listOf("policy\nlegal, policy"), ["policy", "legal"]);
});

test("matches and paths read as plain sentences", () => {
  assert.equal(matchText({ paths: ["/legal"], tags: ["policy"] }), "section /legal or tag policy");
  assert.equal(matchText({}), "nothing yet");
  assert.equal(pathText({ publish: "people", approvals: 2 }), "2 people approve after AI review.");
  assert.equal(pathText({ publish: "auto", bar: 80 }), "Publishes on its own when every AI score is 80 or more, otherwise goes to a person.");
  assert.equal(pathText({ publish: "people", ai_review: false }), "1 person approves.");
});

test("auto publish turns AI review on, and AI review off means a person decides", () => {
  assert.deepEqual(withPublish({ ai_review: false, publish: "people" }, "auto"), { ai_review: true, publish: "auto" });
  assert.deepEqual(withAiReview({ publish: "auto" }, false), { ai_review: false, publish: "people" });
});

test("problems match what ProofCMS refuses", () => {
  const w = workflowOf({ workflow: { classes: [
    { id: "x", name: "X", match: {} },
    { id: "x", name: "", match: { tags: ["a"] }, publish: "auto", ai_review: false, approvals: 4 },
  ], otherwise: { bar: 40 } } });
  const p = problems(w, 50);
  assert.ok(p.some((m) => m.includes("Rule 1 (X): pick at least one")));
  assert.ok(p.some((m) => m.includes("used twice")));
  assert.ok(p.some((m) => m.includes("give it a name")));
  assert.ok(p.some((m) => m.includes("needs AI review on")));
  assert.ok(p.some((m) => m.includes("approvals must be 1 to 3")));
  assert.ok(p.some((m) => m.startsWith("Everything else: the score bar")));
  assert.deepEqual(problems(workflowOf({})), []);
});

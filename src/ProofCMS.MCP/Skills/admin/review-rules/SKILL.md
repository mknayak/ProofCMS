---
name: review-rules
description: Tune AI review - policy, rules, brand and policy standards - through draft, dry run and a second Admin's approval, and watch review health.
---
# Review rules and standards

## See what applies
- `get_review_policy` (site): on/off, thresholds, manual-approval list, spot-check rate, brand guide, policy sources.
- `review_config` with `action=list` (site, kind?) shows every version; `action=export` gives the active set as one JSON document.

## Change them
1. Simple settings: `set_review_policy` with a merge patch (enabled, thresholds, manual_approval, spot_check_rate...).
2. Rules and standards are versioned: `review_config` with `action=propose` (site, kind = rules|brand|policy, body or patch, note).
   For brand/policy, give `sources` and let code prepare rules, terms and key facts; show the person the result.
3. `review_config` with `action=dry_run` (config_id) runs the draft beside the active version on recent pages with recorded
   scores and code checks (no AI tokens). Summarise which results would change and the prompt size.
4. A different Admin approves: `review_config` with `action=approve` (config_id, needs step-up). Or `action=reject` with a reason.
5. If results get worse, `review_config` with `action=rollback` (site, kind) restores the previous version.

## Review paths per class of content (workflow)
Rules can hold a `workflow`: classes checked in order, the first match wins, and a path for everything else.
- A class matches on `schemas` (page types), `paths` (sections such as `/legal`) or the page's `tags`, never on an AI judgement.
- `publish: "people"` waits for `approvals` (1-3) different people. `publish: "auto"` lets the AI Agent publish when every
  AI score meets the class's `bar`; a failed check or a low score goes to a person (`on_fail: "return"` sends it back to the author).
- AI can only add review: auto publish needs `ai_review` on, the manual-approval list still applies, a page whose live version is in a
  stricter class keeps that class, and with no AI model connected every page that would publish on its own goes to a person.
- Propose it like any rules change (`review_config` `action=propose`, kind rules, patch `{ "workflow": { ... } }`), then dry run and
  a second Admin's approval. `review_record` shows which class decided each review.

## Watch health
- `review_insights` (last N days): outcomes, AI-free share, tokens, return rates, spot-check disagreement, open alerts.
- `review_list` filters reviews by outcome, change class, failed dimension, author and date; `review_record` shows one in full.
- `dismiss_review_alert` once an alert has been looked at.

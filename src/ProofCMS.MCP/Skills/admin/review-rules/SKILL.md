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

## Watch health
- `review_insights` (last N days): outcomes, AI-free share, tokens, return rates, spot-check disagreement, open alerts.
- `review_list` filters reviews by outcome, change class, failed dimension, author and date; `review_record` shows one in full.
- `dismiss_review_alert` once an alert has been looked at.

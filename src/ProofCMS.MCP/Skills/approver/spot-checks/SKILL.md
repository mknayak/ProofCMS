---
name: spot-checks
description: Confirm random auto-approvals, and take down or roll back live content that should not be live.
---
# Spot checks and fixing live content

## Spot checks
1. `spot_checks` (site): auto-approvals picked at random, recent auto-approvals, and the disagreement rate.
2. For each, show the change (`review_record` with its run id, `get_preview`) and ask the person whether the agents were right.
3. `spot_check` with `verdict: agree|disagree`. A disagreement needs a `note` saying what the agents missed.
   This only records the verdict; it does not change what is live.

## Fix live content
- `rollback` makes an earlier published version live again (default: the previous one).
- `unpublish` takes an item down; it is refused while live pages still use it (check `where_used`).
- Confirm with the person before either. For incidents that can't wait, an Admin has emergency tools.
- `publish_status` shows recent publish jobs.

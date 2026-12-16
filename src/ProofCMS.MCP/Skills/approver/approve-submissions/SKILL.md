---
name: approve-submissions
description: Work through the approval queue - summarise each submission, comment, approve or reject only on the approver's word, and publish.
---
# Approve submissions

With AI review on, the queue holds only what the agents could not auto-approve. Nobody approves their own change.

1. `approval_queue` (optionally for one site). Present it highest risk first, with `why_here` for each.
2. For the one the person picks, `review_submission`: what changed against live, strict check results, live pages
   affected, comments and a preview link. Summarise it in a few lines: the change, the risks, failing checks, affected pages.
   For agent findings, `review_record` (run_id from the queue) gives each dimension's score and evidence;
   `explain_review_check` gets the full reasoning for one model-scored check.
3. Wait for the person's decision. Never approve, reject or publish on your own judgement.
   - Questions or small fixes: `comment` (on a JSON field path or the whole version).
   - Approve: `approve` with `version_id`; `publish_now: true` or `publish_at` (ISO 8601) if they say so.
     If the page's class needs more than one approval, tell them where it stands (`approvals` of `required_approvals`):
     their approval counts, but the page waits for another Approver and only the last approval publishes.
   - Reject: `reject` with a clear `reason` and optional `field_comments` such as `{ "$.zones.main[0].inline.body": "too long" }`.
4. Approved but not yet live: `publish` with the targets (batch within one site). `publish_status` shows the job.

Use `diff_versions` to compare two versions and `get_preview` for a fresh preview link.

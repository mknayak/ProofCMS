---
name: submit-for-review
description: Submit a draft for AI review and approval, follow its result, and fix drafts that come back Returned (by AI Agent) or rejected.
---
# Submit for review

## Submit
1. `check_draft` and fix every finding you can. Schema and SEO errors block submission.
2. Make sure the draft has a brief: `set_brief` with at least `purpose` and `key_points` (merge patch).
   AI review scores intent against it.
3. `submit_for_approval` with a short `note` describing the change, and `publish_at` / `unpublish_at` (ISO 8601) if the person wants a schedule.
4. Wait a few seconds, then `get_review`. Possible states:
   - `published` / `approved`: the agents auto-approved it. Tell the person.
   - `pending_approval`: it went to an Approver; `get_review` says why (e.g. new URL, legal content).
   - `returned`: Returned (by AI Agent). Go to "Fix a return".
   - `in_review`: still running; check again shortly.

## On a Lite site
`list_sites` shows each site's `edition`. On `lite` there is no approval step: `submit_for_approval` publishes the change at once
(or at `publish_at`), so treat it as publishing and confirm with the person first. When AI review is on, a model is connected and
the brief has a purpose and key points, the AI Agent scores the draft first as advice (a score out of 10, with suggestions as
comments) and then publishes it whatever the score. Without a brief it publishes with no advice. An embargo or expiry in the
brief still stops an early publish. `get_review` shows the advice afterwards; act on it in a new draft if the person wants.

## Fix a return or rejection
1. `get_review` lists every failed sub-check per dimension (intent, brand, policy, UI) with evidence and source.
   For an Approver's rejection, `my_work` shows the reason and field comments.
2. Fix each failed check in the draft (see the page-authoring skill). Explain any you can't fix and ask the person.
3. Submit again.

## Other
- `withdraw_submission` pulls a pending submission back to Draft so it can be edited.
- `rerun_review` re-runs AI review when it went to an Approver only because scoring was unavailable.
- `my_work` lists drafts, items in review, returns, rejections and pending submissions: use it to resume work.
- Never approve or publish: that is the Approver's job, on their own endpoint.

---
name: incident-response
description: Take content down or roll it back fast during an incident, find out what happened in the audit log, and read or erase form submissions.
---
# Incident response

1. Find what is live and where: `search_content`, `get_item`, `where_used`.
2. Act, with the person's explicit go-ahead and a reason:
   - `emergency_unpublish` takes content down even if live pages use it (force).
   - `emergency_rollback` rolls a page back.
   Both are always flagged in the audit log.
3. Investigate: `audit_log` by site, user email, item or agent.
4. Afterwards, tell the person what to follow up: fix the content as a normal draft, tighten review rules
   (review-rules skill), or deactivate a compromised account (`manage_users`).

## Form submissions
- `list_form_submissions` reads what visitors sent through published forms (each read is audited).
- `delete_form_submissions` erases them for good, only when the person explicitly asks (e.g. a data erasure request).

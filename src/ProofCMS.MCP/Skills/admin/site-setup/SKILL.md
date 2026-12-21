---
name: site-setup
description: Create or configure a site, its sections, people, groups, API keys, prompt templates and webhooks.
---
# Site setup

1. Site: `manage_site` with `action=create` adds /web, /data and default Authors, Approvers, Developers and Admins groups,
   puts you in Authors, Developers and Admins, and installs the starter package (LandingPage and its components), so the
   home page can be made straight away. `packages: []` creates a bare site. Approvers starts empty: add someone before publishing.
   `action=update` merges `settings` such as `{ layout: { nav, footer }, theme: { accent }, policy: { banned_terms } }`.
   Redirects for old addresses (a site you're moving from, a retired section) go in `settings.redirects`:
   `{ "/old-post": "/blog/new-post", "/tools/planner": { "to": "https://planner.example.com", "status": 302 } }`.
   Status is 301 unless you say otherwise; `{ "/old-post": null }` removes one; loops and duplicates are refused.
   A live page at the same address is shown instead of the redirect. A published site gets the list at once.
   Moving a page on the authoring endpoint adds its own 301s, so list only addresses that were never pages here.
   Edition: a site is on `proof` (workflow rules, approvals, AI review that can hold a change) unless it says `lite`
   (changes publish when they're submitted; AI review is advice scored 0 to 10). Create with `edition: "lite"`, or switch with
   `action=edition` and `edition`. Switching changes no content, history or proof record; anything already waiting for an
   Approver keeps waiting. On Lite the Approvers group can stay empty.
2. Sections: `create_section` (e.g. parent /web, slug products) for top-level areas authors publish under.
3. People: `manage_users` with `action=invite` (email, name) sends an enrolment link; `deactivate`, `reactivate`,
   `reset_2fa` (with a reason). Writes need a recent passkey or authenticator check (step-up).
4. Groups and roles: `manage_groups` with `action=list`, `create` (site, name, roles) or `update` (add/remove members by email, roles).
   Roles: author, approver, developer, admin, visitor. Nobody should approve their own work, so keep at least one approver who isn't an author.
5. Service keys (CI, Worker, delivery): `manage_api_keys` with `action=issue` (one site, ≤ 90 days, no publishing). Tokens are shown once.
   People sign in with OAuth, never keys.
6. Prompt templates: `manage_prompt_templates` with `action=upsert` (key, title, body with {placeholders}, roles, starter). They appear
   to people as MCP prompts. `action=usage` shows counts.
7. Webhooks: `manage_webhooks` (create, update, rotate_secret, deliveries, test, redeliver). HTTPS only; payloads are signed;
   the secret is shown once.

Confirm each write with the person; most of these affect other people.

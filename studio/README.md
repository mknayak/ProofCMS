# ProofCMS Studio

A thin, chat-first web app for **authors and approvers** who won't set up an MCP client. Studio is itself an MCP client of `ProofCMS.MCP`, so it uses the same tools, permissions and audit as Claude Code or VS Code. Next to the chat, the canvas's **Edit** tab is a form-based editor generated from each component's schema.

```
Browser ──SSE/JSON──► Studio server (Node) ──Claude Agent SDK──► Claude (the application's Anthropic key)
                           │                       │
                           │                       └─ MCP (only mcp__proofcms__*) ─┐
                           └─ direct MCP calls (task list, previews, diffs, checks) ─► ProofCMS.MCP
```

## Run it

```bash
cd studio
cp .env.example .env        # set STUDIO_SECRET to a long random string
npm install
npm run dev                 # server on :5090, web app on http://localhost:5173
# production: npm run build && npm start   (serves the web app from :5090)
```

ProofCMS.MCP must be running (default `http://localhost:5080/mcp`).

1. **Sign in with ProofCMS**: Studio sends you to the ProofCMS sign-in page (passkey, SSO, or email code + authenticator) and back. With `npm run dev`, set `STUDIO_PUBLIC_URL=http://localhost:5173` in `.env` so the sign-in returns to the Vite app.
2. **Optional: add the application's Anthropic key**: a global Admin sets it in Settings → AI key and allowances (or set `STUDIO_ANTHROPIC_API_KEY`). Everyone's chats run on it, each person within a monthly token allowance (1M by default). Without a key Studio still works: there's no chat pane or Ask AI button, and editing, submitting, approving and publishing all work directly.
3. Authors land on **My work** (only pages that need something from you: sent back, your drafts and edits, waiting for approval) and **All content** (every page). Open a page to work on it; **‹ All pages** goes back. With a key, **Chat with AI** opens the chat, where you can pick a **starter** or type a request.

Studio remembers the selected site when it remains accessible; otherwise it selects the first available site. If no sites are available, ask an administrator for access.

## My work and All content

Both read ProofCMS directly, with no model. **My work** comes from `my_work`. **All content** comes from `list_content` through `GET /api/content` (`q`, `schema`, `status`, `edited_by`, `section`, `sort`, `skip`, `take`): one row per page with its title, address, page type, where it stands (Live, Live with edits, Draft not live, Awaiting approval, Changes requested), who last edited it and when. Search, filters, sorting and paging run in ProofCMS, 50 rows at a time, so the list stays quick on large sites. **By section** groups the rows under each top-level folder of `/web`.

Optional: `GET /api/screenshot` (full-page PNG of a preview link) needs `npx playwright install chromium`.

## The left menu

Every part of Studio is one click away in the menu on the left, in four groups: **Work** (Home, Reviews), **Content** (Pages, Shared content, Media, Forms), **Quality** (Content health, AI Jobs, Proof, Audit log) and **Site setup** (Content types, Import, Admin). The ☰ button folds it to a rail of icons on a computer (names show as tooltips, and Studio remembers the choice), leaving the room to the page; on the Edit tab the page preview takes 60% of the canvas and the form 40%; on a phone (under 720px wide) it opens the menu as a drawer, the workspace switches between **List**, **Chat** and **View** from a bar at the bottom, and an opened page fills the screen with a back button. Between 720 and 980px the menu is a row across the top:

| Menu | What's there |
|---|---|
| **Home** | Different for each role, as in the prototype. Authors: "What do you need to get done" (asks the AI, or searches pages with no AI key), Browse the content tree and New page, then My work and All content as below, with what AI agents published on their own since your last visit (from the proof records). Approvers who don't write: the changes waiting on their decision and a spot check. Admins: the site's week in four numbers (waiting for a person, went live on their own, sent back, spot checks where people disagreed), each opening where it comes from, above My work and All content. The menu count is how many of your pages need something from you |
| **Pages** | The workspace on the page tree (`/web`): navigator, chat and canvas. **+ Page** and **+ Folder** at the top of the list start a page or folder at the top level; **+** on a page or folder row starts one under it (`create_page`, `create_section`) |
| **Shared content** | The same workspace on shared content (`/data`) that many pages reuse. **+ Item** picks a content type, names the item and fills its fields, then makes a draft (`create_item`) |
| **Reviews** | Approvers and Admins: the approval queue, with how many are waiting |
| **Admin** | Site Admins: **Workflow rules** (with what is always on for every change), **AI agents**, **Users and roles**, **Review model**, then AI review history, standards and insights |
| **Proof** | Authors, Approvers, Admins and Auditors: the signed proof record of every version that went live, with filters, Verify signature, Verify every record, **Export JSON** (the exact signed text, with what's needed to check it offline), **Print** (a print view with the record number and fingerprint on every page, to save as PDF) and **Download a month as a ZIP** (`export_proofs`, packed by Studio's server; every export is in the audit log). Admins can tick **Ids in place of names** for an export that leaves the company. Approvers can spot-check a page the AI published on its own from its record. **Trust** is a tab at the top for Approvers on Proof and Auditors. An Auditor sees only this and Audit log, read-only, with the date their access ends |
| **Media** | Everyone who writes: every image and file (`media_library`) with a thumbnail (its public URL, or a short-lived signed link to the uploaded original), where it's used on live pages, and whether its alt text is written. **Upload**, at the top, sends a file with its alt text (`upload_media`); it's a draft until approved. An opened image shows the picture and **Replace file** (`upload_media` with `item`); its address, width and height come from the file, so the form shows them read-only |
| **Forms** | Everyone who writes sees every form (shared Form items and Form blocks on pages) and whether it's live (`forms_overview`). Approvers and Admins also see how many answers came in, read them (`list_form_submissions`, every read audited) and download them as CSV; with an AI key they can ask for a summary of the week's answers |
| **Change something everywhere** | Authors, from Home: change a name, price or link on every page and shared item (`find_everywhere`, exact words, no AI). Each place shows the text before and after and starts ticked unless it has someone's unsent edits; places waiting for approval can't be picked. Untick what should stay (with an optional reason for the approver) and send the rest as one change set (`change_set` create). It goes straight to a person, who approves or sends back the whole set in Reviews, and it publishes in one job |
| **Trust** (a tab of Proof) | Approvers, Admins and Auditors: how far to trust the AI over the last 30 or 90 days, from the proof records (`proof_trust`): changes that went live, how many published on their own, how many people sent back, spot checks where people disagreed, changes per week by path, each disagreement (opens its record) and who wrote what went live |
| **Import** | Developers who also write on the site: bring another site's content in from an [import package](../docs/import-package/README.md) (`import_package`). Pick the .zip (up to 20 MB) and **Check** it: the report lists what would be created, what is already there and each problem to fix, and nothing is written. **Import as drafts** appears once the check is clean; it writes everything or nothing. Each import is listed with where it stands: **Submit** sends its drafts in link order (on Lite they publish; ticked by default, only what was published on the old site), **Undo** removes the drafts nobody has published or changed. The file goes from the browser to ProofCMS through Studio's server, never through a model |
| **Audit log** | Admins and Auditors: every action by people, AI agents and ProofCMS (`audit_log`), with who, what and when, read-only |
| **Content types** | Everyone who writes or sets up the site: every page type, shared content type, block and media type with its fields in plain words (kind, required, the help authors see) and a page type's zones (`list_schemas`, `get_schema`). **Ask for a field** files a request to the site's Developers (`request_schema`). Developers and Admins see those requests (`schema_requests`, Mark done or Decline) and get **+ Add a field**: a label, key, kind (short or long text, rich text, number, yes or no, date, link, choice, tags, image, a link to shared content), help and Required. **Save as draft** (`save_schema_draft`) shows what it changes and how many items use the type; **Make it live** (`promote_schema`, with a tick for a breaking change). A field added to a package's type goes into the site's own part (`x-own`), so the package's fields stay as they are |

Opening an item moves the menu to the tree it lives in, so a page opened from Home shows under Pages and a shared item under Shared content.

## CoPilot

CoPilot opens from **✦ CoPilot** in the header when the AI is set up. It is a site-wide chat, separate from the chat beside a page. It answers from your site's own content (it searches and opens your pages first), names the pages it used, and says so when the site doesn't cover something instead of filling the gap. Starters cover four jobs: find gaps in a series, suggest internal links, summarise what the site says about a topic, and plan the next post.

It only saves drafts. Every draft change (new page or item, draft edits, blocks, SEO, brief, comment) shows a Confirm button first, and it can't submit, publish, approve, roll back or change settings: you do those from the page. Each person has one CoPilot chat per site, saved like a page chat; **Start fresh** clears it. The rules live in `server/chatPolicy.ts`.

## The three panes

| Pane | What it's for | How |
|---|---|---|
| **Navigator** (left) | Seeing what exists: the page tree (`/web`) under Pages or shared content (`/data`) under Shared content, and search | Read-only: `browse_hierarchy`, `search_content`, `my_work`. Opening an item shows it in the canvas and adds it to the chat context |
| **Chat** (middle, only with an AI key) | Creating and changing things | The agent, as before. Starters and common prompts are ProofCMS's MCP prompt templates. Context chips (the open item, a picked block) travel with the next message as a short `[Studio context]` block |
| **Canvas** (right) | Proof | Four tabs: **Edit** (a page's preview beside its fields, with AI writing on each long text field), **Checks and proof** (the checks, the AI review, what changed since the live version, and its proof record), **History**, and **Advanced (JSON)**, from `get_item`, `get_preview`, `check_draft`, `diff_versions`. **Review and submit**, at the bottom, opens the brief, a note and Submit. Clicking a block in the preview opens its form and points at it in chat |

The preview loads `get_preview`'s signed link with `?pick=1`, which makes ProofCMS add a small picker script (hover outline and a label naming the block, click posts the block id to Studio).

**Click the page to change it.** On the Edit tab, clicking a block in the preview opens that block's form beside it, scrolled into view and marked, and points at the block in chat so you can ask the AI about it there. The iframe runs scripts but without `allow-same-origin`, so the preview can't reach Studio. Published pages never get the script.

**The generated editor (Edit tab).** Every block, and the page's own fields (a blog post's summary, author, series, order, tags and hero image sit under Page details), get a form drawn from the schema (`get_schema`, nested components resolved), following the widget table in the component model design: single-line inputs with a character counter up to 200 characters and text areas beyond, rich text edited as formatted text with a toolbar (headings, bold, italic, lists, quotes, links, code), saved as the allowed HTML tags and cleaned so it always passes ProofCMS's check, with a **Source** view of the stored text (Markdown values open formatted and stay Markdown until edited), link inputs that check the link as you type, date and email inputs, segmented controls for up to four options and dropdowns beyond, toggles, number inputs with their limits, media and item pickers (`search_content` narrowed to the kind and schema), collapsible groups for nested components such as Link, and repeatable lists (add, remove, move, drag, collapse; an Add button per type where a list takes several components). Labels come from `x-ui.label` or the field name, help from `description`; `x-when` fields show only while they apply, and a component's `x-variants` appear as a **Look** picker. The form checks the data first with a TypeScript port of ProofCMS's validator (`web/src/schema-form/validate.ts`); **Save** then calls one tool through `POST /api/edit` with no model: `edit_blocks` `update` for a block (its whole data and variant) or `update_draft` with a merge patch for the page's fields. ProofCMS checks again, and its errors appear on the matching field. A shared block shows a link to its item instead of a form, since editing it changes every page that uses it.

**The page editor.** For a page, the Edit tab puts the editor beside the live preview (on a narrow canvas the preview is pinned above the form, and **Hide the preview** folds it away). Everything opens on Edit; shared content, which has no page of its own, shows only its fields. **Page details** sets the title and description (`set_seo`) and the address (`move_page`, which adds a redirect from the old one). Each zone the page type defines is listed with its blocks, even when empty: a block opens into its generated form, ↑ and ↓ reorder it (`edit_blocks` `move`), **Remove** asks once and then calls `edit_blocks` `remove`, and **Add a block** shows only the block types that zone allows (`search_components` through `GET /api/components`, narrowed by the zone's `allow` list) and a form for the new block, so nothing is added until it's valid (`edit_blocks` `add`). A zone at its `max` hides Add. **New page** on My work and All content picks a page type (`list_schemas` through `GET /api/page-types`), a title, a section to live under and an address made from the title, then calls `create_page` and opens the draft. Every change goes to the draft only, through `POST /api/actions`, with no model.

**Review and submit.** Draft pages get a **Submit** tab (the bottom bar's **Review and submit** opens it). It shows the path the page will take, read from `get_review`'s `path`: which workflow class matched and why (or that the site's default applies), whether AI review runs and against which bar, whether it can publish on its own and what happens when a score fails, or how many approvers must agree. Under it: the checks (errors stop the submit), a link to what changed since the live version, the brief as a form (purpose, key points, audience, call to action; saved with `set_brief`, so authors without AI can submit), a note for the reviewer, and **Submit**, which stays off while there are errors or the brief is missing.

**AI Jobs.** Authors and Approvers get **AI Jobs** in the left menu. **Plan a job** takes an instruction, what to write (the search description or a top-level text field), an optional page type and section, and whether to fill only empty values; ProofCMS lists the live pages it would change and what each has now, and nothing runs yet. **Approve and run** (on Lite whoever may submit, on Proof another Approver) lets ProofCMS's Worker write each page into a new draft; the screen checks every few seconds and then shows every before and after. **Publish all** (Lite) puts them live in one publish; **Send for approval** (Proof) sends them to a person as one change set. A published job can be rolled back as one. Every button is one `ai_jobs` call through `GET/POST /api/jobs`; no model runs in Studio for this.

**Content health.** Authors and Approvers get **Content health** in the left menu (`content_health` through `GET /api/health`, read-only): the share of live pages with a search description, then each check with its count and the pages behind it, those with work first: missing and over-long search descriptions, images with no alt text, drafts untouched for 30 days, drafts returned by the AI Agent, and changes waiting for a person. **Fix with an AI Job** plans a job for the missing descriptions and opens it on AI Jobs, where someone approves it before anything runs; the other fixes open Media, Reviews or the pages.

**AI writing.** When Studio has an AI key, authors get **✦ AI writing** under each long text field (rich text, and plain text that takes more than a line): **Improve**, **Shorten**, **Simplify**, **Expand** or **Fix spelling and grammar**. Beside a page's title and description are **Suggest a title** and **Write a search description**, written from the whole page. `POST /api/write` makes one model call with no tools, on the Studio key and the author's allowance, using the site's `writing-*` prompt template when the `ai-writing` package is installed (so a site can edit how it writes with `manage_prompt_templates`) and the same wording built into `server/writing.ts` otherwise. The suggestion shows in an editable box; **Use it** puts it in the field, and the form's **Save** keeps it in the draft. Nothing reaches visitors until the page is submitted.

**Approving.** The Approver queue shows each submission's workflow rule and how far its approvals have got ("1 of 2 approvals"). Opening one shows who sent it and their note, **Why this needs you** (the rule from `approval_queue`'s `className`, the reason, and "Needs 2 approvals. 1 done, by …"), the AI scores as bars with the bar each had to reach marked, what changed, the checks, and **Your decision**. **Approve** calls `approve`; when it isn't the last approval needed it only records yours, and the button says so. The approval that publishes reads **Approve and publish**: ProofCMS asks for a passkey or authenticator check from the last 15 minutes, so Studio shows **Confirm it's you**, opens ProofCMS's check, and approves once you're back. **Request changes** needs a note and sends it back with `reject`. You can't approve a page you sent, or approve twice. With AI connected, **Ask AI about it** opens a chat about the submission; nothing on this screen needs it.

**Workflow rules.** In **Admin**, the **Workflow rules** tab edits the site's review paths. Each rule has a name and matches page types, sections (such as `/legal`) or tags from the page's `tags` field; the first match wins, and **Everything else** covers the rest. For each rule you set whether AI review runs, who publishes (a person approves, or it publishes on its own when every AI score reaches the bar), the score bar (the site's thresholds, or one bar for every dimension), how many people must approve (1 to 3), and whether a page under the bar goes to a person or back to the author. Studio shows problems ProofCMS would refuse before you propose. **Try a page** asks ProofCMS (`review_config` action `try`) which path a page would take under the rules as edited, before anything is saved. **Propose as a new version** starts the usual rules change: a dry run on recent pages, then a different Admin approves it with a passkey. **Export as JSON** downloads the active rules and standards for git.

**The same form in Claude (MCP app view).** `web/mcp-app` wraps the generated form for MCP hosts: ProofCMS's `open_block_editor` and `open_item_editor` tools point at `ui://proofcms/editor`, and the host shows this view with the tool's result. It talks to the host over postMessage (`mcp-app/bridge.ts`: the `ui/initialize` handshake, tool results, host theme variables, size changes), searches with `search_content` and saves with `edit_blocks` or `update_draft` through `tools/call`, then sends the model a one-line note of what changed (`ui/update-model-context`). `npm run build:mcp-app` builds it into one HTML file at `src/ProofCMS.MCP/Apps/editor.html`, which the MCP server embeds; commit it with any change to `web/src/schema-form` or `web/mcp-app` (CI checks). The form takes its search function as a prop, so it has no Studio server calls of its own.

The same view also shows the content tree (`open_content_tree`), a page (`open_page`: this page editor, checks, changes, Publish and the review's scores) and the new page form, reusing `PageEditor`, `SubmitPanel`, `NewPageDialog` and `ScoreBars` as they are. Inside the host there is no Studio server, so `mcp-app/studioFetch.ts` answers their `/api/*` calls with the same ProofCMS tool and arguments as `server/index.ts` (keep the two in step; `studioFetch.test.ts` checks the mapping). Only the editing and submit actions are mapped; approve, reject, unpublish and rollback stay in Studio. Dialogs open in place (`app.css`), since a fixed overlay can't be sized inside the host's frame.

**Buttons, not prompts, for deterministic actions.** Submit for review, Withdraw, Unpublish, Make live again (rollback), and the approver's Approve and publish / Request changes each call exactly one ProofCMS tool through `POST /api/actions`, after a confirm step in the button. No model, no tokens; permissions, checks, step-up and audit are ProofCMS's as usual.

**One chat per page.** A chat is about one page (or item). Opening another page in the navigator ends the current chat and starts a fresh one; the old chat is saved for its page (in `data/studio.json`, per user) and shown read-only when you come back, with **Continue** (the AI gets a short summary of it, up to ~3,000 characters, never the whole transcript) or **Start fresh**. A general chat (no page open) attaches itself to the first page it opens or creates. This keeps every request small.

**Changes apply directly.** When the AI knows what to do, draft edits (create, update, blocks, SEO, brief) happen without a confirm prompt: they only change the draft, nothing reaches visitors, and History reverts them. Submitting (which may now auto-publish after AI review), moving a page, unpublishing, rolling back, publishing and any edit to a shared item under `/data` still show a Confirm button.

**Admin settings.** Settings has **You** (your monthly usage) and **AI key and allowances** (global Admin: the application key, the default monthly allowance, and per-user usage with an editable allowance).

**Admin.** Site Admins get **Admin** in the left menu, for agent review: **Reviews** (every review, filterable by outcome, change class, failed dimension and period; opening one shows what changed, checks run and skipped and why, scores, evidence, sources, reasoning with an **Explain** button, the rules and standards versions used, tokens, the timeline and the spot-check verdict), **Rules** and **Standards** (edit and *propose* a new version, **Dry run**, **Approve and activate** by a different Admin, **Reject**, **Roll back**, **Export as JSON**) and **Insights** (return rates, AI-free share, tokens, spot-check disagreement and alerts). It calls the same MCP tools through `GET/POST /api/review-admin/:tool` (an allow-list; ProofCMS enforces the permissions). Three more tabs follow the prototype. **AI agents** (`ai_agents`) lists the AI clients that changed content this month, how many changes and people, and what they may do, plus ProofCMS's review agent and publisher. **Users and roles** (`site_people`) lists everyone with a role on the site, any end date, and how they sign in; **Change roles** adds or removes them in the site's role groups (`manage_groups` update only), and **Invite** sends an invite and adds the role (`manage_users` invite only). Both ask for a passkey or authenticator check. **Review model** shows the model, tokens this month and the cap per review, and turns the AI review on or off (`set_review_policy`); while it's off, every change goes to a person. The **Workflow rules** tab also lists what is always on for every change, worded from the site's own policy.

**Token allowance.** Usage is counted per user per calendar month (UTC) from the SDK's `modelUsage`: input + output + cache writes, plus cache reads at a tenth (they cost a tenth). At 80% the chat warns; at 100% new chats and messages are refused until the 1st or until an Admin raises that person's allowance.

**Approver view.** Users with the approver (or admin) role get **Reviews** in the left menu. It is a review screen: the queue (`approval_queue`), check results grouped by check, the diff against live, affected live pages, comments, a note, and the two decisions (`review_submission`, `approve`, `reject`). "Ask AI about it" opens a chat task for the submission.

On screens under 980px the author view shows one pane at a time with tabs.

## How it follows the design

| Rule | How |
|---|---|
| Only ProofCMS tools | `tools: []` turns off the SDK's shell, file and web tools; `strictMcpConfig` loads only the ProofCMS server |
| Confirmations are buttons, not a model round-trip | `canUseTool` lets read-only tools, `dry_run` and draft edits through; submit, moves, publishing, rollback, admin tools and edits to shared `/data` items pause for a Confirm/Decline card |
| Previews, diffs, checks stay out of the model's context | After a write, Studio calls `get_preview` and `check_draft` itself and pushes the results to the side panel |
| Small contexts | `persistSession: false` and one task per page. A saved chat is shown, not resent; continuing it sends a short summary. Resuming work builds a short brief from `get_item` and `my_work` |
| Runaway sessions stop | `maxTurns` (default 40) and `maxBudgetUsd` (default $2) per task |
| One application key | Encrypted (AES-256-GCM, key derived from `STUDIO_SECRET`) in `data/studio.json`, never sent to the browser. Older per-site and personal keys are used only when no application key is set |
| Sign-on | OAuth 2.1 + PKCE as a registered public client (dynamic registration, once). Tokens stay on the Studio server, encrypted in memory; access tokens (30 min) refresh on demand; when ProofCMS ends the sign-in (24 h, sign-out, deactivation) Studio asks you to sign in again. `STUDIO_ALLOW_API_KEY=true` keeps API-key sign-in for development |
| Agents never hold a ProofCMS token | Each task's agent talks to `/mcp-proxy/<task>` on Studio with a random per-task secret; the proxy adds your current access token |
| Step-up | When publishing or an admin change needs a fresh check, the chat shows **Confirm in ProofCMS** (opens `/step-up`), then **retry** |
| Prompt templates | Starters and common prompts come from ProofCMS (its MCP prompts); using one bumps a counter only |
| Audit | Every tool call reaches ProofCMS with the user's own key and agent `proofcms-studio/0.1` |

## Configuration (`.env`)

| Variable | Default |
|---|---|
| `PROOFCMS_MCP_URL` | `http://localhost:5080/mcp` |
| `PROOFCMS_INTERNAL_URL` | unset; where Studio's server reaches ProofCMS when browsers use another address (Docker Compose sets `http://mcp:5080`) |
| `STUDIO_SECRET` | required (24+ chars) |
| `PORT` | `5090` |
| `STUDIO_MODEL` | `claude-sonnet-5-5` |
| `STUDIO_MAX_TURNS` | `40` |
| `STUDIO_TASK_BUDGET_USD` | `2` |
| `STUDIO_DATA` | `data` |
| `STUDIO_ANTHROPIC_API_KEY` | unset (set it here or in Settings → AI key and allowances; the Settings value wins) |
| `STUDIO_MONTHLY_TOKENS` | `1000000` (default allowance per user; Admins can change it in Settings) |

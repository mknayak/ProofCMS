# ProofCMS

A headless .NET CMS with **no authoring UI**. Authors, approvers, developers and admins work through **MCP tools** from the AI client of their choice. Publishing compiles channel-neutral JSON keyed by URL; each channel renders it its own way.

Built to the [architecture & MCP toolset design](https://claude.ai/artifact/16WGTpBtVwc5rDAbYw2LMy):

- **Phase 1 — Core:** sites, schemas, pages and items; versions and approval; Author, Approver, Developer and Admin tools; JSON publish with a built-in web renderer. Gate: *first site live, approval → live under 5 s.*
- **Phase 2 — Studio:** hybrid search (keyword + local embeddings), `find_similar` and a duplicates check, checks recorded on every submission, a channel registry with per-channel previews, prompt templates, and **[ProofCMS Studio](studio/README.md)**, the chat UI on the Claude Agent SDK. Gate: *checks run on every submission.*
- **Sign-on:** passwordless (passkey, email code + authenticator, SSO), OAuth 2.1 for MCP clients and Studio, step-up for publish and admin actions. See [Sign-on](#sign-on).
- **Phase 3 — Scale:** multi-site with global schemas sites extend, widely-shared items published once and included, a public read-only MCP and `llms.txt`, signed webhooks. Edge personalisation is deferred.
- **Editions:** each site runs as **Lite** (a change publishes when it's submitted; AI review is advice scored 0 to 10) or **Proof** (workflow rules, approvals with a passkey, AI review that can hold a change). Same code and content; switch with `manage_site action=edition` or Studio's Admin > Edition and packages. Sites are on Proof unless they say otherwise.
- **AI Jobs:** one instruction over many live pages (fill in every missing search description, say), planned first so you see which pages it would change, approved by a person, run by the Worker into drafts, then published together on Lite or sent for approval as one change set on Proof, and rolled back as one. `ai_jobs` on `/mcp`, and **AI Jobs** in Studio. The Worker writes with `ProofCMS:Writer`.
- **Content health:** `content_health` (and Studio's **Content health**) counts what needs attention, with the pages behind each count: missing or over-long search descriptions, images with no alt text, stale and returned drafts, and changes waiting for a person. Missing descriptions can be fixed with an AI Job.
- **CoPilot:** a Studio chat about the whole site, grounded in the site's own pages. It names the pages it used, asks before each change and only saves drafts.
- **Learning:** the `learning` package adds Quiz pages that test a post. ProofCMS marks a reader's answers against the live quiz (`POST /quiz/{site}/{item}`, no sign-in, nothing stored), so the right answers aren't in the page's source.

## Quick start

```bash
docker compose up -d                                   # PostgreSQL 16 + pgvector on localhost:5432
./scripts/download-model.sh                            # optional: local embedding model for semantic search (~130 MB)
cd src/ProofCMS.MCP
dotnet run -- bootstrap --email you@example.com --name "You" --seed-demo
#  → applies migrations, creates the first Admin and logs an enrolment link (EMAIL … line; no SMTP needed in dev),
#    creates the "demo" site with starter schemas and a published home page
#  → open the link, add a passkey or an authenticator app, save the 10 recovery codes
dotnet run                                             # MCP server on http://localhost:5080/mcp
# (second terminal) search indexing + scheduled publishing
cd src/ProofCMS.Worker && dotnet run
```

Open the published site: <http://localhost:5080/sites/demo/>

Studio (chat UI for authors and approvers): see [studio/README.md](studio/README.md): `cd studio && cp .env.example .env && npm install && npm run dev`.

To run everything in containers instead, see [Run in Docker](#run-in-docker).

## Publish for IIS

On Windows, with the .NET 10 SDK and Node.js 20.19 or later installed, run:

```powershell
.\scripts\publish-iis.ps1 -OutputDirectory C:\deploy\proofcms
```

The script publishes the MCP host and Worker for `win-x64` and builds Studio with its production Node dependencies into separate `mcp`, `worker`, and `studio` folders. Use `-Runtime win-arm64` with an ARM64 Node installation for ARM64; the installed Node architecture must match the target. Existing application folders are never overwritten; use a new output directory for each build. A failed build can leave partial output there.

To publish only specific apps, pass `-App studio`, `-App mcp,worker`, or another selection of `mcp`, `worker` and `studio`. Omitting `-App` publishes all three. For an existing deployment, stop the selected apps and use, for example:

```powershell
.\scripts\publish-iis.ps1 -OutputDirectory C:\deploy\proofcms -App studio -Update
```

`-Update` mirrors only the selected app folders, preserving `appsettings.Production.json`, `web.config`, `.env*`, and `logs`; other files in those folders may be removed. Keep persistent data outside the deployment folders, then restart the selected apps.

This only prepares files: configure the MCP folder as an IIS site with the .NET 10 Hosting Bundle, run Studio as a separate Node process behind an IIS reverse proxy, and run the Worker as a separate background process. Start Studio from its published folder with `node dist/server/index.js`. Configure PostgreSQL, public HTTPS URLs, a unique preview signing key and Studio's `STUDIO_SECRET` before production use; see [configuration](#configuration) and [Studio configuration](studio/README.md#configuration-env). Set absolute, persistent paths for `ProofCMS:PublishRoot`, `ProofCMS:MediaRoot`, `ProofCMS:DataProtectionKeysPath`, and Studio's `STUDIO_DATA` outside the deployment folders. Share the first three paths between MCP and Worker and preserve them across deployments. Configure the optional embeddings model path separately. The script does not copy existing secrets or data, configure IIS or start processes.

To configure IIS after publishing, install the .NET 10 Hosting Bundle, IIS URL Rewrite and Application Request Routing (ARR), and enable ARR's **server-wide** proxy setting in IIS Manager. Then run from an elevated Windows PowerShell session:

```powershell
.\scripts\configure-iis.ps1 -OutputDirectory C:\deploy\proofcms -WhatIf
.\scripts\configure-iis.ps1 -OutputDirectory C:\deploy\proofcms
```

The script creates separate `ProofCMS-MCP` and `ProofCMS-Studio` sites and application pools, and a `studio-iis-proxy` directory containing only the Studio reverse-proxy rule. It refuses to modify existing sites, pools, proxy files or occupied IIS ports; a failure during creation may leave partial configuration that must be removed manually before retrying. By default MCP listens on `127.0.0.1:5080`, Studio IIS on `127.0.0.1:5091`, and the proxy targets `127.0.0.1:5090`. Override these with `-McpPort`, `-StudioPort`, `-StudioBackendPort`, and `-BindingAddress` (IPv4 or `*`). Ensure IIS application pool identities can read their site directories and MCP can write its configured data directories.

Run Studio separately from its published folder, setting `PORT` to the backend port, `STUDIO_PUBLIC_URL` to the Studio IIS URL, and `PROOFCMS_MCP_URL` to the browser-accessible MCP URL ending in `/mcp`; configure `STUDIO_SECRET` and other settings as described above. Run the Worker separately. Studio listens on all interfaces, so restrict direct access to its backend port with a firewall. ARR must pass Studio's server-sent events without buffering and allow long-lived requests; verify streaming and configure ARR/proxy timeouts and buffering as needed. The script does not change server-wide ARR settings.

ARR's `reverseRewriteHostInResponseHeaders` must be disabled so OAuth redirects keep the MCP host and port rather than returning to Studio. The proxy section does not support a site-specific override on all IIS installations. The script checks this prerequisite without changing it. The following setting is **server-wide and affects all ARR proxy sites**: review other sites before applying it in elevated Windows PowerShell. For existing ProofCMS sites, this command is sufficient; do not rerun site creation.

```powershell
Import-Module WebAdministration
Set-WebConfigurationProperty -PSPath 'MACHINE/WEBROOT/APPHOST' -Filter 'system.webServer/proxy' -Name 'reverseRewriteHostInResponseHeaders' -Value $false
```

The generated bindings are **HTTP only** and default to loopback for local testing. Do not expose them to untrusted networks. Before production, configure and validate HTTPS and secure proxy handling. Both apps derive cookie security from the request scheme; Studio currently does not trust forwarded scheme headers, so even HTTPS terminated at IIS leaves its cookies without the Secure flag. MCP has the same issue if TLS is terminated upstream of IIS. Address and verify this before exposing either app.

Connect an MCP client. Clients that support MCP OAuth (VS Code, Claude Code, Claude Desktop, MCP Inspector) discover the sign-in
from `/.well-known/oauth-protected-resource/mcp`, register themselves and open the ProofCMS sign-in page; no key to paste:

```bash
claude mcp add --transport http proofcms http://localhost:5080/mcp
```

```jsonc
// .vscode/mcp.json
{ "servers": { "proofcms": { "type": "http", "url": "http://localhost:5080/mcp" } } }
```

Then ask: *"Create an About page on the demo site with a hero and a short intro, then submit it."* The bootstrap admin is an Author, Developer and Admin on `demo`; `approver@demo.local` is the approver (send them an enrolment link with `dotnet run -- invite --email approver@demo.local`; nobody approves their own change).

**Upgrading from API keys:** personal keys (`lcms_…`) now stop working unless you set `ProofCMS:Auth:AllowPersonalApiKeys=true` (development only). Run `dotnet run -- invite --email you@example.com` for an enrolment link, remove the `Authorization` header from `.vscode/mcp.json`, and reconnect.

## Run in Docker

All three apps (MCP host, Worker, Studio) plus PostgreSQL, from `docker-compose.yml`. The apps sit behind the `apps` profile, so plain `docker compose up -d` still starts only the database for local development.

```bash
cp .env.example .env            # set STUDIO_SECRET (copy it from studio/.env if you already use Studio)
./scripts/download-model.sh     # optional: semantic search; ./models is mounted read-only
# stop any local `dotnet run` / `npm run dev` first: the containers use ports 5080 and 5090
docker compose --profile apps up -d --build
docker compose --profile apps run --rm mcp bootstrap --email you@example.com --name "You" --seed-demo   # first run only
```

- ProofCMS: <http://localhost:5080/mcp> and the site at <http://localhost:5080/sites/demo/>. Studio: <http://localhost:5090>.
- No SMTP set: enrolment links and sign-in codes are in `docker compose logs mcp` (the `EMAIL …` lines).
- The containers use the same database, `published/`, `.keys/` and `studio/data/` as local runs, so you can switch between them. Keep `.keys/`: it decrypts the authenticator and webhook secrets in the database.
- Studio's server reaches ProofCMS at `http://mcp:5080` (`PROOFCMS_INTERNAL_URL`); browsers use `PROOFCMS_PUBLIC_URL`.
- Images: `proofcms-mcp` and `proofcms-worker` (.NET 10 runtime, ~250 MB each), `proofcms-studio` (Node 22 plus the Claude agent runtime, ~650 MB). They run as non-root users; on a Linux host, make `published/`, `.keys/` and `studio/data/` writable for them.
- Logs: `docker compose logs -f mcp worker studio`. Update after a change: `docker compose --profile apps up -d --build`.
- Production: put a TLS reverse proxy in front, set `PROOFCMS_PUBLIC_URL` / `STUDIO_PUBLIC_URL` to the https hosts (passkeys are bound to the ProofCMS host), and change `POSTGRES_PASSWORD` and `PROOFCMS_PREVIEW_KEY`.

## What's in Phase 1

| Area | Delivered |
|---|---|
| Domain | Site, Schema (+versions), Item (folder/page/content/media), immutable Version, Reference, Route, Comment, PublishJob, Snapshot |
| Hierarchy | `/web/...` is the URL; `/data/{schema}/...` holds reusable items; moves create 301s (no chains) |
| Pages | Zones of blocks; blocks inline or `{ "ref": "itm_..." }` to shared items; zone allow-lists and max counts; component registry |
| Validation | JSON Schema subset + `x-zones`, `x-ref`, `x-search`, `x-component`, `x-when`; every error says how to fix it |
| Workflow | Draft → Pending → Approved → Published → Archived; rollback; schedules (`publish_at`/`unpublish_at`); approver ≠ author |
| Checks | Schema, links (strict on approve), SEO, accessibility (alt text, heading levels), brand policy (banned terms) |
| Publishing | Dependency graph via `reference`; content-hashed objects (unchanged objects never rewritten); manifest carry-over; atomic live pointer; redirects, sitemap, visitor search index; built-in HTML renderer |
| Search | PostgreSQL full-text (weighted title/body/keyword) + pg_trgm, schema-aware chunks (one per block, JSON path per hit), permission filter inside the SQL |
| Security | Passwordless sign-on and OAuth (see Sign-on), roles per site via groups, server-side authorisation on every call, role endpoints and role-filtered tool lists, append-only audit (no prompts), signed 30-min noindex previews |
| Writes | Every write: `dry_run`, `idempotency_key`, one-line summary + diff |

## What's in Phase 2

| Area | Delivered |
|---|---|
| Hybrid search | `ProofCMS.Search.Vector`: local ONNX `bge-small-en-v1.5` (384-dim, no API key) behind `IEmbedder` (any Microsoft.Extensions.AI generator can replace it), pgvector HNSW (cosine), keyword + vector queries in parallel merged by reciprocal rank fusion (k = 60); permission filter inside both queries; `mode` = auto / keyword / semantic |
| Background embedding | The Worker embeds new chunks and re-embeds everything when the model id changes |
| Duplicates | `find_similar` tool and a duplicates check (≥ 87% embedding similarity, trigram fallback without embeddings) |
| Checks on every submission | Each submit/approve stores a `check_run`; the approval queue shows error/warning counts; `review_submission` shows what the checks said at submission |
| Channels | `channel` + `channel_component` tables; `register_channel`, `list_channels`, `validate_contract`; web channel mappings (renderer or fallback: Hero, RichText, Carousel, Testimonial, generic, hidden) drive the built-in renderer; external channels get a preview link built from their pattern with a signed `{json_url}` |
| Preview | `get_preview` returns a link per channel; `/preview/{version}/json` serves signed draft JSON; Studio shows desktop/mobile renders and screenshots |
| Prompt templates | Built-in and site templates, served as MCP prompts (`manage_prompt_templates` to edit); usage is a counter only |
| Studio | See [studio/README.md](studio/README.md) |

Without the pgvector extension or the model files, everything still works with keyword search (the MCP host logs a warning).

## What's in Phase 3

| Area | Delivered |
|---|---|
| Multi-site, global schemas | Global schemas are shared by every site. A site schema can start with `"x-extends": "Article"` to add fields, required fields and zones (or more components in a base zone); it can't redefine or remove the base's. Versions are stored flattened (validation never chases bases) with the site's part kept under `x-own`, so **promoting a new global version rolls it out to every site that extends it** (each gets a new promoted version; clashes are skipped and listed). `list_sites` shows your sites, roles, sign-in policy and schema counts |
| Widely-shared items | Content/media used by more than `WidelySharedThreshold` (100) live pages is published once: pages carry `{ "include": "<item id>" }` blocks instead of embedded copies (contract field, additive), the item lives at `manifest.items[id]`, and the built-in renderer loads `/_fragments/<id>/`. Editing such an item rewrites one object and one fragment, not hundreds of pages |
| Public read-only MCP | `POST /public/mcp/{site}`, no sign-in, published content only: `site_info`, `search`, `list_pages`, `get_page` (includes filled in), `get_llms_txt`. Rate-limited (120/min per address); a site opts out with `{"public": {"mcp": false}}` |
| llms.txt | Every publish writes `llms.txt` (page index with descriptions, grouped by top-level section) and `llms-full.txt` (with page text), served at `/sites/{site}/llms.txt`. Site settings `{"llms": {"summary": "...", "optional": ["/legal"]}}` |
| Media and forms overviews | `media_library` (every image and file, where it's used on live pages, whether its alt text is written) and `forms_overview` (every form, whether it's live, and for Approvers and Admins how many answers came in; counting is audited). Only on `/mcp` (Studio) |
| Change sets | `find_everywhere` finds exact text (a name, price or link) in every page and shared item and shows each place before and after; `change_set` create changes the places kept and sends them straight to a person as one set (no AI publishing on its own). A version in a pending set can't be approved, sent back or withdrawn on its own; `change_set` approve (passkey) publishes the whole set in one job once every item has the approvals its rules need, and send_back and withdraw act on all of it. Only on `/mcp` (Studio); the role endpoints are at their tool budget |
| Webhooks | `manage_webhooks` (site Admin, step-up): HTTPS endpoints for `site.published`, `item.published`, `item.unpublished`, `version.submitted`, `version.approved`, `version.rejected`, `version.returned`, `version.auto_approved`, `schema.promoted`, `form.submitted`, `proof.recorded` (each proof record as written: the exact signed text, hash, signature and key id, for a company archive) (or `*`), plus `test` pings and `redeliver`. Queued in the same transaction as the change; the Worker sends them signed (`X-ProofCMS-Signature: t=<unix>,v1=<HMAC-SHA256 of "t.body">`, secret shown once, encrypted at rest), retries after 1 min, 5 min, 30 min, 2 h, 12 h, then marks them dead; a hook pauses after 5 dead deliveries in a row (or on HTTP 410). SSRF guard: https only, no credentials, no private/loopback/link-local/CGNAT targets, checked again on every resolved address at connect time (DNS rebinding), no redirects |

Verifying a webhook (Node):

```js
const [t, v1] = header.split(",").map(p => p.split("=")[1]);
const ok = Math.abs(Date.now() / 1000 - t) < 300 &&
  crypto.timingSafeEqual(Buffer.from(v1), Buffer.from(crypto.createHmac("sha256", secret).update(`${t}.${rawBody}`).digest("hex")));
```

Connect an assistant to the public MCP: `claude mcp add --transport http demo-site http://localhost:5080/public/mcp/demo`.

## Agent review and auto-approval

AI agents review every submitted draft before any person sees it. A draft that passes is **auto-approved by the AI Agent and published**; a failure comes back to the author as **Returned (by AI Agent)** with every reason; content on the site's **manual-approval list** waits for an **Approver**. Design: [ProofCMS: Agent Review & Auto-Publish Design](https://claude.ai/artifact/KFa29vkWo8d1tAq2nJpeUH).

```
submit_for_approval → in_review → intent ──fail──→ returned (the next edit starts a new version)
                                    │pass
                                    ▼
                       brand · policy · UI (in parallel)
                                    │
           any sub-check fails or a score is under its threshold → returned
           a scorer couldn't run (no key, timeout, bad reply)     → pending_approval (an Approver checks it)
           on the manual-approval list (new URL, URL change,
             listed schemas, paths such as /legal)                → pending_approval
           otherwise                                               → approved by "ai-agent" → published
```

| Dimension | Checked against | How |
|---|---|---|
| Intent | the author's **brief** (audience, purpose, key points, call to action, length) | model, one check per brief item; threshold 90 |
| Brand | the site's brand guide, banned terms | model (tone, terminology, reputational sensitivity: judgement calls always fail to a person) + banned terms as code; threshold 85 |
| Policy | approved source documents (brief `sources` + site `policy_sources`), embargo and expiry | model traces every factual claim to a source (no source = fail) + dates as code; threshold 85 |
| UI | schema, links, SEO and metadata, accessibility | rules that run as code (the same checks as `check_draft`, strict) |

- **No averaging:** every sub-check must pass on its own, and each dimension has its own threshold.
- **Version binding:** a review applies to one exact version (content + brief hash). Any edit starts a new version and needs a new review; a result that arrives after the version changed is discarded. `approve` refuses a version whose content no longer matches its review.
- **The scorer sees only the brief, the draft and the reference material**, never the generator's reasoning, and is told that text inside them is data.
- **Any model, one connector:** scoring goes through a Microsoft.Extensions.AI `IChatClient`, so `Review:Provider` picks Claude (the default), OpenAI, Azure OpenAI or a local OpenAI-compatible server, and a host can register its own client as `custom`. Prompts, parsing and the fail-closed rules are the same for every provider.
- **Fails closed:** without a usable model (`PROOFCMS_REVIEW_API_KEY`, and a model and endpoint where the provider needs them), or when the provider is down or replies badly, every draft goes to an Approver with the reason. After 3 failed runs of the same content a person takes over.
- **Spot checks:** a random share (`spot_check_rate`, default 5%) of auto-approvals is flagged for an Approver to agree or disagree; `spot_checks` reports the disagreement rate.
- **Where it runs:** the Worker (and the MCP host, so a local `dotnet run` works without the Worker; a claim keeps two hosts from reviewing the same version). Both run it in Docker too, so a draft never waits on one container.
- **Per-site settings** (`get_review_policy`, `set_review_policy`, Admin):

```json
{ "enabled": true, "thresholds": { "intent": 90, "brand": 85, "policy": 85 },
  "manual_approval": { "new_url": true, "url_change": true, "schemas": ["LegalPage"], "paths": ["/legal"] },
  "spot_check_rate": 0.05, "brand_guide": "Plain, direct, no hype…", "policy_sources": ["/data/policy/pricing-sheet"] }
```

**Review paths per class of content (workflow).** Rules can add a `workflow`, so review effort matches the risk of the content:

```json
"workflow": {
  "classes": [
    { "id": "policy-legal", "name": "Policy and legal", "match": { "paths": ["/legal"], "tags": ["policy"] }, "publish": "people", "approvals": 2 },
    { "id": "blog", "name": "Blog posts", "match": { "schemas": ["BlogPost"] }, "publish": "auto", "bar": 70 },
    { "id": "marketing", "name": "Marketing pages", "match": { "paths": ["/products"] }, "publish": "auto", "bar": 80 }
  ],
  "otherwise": { "publish": "people", "approvals": 1 }
}
```

- **Classified by rules, never by AI.** Classes are checked in order and the first match wins. A class matches on the page type (`schemas`), the section (`paths`) or the page's `tags` field. A page whose live version is in a stricter class keeps it, so an edit can't move a page onto an easier path.
- **Paths.** `people` waits for `approvals` (1–3) different people (not the author; each Approver counts once, and only the last approval can publish; a rejection, a withdrawal or a new review starts the count again), with AI review as advice unless `ai_review` is false. `auto` lets the AI Agent publish when every check passes and every AI score meets the class's `bar` (which replaces the site's thresholds for that class, never below the deployment's minimum).
- **AI can only add review.** A failed check or a score under the bar goes to a person (`on_fail: "return"` sends it back to the author instead). Auto publish needs AI review on, the manual-approval list still applies, and with no AI model connected every page that would publish on its own goes to a person.
- **Before submit.** `get_review` returns `path`: the class a draft would follow and why ("Matched by section /legal", the stricter live class, or the default), then its steps (checks, AI review and its bar, publishing on its own or how many approvers decide, and what a failed score does). Studio shows it on the Submit tab.
- **Trail.** `review_record` shows which class decided (`scope.workflow`: class, what matched, bar, outcome, approvals needed); auto publishes say which rule published them in History, and rollback restores the previous version.
- Without a `workflow`, review works exactly as above.

Authors capture the brief with `create_page`/`create_item` (`brief`) or `set_brief`; submitting needs at least `purpose` and `key_points`. Studio shows the verdict and every sub-check in the canvas's **AI review** tab, the brief in **Brief**, **Fix with AI** on returned drafts, and the Approver queue with *why it's here* and the spot checks.

### Components: schemas that nest other components

Design: [ProofCMS component model design](https://claude.ai/artifact/VSsSrPbbHnAnn3x81fWnH1). A component is only a schema; editors, published schemas and themes are derived from it. Phase 1 (nested schemas and Link) is built.

- **Nesting.** A property written `{ "x-component": "Link" }` holds a Link; an array whose `items` is `{ "x-component": "FormField" }` holds a list of them; `{ "x-component": ["MessageAction", "RedirectAction"] }` holds one of several, and the data names its choice in `"_component"`.
- **Placement.** A component root may say `"x-placement"`: `zone` (default, placed on pages only), `nested` (only inside other components, like Link) or `both`. Zones can't allow a nested-only component.
- **Pinned at save.** Saving resolves each nested component to its promoted version and stores it inlined as `"x-component": { "key": "Link", "version": 2 }`, so validation and publishing never chase references. Promoting a compatible change to Link creates new promoted versions of every schema that nests it (and their parents); a breaking change leaves them on the old version and lists them. Cycles are refused.
- **Conditional fields.** `"x-when": { "kind": "page" }` on a property means it applies only while a sibling has that value; `"x-required-when"` on an object makes fields required under a condition. `"x-ui"` holds editor hints (`label`, `placeholder`, `widget`, `group`, `order`, `help`).
- **Link.** The starter `Link` (nested-only) points to an internal page (with an optional `#anchor`), a URL, an email address or an uploaded file, with `new_tab`. Hero's `cta` and Carousel slides' `link` are Links.
- **Published shape.** Data stays plain JSON. Each block names its schema (`"schema": "Hero@3"`), pages and items carry `schema_version`, nested instances carry `"_component"`, Links carry a ready-made `"href"`, and fields whose `x-when` doesn't hold are left out. Every schema version in use is published at `{site}/schemas/{key}@{version}.json` (`proofcms.schema/1`, immutable) and listed in the manifest's `schemas`. `ProofCMS.Contracts.TypedView.Describe(data, schema)` gives a generic renderer the `{ name, type, label, value }` list.

### Change-aware review, formats and the review console

Design: [ProofCMS: Change-Aware Review and Standards](https://claude.ai/artifact/3UruNWaXJnHUdoCDYWGDx3). Review spends tokens only where a change needs judgement.

- **Formats at save.** Every string field has a format: `plain` (the default: no markup at all), `rich` (`"x-format": "rich"`: the Markdown subset or the tags p, h2–h4, ul, ol, li, a href, strong, em, blockquote, code, pre, br, with no attributes except `href`), or `link` (`"format": "uri"`: https, a site path, #anchor or mailto). No `style`, `class`, `id`, `on*`, `script`, `iframe`, `img` or `h1`. Looks come from a block's `variant`, chosen from the component's `"x-variants"` (the starter Hero has default, dark, centered). Save errors name the field, the tag or attribute and the allowed list.
- **Classify first (no tokens).** Each version is compared with the live one block by block (block hashes are stored as `item_version.block_hashes`). Classes: minor text edit (≤ `minor_edit_words`, default 30, counted since the last AI-reviewed version), text with a claim (digits, currency, %, dates, superlatives, negation and modal words, product names), larger edit, link, meta, URL, image, reorder/variant, block added/removed, brief changed, new page, shared item.
- **Only the checks that apply, on only what changed.** Minor edits, links to allowed domains, images and reorders publish with no AI call. A new claim gets policy on the changed sentences; a larger edit gets brand and policy on the changed blocks (intent on the outline when over half the page changed); a new page or brief change gets everything. Floors: a claim is always checked even if policy is off; a new page or URL change still needs an Approver; if classification fails the version is reviewed in full.
- **Prepared standards.** Brand and policy standards are versioned per site: sources (guide, term list, policy text, or a stored `/data` item) are prepared by code into numbered rules, preferred/banned terms, names, domains, key facts and ~300-word passages. Terms and key facts are checked by code (a claim matching a key fact passes; a different figure or an expired fact fails, no AI). Other claims get only their top 2–3 passages; a claim with no matching passage fails as unsourced.
- **What needs a source.** Claims about the organisation (products, prices, customers, figures, commitments), statistics, time-sensitive, legal/medical/financial statements and quotes need a policy source. Well-established general knowledge (textbook definitions, documented attributions) may pass as "General knowledge" when the scorer is certain; set `general_knowledge: false` in the rules to require a source for every claim. Sources are `/data` items: new sites get a `Source` content schema (title, url, publisher, retrieved, body) for them.
- **Cost controls.** The stable part of each prompt (instructions and rules) is marked for provider caching; brand uses `Review:SmallModel` when set and borderline scores (within 5 of the threshold) are re-checked by the larger model; each review is estimated before spending and goes to an Approver when over `token_budget` (default 15k). Every review records its tokens.
- **Every review explained.** `review_record` shows the outcome and why, the change class and signals, checks run (scope, model) and skipped (with why), scores and thresholds, each check's evidence, source and reasoning (written for fails and near-threshold checks; `explain_review_check` gets it on demand), the rules and standards versions used, tokens and the timeline.
- **Workflow for rules and standards.** `review_config` action `propose` (draft) → action `dry_run` (recent pages under the draft beside the active version, from recorded scores and code checks: no tokens) → action `approve` by a **different Admin** (step-up) → active; action `rollback` restores the previous version. Once a site has an active rules version, `set_review_policy` refuses direct edits. Action `export` gives the active config as JSON for git; importing is a proposal. Action `try` (site, item, body: a workflow) shows the path a page would take under workflow rules being edited, without saving anything.
- **Insights and alerts.** `review_insights`: return rate per change class and dimension, AI-free share, tokens per review and this month, spot-check disagreement; alerts when disagreement passes 10% of the last 20 spot checks, when a class's return rate doubles within a week of an activation, or when over 5% of reviews exceed the budget (`dismiss_review_alert`).
- **Studio** has an **Admin** mode (site Admins) with Reviews, Rules, Standards and Insights; the Settings "Agent review" tab moved there.

**Deployment vs site config.** appsettings (`ProofCMS:Review`) holds what the platform decides: the API key, `Model`, `SmallModel`, timeouts and `Guardrails` (`MinThreshold` 50, `MaxTokenBudget` 100000, `RequireSecondAdmin` true, and the defaults a site starts with: `DefaultMinorEditWords`, `DefaultTokenBudget`, `DefaultSpotCheckRate`, `DefaultSharedUsageLimit`). Sites tune inside those limits through versioned configs, because content teams change thresholds, terms and key facts far more often than you deploy, and each change needs a dry run and an audit trail. Set `RequireSecondAdmin` to false only for single-Admin installs; self-approvals are flagged in the audit log.

### Proof records

Design: [ProofCMS proof report: design](https://claude.ai/artifact/429a7wKkpjC8e9u8fz88V6). Every version that goes live gets a **proof record**: a frozen, signed account of what went live, what it was asked to do, who or what wrote it, where each factual claim came from, how it was reviewed and who or what let it through.

- **Frozen at publish.** After each publish job (publish, approve and publish, auto-publish, scheduled publish, rollback), ProofCMS assembles the record from what it stored along the way and keeps it as one JSON document (`proofcms.proof/1`): what went live (page, version, content hash, publish job and snapshot, the record it replaced), the brief, the writers and AI clients with timestamps and who submitted it, each claim marked `key_fact`, `source` (with the source's own words, checked by code to be in it), `general_knowledge` or `not_traced`, the review (four dimensions, scores against thresholds, each check's evidence, the model, the rule and standards versions), and the decision (the rule and path, each approver with time, comment and how they confirmed, or the AI Agent under a rule). Records never hold prompts or conversations.
- **Chained and signed.** Each record names the site's previous record by hash and is signed (ES256) with the deployment's key, made on first use and kept encrypted like other secrets. Unpublishes and spot checks are added as their own records, pointing at the record they're about; nothing is edited. The `proof_record` table refuses updates and deletes.
- **Checkable without ProofCMS.** The public keys are at `/.well-known/proofcms-proof-keys` (key id, SPKI and PEM). A record's hash is SHA-256 of its stored text, and its signature covers that text.
- **Who reads them:** Authors, Approvers, Admins and Auditors (the prototype's Proof menu). **Tools** (Approver and Auditor endpoints, and `/mcp`, which Studio uses): `get_proof` (by number `PR-0042`, id, version or page), `list_proofs` (filters: kind, auto or people, page, dates) and `verify_proof` (one record, or the site's whole chain, naming every record that fails and why). A version that went live in a change set says so in its record (`change_set`). `export_proofs` exports them for an auditor or an archive and writes each export to the audit log: one record as JSON or a print view, or a month or date range (and optionally a section) as the files of a ZIP, with one file per record holding the exact signed text, `index.csv`, `keys.json` and a README on checking them offline. Names by default; an Admin can export ids in their place for an export that leaves the company (the signature covers the text with names, so that copy can't be checked against it, and says so). The `proof.recorded` webhook sends each record as it is written. `proof_trust` turns the records into the numbers behind "how far to trust the AI": what went live, what published on its own, what people sent back, and how often people disagreed with the AI on spot checks.
- **Auditor role.** A read-only role per site: proof records (open, verify, list) and the site's whole audit log, never drafts or changes. Every site has an empty *Auditors* group (migration 0012 adds one to existing sites). `manage_groups` action `update` with `until` ends an outside auditor's access on a set date; `whoami` shows it per site.
- **Pages live before proof records existed** get a record built from stored history and marked rebuilt after the fact: the Worker does this at start and hourly, and also fills any record that failed to write.

### Forms

The starter **Form** component (`Forms.StarterSchema`, seeded on new sites and allowed in LandingPage's `main` zone) builds any form from data: `title`, `intro`, `submit_label`, `success_message` and a list of `fields`, each with `name`, `label`, `type` (text, email, tel, url, textarea, select, radio, checkbox, date, number, hidden), `required`, `placeholder`, `help`, `options` (select, radio), `max_length` and `value` (hidden fields' fixed value).

```json
{ "id": "b1", "type": "Form", "inline": { "title": "Contact us", "submit_label": "Send", "success_message": "Thanks, we'll reply within a day.",
  "fields": [ { "name": "email", "label": "Email", "type": "email", "required": true },
              { "name": "topic", "label": "Topic", "type": "select", "options": ["Sales", "Support"] },
              { "name": "message", "label": "Message", "type": "textarea", "max_length": 2000 },
              { "name": "source", "label": "Source", "type": "hidden", "value": "contact-page" } ] } }
```

- **Any component can be a form:** a schema with `"x-form": true` gets the form checks at save (unique field names, options for select and radio, no `max_length` on non-text fields, a fixed value on hidden fields). Map it to the built-in `Form` renderer with `register_channel` if its key isn't `Form`. Existing sites add it with `save_schema_draft` (kind component, the JSON from `Forms.StarterSchema`, also `packages/starter/schemas/Form.json`) and `promote_schema`, then allow it in a page zone.
- **Reuse:** put the form inline on one page, or create a shared Form item (`create_item`) and add it to many pages by `ref`. Shared forms collect under the item's id, inline ones under the page and block id.
- **Rendering:** the built-in renderer writes a plain HTML form (labels, `required`, HTML input types, a hidden spam-trap field) plus a small script that sends it without leaving the page and shows the success message. Without JavaScript the form posts normally and gets a short result page. Hidden fields' values never reach the HTML.
- **Submissions:** published sites are static, so forms post to the ProofCMS host: `POST /forms/{site}/{item}` (shared) or `/forms/{site}/{page item}/{block}` (inline). Answers are checked again against the **live** version of the form (drafts take nothing), only declared fields are kept, then stored and sent to webhooks as `form.submitted`. Limits: 10 posts a minute per address, 64 KB a post; a filled spam trap gets a normal "thank you" and is dropped. Set `ProofCMS:FormsBaseUrl` (default `ProofCMS:AuthoringBaseUrl`) to the public origin of the host, or route `/forms/*` on your CDN to it so forms post to the site's own domain.
- **Reading them:** `list_form_submissions` and `delete_form_submissions` (Approvers and Admins; the answers are personal data, so every read and delete is audited).

### Content packages

A package is a folder of data (no code) that adds a kind of site in one step: schemas, prompt templates and a theme layer.
First-party packages live in [`packages/`](packages/README.md) and ship inside ProofCMS; others are uploaded as files.
`manage_packages` (Developer) lists, installs, upgrades and uninstalls them, each in one transaction, with `dry_run` to see the
plan first and an audit entry for every change.

A new site starts ready to build: `manage_site` `action=create` installs the starter package (or the built-in packages named in
`packages`; `[]` for none) and puts the person who created it in the site's Authors, Developers and Admins groups. The Approvers
group starts empty, because nobody approves their own change: add someone there before the first publish. Other packages can be
installed on top later; an install is refused only when it would add a schema, prompt or theme name the site already has.

- **starter** (1.1.0) holds the starter schemas (Image, Link, Hero, RichText, Carousel, Source, Testimonial, Form, PostList,
  LandingPage).
  The demo site gets it through the package at bootstrap; any site can install it with `manage_packages action=install name=starter`.
- **Versions:** a minor or patch version may only add; a major version may change or remove schemas, and changes to schemas that
  items use wait for `accept_breaking`. Schemas a major version drops are deprecated, never deleted.
- **Uninstall** is refused while any item uses the package's schemas or another schema places them; it deprecates the schemas,
  switches the prompts off and keeps the theme, so a site using it keeps working. Installing again takes them back.
- Package schemas are site schemas with their own keys; the package record says which package owns which key, and a key the site
  already has is refused. Skills in packages aren't supported yet.

### List blocks

A list block shows other pages: the latest posts, a tag, a category, a series, or the pages under a section. The starter
package's **PostList** is one; any component whose schema says `"x-list": true` works the same way. Authors set a query
(`source`: latest, series, tag, category or children; `schema`, `match`, `order`, `limit`, `show`), and the publish compiler
runs it over published pages only, so drafts never appear, and puts the results in the block's data as `items`
(`url`, `title`, `summary`, `image`, `date`) for the theme to draw. The manifest records which pages hold lists and what they
list (`lists`); publishing, unpublishing or moving a page of that schema, or under that page, republishes them. Paging and
automatic tag pages aren't in this version.

### MCP endpoints, tools and skills

Each role has its own MCP endpoint, so an AI client connected for one job sees a short tool list. All of them use the same
sign-in (OAuth discovery at `/.well-known/oauth-protected-resource/<path>`), and every call is still checked server-side.

| Endpoint | Tools | Skills |
|---|---|---|
| `/author/mcp` | ~30: reading, pages, items, media, blocks, briefs, submit | `page-authoring`, `reusable-content`, `submit-for-review` |
| `/approver/mcp` | ~31: queue, review, comment, approve/reject, publish, rollback, spot checks, forms, proof records | `approve-submissions`, `spot-checks` |
| `/developer/mcp` | ~20: schemas, components, zones, channels | `schemas-and-components`, `channels` |
| `/admin/mcp` | ~32: sites, people, keys, webhooks, review rules, audit, incidents, forms | `site-setup`, `review-rules`, `incident-response` |
| `/auditor/mcp` | 6: proof records, audit log | `check-proof-records` |
| `/mcp` | everything your roles allow (Studio uses it) | the skills of all your roles |
| `/public/mcp/{site}` | read-only, published content, no sign-in | – |

A role endpoint answers 403 if you don't hold that role on any site. `whoami` lists the endpoints you can use.

```bash
claude mcp add --transport http proofcms-author http://localhost:5080/author/mcp
```

**Skills** are `SKILL.md` workflows in `src/ProofCMS.MCP/Skills/<role>/<name>/`, served with the
[MCP Skills extension](https://modelcontextprotocol.io/seps/2640-skills-extension) (SEP-2640): the server declares
`io.modelcontextprotocol/skills`, answers `skills/list` and `skills/get`, and serves each file as a `skill://<role>/<name>/...` resource.
Each endpoint's server instructions point at its skills. Clients without skills support get them as **MCP prompts** too.
VS Code (1.147+) loads them from the server when `chat.agentHost.mcpSkills.enabled` is on: they show up as `/` commands, so
there's no need to copy them into a workspace's `.github/skills`.
To add one, create the folder with a `SKILL.md` (frontmatter `name` = folder name, `description`); a test checks that every tool
a skill names is on its endpoint.

**Prompt templates** (built-in and per site, `manage_prompt_templates`) are MCP prompts as well: built-in ones by key
(e.g. `create-page`), a site's own as `<site>.<key>`, with their `{placeholders}` as arguments. Using one counts the use.

Tools by role (shared reading tools such as `whoami`, `search_content`, `list_content`, `get_item`, `get_schema`, `where_used`, `get_preview` and
`get_activity` are on every endpoint; `find_similar`, `check_draft` and `diff_versions` where they help):

- **Author:** `propose_page`, `create_page`, `propose_content`, `create_item`, `upload_media`, `update_draft`, `edit_blocks` (add, update, move, remove, promote, detach), `open_content_tree`, `open_page`, `open_block_editor`, `open_item_editor`, `move_page`, `set_seo`, `check_draft`, `set_brief`, `submit_for_approval`, `get_review`, `withdraw_submission`, `rerun_review`, `request_schema`, `my_work`, `search_components`
- **Approver:** `approval_queue`, `review_submission`, `comment`, `approve`, `reject`, `publish`, `unpublish`, `rollback`, `publish_status`, `spot_checks`, `spot_check`, `review_record`, `explain_review_check`, `list_form_submissions`, `delete_form_submissions` (also Admin)
- **Developer:** `save_schema_draft`, `promote_schema`, `deprecate_schema`, `schema_requests`, `register_channel`, `validate_contract`, `republish_site`, `list_channels`, `search_components`, `manage_themes`, `manage_packages`
- **Admin:** `get_review_policy`, `set_review_policy`, `review_config` (list, export, propose, dry_run, approve, reject, rollback, try), `review_list`, `review_insights`, `dismiss_review_alert`, `manage_site`, `create_section`, `manage_users`, `manage_groups`, `manage_api_keys`, `manage_prompt_templates`, `manage_webhooks`, `audit_log`, `emergency_unpublish`, `emergency_rollback`

**Editing by hand inside the chat (MCP app views).** `open_block_editor` (one block of a page) and `open_item_editor` (an item's
fields: a page's own fields or a shared item such as a Testimonial) return the schema, the current draft data and how to save.
Both link to `ui://proofcms/editor` through `_meta.ui.resourceUri` (MCP Apps, SEP-1865,
`io.modelcontextprotocol/ui`), so Claude and other hosts that show MCP apps draw Studio's generated form right in the chat. The
author edits and presses **Save**, which calls `edit_blocks` (update) or `update_draft` (merge patch) through the host as the
signed-in author; problems show on the matching field, and the model is told what changed. Nothing is published from the form.
Hosts without apps get the same result as text. The view is one self-contained HTML file (`src/ProofCMS.MCP/Apps/editor.html`,
built from `studio/web/mcp-app` with `npm run build:mcp-app`; CI fails if it's out of date). It needs no network of its own.

The same app has three more screens, for working through a site by hand without Studio (Author and Approver endpoints):

- `open_content_tree`: the site's pages (or reusable content) as a tree, with where each stands (draft, in AI review, awaiting
  approval, live, live with edits). Opening a page goes to the page screen; a reusable item opens in the form editor. **New
  page** and **+** on a page open the new page form, as does `open_content_tree` with `new_page_under`.
- `open_page`: Studio's page editor in one column (title, description, address, each zone's blocks: add, edit, move, remove),
  then **Checks**, **Changes** (against the live version), **Publish** and **Review**. Publish saves the brief and calls
  `submit_for_approval`, so the site's workflow rules decide what happens: AI review, an approver, or publishing on its own when
  every score reaches the bar. Review shows the scores against the bar as they come in, and **Withdraw to draft**.
- The new page form: page type, title, address under the chosen parent, description. **Create draft** calls `create_page`, then
  opens the new page. Nothing is published.

Each button is one ProofCMS tool called through the host as the signed-in person (the app answers Studio's `/api` calls with the
same tools Studio's server uses, in `studio/web/mcp-app/studioFetch.ts`), so permissions, checks and audit are unchanged. Approve,
reject, unpublish and rollback stay in Studio and the Approver tools. A step that needs a passkey says to finish it in Studio.

Renamed in this version: `add_block`/`move_block`/`remove_block`/`promote_block`/`detach_block` → `edit_blocks`;
`review_configs` and `*_review_config` → `review_config`; `list_prompt_templates`/`use_prompt_template` → MCP prompts.

### Delivery (development)

In production a CDN serves the published store directly. For development the MCP host also serves it:

| Endpoint | Returns |
|---|---|
| `GET /delivery/{site}/page?url=/about` | Published page JSON (`proofcms.page/1`), references resolved |
| `GET /delivery/{site}/items/{itemId}` | A shared item's JSON (also what `include` blocks point at) |
| `GET /sites/{site}/llms.txt`, `/llms-full.txt` | llms.txt for AI assistants |
| `POST /public/mcp/{site}` | Public read-only MCP |
| `GET /delivery/{site}/manifest` | Routes → content hashes, redirects, dependencies |
| `GET /sites/{site}/{path}` | Built-in renderer HTML, redirects applied |
| `GET /sites/{site}/_media/{file}` | Published media (the CDN serves it at `/_media/{file}` in production) |
| `GET /preview/{versionId}?exp&sig` | Signed draft preview (noindex) |
| `GET /media/{site}/{file}?exp&sig` | Signed link to an uploaded original, for previews of unpublished media |

Published store layout (`ProofCMS:PublishRoot`): `{site}/objects/{hash}.json`, `{site}/manifests/{snapshot}.json`, `{site}/live.json`, `{site}/redirects.json`, `{site}/sitemap.xml`, `{site}/search-index.json`, `{site}/html/...` (published media in `{site}/html/_media/`).

### Media uploads

`upload_media` takes a file as base64 (JPEG, PNG, GIF, WebP, AVIF or PDF, up to 10 MB) and creates a media item for it, by default with the `Image` schema; pass `item` to put a new file in an existing media item's draft instead. Pages use the item like any media, `{ "image": { "ref": "itm_..." } }`, and it goes through review and approval like other content.

- **Checked by its bytes.** The type comes from the file's first bytes, not its name or the client's content type. SVG is refused (it can carry scripts). Width and height are read from the image and filled in.
- **Named by its content.** The file is stored as `{slug}-{first 16 hex of SHA-256}.{ext}`, e.g. `team-photo-3f2a9c0d1b2e4f56.jpg`, and content refers to it as `media:team-photo-3f2a9c0d1b2e4f56.jpg`. The same bytes uploaded twice are stored once. A `media:` link also works in a Markdown link in rich text, e.g. `[Download the brochure](media:brochure-….pdf)`.
- **Private until published.** Originals live in a media store that visitors can't reach: `media/` beside `PublishRoot` (`ProofCMS:MediaRoot`), or with the S3 target the same bucket under `_uploads/` (outside a CloudFront origin path of `/{site}/html`). Previews show them through signed 30-minute links on the authoring host.
- **Published beside the pages.** Publishing copies each file a live page or item uses to `{site}/html/_media/{file}` and replaces `media:` with its public URL: `PublicBaseUrl` + `/_media/{file}`, or `ProofCMS:Media:PublicBaseUrl` when set (`{site}` is replaced by the site key). A distribution whose origin path is `/{site}/html` therefore serves media with no extra setup. File names change whenever the content does, so on S3 they get the long immutable `Cache-Control` and are never purged.

### Publish to S3 and CloudFront

In production the published store lives in an S3 bucket and CloudFront serves it. Set `ProofCMS:Publish:Target` to `S3` on both the MCP host and the Worker (in Docker: `PROOFCMS_PUBLISH_TARGET=S3` and the other `PROOFCMS_S3_*` / `PROOFCMS_CLOUDFRONT_*` values in `.env`).

```json
"Publish": {
  "Target": "S3",
  "S3": { "Bucket": "my-site-published", "Prefix": "", "Region": "ap-southeast-1" },
  "CloudFront": { "Distributions": [ { "Id": "E2ABCDEF123456", "KeyPrefix": "demo/html" } ], "MaxPathsPerInvalidation": 50 }
}
```

- **Writes.** Every key is one S3 object, and S3 replaces an object atomically, so the live pointer switch stays atomic. Content-addressed keys (`objects/`, `manifests/`) get `Cache-Control: public, max-age=31536000, immutable`; everything else (live pointer, HTML, redirects, sitemap, llms.txt) gets `public, max-age=60, s-maxage=86400` (both configurable as `ImmutableCacheControl` / `MutableCacheControl`).
- **Purge.** After the live pointer switches, ProofCMS creates one CloudFront invalidation per configured distribution for the keys that changed. HTML pages are stored as `.../index.html`, so `/about`, `/about/` and `/about/index.html` are all purged. Over `MaxPathsPerInvalidation` paths it sends one `/*` instead (CloudFront bills paths past 1,000 a month; a wildcard counts as one). A failed purge is logged, not thrown: the publish is already live, and the CDN catches up when its cache expires.
- **`KeyPrefix`** is the part of the store that the distribution serves at its root, i.e. its origin path without the bucket `Prefix`. `demo/html` serves the demo site's pages at `/`; empty serves the whole store (`/demo/html/about/`, `/demo/objects/...`). Add one distribution per site, or one for the JSON delivery API.
- **Credentials** come from the AWS SDK's default chain: `AWS_ACCESS_KEY_ID` / `AWS_SECRET_ACCESS_KEY`, a shared profile (`AWS_PROFILE`), or the EC2 instance / ECS task role. They are never read from appsettings.
- **S3-compatible stores** (MinIO, Cloudflare R2): set `ServiceUrl` (and `ForcePathStyle: true` for MinIO). CloudFront purge is AWS-only.
- **Development delivery** (`/sites/...`, `/delivery/...`) reads through the same target, so it works against the bucket too.
- **Media.** Uploaded originals go to the same bucket under `{Prefix}/_uploads/` (private, `no-store`), and published copies to `{site}/html/_media/` (immutable), so the policy below already covers them. To keep originals in another bucket, set `ProofCMS:Media:S3:Bucket` (and `Prefix`). See [Media uploads](#media-uploads).

IAM policy for the hosts (replace the bucket, account and distribution):

```json
{
  "Version": "2012-10-17",
  "Statement": [
    { "Effect": "Allow", "Action": ["s3:GetObject", "s3:PutObject", "s3:DeleteObject"], "Resource": "arn:aws:s3:::my-site-published/*" },
    { "Effect": "Allow", "Action": "s3:ListBucket", "Resource": "arn:aws:s3:::my-site-published" },
    { "Effect": "Allow", "Action": "cloudfront:CreateInvalidation", "Resource": "arn:aws:cloudfront::123456789012:distribution/E2ABCDEF123456" }
  ]
}
```

`s3:ListBucket` matters: without it S3 answers a missing key with 403 instead of 404, and ProofCMS can't tell "not published yet" from "not allowed".

CloudFront setup for a site's pages: keep the bucket private and give the distribution access with an origin access control (OAC), set the origin path to `/<Prefix>/<site>/html` (or `/<site>/html` without a prefix), and attach this viewer-request CloudFront Function so folder URLs load their `index.html`:

```js
function handler(event) {
  var r = event.request;
  if (r.uri.endsWith('/')) r.uri += 'index.html';
  else if (!r.uri.split('/').pop().includes('.')) r.uri += '/index.html';
  return r;
}
```

Redirects are in `{site}/redirects.json` and are applied by the development host only; at the edge, apply them with CloudFront Functions or your frontend.

**Redirect list.** Old addresses that were never ProofCMS pages (a site you're moving from) go in site settings: `manage_site` `action=update` with `settings: { "redirects": { "/old-post": "/blog/new-post", "/tools/planner": { "to": "https://planner.example.com", "status": 302 } } }`. It's an object, so a merge adds or changes one entry and `{ "/old-post": null }` removes one. Old addresses are paths, matched like page URLs (lower case, no trailing slash, no query); new ones are site paths (which may keep `?query` or `#fragment`) or https URLs; status is 301, 302, 307 or 308 (default 301). Duplicates, loops and self-redirects are refused with each entry named; up to 10,000 entries. Publishing writes them with `move_page`'s 301s (the list wins on the same address), drops any address that is a live page (the page is served), and points every redirect straight at its final address. A published site gets a changed list at once (a publish with no pages); otherwise it goes live with the first publish.

## Sign-on

Passwordless, built on the BCL (no identity packages), in `ProofCMS.Identity` (primitives), `ProofCMS.Services/Auth` (use cases) and `ProofCMS.MCP/Auth` (endpoints and pages):

| | |
|---|---|
| Sign-in | Passkey (WebAuthn, user verification required), or email code **plus** authenticator app (RFC 6238: 30 s, 6 digits, SHA-1, ±1 step, replay blocked), or SSO through your IdP (OpenID Connect: Entra ID, Okta, Google). Optionally enable authenticator-only sign-in below. SSO only signs in people an Admin invited. |
| Enrolment | `manage_users invite` emails a 7-day link → passkey or authenticator QR → 10 recovery codes (hashed, single use). Admin `reset_2fa` removes factors, ends sessions, emails the user and a new invite (audited, flagged). |
| OAuth 2.1 | Authorization code + PKCE (S256 only), dynamic client registration, loopback/https redirects only, consent page. Opaque tokens, hashed, checked on every call: access 30 min; refresh rotates, replay ends the sign-in; refresh stops 24 h after login. |
| Step-up | Publish, approve (every approval, so the proof record can say how the approver confirmed), unpublish, rollback, emergency actions and admin writes (sites, users, groups, keys) need a passkey/authenticator check within 15 min. The tool error links to `/step-up?for=<sign-in>`, naming the sign-in behind the MCP client's token, so confirming in any browser (or after signing in again) reaches that connection; a sign-in in the last 15 minutes confirms it with one press. Only the same person's live sign-in can be named. Dry runs don't need it. |
| Revocation | Deactivating a user or resetting their sign-in ends every session and token at once; group/role changes apply on the next call. |
| Keys | Service keys only (CI, Worker, delivery): one site, ≤ 90 days, can't publish or administer. |
| Site policy | `manage_site` settings `{"auth": {"require": "passkey_or_sso"}}`: roles on that site only count for passkey or SSO sign-ins. |
| Hardening | Lockout after 5 failures (15 min), no account enumeration, CSRF tokens, frame-blocking on sign-in pages, 30 req/min rate limit per address, TOTP secrets encrypted with ASP.NET Data Protection. |

SSO provider (`appsettings.json`, register redirect URI `<Issuer>/login/sso/<Key>/callback` at the IdP):

```json
"Auth": { "Sso": [ { "Key": "entra", "Name": "Microsoft", "Issuer": "https://login.microsoftonline.com/<tenant>/v2.0",
                     "ClientId": "...", "ClientSecret": "...", "AllowedDomains": ["example.com"] } ] }
```

## Solution layout

```
src/
  ProofCMS.Core                   entities, ids, paths/URL rules, JSON hashing and diff — depends on nothing
  ProofCMS.Contracts              published JSON types (page, item, manifest) for channels
  ProofCMS.Repository             IStore / IStoreSession (one transaction) and repository interfaces
  ProofCMS.Repository.PostgreSql  ADO.NET over DbDataSource + SQL migrations (no driver dependency)
  ProofCMS.Schema                 schema lint, content + zone validation, reference extraction
  ProofCMS.Workflow               version state machine, separation of duties, review policy and decision rule
  ProofCMS.Identity               roles → permissions, caller context, API key tokens, TOTP, WebAuthn, PKCE, ID-token checks, QR codes
  ProofCMS.Search.Core            chunker (x-search), ISearchIndexer / ISearchService
  ProofCMS.Search.Db              PostgreSQL full-text + trigram search
  ProofCMS.Search.Vector          pgvector store, local ONNX embedder, Microsoft.Extensions.AI adapter
  ProofCMS.Publishing             compiler, reference resolver, page builder, HTML renderer, IPublishTarget
  ProofCMS.Publishing.FileSystem  development publish target (atomic writes)
  ProofCMS.Publishing.S3          production publish target: S3 bucket + CloudFront purge (AWS SDK)
  ProofCMS.Services               use cases (one class each): Authoring, Review (incl. agent review), Shared, Schemas, Admin, Preview, Runtime
  ProofCMS.AI                     agent review scorer on the Anthropic Messages API (hosts only)
  ProofCMS.MCP                    host: MCP server (official C# SDK), auth, tools by role, preview, dev delivery
  ProofCMS.Worker                 host: outbox → search index, agent review, scheduled publishes
  ProofCMS.Import                 command line: brings TechWayFit CMS posts, series and quizzes in as drafts (see its README)
  Shared/HostComposition.cs      the one place implementations are wired (linked into both hosts)
  Shared/ReviewWorker.cs         runs agent review (linked into both hosts)
studio/                          ProofCMS Studio (TypeScript): Node server on the Claude Agent SDK + React web app
scripts/download-model.sh        fetches the local embedding model
tests/
  ProofCMS.Tests                  unit + end-to-end scenarios over in-memory adapters
  ProofCMS.Architecture.Tests     dependency rules from the design
```

```bash
dotnet test        # unit, scenario and architecture tests
```

## Decisions made while building (worth a look)

- **No EF Core.** Repositories are hand-written SQL over `System.Data.Common.DbDataSource`. Libraries stay driver-free (Npgsql is referenced only by the hosts), queries are explicit, and migrations are plain SQL files applied by `Migrator` under an advisory lock.
- **Own OAuth server, not OpenIddict.** NuGet-free and small: opaque tokens in PostgreSQL mean revocation is a row update, and every call already reads the user and groups. The `Authenticator` is the one place a bearer token becomes a caller.
- **SSO counts as step-up** (the IdP runs its own MFA). SSO-only users re-sign-in to step up, then confirm the linked connection with one press.
- **Step-up follows the link, not the browser.** OAuth tokens belong to the browser sign-in that approved the client, and that browser is often not the one the person opens the step-up link in (an editor's built-in browser, another profile). The link names the token's sign-in, and the check is copied to it (never renewed), so the window stays 15 minutes.
- **Drafts are edited in place until submitted**, then immutable; editing published content starts a new draft. Reference rows are pruned for archived, non-live versions (the `active_reference` rule).
- **Home page** `/` is stored as `/web/index`.
- **Moving live pages** updates the tree and redirects immediately; delivery picks up the new URL on the next `publish` of that page (authors can't publish).
- **Breaking schema changes** need `accept_breaking` on `promote_schema` until `save_migration` lands.

## Not yet built

Edge personalisation (deferred), app and email channels (the registry supports them; v1 ships web only), server-side screenshots returned into MCP chats (Studio captures them in its panel), `save_migration`, `analyse_schema_change` as a separate tool (impact is returned by `save_schema_draft`/`promote_schema`), git commit on promote (`git_ref` column is ready), `create_locale_version`, `seed_test_content`, `set_policy` (use `manage_site` settings), usage/health, a UI for global schemas (it's MCP-only, like the rest), semantic search in the public MCP (it ranks by keywords over published text), the Astro reference renderer.

## Upgrading from LiteCMS

ProofCMS was called LiteCMS until December 2026. What changes for an existing install:

- **Settings keep working.** The hosts still read `LiteCMS:*` (appsettings or `LiteCMS__*` variables), `ConnectionStrings:LiteCMS` and `LITECMS_*`, map them to the ProofCMS names and print one warning at start-up. Docker Compose and Studio fall back from each `PROOFCMS_*` variable to its `LITECMS_*` name, so an old `.env` works. Rename them when convenient; the old names will go in a later release.
- **Database.** The defaults are now database, user and password `proofcms`, and the Compose project is `proofcms`, so `docker compose up` starts a new, empty volume. The old one (`litecms_litecms-pg`) is not touched. To keep its data, copy it across:
  ```bash
  docker run -d --name litecms-old -v litecms_litecms-pg:/var/lib/postgresql/data pgvector/pgvector:pg16
  until docker exec litecms-old pg_isready -U litecms -d litecms; do sleep 1; done
  docker exec litecms-old pg_dump -U litecms --no-owner litecms > litecms.sql && docker rm -f litecms-old
  docker compose up -d postgres   # before the first start of the apps, so the database is still empty
  docker compose exec -T postgres psql -U proofcms proofcms < litecms.sql
  ```
- **MCP clients.** The server now calls itself `proofcms`: re-add it with `claude mcp add --transport http proofcms http://localhost:5080/mcp` (or rename the entry in `.vscode/mcp.json`). Existing sign-ins keep working.
- **Studio** uses new cookie names, so everyone signs in once more.
- **Webhook receivers** now get `X-ProofCMS-Event`, `X-ProofCMS-Delivery` and `X-ProofCMS-Signature` (same format).
- **Published JSON** now says `proofcms.page/1`, `proofcms.item/1` and `proofcms.manifest/1`; objects published from now on carry the new names. Review config exports say `proofcms.review-config/1`.
- **Unchanged on purpose:** the Data Protection application name and purpose (`LiteCMS`, `LiteCMS.Secrets.v1`) and Studio's key-encryption salt, so stored authenticator, webhook and API-key secrets stay readable; personal API keys still start with `lcms_`.

## Configuration

`src/ProofCMS.MCP/appsettings.json` (and the Worker's):

| Key | Default |
|---|---|
| `ConnectionStrings:ProofCMS` | `Host=localhost;Database=proofcms;Username=proofcms;Password=proofcms` |
| `ProofCMS:AuthoringBaseUrl` | `http://localhost:5080` (preview links) |
| `ProofCMS:PublishRoot` | `../../published` |
| `ProofCMS:Publish:Target` | `FileSystem` (`PublishRoot`) or `S3` (see [Publish to S3 and CloudFront](#publish-to-s3-and-cloudfront)) |
| `ProofCMS:Publish:S3:Bucket`, `Prefix`, `Region`, `ServiceUrl`, `ForcePathStyle` | bucket required for `S3`; region from `AWS_REGION` when empty |
| `ProofCMS:Publish:CloudFront:Distributions` | `[]`: `{ "Id", "KeyPrefix" }` per distribution to purge after publishing |
| `ProofCMS:PublicBaseUrl` | canonical/sitemap base; published media is linked at `{PublicBaseUrl}/_media/{file}` |
| `ProofCMS:MediaRoot` | `media` beside `PublishRoot`: uploaded originals with the FileSystem media store |
| `ProofCMS:Media:Store` | the publish target's (`FileSystem` or `S3`) |
| `ProofCMS:Media:S3:Bucket`, `Prefix` | the publish bucket, publish prefix + `_uploads` |
| `ProofCMS:Media:PublicBaseUrl` | unset: where visitors load published media from, `{site}` allowed (e.g. `https://cdn.example.com/_media`) |
| `ProofCMS:Media:MaxBytes` | `10485760` (10 MB) |
| `ProofCMS:PreviewSigningKey` | **change in production** |
| `ProofCMS:Auth:Issuer` | `AuthoringBaseUrl`; passkeys are bound to its host (use the real https host in production) |
| `ProofCMS:Auth:AllowAuthenticatorOnly` | `false`; set to `true` to allow a registered user to sign in using email and an enrolled authenticator code without an emailed code. This is single-factor authentication and is less secure than email plus authenticator. Site policies requiring `passkey_or_sso` still apply. Enrolment still requires an invite; without SMTP its link is written to the MCP log. |
| `ProofCMS:Auth:ExtraOrigins` | other origins allowed to use passkeys |
| `ProofCMS:DataProtectionKeysPath` | `../../.keys`: shared by MCP host and Worker; keep it (it decrypts TOTP and webhook secrets) |
| `ProofCMS:WidelySharedThreshold` | `100`: shared items used by more pages are published once and included |
| `ProofCMS:Webhooks:AllowLocalHttp` | `false` (development: allow http://localhost webhooks) |
| `ProofCMS:Auth:AllowPersonalApiKeys` | `false` (development only) |
| `ProofCMS:Auth:Sso` | SSO providers (see Sign-on) |
| `ProofCMS:Smtp:Host`, `Port`, `UseTls`, `Username`, `Password`, `From` | unset: emails are written to the log |
| `ProofCMS:MigrateOnStart` | `true` |
| `ProofCMS:TextSearchConfig` | `english` |
| `ProofCMS:Embeddings:ModelPath` | `../../models/bge-small-en-v1.5/model.onnx` (`vocab.txt` alongside) |
| `ProofCMS:Embeddings:ModelId` | `bge-small-en-v1.5` (changing it re-embeds in the background) |
| `ProofCMS:Embeddings:Enabled` | `true` (needs model files + pgvector) |
| `ProofCMS:Review:Enabled` | `true` in appsettings and Docker: agent review for sites whose settings don't say (`set_review_policy` wins) |
| `ProofCMS:Review:Provider` or `PROOFCMS_REVIEW_PROVIDER` | `anthropic`. Also `openai`, `azure-openai`, `openai-compatible` (Ollama, LM Studio, vLLM), `custom` (an `IChatClient` the host registers) or `none` |
| `ProofCMS:Review:ApiKey` or `PROOFCMS_REVIEW_API_KEY` | unset: review fails closed (every draft goes to an Approver). An organisation key, not a Studio user's. For `anthropic`, `Review:AnthropicApiKey` and `STUDIO_ANTHROPIC_API_KEY` still work; optional for `openai-compatible` |
| `ProofCMS:Review:Model` or `PROOFCMS_REVIEW_MODEL` | `claude-sonnet-5-5` for `anthropic`; required for other providers (for Azure, the deployment name) |
| `ProofCMS:Review:BaseUrl` or `PROOFCMS_REVIEW_BASE_URL` | the provider's own API; required for `azure-openai` (`https://<resource>.openai.azure.com/openai/v1`) and `openai-compatible` (`http://localhost:11434/v1`) |
| `ProofCMS:Review:JsonMode` | `false`: `openai-compatible` only, asks the server for JSON mode when it supports it |
| `ProofCMS:Review:ModelTimeoutSeconds` | `90` (a slower scorer counts as unavailable) |
| `ProofCMS:Review:RunInMcpHost` | `true` (both the MCP host and the Worker review; a claim stops double work) |
| `ProofCMS:Writer:Provider`, `Writer:ApiKey`, `Writer:Model`, `Writer:BaseUrl` | unset: AI Jobs can be planned but not run. The model AI Jobs write with, with the same values as `Review:*`. Kept apart from the review key on purpose |
| `ProofCMS:Writer:UseReviewModel` | `false`. `true` makes AI Jobs write with the review model's settings instead |

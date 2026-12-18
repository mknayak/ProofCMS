---
name: schemas-and-components
description: Add or change page, content, component and media schemas, zones, nested components (e.g. Link) and conditional fields, safely (draft, impact, promote).
---
# Schemas and components

A component is a schema of kind `component`. Page schemas define zones and which components each zone allows.
Components can also nest inside other components (a Hero's `cta` is a Link). Schemas are JSON Schema plus ProofCMS
extensions; read an existing one with `get_schema` (e.g. Hero, Link) to see the conventions before writing a new one.

## Extensions
- `x-zones` (page schemas): `{ "main": { "allow": ["Hero", "RichText"], "max": 10 } }`.
- `x-ref`: the property holds a reference, `{ "kind": "media" | "page" | "content" }`.
- `x-search`: `title`, `body`, `keyword`, `facet` or `none`.
- `x-extends`: a site schema adds fields or zones to a global one (under a new key), or to a schema one of its packages installed
  (under that schema's own key, so the package's theme keeps working). The base's fields can't be redefined.
- `x-component`: the property holds another component. `{ "x-component": "Link" }` for one; an array with
  `"items": { "x-component": "FormField" }` for a list; `["MessageAction", "RedirectAction"]` for one of several, where the
  data names its choice in `"_component"`. Reuse a component (Link for any link) instead of repeating its fields.
- `x-placement` on a component's root: `zone` (default, pages only), `nested` (only inside other components, like Link) or `both`.
  A zone can't allow a nested-only component.
- `x-when` on a property: it applies only while a sibling has that value, e.g. `{ "kind": "page" }`. Fields whose condition
  doesn't hold are left out when published. `x-required-when` on an object makes fields required under a condition.
- `x-format` on a string property: `plain` (the default, no markup), `rich` (a small Markdown and HTML subset), `link`
  (an https URL, site path, #anchor, mailto: or media: file) or `code` (text kept exactly as written, such as source code or a
  Mermaid diagram, with only control characters refused; themes print it escaped).
- `x-ui`: editor hints (`label`, `placeholder`, `widget`, `group`, `order`, `help`).
- `x-list: true` on a component's root makes it a list block (the starter package's PostList): its `source`, `schema`, `match`,
  `order`, `limit` and `show` fields are a query that runs when the page is published, over published pages only, and its
  `items` are filled in then (so don't declare an `items` property, and don't make it nested-only). Sources: `latest`, `series`,
  `tag`, `category` (pages whose `series`, `tags` or `category` field holds `match`) and `children` (pages under the page at the
  URL in `match`, else under the list's own page). Each item has `url` plus what `show` asks for: `title`, `summary` (the
  page's description, else its `summary` field), `image` (its `image` field) and `date` (its `date` field, else when it went
  live). `order_asc` sorts by a page's `order` field. Publishing, unpublishing or moving a page rebuilds the lists that could
  show it, so a page schema meant for lists should name those fields exactly.
- `x-sequence` on a page schema's root names one of its fields, e.g. `"x-sequence": "series"`. Published pages of the schema
  that share that field's value (the same item, or the same text) form a sequence ordered by their `order` field, then title.
  Each page's published JSON gets `sequence` (`position`, `count`, `previous` and `next` links), which themes read as
  `page.sequence`. Publishing, unpublishing or moving a page rebuilds its neighbours.

## Workflow
1. Start from the need: an author's request (`schema_requests`) or the person's brief. `list_schemas`,
   `get_schema` and `search_components` to reuse what exists.
2. Write the schema and `save_schema_draft` (site, key, name, kind, json). Omit site for a global schema that sites can extend.
   Read the impact report against the current version and explain it.
3. When the person agrees, `promote_schema`. Breaking changes that affect existing items need `accept_breaking: true`:
   only with the person's explicit OK. Promoting a global schema re-applies it to the site schemas that extend it.
4. New component: promote nested components first (saving pins each `x-component` to its promoted version, so it must exist).
   For a zone component, add its key to the page schema's zone allow list (save and promote the page schema).
5. Check rendering: `validate_contract` shows components a channel can't render (see the channels skill).
6. If live pages need recompiling after the change, `republish_site`.
7. Close the author's request: `schema_requests` with `request_id` and a `resolution` (or `declined: true`).

## Rules
- Promoted schemas are immutable; every change is a new draft.
- Changing a nested component (e.g. Link): a compatible change creates new promoted versions of every schema that nests it,
  and of their parents. A breaking change leaves them on the old version and lists them; tell the person which ones.
  Cycles (a component nesting itself) are refused.
- `deprecate_schema` blocks new items while existing ones stay published. Prefer it over breaking changes.
- Use `dry_run: true` when unsure.

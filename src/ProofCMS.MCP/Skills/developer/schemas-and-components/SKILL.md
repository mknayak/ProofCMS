---
name: schemas-and-components
description: Add or change page, content, component and media schemas, page zones and components, safely (draft, impact, promote).
---
# Schemas and components

A component is a schema of kind `component`. Page schemas define zones and which components each zone allows.
Schemas are JSON Schema plus ProofCMS extensions; read an existing one with `get_schema` to see current conventions
(e.g. `x-zones`, `x-ref`, `x-search`, `x-extends`) before writing a new one.

## Workflow
1. Start from the need: an author's request (`schema_requests`) or the person's brief. `list_schemas`,
   `get_schema` and `search_components` to reuse what exists.
2. Write the schema and `save_schema_draft` (site, key, name, kind, json). Omit site for a global schema that sites can extend.
   Read the impact report against the current version and explain it.
3. When the person agrees, `promote_schema`. Breaking changes that affect existing items need `accept_breaking: true`:
   only with the person's explicit OK. Promoting a global schema re-applies it to the site schemas that extend it.
4. New component: after promoting it, add its key to the page schema's zone allow list (save and promote the page schema).
5. Check rendering: `validate_contract` shows components a channel can't render (see the channels skill).
6. If live pages need recompiling after the change, `republish_site`.
7. Close the author's request: `schema_requests` with `request_id` and a `resolution` (or `declined: true`).

## Rules
- Promoted schemas are immutable; every change is a new draft.
- `deprecate_schema` blocks new items while existing ones stay published. Prefer it over breaking changes.
- Use `dry_run: true` when unsure.

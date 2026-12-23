---
name: importing
description: Bring content from another site into ProofCMS with an import package (manifest, one JSON file per item, media files with metadata), check it, import it as drafts, then submit or undo it.
---
# Importing content from another site

ProofCMS imports one format: the **import package** (docs/import-package in the ProofCMS repository, with a JSON Schema and an
example). Getting content out of the old site and into that format is a converter's job, outside ProofCMS: a script, an export, or
you, working from the old site's pages. ProofCMS has nothing specific to any one old site.

## The package
- `import.json`: `format` ("proofcms-import/1"), `name`, optional `source`, `requires` (packages and site-added fields the site must
  have), `defaults.parent_schema` (a page schema for parent pages the importer adds where a URL needs one) and `redirects`.
- `items/**.json`: one page, content item or media item each: `key` (unique; others point at it with `@key`), `type` (page, content,
  media), `schema`, `url` and `title` (pages), `title` or `slug` (content), `description`, `seo`, `brief`, `fields`, `source`, `notes`.
- `media/<file>` with `media/<file>.json` beside it (a media item whose `file` is that file's name).
- References: `{ "ref": "@key" }` for an item in the package, `"itm_…"` or a site path for one already on the site. A plain text field
  that must hold an id (a Post list's `match`) takes `{ "$id": "@key" }`.
- A page zone holds blocks, `{ "html": "…" }`, `{ "markdown": "…" }` or a string (HTML if it starts with a tag, otherwise Markdown).
  Images in a body must be files in `media/` (`<img src="media/x.png">`, `![alt](media/x.png)`).

## Steps
1. Check what the site has: `get_schema` for each schema the content needs. Write fields exactly as the site's schemas define them.
2. `import_package` with `action=validate` (site, `files` or `zip_base64`). Read `markdown`: problems with the package first, then each
   item to fix. Fix them and validate again. Nothing is written by validate.
3. When it is clean, show the person the summary (how many pages, which already exist) and ask before `action=import`. The import is
   all or nothing: any problem and nothing is written. Every item is a draft. Give the person the `batch_id`.
4. `action=submit` with the batch, after the person says so. On a Lite site the drafts publish as they are submitted; on a Proof site
   they go to review or an Approver. `only_published_before=true` leaves what was a draft on the old site as a draft.
5. To take an import back: `action=undo` with `dry_run=true` first, then without. It removes only drafts nobody has published or
   changed, and frees their URLs so the package can be imported again.

import_package is a Developer tool; writing and submitting drafts also needs the Author role on the site.

A package passed inline has to fit in one call; for a large one (many images), ask the person to use Studio's Import screen.
Never invent content the old site didn't have; say in an item's `notes` what you changed or left out.

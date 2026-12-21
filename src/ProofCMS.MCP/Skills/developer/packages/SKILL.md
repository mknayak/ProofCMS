---
name: packages
description: Install, upgrade or remove a content package (schemas, prompt templates and a theme layer shipped together), or build your own.
---
# Content packages

A package adds a kind of site in one step: its schemas, prompt templates and a theme layer. Packages are data only (JSON,
Liquid and Markdown). Built-in packages ship with ProofCMS; others are sent as files. Installing, upgrading and uninstalling need
the Developer role on the site.

## Steps

1. `manage_packages` action=`list` (site): what the site has installed and the built-in packages, with any newer version.
2. Run the change with `dry_run=true` first and show the person the plan: which schemas are added or updated, which change
   breaks items, which prompts and theme versions are added.
3. Run it again without `dry_run` once they agree. Either the whole package changes or nothing does.
4. A theme layer is stored as a site theme named after the package. It isn't used until someone activates it with
   `manage_themes` (preview first).

## Files

| Path | What it is |
| --- | --- |
| `package.json` | `{ "name": "blog", "version": "1.0.0", "description": "...", "requires": { "features": ["schemas", "prompts", "site-themes", "post-list"], "packages": { "starter": "1.1.0" } }, "schemas": ["Author", "BlogPost"], "theme": { "extends": "default" } }` |
| `schemas/{Key}.json` | `{ "name": "Blog post", "kind": "page", "schema": { ...JSON Schema... } }`, one per key in `schemas`, listed in install order (components before the schemas that nest them) |
| `prompts/{key}.md` | Optional front matter (`title`, `roles` such as `author, developer`, `starter: true`, `sort`), then the prompt text (up to 4000 characters) |
| `theme/...` | A theme layer: `components/{Type}.liquid`, `snippets/...`, `assets/...`. `theme.json` is made for you (named after the package, extending `theme.extends` or `default`). `theme.extends` may name a required package, e.g. `blog`, to build on its layer at its latest version |
| `README.md` | Notes for people; not installed |

## Rules

- Names: 2 to 40 lower-case letters, digits and hyphens. Versions: `major.minor.patch`.
- Schema keys stay as they are (`BlogPost`, not `blog/BlogPost`). A key the site already has, a global schema's key, or a key
  another package owns is refused: rename it in the package.
- `requires.packages` names other packages the site must already have, each with the lowest version that will do. Install
  and upgrade are refused until they are there, and those packages can't be uninstalled while this one needs them. Reuse their
  schemas (the blog package uses starter's Image, Link, RichText and PostList) rather than repeating them.
- A minor or patch version may only add (new schemas, new optional fields, new zones). Removing a field or schema, changing a
  type or making a field required needs a new major version, and if items use the schema, `accept_breaking=true` after the person
  has seen the plan.
- A site adds its own fields to a package's schema by saving it under the same key with `"x-extends"` naming that key, e.g.
  `save_schema_draft` key `BlogPost` with `{ "x-extends": "BlogPost", "properties": { "reading_time": { "type": "integer" } } }`.
  The package's fields can't be redefined. The key stays the same, so the package's theme and lists keep working, and an upgrade
  puts the site's fields back on top of the new version. An upgrade that adds a field the site already added is refused: rename
  or remove the site's field first.
- Uninstall is refused while items use the package's schemas or another schema places them. It deprecates the schemas (they are
  kept), switches the prompts off and keeps the theme. Installing again takes them back.
- `skills/` folders aren't supported yet (the blog package's `blogging` skill ships with ProofCMS instead), and
  `requires.proofcms` isn't checked yet.

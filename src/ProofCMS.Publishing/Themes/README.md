# Themes

A theme is a folder of [Liquid](https://shopify.github.io/liquid/) templates that turns a published page into HTML.
ProofCMS renders them with [Fluid](https://github.com/sebastienros/fluid). The built-in themes live in this folder and
are embedded in `ProofCMS.Publishing`; `default` is today's built-in look.

A site picks its theme in its settings: `{ "theme": { "name": "default" } }`. With no name, or a name no theme has,
the site gets `default`.

## Site themes

A site can also have its own themes, stored in the database (`site_theme`) and managed with the `manage_themes` tool
(Developer or Admin): `validate`, `upload` (each upload with new files is a new, unchangeable version), `preview` (a
signed link that renders one page with a version) and `activate` (sets `{ "theme": { "name", "version" } }` and
republishes the site). A site theme may extend a built-in theme or another of the site's own themes, which it follows at that
theme's latest version (up to four site themes deep), so a package's theme layer can build on a required package's layer. `SiteThemes.ForSiteAsync` picks a site's theme;
`ThemeFiles.Check` holds the rules an upload must pass.

## Files

| File | What it renders |
| --- | --- |
| `theme.json` | `name`, an optional `description`, and an optional `extends` (a parent theme) |
| `layout.liquid` | The whole page |
| `block.liquid` | The wrapper around each block; the component's HTML is in `content` |
| `components/{Type}.liquid` | One component type, such as `Hero` |
| `components/{Type}.{variant}.liquid` | That type when an editor picks the variant |
| `components/_generic.liquid` | Any type the theme has no template for |
| `snippets/{name}.liquid` | Partials for `{% render 'name' %}` |

A component's template is looked up as `{Type}.{variant}`, then `{Type}`, in the theme and then its parent, then
`_generic`. A theme that `extends` another only needs the files it changes. A theme must have (itself or through its
parent) `layout.liquid`, `block.liquid` and `components/_generic.liquid`, and every template must parse, or the theme
fails to load.

## Assets

Files under `assets/` (css, js, svg, woff, woff2, png, ico; binary ones stored as base64) are published with the site at
`/assets/theme/{name}/{hash}/{path}`, where the hash is taken from all of the theme's files. Link them with
`{{ 'site.css' | asset_url }}`; a path the theme (or its parent) doesn't have gives nil. Previews link to signed
`/theme-assets/...` URLs instead, so unpublished themes stay private.

One final newline is dropped from every template and theme.json, so a template can end with a newline without adding one to the output.

## What templates see

- `site`: `key`, `name`, `accent`, `nav`, `footer`, `settings`
- `page`: `url`, `locale`, `schema`, `title`, `description`, `canonical`, `og`, `structured_data`, `fields`, `zones`, `has_hero`,
  `has_includes`, `block_types` (the component types on the page, e.g. to load a script only where a Diagram is), and `sequence`
  (`position`, `count`, `previous` and `next` with `url` and `title`) when the page schema has `x-sequence`
- `block`: `id`, `type`, `schema`, `source`, `item_id`, `include`, `variant`, `css`, `variant_class`
- `data`: the block's fields (in component templates)
- `render`: `preview`, `used_forms`, `forms_base` (the origin a published page posts to ProofCMS at, for forms and quiz checks; empty means the page's own origin)

## Tags and filters

- `{% zone "main" %}` renders the blocks of a zone.
- `{% component data.cta %}` renders a nested component (an object with `_component`) with its own template.
- `str`, `img`, `link_to: "class"`, `href`, `new_tab`, `rich`, `markdown`, `objects`, `entries`, `form` and `asset_url`
  are ProofCMS filters; see `ThemeRenderer.CreateOptions`. Liquid's standard filters work too.

Output is HTML-escaped by default. Filters that build HTML (`img`, `link_to`, `rich`, `markdown`) return it ready to
print; use `raw` only for HTML you trust.

## Tests

`tests/ProofCMS.Tests/Themes` renders a set of pages with the default theme and compares them byte for byte with the
HTML the C# renderer produced before the theme replaced it (`Golden/*.html`).

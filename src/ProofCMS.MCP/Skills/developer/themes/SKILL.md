---
name: themes
description: Build a site's own theme (Liquid templates, CSS and fonts), upload it, preview pages in it and switch the site to it.
---
# Site themes

A theme turns published pages into HTML. Every site can use a built-in theme (`default`, ...) or one of its own, stored
in ProofCMS. Only Developers and Admins of the site can manage themes, because a theme's scripts run on the public site.

## Files

Send a theme as an object of path → content:

| Path | What it is |
| --- | --- |
| `theme.json` | `{ "name": "acme", "description": "...", "extends": "default" }` |
| `layout.liquid` | The whole page |
| `block.liquid` | The wrapper around each block |
| `components/{Type}.liquid`, `components/{Type}.{variant}.liquid` | One component type, or one of its variants |
| `components/_generic.liquid` | Any type without a template |
| `snippets/{name}.liquid` | Partials for `{% render 'name' %}` |
| `assets/...` | css, js and svg as text; woff, woff2, png and ico as base64 |

- The name is lower-case letters, digits and hyphens, and can't be a built-in theme's name.
- `extends` names a built-in theme or another of the site's own themes (followed at its latest version, up to four deep, and
  never back to itself). A theme that extends one only needs the files it changes; templates are looked up in the theme, then
  its parent, then `_generic`.
- Link an asset with `{{ 'site.css' | asset_url }}` (the path under `assets/`). Published pages get
  `/assets/theme/{name}/{hash}/site.css`; the hash changes with every new version, so browsers never see stale files.
  Inside a stylesheet, relative links (`url(fonts/inter.woff2)`) work.
- Limits: 300 files, 512 KB per file, 5 MB in all.

The variables, tags and filters templates can use are the same as the built-in themes' (`site`, `page`, `block`,
`data`, `{% zone %}`, `{% component %}`, `img`, `link_to`, `rich`, ...).

A list block's template (`components/PostList.liquid`) gets the published pages in `data.items`: each has `url` and, as the
block's `show` asks, `title`, `summary`, `image` and `date` (ISO text; `{{ post.date | date: "%B %-d, %Y" }}` formats it).
`data.items` is empty when nothing matches yet, so say so rather than drawing an empty list.

## Steps

1. `manage_themes` action=`list` (site): the built-in themes, the site's themes and versions, and which is active.
2. action=`validate` (site, files): problems (fix these) and warnings (unknown theme.json keys, links to missing assets).
3. action=`upload` (site, files): stores the files as the theme's next version. The site doesn't change. Uploading the
   same files again is a no-op.
4. action=`preview` (site, name, version?, page): a signed link that shows the page's latest draft in that version.
   Check the pages that matter (home, an article, a form) before going on.
5. action=`activate` (site, name, version?): switches the site and republishes every live page, so it changes all at
   once. Try it with `dry_run` first to see how many pages change; the real call needs a recent sign-in (step-up).
   Leaving out `version` picks the latest version. To go back, activate the earlier version or a built-in theme.

Once a theme adds a component template, `register_channel` can map components to it on the web channel.

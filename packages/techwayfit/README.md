# techwayfit

TechWayFit's developer lessons, on top of the [learning](../learning/) package (1.0.0 or later), which needs [blog](../blog/).
Quiz pages, the quiz prompt and answer checking come from learning.

Prompts: "Write a TechWayFit lesson" (authors) and "Add reading time and quiz links to blog posts" (developers).

Version 1.0.0 owned Quiz itself. A site with 1.0.0 installed can't move to 2.0.0 in place, because learning can't install while
techwayfit owns Quiz and techwayfit 2.0.0 needs learning. Install 2.0.0 on a site that doesn't have 1.0.0.

## Reading time and the quiz link

These two go on the blog package's BlogPost, which another package can't change: the blog package owns it, and a package is
refused if it ships a schema key another package has. So they are the site's own fields on top of BlogPost (`x-extends`), which
the blog package keeps when it is upgraded. Run the developer prompt once after installing, or save this as BlogPost:

```json
{ "x-extends": "BlogPost", "properties": {
  "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
  "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }
```

The theme draws both when a post has them and leaves them out when it doesn't, so it works before the fields exist.

## Theme

The theme layer (`techwayfit`) extends the learning package's theme layer (which extends the blog package's). Since 2.1.0 it
carries TechWayFit's own look, from the "Redesign TechwayFit" design: DM Sans, Space Grotesk and IBM Plex Mono (from Google Fonts),
an ink and periwinkle palette with cobalt buttons, and these parts:

- `layout.liquid`: the learning layout inside a new page frame: an ink header with the brand mark, the nav and an optional
  call to action, a menu that folds into a button on phones, a full-width hero band, and an ink footer. It keeps every
  render of the learning layout (post, quiz link, series nav, author, quiz page, zones, scripts), so keep the two in step.
- `components/Hero.liquid`: the dark hero. A title of two sentences ("Build better. Code it right.") puts the second on its
  own line in the accent; with no hero image, a code editor picture stands in.
- `components/PostList.liquid`: article cards in a three-column grid, with a patterned panel where a page has no picture.
- `components/CodeBlock.liquid`: the blog's code block in an editor frame with the language on top.
- `snippets/post-meta.liquid`: the blog's post meta line with "N min read".
- `assets/techwayfit.css`: the design's tokens (`--twf-*`) and the styles for all of the above, plus posts, callouts, tables,
  the quiz link (as a dark "Test yourself" panel) and quiz pages (dark question cards with lettered options).

The theme sets `--accent` to TechWayFit's cobalt, so the site's accent setting doesn't change its look.

Two optional site settings fill parts of the frame, next to `layout.nav` and `layout.footer`:

```json
{ "layout": { "cta": { "label": "Start learning", "url": "/blogs" },
              "footer_nav": [ { "label": "About", "url": "/about-us" }, { "label": "Privacy", "url": "/privacy-policy" } ] } }
```

A site uses the theme once a developer activates it with `manage_themes`, and again after an upgrade, to pick up the new
version. The learning and blog themes must still be on the site, because this one builds on them at their latest versions.

Content isn't part of the package: posts and quizzes are pages, brought in with an [import package](../../docs/import-package/README.md) once the package is installed.

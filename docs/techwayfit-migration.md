# Moving techwayfit.com onto ProofCMS

This is the plan for moving techwayfit.com from its current CMS onto ProofCMS. It is based on a read-only look at the
live site's content through the TechWayFit CMS MCP server on 15 December 2026. Nothing on TechWayFit was changed.

The short answer: the move is feasible. The content is well structured, but ProofCMS needs six things it doesn't
have yet before the site can move without losing anything. They are listed under [What ProofCMS needs](#what-proofcms-needs),
in the order they should be built.

## What techwayfit.com has today

| Kind | Count | Notes |
| --- | --- | --- |
| Blog posts | about 90 | 2 are empty drafts. One author ("Tech Buddy"). Fields: category, tags (a JSON array), reading time, sort order, short description, SEO fields |
| Series (blog groups) | 9, including "Ungrouped" | Each has a description. Posts are ordered by `sortOrder` |
| Pages | 12 | Home, About, Contact, Privacy, Terms, Founder profile, the blog portal, Learn (draft), the project planner tool and 3 landing pages |
| Quizzes | 13 | Questions are already structured: `{ question, options[], correctIndex, explanation }`. Each quiz is linked to a series |
| Categories | 6 | Security, Design Principles, Design Patterns, General, Developer Wisdom, Generative AI |
| Tags | 23 | |
| Media | 50+ | Blog images (png, webp), the site's CSS and JS, logos, and one zip attachment |

Series and post counts:

| Series | Posts (approx.) | URL shape today |
| --- | --- | --- |
| Design Patterns in Practice | 22 | `/blogs/design-patterns-in-practice/design-patterns/{slug}` (one post uses `.../design-patterns-in-practice/...`) |
| Demystify AI for Developers | 16 | `/blogs/demystify-ai-for-developer/{slug}` (one is under `.../generative-ai/{slug}`) |
| AI for .NET developers (Python for AI) | 15 | `/blogs/ai-for-net/{slug}` |
| Developer 101 | 10 | `/blogs/developer-101/developer-101/{slug}` |
| Design Principles | 9 | `/blogs/design-principles/design-principles/{slug}` |
| Secure by Design | 8 | `/blogs/secure-by-design/secure-by-design/{slug}` |
| Responsible AI | 7 | `/responsible-ai/{slug}` (no `/blogs` prefix) |
| Developer Wisdom | 5 | `/blogs/developer-wisdom/developer-wisdom/{slug}` |

### What the content is made of

Blog bodies are HTML. Besides headings, paragraphs and lists, they use:

- a table of contents heading (`h2.toc-title`)
- code blocks with a language class, some with highlight.js `<span>`s already baked in
- Mermaid diagrams (`pre.mermaid`)
- tables (`table.table`)
- callouts (`div.tw-callout`) and Bootstrap alerts (`div.alert ...`)
- "Key takeaways" boxes (`div.tw-takeaways` or `div.takeaways`)
- an `<article>` wrapper
- inline images

Pages are mostly raw HTML with `tw-*` classes. The home page also has:

- a template include for the latest 3 posts (`{{ include 'component-latest-blogs' }}`)
- a mini quiz written as an inline `<script>`
- testimonials written into the HTML
- links to series pages and to `/quizs`

The blog portal (`/blogs`) has no content of its own; a template lists the series and posts. Contact uses
`twf-contact.js`, posts use `twf-comments.js`, and the project planner is a single-page browser app that keeps its
data in `localStorage`.

SEO is thin: most posts have no meta title, meta description or focus keyword, and many have no primary image. Some
short descriptions contain HTML (`<code>`).

## How it maps onto ProofCMS

| TechWayFit | ProofCMS |
| --- | --- |
| Blog post | A page with a new `BlogPost` page schema. Fields: `summary`, `category`, `tags[]`, `reading_time`, `series` (ref), `order`, `hero` (Image ref). Zones: `body` |
| Blog group (series) | A `Series` content item (title, description, slug) plus a series index page |
| Quiz | A `Quiz` component or content item with the same question shape, rendered by the theme |
| Category, tag | Enum or keyword fields with `x-search: facet`, plus generated listing pages |
| Author | A field on `BlogPost` for now (there is one author) |
| SEO fields | `set_seo` on each page; missing ones filled in during the move |
| Pages (About, Privacy, Terms, Founder) | `LandingPage` pages built from `RichText` and the new blocks |
| Home page | A `LandingPage` with `Hero`, a new `LatestPosts` block, `Testimonial` refs and a `Quiz` block |
| Contact page | A page with the existing `Form` component |
| Images | `upload_media` into `Image` items, with alt text |
| Site CSS and JS | A `techwayfit` theme in `src/ProofCMS.Publishing/Themes` |

## What ProofCMS needs

These are listed in build order. Each would be its own pull request.

### 1. Blog body components

**Why:** `RichText` allows only `p, h2-h4, ul, ol, li, a, strong, em, blockquote, code, pre, br`, with no attributes
except `href`. Tables, code languages, diagrams, callouts and images in posts would be lost.

**What:** new starter components, each with a default theme template and a Studio and MCP app form for free from the
schema:

| Component | Fields |
| --- | --- |
| `CodeBlock` | `language` (enum), `code` (plain, up to 20,000), `caption` |
| `Table` | `caption`, `header[]`, `rows[][]` (plain or rich cells) |
| `Diagram` | `kind` (`mermaid`), `source`, `caption`; the theme loads Mermaid only on pages that use it |
| `Callout` | `tone` (info, tip, warning, danger), `title`, `body` (rich) |
| `Takeaways` | `title`, `items[]` |
| `Figure` | `image` (Image ref), `caption` |

The table of contents is generated by the theme from the `RichText` headings, so it isn't stored.

**Size:** medium. Mostly schema JSON, Liquid templates and golden-file tests.

### 2. HTML-to-blocks importer

**Why:** about 90 posts need converting, and doing it by hand through chat would be slow and inconsistent.

**What:** a command-line tool (`scripts/import-techwayfit` or a `ProofCMS.Import` project) that:

1. reads an export of posts, series, quizzes and pages (JSON, saved from the TechWayFit MCP read tools);
2. splits each body into blocks: runs of plain prose become `RichText`, and each table, code block, diagram, callout,
   takeaways box and image becomes its own block;
3. strips highlight.js `<span>`s and the `<article>` wrapper, and maps `alert-*` classes to `Callout` tones;
4. downloads images, uploads them with `upload_media` and points blocks at the new items;
5. creates each page through ProofCMS's own MCP tools (`create_page`, `edit_blocks`, `set_seo`) so validation,
   versioning and review all apply;
6. writes a report per post of anything it couldn't map, so nothing is dropped silently.

It must be safe to run twice: it looks a post up by its old URL before creating it.

**Size:** large. This is the biggest piece of work.

### 3. Listing blocks

**Why:** the theme today only sees the page being rendered and the site's nav. The home page's "latest 3 posts",
each series page, the blog portal, and tag and category pages all need lists of other pages.

**What:** a `PostList` component (`source`: latest, series, tag or category; `filter`; `limit`; `order`) that the
`PublishCompiler` resolves at publish time from the search index, and a theme template for it. Pages that hold a list
are republished when a page they list changes.

**Size:** large. It touches publishing and needs a dependency rule for republishing.

### 4. Redirect import

**Why:** today a redirect only comes from `move_page`. Moving onto clean URLs (or even keeping today's) needs a set
of old-to-new 301s, including `/responsible-ai/...` and the doubled-segment addresses.

**What:** a `redirects` list in site settings (from, to, status), written by `manage_site`, merged with `move_page`
redirects in the publish manifest, and checked for loops and for clashes with live page URLs.

**Size:** small.

### 5. Attachments

**Why:** one post has a zip attachment, and ProofCMS stores images and PDFs only.

**What:** either allow `zip` in `Media.cs` as a download-only type (never inline, served with
`Content-Disposition: attachment`), or host that one file outside ProofCMS and link to it. One file doesn't justify a
new type, so the second is suggested.

**Size:** small.

### 6. TechWayFit theme and interactive parts

**Why:** the site's look and its interactive pieces live in CSS and JS that ProofCMS doesn't know about.

**What:** a `techwayfit` theme that `extends` `default`:

- `layout.liquid` with the site's header, footer and CSS;
- templates for the new components above;
- a `Quiz` template plus a small script (the quiz data is already structured);
- the contact page through the `Form` component, so submissions land in ProofCMS;
- comments: keep `twf-comments.js` as is, loaded on `BlogPost` pages;
- the project planner: keep it as a static file outside ProofCMS and link to it, since it is an app, not content.

**Size:** medium.

## URLs

Today's URLs are inconsistent: most series repeat their name (`/blogs/developer-101/developer-101/...`) and Responsible
AI has no `/blogs` prefix. There are two ways to go:

1. **Keep every URL as it is.** No redirects needed and no search ranking risk, but the doubled segments stay.
2. **Move to one shape, `/blogs/{series}/{slug}`,** with a 301 from every old URL. Cleaner, at the cost of a short
   dip in search traffic while the redirects are picked up.

Option 2 is suggested, since the redirect import (item 4) is needed anyway and the site is still small. The quiz URLs
(`/blogs/design-principles/srp` style) and `/quizs` would move to `/quizzes/{slug}` the same way.

## Steps for the move itself

1. Build items 1 to 6 above, each as its own pull request.
2. Export TechWayFit's content with the read-only MCP tools into a local folder outside the repo, since it includes
   unpublished drafts.
3. Run the importer against a staging ProofCMS site and read its report.
4. Fix what didn't map, by hand through the MCP app editors or by improving the importer.
5. Fill in missing SEO titles and descriptions while each post is in review.
6. Compare a sample of old and new pages side by side, including diagrams, code and tables.
7. Publish the staging site, load the redirects, and check every old URL returns a 301 to a live page.
8. Point techwayfit.com at the ProofCMS output, and keep the old CMS read-only for a few weeks as a fallback.

## Decisions for Manas

- Clean URLs (option 2) or keep today's?
- Comments: keep the current script, or move to something else?
- Mermaid: render in the browser (simplest), or to SVG at publish time (faster pages, more work)?
- The zip attachment: host it outside ProofCMS, or add zip as a download type?
- Approval: should imported posts go through review one by one, or be approved in one batch after the side-by-side check?

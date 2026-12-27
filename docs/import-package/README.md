# ProofCMS import package (format 1)

An **import package** brings content from any other site into a ProofCMS site. ProofCMS defines the format and owns one
generic importer. Getting content out of the old site and into this format is a **converter's** job, outside ProofCMS: a
script, an export from the old CMS, or an AI tool working from the old site's pages. The importer checks every item
against the site's installed schemas before it writes anything, so a converter that gets something wrong (by hand or by AI)
gets a report, never half an import.

Nothing here is specific to one site. A converter for TechWayFit (or any other site) lives outside ProofCMS.

```
my-import/                     (a folder, or the same files in a .zip)
  import.json                  the manifest
  items/                       one JSON file per page or content item (any names, any sub-folders)
    posts/llms-explained.json
    series/demystify-ai.json
  media/                       each image or file, with its metadata JSON beside it
    llm-diagram.webp
    llm-diagram.webp.json
```

[`import-package.schema.json`](import-package.schema.json) is the JSON Schema for both file kinds, and [`example/`](example/)
is a small complete package (a series page, a series, an author, an image, three posts with a body as blocks, as HTML and as Markdown, and a quiz).

## The manifest: `import.json`

```json
{
  "format": "proofcms-import/1",
  "name": "techwayfit-2026-12-23",
  "source": { "name": "TechWayFit CMS", "url": "https://techwayfit.com", "exported_at": "2026-12-23T08:00:00Z" },
  "requires": { "packages": { "blog": "1.0.0", "learning": "1.0.0" }, "fields": { "BlogPost": ["reading_time"] } },
  "defaults": { "parent_schema": "BlogIndex", "locale": "en" },
  "redirects": [ { "from": "/blog/old-name", "to": "/blogs/new-name" } ]
}
```

| Key | Required | Meaning |
| --- | --- | --- |
| `format` | yes | `proofcms-import/1`. A later format raises the number; the importer refuses one it doesn't know. |
| `name` | yes | A name for this import, shown in reports and in undo. |
| `source` | no | Where the content came from. Shown in reports, proof records and the audit log. |
| `requires.packages` | no | Content packages (and lowest versions) the site must have. The dry run says which are missing. |
| `requires.fields` | no | Site-added fields a schema must have (e.g. `reading_time` on BlogPost). |
| `defaults.parent_schema` | no | If a page's URL needs a parent page that neither the site nor the package has, the importer adds one of this page schema, listing the pages under it. Leave it out and such a page fails instead. |
| `defaults.locale` | no | Locale of every item that doesn't set its own (default: the site's). |
| `redirects` | no | Old addresses that aren't pages any more, `{ from, to, status? }` (301 unless 302, 307 or 308). Added to the site's redirect list. |

## An item: `items/**/*.json`

```json
{
  "key": "post/llms-explained-simply",
  "type": "page",
  "schema": "BlogPost",
  "url": "/blogs/demystify-ai-for-developer/generative-ai/llms-explained-simply",
  "title": "LLMs Explained Simply",
  "description": "What an LLM really is: a next-token predictor …",
  "seo": { "og:image": "https://techwayfit.com/assets/llms.webp" },
  "brief": { "purpose": "…", "key_points": ["…"] },
  "fields": {
    "summary": "What an LLM really is …",
    "series": { "ref": "@series/demystify-ai" },
    "order": 2,
    "author": { "ref": "@author/tech-buddy" },
    "tags": ["GenAI"],
    "zones": { "body": [
      { "type": "RichText", "inline": { "body": "<h2>What it is</h2><p>…</p>" } },
      { "type": "CodeBlock", "inline": { "language": "python", "code": "print('hi')" } },
      { "type": "Figure", "inline": { "image": { "ref": "@image/llm-diagram" }, "caption": "…" } }
    ] }
  },
  "source": { "id": "61ADCE04561F4D9088C36A60A5A9D837", "url": "https://techwayfit.com/blogs/…", "status": "Published" },
  "notes": ["a YouTube embed was left out"]
}
```

| Key | For | Meaning |
| --- | --- | --- |
| `key` | all | Unique in the package: letters, digits, `/ - _ .`. Other items point at it with `@key`; reports name the item by it. |
| `type` | all | `page`, `content` (reusable items under Data, e.g. Series, Author) or `media` (e.g. Image). |
| `schema` | all | The schema key on the site (`BlogPost`, `Series`, `Image`, …). |
| `url` | page | The page's address. Keep the old one and links keep working. Lower case, `-` between words, at most 7 levels. |
| `title` | page, and the name of content and media | The page title, or the item's name in Data. |
| `slug` | content, media | Its last path segment under `/data/{schema}/` (default: made from the title). |
| `description`, `seo`, `brief` | page | Meta description; `og:*` tags and `structured_data`; the brief AI review scores against. |
| `fields` | all | The item's fields as the schema defines them. For pages, `zones` holds each zone's content as blocks, HTML or Markdown (see [Page bodies](#page-bodies)). |
| `file` | media | The file's name, in the same folder as the metadata JSON. Becomes the media item's `url` once stored. |
| `source` | all | The old id, address and status. Reports list it, so you know what was live before. |
| `notes` | all | What the converter changed or left out. Reports repeat them next to the item. |

### References

Anywhere a schema field takes a reference (`{ "ref": … }`), the value may be:

- `"@key"`: another item in this package;
- `"itm_…"`: an item already on the site;
- a site path such as `"/data/author/tech-buddy"` or a page URL such as `"/about"`: an item already on the site.

Where a plain text field must hold another item's id (a Post list's `match` for a series), write `{ "$id": "@series/demystify-ai" }`;
the importer replaces it with the id.

The importer works out the order itself: what an item points at is created first, and a page's parent before the page.
A loop of references is fine (a Series item and its series page point at each other): the importer creates both, then fills
in the second link.

### Page bodies

A zone holds one of three things, and the importer tells them apart:

| Zone value | Example | What the importer does |
| --- | --- | --- |
| A list of blocks | `[ { "type": "RichText", "inline": { "body": "…" } }, … ]` | Uses them as written and gives them ids. |
| `{ "html": "…" }` | `{ "html": "<h2>Why</h2><p>…</p><pre><code class=\"language-csharp\">…</code></pre>" }` | Converts the HTML to blocks. |
| `{ "markdown": "…" }` | `{ "markdown": "## Why\n\n…\n\n```csharp\n…\n```" }` | Converts the Markdown to blocks. |
| A plain string | `"<p>…</p>"` or `"## Why\n…"` | Reads it as HTML when it starts with a tag, otherwise as Markdown, and converts it. |

HTML and Markdown both become the same blocks: RichText per h2 section, CodeBlock (the language from `language-…` or the
code fence), Diagram (`pre.mermaid` or a `mermaid` fence), Table, Figure for images, and, from HTML, Callout and Takeaways
(`callout`, `alert`, `takeaways` boxes). Scripts, styles, buttons and embedded frames are left out, and the report names each.
Images in a body (`<img src="media/x.png">` or `![alt](media/x.png)`) must be files in the package's `media/` folder; any
other image is left out and named in the report.

Blocks are the most exact: a converter that writes them keeps callouts, takeaways and diagrams as the author meant them.
HTML or Markdown is easier to produce, by a script or an AI tool, and the importer's checks catch anything that doesn't fit.

### Media

Each file sits in `media/` (sub-folders are fine) with a metadata JSON beside it, named after the file plus `.json`:

```
media/srp-diagram.png
media/srp-diagram.png.json
```

```json
{
  "key": "image/srp-diagram",
  "type": "media",
  "schema": "Image",
  "title": "SRP diagram",
  "file": "srp-diagram.png",
  "fields": { "alt": "A class split into a report writer and a repository", "credit": "Example blog" },
  "source": { "url": "https://blog.example.com/assets/srp-diagram.png" }
}
```

The importer stores the file in ProofCMS's media library (checked by its bytes: JPEG, PNG, GIF, WebP, AVIF or PDF), then
creates the media item with `url` pointing at it and width and height filled in. Pages point at it with `{ "ref": "@image/srp-diagram" }`.
Nothing is downloaded during an import: a package carries every file it uses.

## What the importer does

| Step | Over | What happens |
| --- | --- | --- |
| Validate (dry run) | Studio, MCP | Reads the package, checks its files' shape, then every item against the site's installed schemas, zones, content rules, references, URLs, media files and `requires`. Makes every write in one transaction and rolls it back. Returns a report. |
| Import | same | The same writes, kept only when **nothing failed**: one problem and nothing is written. Every item is a **draft**; nothing is published. A page whose address already exists on the site, or a content or media item already at its `/data` path, is left as it is, so a run can be repeated (after fixing a problem, or after an undo). The import is stored as a **batch** with its report. |
| Submit | same | Submits the batch's drafts in the order they were made, which puts what an item links to first. On Lite they publish as they go; on Proof they go to review or an Approver. `only_published_before` submits only what was published on the old site (`source.status`). |
| Undo | same | Archives the batch's drafts and frees their URLs, except anything published, edited or linked from other content since. |

Reports list every item: created, already there, or to fix with the reasons, plus the converter's notes.

Redirects from `import.json` are added to the site's list when the person importing is an Admin of the site (after the usual
confirm-it's-you check); they go live with the next publish. Otherwise the report says so, and an Admin can import the package
again (everything already there is kept) or add them with `manage_site`.

Two ways in, both for Developers who are also Authors on the site (the import writes drafts):

- **Studio**, **Import** in the menu: pick the .zip, read the check's report, then Import, and later Submit or Undo from the list of
  imports. The file goes straight to ProofCMS, not through a model.
- **MCP**, `import_package`: `validate`, `import`, `submit`, `undo`, `list`, `status`, taking the package as `files` (path → content:
  JSON as objects or text, media as base64) or `zip_base64`. Claude can build and check a small package this way, item by item; for
  a large one, use Studio.

## Try it on a local ProofCMS

The [`example/`](example/) package works on any site with the blog and learning packages and two extra fields on Blog post. On
Windows (PowerShell), from the repository folder:

1. As a Developer, `manage_packages` with `action=install` for `blog` and `learning`, then save this as Blog post, the site's own
   fields on top of the blog package's (`x-extends`):

   ```json
   { "x-extends": "BlogPost", "properties": {
     "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
     "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }
   ```
2. Make sure your user is in the site's Developers and Authors groups (Studio, Admin > Users and roles).
3. Zip the example: `Compress-Archive -Path docs\import-package\example\* -DestinationPath $env:TEMP\example.zip -Force`.
4. In Studio, open **Import**, pick the .zip and press **Check**. The report lists 9 items to create (5 pages, a series, an author, an
   image and the /blogs page the importer adds) and one redirect. Press **Import as drafts**, then **Submit** on the import in the list.
   **Undo** takes it back while nobody has changed the drafts.

From Claude Code or another MCP client connected to `/developer/mcp`, ask it to read the skill `importing` and validate the example
folder with `import_package`.

## Limits

A package of up to 2,000 items in one transaction, each file within the site's media size limit (`ProofCMS:Media:MaxBytes`,
10 MB by default). A package travels in one request, so through Studio or MCP the .zip can be about 20 MB (ProofCMS takes requests
of up to 30 MB, and base64 adds a third). Larger moves go in several packages; references to items from an earlier package use
their site path or id.

## Decided

1. **Page bodies:** blocks, HTML or Markdown; the importer tells them apart and converts HTML and Markdown to blocks.
2. **Converters:** outside ProofCMS. ProofCMS holds the format and the generic importer, and nothing specific to one site.
3. **Media:** a package carries its files, each with a metadata JSON beside it. Imports never download.
4. **All or nothing:** an import with any problem writes nothing, so a site never holds half a package.

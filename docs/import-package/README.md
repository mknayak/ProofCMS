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
| `key` | all | Unique in the package: letters, digits, `/ - _ .`. Other items point at it with `@key`. Undo and re-runs find the item by it. |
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
| Validate (dry run) | Studio, MCP, command line | Reads the package, checks it against the JSON Schema, the site's installed schemas, zones, content rules, references, URLs, media files and `requires`. Makes every write in one transaction and rolls it back. Writes a report. |
| Import | same | The same writes, committed. Every item is a **draft**; nothing is published. An item whose `key` was imported before, or whose URL is taken, is left as it is, so a run can be repeated. |
| Submit | same | Submits the import's drafts in reference order. On Lite they publish as they go; on Proof they go to review or an Approver. |
| Undo | same | Archives the drafts the import created and frees their URLs, except anything published, edited or linked from other content since. |

Reports list every item: created, already there, or not brought in with the reasons, plus the converter's notes.

Upload paths:

- **Studio**, Admin > Import: upload the .zip, read the dry-run report, then Import, Submit or Undo.
- **MCP**, `import_package` (Developer): `validate`, `import`, `submit`, `undo`, `status`, taking an uploaded package's id or a
  small package inline. Claude can build and check a package this way, item by item.
- **Command line**, for large packages on the server: `proofcms import <package.zip> --site … --dry-run`.

## Limits

A package of up to 2,000 items and 500 MB of media in one transaction, each file within the site's media size limit
(`ProofCMS:Media:MaxBytes`, 10 MB by default). Larger moves go in several packages; references to items from an earlier
package use their site path or id.

## Decided

1. **Page bodies:** blocks, HTML or Markdown; the importer tells them apart and converts HTML and Markdown to blocks.
2. **Converters:** outside ProofCMS. ProofCMS holds the format and the generic importer, and nothing specific to one site.
3. **Media:** a package carries its files, each with a metadata JSON beside it. Imports never download.

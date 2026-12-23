# ProofCMS import package (draft 1, for review)

An **import package** brings content from any other site into a ProofCMS site. ProofCMS defines the format and owns one
generic importer. Getting content out of the old site and into this format is a **converter's** job, outside ProofCMS: a
script, an export from the old CMS, or an AI tool working from the old site's pages. The importer checks every item
against the site's installed schemas before it writes anything, so a converter that gets something wrong (by hand or by AI)
gets a report, never half an import.

Nothing here is TechWayFit-specific. TechWayFit is the first converter.

```
my-import/                     (a folder, or the same files in a .zip)
  import.json                  the manifest
  items/                       one JSON file per item (any names, any sub-folders)
    posts/llms-explained.json
    series/demystify-ai.json
  media/                       files that media items point at (optional)
    llm-diagram.webp
```

[`import-package.schema.json`](import-package.schema.json) is the JSON Schema for both file kinds, and [`example/`](example/)
is a small complete package (a series page, a series, an author, an image, two posts and a quiz).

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
| `fields` | all | The item's fields exactly as the schema defines them; for pages, `zones` holds the blocks. The importer gives blocks their ids. |
| `file` | media | A path under `media/`, or an `https://` address the importer downloads. Becomes the media item's `url`. |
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

### HTML in a package (proposal: see decision 1 below)

A zone may hold `{ "html": "<p>…</p>" }` in place of blocks. The importer turns it into the zone's blocks with its built-in
converter: RichText per h2 section, CodeBlock, Diagram (`pre.mermaid`), Table, Callout, Takeaways and Figure (images become
media items). Anything it leaves out goes in the report. A converter can then copy an old CMS's HTML across without knowing
ProofCMS's blocks, and a converter that does know them (or an AI tool) can write blocks directly.

## What the importer does

| Step | Over | What happens |
| --- | --- | --- |
| Validate (dry run) | Studio, MCP, command line | Reads the package, checks it against the JSON Schema, the site's installed schemas, zones, content rules, references, URLs and `requires`. Makes every write in one transaction and rolls it back. Writes a report. |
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

A package of up to 2,000 items and 500 MB of media in one transaction. Larger moves go in several packages; references to
items from an earlier package use their site path or id.

## Decisions for review

1. **HTML in packages.** I suggest allowing `{ "html": … }` in zones and keeping the HTML-to-blocks converter (already
   written and tested on 94 TechWayFit posts) in ProofCMS as a generic part of the importer. The alternative is blocks only,
   with every converter (or AI tool) doing that work itself.
2. **Where the TechWayFit converter lives.** It reads TechWayFit CMS and writes a package; it doesn't belong in ProofCMS. I
   suggest the TechWayFit site's own repository, next to the techwayfit content package. Which repository is that?
3. **Media.** Packages may carry files under `media/` or name `https://` addresses for the importer to download. Downloading
   is convenient but reaches out from your server; carrying files keeps the import self-contained.

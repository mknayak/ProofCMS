# proofcms-import: bring TechWayFit into ProofCMS

`proofcms-import` copies TechWayFit CMS's posts, series and quizzes into a ProofCMS site as **drafts**, at their **old URLs**,
so links keep working. It never publishes on its own and never changes TechWayFit CMS (it only reads it).

| Command | What it does |
| --- | --- |
| `export` | Reads every series, post and quiz from TechWayFit CMS's MCP endpoint into a folder. Signs in through your browser, as Claude does. |
| `plan` | Dry run: checks every page against the site (schemas, blocks, links, URLs) and writes a report. Writes nothing. |
| `run` | The same, and writes the drafts. Its JSON report is the undo list. Running it again skips what is already there. |
| `submit` | Submits a run's drafts in the order their links need. On a Lite site each one publishes as it goes. |
| `undo` | Removes what a run created, except anything published, edited or linked from other content since. |

`plan`, `run`, `submit` and `undo` talk to the ProofCMS database directly, like the Worker, so run them on the machine where
ProofCMS runs and give them the same settings (`--config`).

## How TechWayFit maps to ProofCMS

| TechWayFit CMS | ProofCMS |
| --- | --- |
| Blog group (series) | A **Series** item (title, slug, description) and a **Blog index** page at the group's link that lists the series in order. "Ungrouped" gets an index page but no series. |
| Blog | A **Blog post** page at the blog's link (draft), title and summary, series and **order**, author, category, tags. |
| Blog `sortOrder` | Order 1, 2, 3 … within the series, in TechWayFit's order (ProofCMS starts at 1, TechWayFit at 0). |
| Blog HTML | Body blocks: **RichText** per h2 section (tags without attributes), **CodeBlock** (language from `language-…`; tabbed C#/Python code keeps the tab name as caption), **Diagram** (`pre.mermaid`), **Table**, **Callout** (`tw-callout`, `callout`, `alert`; tip, warning and danger tones), **Takeaways** (`tw-takeaways`, `takeaways`), **Figure** for images. |
| Images (`/assets/…`) | **Image** media items. They point at `--media-base` (e.g. https://techwayfit.com); with `--copy-media` the file is downloaded and stored in ProofCMS, so the page no longer needs the old site. |
| `readingTime` ("6 min") | `reading_time` 6, when the site has the techwayfit package's post fields (see below). |
| `metaDescription` (or `shortDescription`) | The page's meta description. |
| `ogImage` | `og:image`. A `metaTitle` that differs from the title becomes `og:title`. |
| `author` | An **Author** item per name, shared by every post. |
| Quiz | A **Quiz** page at the quiz's link, linked to its series; questions, options, right answer (`correctIndex` → `correct_index`) and explanation. |
| Brief | Purpose from the summary and key points from the h2 headings, so AI review has something to score against later. |

Left out, and named in the report each time: scripts, styles, buttons, iframes (the report gives the video address),
`canonicalUrl` (ProofCMS writes its own), `noIndex`, `focusKeyword`, links that aren't https or a site path (the words stay),
and anything over a field's limit (shortened, and said so). TechWayFit links quizzes to series, not posts, so a post's quiz
link stays empty. Angle brackets in plain text (a table cell saying `List<T>`) are kept with an invisible word joiner so the
field doesn't read them as markup.

Parent pages that TechWayFit's URLs need but don't have (for example `/blogs` or `/blogs/secure-by-design/secure-by-design`)
are added as Blog index pages that list the pages under them. The report lists each one.

## Try it on your machine (Windows)

You need the .NET 10 SDK, PostgreSQL with your ProofCMS database, and ProofCMS's MCP host and Worker set up as usual. Run the
commands from the root of the ProofCMS repository in PowerShell. Below, `C:\deploy\proofcms\mcp\appsettings.json` stands for
your MCP host's settings file, and `you@example.com` for the email you sign in to ProofCMS with.

**1. Back up the database.** Undo exists, but a backup is the simplest way back:

```powershell
pg_dump -U proofcms -d proofcms -F c -f C:\backups\proofcms-before-twf.dump
```

**2. Make a trial site** (ask Claude, connected to ProofCMS, or use Studio's Admin screens):

- Create a site, for example `twf-trial`, with `manage_site` (action create). Switch it to the **Lite** edition, so submitting a
  page publishes it and you can see the rendered site straight away.
- Install the packages **blog**, **learning** and **techwayfit** with `manage_packages` (dry run first), as a Developer.
- Run the techwayfit prompt **"Add reading time and quiz links to blog posts"**, which adds `reading_time` and `quiz` to Blog post.
- Activate the `techwayfit` theme with `manage_themes`.
- Optional: turn AI review off on the trial site (`set_review_policy` with `enabled: false`). With a review model connected,
  Lite asks it for advice on each page you submit, and that costs tokens for about a hundred pages.

**3. Export from TechWayFit CMS.** Use the TechWayFit CMS MCP address from your Claude connector settings:

```powershell
dotnet run --project src\ProofCMS.Import -- export --twf-url https://<your TechWayFit CMS>/mcp --out C:\twf-export
```

A browser window opens to sign in to TechWayFit CMS. If your server takes an API key or token instead, add
`--token <token>` or `--header "X-Api-Key: <key>"`. The folder gets `groups\<series>\…` (one `.html` and one `.meta.json` per
post) and `quizzes\`.

**4. Dry run:**

```powershell
dotnet run --project src\ProofCMS.Import -- plan --from C:\twf-export --site twf-trial --as you@example.com `
  --media-base https://techwayfit.com --config C:\deploy\proofcms\mcp\appsettings.json --report C:\twf-reports
```

It prints the totals and writes `plan-twf-trial-<time>.md`. Read **Not brought in** (fix these in TechWayFit CMS or ask for
an importer change, then export and plan again) and **Brought in with changes to check**. Exit code 3 means at least one page
can't be brought in.

**5. Import:** the same command with `run` instead of `plan`. Add `--copy-media` to store the images in ProofCMS:

```powershell
dotnet run --project src\ProofCMS.Import -- run --from C:\twf-export --site twf-trial --as you@example.com `
  --media-base https://techwayfit.com --copy-media --config C:\deploy\proofcms\mcp\appsettings.json --report C:\twf-reports
```

Keep the `import-twf-trial-<time>.json` it writes: `submit` and `undo` need it.

**6. Check the drafts in Studio.** Open the trial site: **All content** lists the posts and quizzes as drafts. Open a post and
check the blocks, the series and order, the author and tags, then its preview. Open a quiz and check the questions and the
right answers. The Worker has to be running for search to find the new drafts.

**7. Check the rendered site.** Publish the trial in link order (images and authors, index pages, series, posts, quizzes):

```powershell
dotnet run --project src\ProofCMS.Import -- submit --report-file C:\twf-reports\import-twf-trial-<time>.json `
  --as you@example.com --config C:\deploy\proofcms\mcp\appsettings.json
```

Then open the site (`ProofCMS:PublicBaseUrl` in your settings) and check `/blogs`, a series page such as
`/blogs/design-patterns-in-practice`, a few posts (previous and next links, reading time, code, diagrams) and a quiz page.
On a Proof-edition site the pages go to review or to an Approver instead; approve them in the order the submit report lists.

**8. Undo** (a dry run first, then for real):

```powershell
dotnet run --project src\ProofCMS.Import -- undo --report-file C:\twf-reports\import-twf-trial-<time>.json `
  --as you@example.com --config C:\deploy\proofcms\mcp\appsettings.json --dry-run
dotnet run --project src\ProofCMS.Import -- undo --report-file C:\twf-reports\import-twf-trial-<time>.json `
  --as you@example.com --config C:\deploy\proofcms\mcp\appsettings.json
```

Undo archives the drafts the run created and frees their URLs, so you can fix something and import again. It keeps anything
that was published, edited or submitted since, or that other content links to, and says why (`--force` removes edited
drafts too). To go back completely, restore the backup instead:

```powershell
pg_restore -U proofcms -d proofcms --clean C:\backups\proofcms-before-twf.dump
```

## Settings

`--config` can be given more than once (for example `appsettings.json` and then `appsettings.Production.json`). Environment
variables override files, as for the MCP host (`ConnectionStrings__ProofCMS`, `ProofCMS__MediaRoot` and so on). Relative paths
in the settings are read from the first settings file's folder, so images go to the same media folder the MCP host serves.
Without `--config`, the tool uses its own `appsettings.json` (local development defaults).

## Other sources

Only `TechWayFit.cs` knows TechWayFit's export format. `HtmlBlocks` (HTML to blocks), `BlogImport` (writing),
`ImportSubmit` and `ImportUndo` live in `ProofCMS.Services/Import` and take an `ImportBundle`, so another blog's importer only
needs a reader that fills one.

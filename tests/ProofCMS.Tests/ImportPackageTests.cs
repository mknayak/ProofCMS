using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;
using ProofCMS.Services;
using ProofCMS.Services.Authoring;
using ProofCMS.Services.Import;
using ProofCMS.Services.Packages;
using ProofCMS.Services.Schemas;
using ProofCMS.Tests.Support;
using Xunit;
using static ProofCMS.Tests.Support.TestCms;

namespace ProofCMS.Tests;

/// <summary>
/// The import package and its one importer: HTML and Markdown become blocks that pass the content rules, the reader checks the
/// package's shape, validate writes nothing, import writes drafts all or nothing with references resolved, a second run keeps what is
/// there, submit publishes in link order, and undo takes a batch back.
/// </summary>
public class ImportPackageTests
{
    // ---- HTML to blocks

    [Fact]
    public void Html_becomes_sections_code_callouts_takeaways_tables_and_diagrams()
    {
        const string html = """
            <p>Two developers ask a model the same thing.</p>
            <div class="tw-callout tip"><div class="ic">💡</div><div class="ct"><strong>The short version</strong><p>A prompt is a <em>contract</em>.</p></div></div>
            <h2 class="toc-title">What a good prompt contains</h2>
            <ul><li><strong>The task.</strong> Say it plainly.</li><li>Context <span class="x">it can't know</span>.</li></ul>
            <pre><code class="language-python">def f(x: list[str]) -&gt; None:
                <span class="hljs-keyword">return</span> List<string>()
            # a comment</code></pre>
            <div class="table-responsive"><table class="table"><thead><tr><th>Option</th><th>Cost</th></tr></thead>
              <tbody><tr><td>Prompting</td><td><b>Low</b></td></tr><tr><td>Fine-tuning</td><td>High</td></tr></tbody></table></div>
            <pre class="mermaid">flowchart LR
              A --> B</pre>
            <script>alert(1)</script>
            <h2>Wrap up</h2>
            <p>See the <a href="/blogs/next" class="btn">next post</a> or <a href="http://old.example.com">this</a>.</p>
            <div class="tw-takeaways"><h3>Key Takeaways</h3><ul><li>Prompts are specs.</li><li>Test them.</li></ul></div>
            """;
        var body = HtmlBlocks.Convert(html);
        var types = body.Blocks.Select(b => b["type"]!.ToString()).ToList();
        Assert.Equal(["RichText", "Callout", "RichText", "CodeBlock", "Table", "Diagram", "RichText", "Takeaways"], types);
        Assert.Equal(["b1", "b2", "b3", "b4", "b5", "b6", "b7", "b8"], body.Blocks.Select(b => b["id"]!.ToString()));

        var callout = body.Blocks[1]["inline"]!;
        Assert.Equal("tip", callout["tone"]!.ToString());
        Assert.Equal("The short version", callout["title"]!.ToString());
        Assert.Equal("<p>A prompt is a <em>contract</em>.</p>", callout["body"]!.ToString());

        var section = body.Blocks[2]["inline"]!["body"]!.ToString();
        Assert.StartsWith("<h2>What a good prompt contains</h2><ul><li><strong>The task.</strong> Say it plainly.</li>", section);
        Assert.DoesNotContain("class", section);
        Assert.Equal(["What a good prompt contains", "Wrap up"], body.Headings);

        var code = body.Blocks[3]["inline"]!;
        Assert.Equal("python", code["language"]!.ToString());
        Assert.Contains("def f(x: list[str]) -> None:", code["code"]!.ToString());
        Assert.Contains("return List<string>()", code["code"]!.ToString());   // a raw generic stays as written

        var table = body.Blocks[4]["inline"]!;
        Assert.Equal(["Option", "Cost"], table["header"]!.AsArray().Select(h => h!.ToString()));
        Assert.Equal("Low", table["rows"]![0]![1]!.ToString());
        Assert.Equal("flowchart LR\n  A --> B", body.Blocks[5]["inline"]!["source"]!.ToString().Replace("              ", "  "));

        var last = body.Blocks[6]["inline"]!["body"]!.ToString();
        Assert.Contains("<a href=\"/blogs/next\">next post</a>", last);
        Assert.Contains("or this.", last);                                     // an http link keeps its words, not the link
        Assert.Equal(["Prompts are specs.", "Test them."], body.Blocks[7]["inline"]!["items"]!.AsArray().Select(i => i!.ToString()));
        Assert.Equal("Key Takeaways", body.Blocks[7]["inline"]!["title"]!.ToString());

        Assert.Contains(body.Notes, n => n.Contains("<script> left out"));
        Assert.Contains(body.Notes, n => n.Contains("http://old.example.com"));
        foreach (var b in body.Blocks.Where(b => b["type"]!.ToString() is "RichText"))
            Assert.Empty(ProofCMS.Schema.ContentFormats.CheckRich(b["inline"]!["body"]!.ToString()));
    }

    [Fact]
    public void Images_become_figures_and_odd_markup_is_unwrapped()
    {
        var body = HtmlBlocks.Convert("""
            <h1>Old title</h1>
            <p>Intro <img src="/assets/a.webp" alt="Flow diagram" class="img-fluid"> text</p>
            <figure><img src="https://cdn.test/b.png"><figcaption>The <b>B</b> view</figcaption></figure>
            <h5 class="card-title">Small heading</h5>
            <p># not a heading and [x](y) not a link</p>
            <details><summary>More</summary><p>Hidden text</p></details>
            <iframe src="https://www.youtube.com/embed/abc"></iframe>
            """);
        Assert.Equal(["RichText", "Figure", "Figure", "RichText"], body.Blocks.Select(b => b["type"]!.ToString()));
        Assert.Equal(new FoundImage("/assets/a.webp", "Flow diagram", null), body.Images["b2"]);
        Assert.Equal("The B view", body.Images["b3"].Caption);
        Assert.Equal("The B view", body.Blocks[2]["inline"]!["caption"]!.ToString());
        var first = body.Blocks[0]["inline"]!["body"]!.ToString();
        Assert.Equal("<h2>Old title</h2><p>Intro text</p>", first.Replace("  ", " "));
        var rest = body.Blocks[3]["inline"]!["body"]!.ToString();
        Assert.Contains("<h4>Small heading</h4>", rest);
        Assert.Contains("<p><strong>More</strong></p><p>Hidden text</p>", rest);
        Assert.Contains(body.Notes, n => n.Contains("youtube.com/embed/abc"));
        foreach (var b in body.Blocks.Where(b => b["type"]!.ToString() is "RichText"))
            Assert.Empty(ProofCMS.Schema.ContentFormats.CheckRich(b["inline"]!["body"]!.ToString()));
    }

    [Fact]
    public void Tabbed_code_keeps_each_tab_label_as_the_caption()
    {
        var body = HtmlBlocks.Convert("""
            <div class="code-tabs"><div class="tab-buttons"><button class="active">C#</button><button>Python</button></div>
              <div class="tab-content active"><pre><code class="language-csharp">var x = 1;</code></pre></div>
              <div class="tab-content"><pre><code class="language-python">x = 1</code></pre></div></div>
            """);
        Assert.Equal([("csharp", "C#"), ("python", "Python")],
            body.Blocks.Select(b => (b["inline"]!["language"]!.ToString(), b["inline"]!["caption"]!.ToString())));
        Assert.Empty(body.Notes);
    }


    // ---- Markdown to blocks

    [Fact]
    public void Markdown_becomes_the_same_blocks_as_html()
    {
        var body = MarkdownHtml.ToBlocks("""
            Intro with **bold**, *em*, `List<string>` and a [link](/blogs/next).

            > [!TIP]
            > Keep prompts **short**.

            ## Steps

            1. First
               - nested *one*
               - nested two
            2. Second

            ```csharp
            var x = new List<string>(); // # not a heading
            ```

            ```mermaid
            flowchart LR
              A --> B
            ```

            | Option | Cost |
            | --- | ---: |
            | Prompting | `Low` |
            | Fine-tuning | High \| very |

            ![A diagram](media/d.png "The flow")

            > Quoted words.

            ---

            Text with List<string> in it and a < b.
            """);
        Assert.Equal(["RichText", "Callout", "RichText", "CodeBlock", "Diagram", "Table", "Figure", "RichText", "RichText"], body.Blocks.Select(b => b["type"]!.ToString()));
        var intro = body.Blocks[0]["inline"]!["body"]!.ToString();
        Assert.Equal("<p>Intro with <strong>bold</strong>, <em>em</em>, <code>List&lt;string&gt;</code> and a <a href=\"/blogs/next\">link</a>.</p>", intro);
        Assert.Equal("tip", body.Blocks[1]["inline"]!["tone"]!.ToString());
        Assert.Equal("Tip", body.Blocks[1]["inline"]!["title"]!.ToString());
        Assert.Equal("<p>Keep prompts <strong>short</strong>.</p>", body.Blocks[1]["inline"]!["body"]!.ToString());
        Assert.Equal("<h2>Steps</h2><ol><li>First<ul><li>nested <em>one</em></li><li>nested two</li></ul></li><li>Second</li></ol>",
            body.Blocks[2]["inline"]!["body"]!.ToString());
        Assert.Equal("csharp", body.Blocks[3]["inline"]!["language"]!.ToString());
        Assert.Equal("var x = new List<string>(); // # not a heading", body.Blocks[3]["inline"]!["code"]!.ToString());
        Assert.Equal("flowchart LR\n  A --> B", body.Blocks[4]["inline"]!["source"]!.ToString());
        Assert.Equal(["Option", "Cost"], body.Blocks[5]["inline"]!["header"]!.AsArray().Select(h => h!.ToString()));
        Assert.Equal("High | very", body.Blocks[5]["inline"]!["rows"]![1]![1]!.ToString());
        Assert.Equal(new FoundImage("media/d.png", "A diagram", "The flow"), body.Images["b7"]);
        Assert.Equal("<blockquote><p>Quoted words.</p></blockquote>", body.Blocks[7]["inline"]!["body"]!.ToString());   // a rule ends the section
        Assert.Equal("<p>Text with List&lt;string> in it and a &lt; b.</p>", body.Blocks[8]["inline"]!["body"]!.ToString());
        foreach (var b in body.Blocks.Where(b => b["type"]!.ToString() is "RichText"))
            Assert.Empty(ProofCMS.Schema.ContentFormats.CheckRich(b["inline"]!["body"]!.ToString()));
    }

    [Fact]
    public void A_markdown_h1_becomes_an_h2_and_loose_lists_keep_their_paragraphs()
    {
        var html = MarkdownHtml.ToHtml("# Title\n\n- one\n\n- two\n\n  more of two\n\nAfter.\n\n    indented code\n");
        Assert.Equal("<h1>Title</h1>\n<ul><li><p>one</p></li><li><p>two</p>\n<p>more of two</p></li></ul>\n<p>After.</p>\n<pre><code>indented code</code></pre>\n", html);
        Assert.Equal("RichText", MarkdownHtml.ToBlocks("# Title").Blocks.Single()["type"]!.ToString());
        Assert.Equal("<h2>Title</h2>", MarkdownHtml.ToBlocks("# Title").Blocks.Single()["inline"]!["body"]!.ToString());
    }

    // ---- reading a package

    private static string ExampleFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "docs", "import-package", "example");
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException("docs/import-package/example");
    }

    private static Dictionary<string, byte[]> ExampleFiles() =>
        Directory.EnumerateFiles(ExampleFolder(), "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(ExampleFolder(), f).Replace('\\', '/'), File.ReadAllBytes);

    private static void Edit(Dictionary<string, byte[]> files, string path, Action<JsonObject> change)
    {
        var o = JsonNode.Parse(files[path])!.AsObject();
        change(o);
        files[path] = Encoding.UTF8.GetBytes(o.ToJsonString());
    }

    [Fact]
    public void The_example_package_reads_cleanly_from_a_folder_and_from_a_zip()
    {
        var package = ImportPackage.FromFolder(ExampleFolder());
        Assert.Empty(package.Problems);
        Assert.Equal("example-design-principles", package.Name);
        Assert.Equal("Example blog, https://blog.example.com", package.Source);
        Assert.Equal(8, package.Items.Count);
        Assert.Equal("BlogIndex", package.ParentSchema);
        Assert.Equal(("/solid", "/blogs/design-principles", 301), package.Redirects.Single());
        var image = package.Items.Single(i => i.Type == "media");
        Assert.Equal("media/srp-diagram.png", image.FilePath);
        Assert.NotNull(package.File("media/srp-diagram.png"));

        using var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (path, bytes) in ExampleFiles())
            {
                using var entry = archive.CreateEntry("my-export/" + path).Open();
                entry.Write(bytes);
            }
        var zipped = ImportPackage.FromZip(zip.ToArray());
        Assert.Empty(zipped.Problems);
        Assert.Equal(package.Items.Select(i => i.Key), zipped.Items.Select(i => i.Key));
    }

    [Fact]
    public void The_reader_names_each_problem_with_its_file()
    {
        var files = ExampleFiles();
        Edit(files, "import.json", o => { o["format"] = "proofcms-import/9"; o["extra"] = true; });
        Edit(files, "items/posts/ocp.json", o => o["key"] = "post/srp");
        Edit(files, "items/posts/dip.json", o => { o["url"] = "/Blogs/DIP"; o["slug"] = "dip"; });
        files.Remove("media/srp-diagram.png.json");
        files["../outside.json"] = "{}"u8.ToArray();
        files["items/broken.json"] = "{ not json"u8.ToArray();
        var package = ImportPackage.Read(files);
        Assert.Contains(package.Problems, p => p.Contains("format \"proofcms-import/9\""));
        Assert.Contains(package.Problems, p => p.Contains("unknown key \"extra\""));
        Assert.Contains(package.Problems, p => p.StartsWith("items/posts/srp.json") && p.Contains("also used by items/posts/ocp.json"));
        Assert.Contains(package.Problems, p => p.StartsWith("items/posts/dip.json: url"));
        Assert.Contains(package.Problems, p => p.StartsWith("items/posts/dip.json") && p.Contains("leave out \"slug\""));
        Assert.Contains(package.Problems, p => p.Contains("media/srp-diagram.png has no metadata file"));
        Assert.Contains(package.Problems, p => p.StartsWith("../outside.json"));
        Assert.Contains(package.Problems, p => p.StartsWith("items/broken.json: not valid JSON"));
    }

    // ---- validate, import, re-run

    /// <summary>The site's own fields on BlogPost that TechWayFit's posts carry: reading time and a link to the post's quiz.</summary>
    private const string PostFields = """
        { "x-extends": "BlogPost", "properties": {
          "reading_time": { "type": "integer", "minimum": 1, "maximum": 600, "description": "Minutes to read" },
          "quiz": { "type": "object", "x-ref": { "kind": "page", "schema": "Quiz" }, "x-ui": { "label": "Quiz" }, "description": "The quiz page for this post, if it has one" } } }
        """;

    private static async Task<TestCms> CmsReadyForBlogsAsync()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        foreach (var p in new[] { "blog", "learning" })
            await packages.InstallAsync(cms.Admin, "demo", p, null, WriteOptions.Default);
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "BlogPost", "Blog post", "page", J(PostFields)), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "BlogPost"), WriteOptions.Default);
        return cms;
    }

    private static Task<ImportReport> ImportAsync(TestCms cms, bool dryRun, Dictionary<string, byte[]>? files = null) =>
        new PackageImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", ImportPackage.Read(files ?? ExampleFiles()), dryRun);

    private static async Task<JsonObject> DraftAsync(TestCms cms, string path)
    {
        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        var tree = path.StartsWith("/data/", StringComparison.Ordinal) ? path : Paths.UrlToTreePath(path);
        var item = await s.Items.GetByPathAsync(site!.Id, tree) ?? throw new InvalidOperationException(path);
        var v = await s.Versions.GetAsync(item.LatestVersionId!);
        return new JsonObject { ["item"] = item.Id, ["state"] = v!.State.ToString(), ["fields"] = J(v.Fields), ["meta"] = J(v.Meta), ["brief"] = J(v.Brief) };
    }

    private static string Why(ImportReport r) => string.Join("\n", r.Problems.Concat(r.Entries.Where(e => e.Outcome == "failed").Select(e => $"{e.Key}: {string.Join("; ", e.Notes)}")));

    [Fact]
    public async Task Validate_checks_every_item_and_writes_nothing()
    {
        var cms = await CmsReadyForBlogsAsync();
        var plan = await ImportAsync(cms, dryRun: true);
        Assert.False(plan.HasProblems, Why(plan));
        Assert.False(plan.Committed);
        Assert.Equal("", plan.BatchId);
        Assert.Equal(5, plan.Count("would_create", "page"));
        Assert.Equal(2, plan.Count("would_create", "content"));
        Assert.Equal(1, plan.Count("would_create", "media"));
        Assert.Equal("/blogs", plan.Entries.Single(e => e.Kind == "parent").Url);
        Assert.Contains(plan.Notes, n => n.Contains("1 redirect would be added"));
        Assert.Contains("Would create", plan.ToMarkdown());

        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs"));
        Assert.Empty(await s.Imports.ListAsync(site.Id, 10));
    }

    [Fact]
    public async Task Import_writes_drafts_with_references_bodies_and_media_and_a_second_run_keeps_them()
    {
        var cms = await CmsReadyForBlogsAsync();
        var report = await ImportAsync(cms, dryRun: false);
        Assert.False(report.HasProblems, Why(report));
        Assert.True(report.Committed);
        Assert.StartsWith("imp_", report.BatchId);
        Assert.Equal(9, report.Count("created"));
        Assert.All(report.Entries, e => Assert.NotNull(e.ContentHash));

        var series = await DraftAsync(cms, "/data/series/design-principles");
        var page = await DraftAsync(cms, "/blogs/design-principles");
        var image = await DraftAsync(cms, "/data/image/srp-diagram");
        var author = await DraftAsync(cms, "/data/author/tech-buddy");
        Assert.Equal(page["item"]!.ToString(), series["fields"]!["page"]!["ref"]!.ToString());
        // The page held the series id as text ($id); it was filled in once the series existed.
        Assert.Equal(series["item"]!.ToString(), page["fields"]!["zones"]!["main"]![0]!["inline"]!["match"]!.ToString());
        Assert.StartsWith("media:", image["fields"]!["url"]!.ToString());
        Assert.Equal(4, image["fields"]!["width"]!.GetValue<int>());
        Assert.Equal("A class split into a report writer and a repository", image["fields"]!["alt"]!.ToString());

        var srp = await DraftAsync(cms, "/blogs/design-principles/srp");
        Assert.Equal("Draft", srp["state"]!.ToString());
        Assert.Equal(series["item"]!.ToString(), srp["fields"]!["series"]!["ref"]!.ToString());
        Assert.Equal(author["item"]!.ToString(), srp["fields"]!["author"]!["ref"]!.ToString());
        Assert.All(srp["fields"]!["zones"]!["body"]!.AsArray(), b => Assert.Matches("^b\\d+$", b!["id"]!.ToString()));

        var dip = await DraftAsync(cms, "/blogs/design-principles/dip");
        var blocks = dip["fields"]!["zones"]!["body"]!.AsArray();
        Assert.Equal(["RichText", "RichText", "CodeBlock", "Table", "Figure"], blocks.Select(b => b!["type"]!.ToString()));
        Assert.Equal(image["item"]!.ToString(), blocks[4]!["inline"]!["image"]!["ref"]!.ToString());
        Assert.Equal("csharp", blocks[2]!["inline"]!["language"]!.ToString());

        var ocp = await DraftAsync(cms, "/blogs/design-principles/ocp");
        Assert.Contains(ocp["fields"]!["zones"]!["body"]!.AsArray(), b => b!["type"]!.ToString() == "CodeBlock");

        var quiz = await DraftAsync(cms, "/blogs/design-principles/srp-quiz");
        Assert.Equal(srp["item"]!.ToString(), quiz["fields"]!["post"]!["ref"]!.ToString());

        await using (var s = await cms.Store.OpenAsync())
        {
            var site = await s.Sites.GetByKeyAsync("demo");
            Assert.Equal("/blogs/design-principles", J(site!.Settings)["redirects"]!["/solid"]!.ToString());
            var batch = Assert.Single(await s.Imports.ListAsync(site.Id, 10));
            Assert.Equal(report.BatchId, batch.Id);
            Assert.Equal("imported", batch.Status);
        }

        var again = await ImportAsync(cms, dryRun: false);
        Assert.False(again.HasProblems, Why(again));
        Assert.Equal(0, again.Count("created"));
        Assert.Equal(8, again.Count("kept"));
    }

    [Fact]
    public async Task One_bad_item_means_nothing_is_written_and_the_report_says_which()
    {
        var cms = await CmsReadyForBlogsAsync();
        var files = ExampleFiles();
        Edit(files, "items/posts/ocp.json", o => o["fields"]!["order"] = "first");
        Edit(files, "items/posts/srp.json", o => o["fields"]!["author"] = new JsonObject { ["ref"] = "@author/nobody" });
        var report = await ImportAsync(cms, dryRun: false, files);
        Assert.True(report.HasProblems);
        Assert.False(report.Committed);
        Assert.Contains(report.Entries.Single(e => e.Key == "post/ocp").Notes, n => n.Contains("order"));
        Assert.Contains(report.Entries.Single(e => e.Key == "post/srp").Notes, n => n.Contains("@author/nobody isn't an item in the package"));
        Assert.Contains(report.Entries.Single(e => e.Key == "quiz/srp").Notes, n => n.Contains("@post/srp"));   // it points at the broken post
        Assert.Contains("nothing was imported", report.Summary());

        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs"));
        Assert.Null(await s.Items.GetByPathAsync(site.Id, "/data/image/srp-diagram"));
    }

    [Fact]
    public async Task A_site_without_what_the_package_requires_is_told_what_to_install()
    {
        var cms = await CreateAsync();
        var report = await ImportAsync(cms, dryRun: true);
        Assert.Contains(report.Problems, p => p.Contains("blog package"));
        Assert.Contains(report.Entries.Single(e => e.Key == "post/srp").Notes, n => n.Contains("no active page schema BlogPost"));
    }

    [Fact]
    public async Task Body_images_must_be_package_files_and_pages_need_a_parent()
    {
        var cms = await CmsReadyForBlogsAsync();
        var files = ExampleFiles();
        Edit(files, "import.json", o => o["defaults"] = new JsonObject());
        Edit(files, "items/posts/ocp.json", o => o["fields"]!["zones"]!["body"] = "<p>Hi</p><img src=\"https://cdn.example.com/x.png\" alt=\"x\">");
        var report = await ImportAsync(cms, dryRun: true, files);
        Assert.Contains(report.Entries.Single(e => e.Key == "post/ocp").Notes, n => n.Contains("https://cdn.example.com/x.png") && n.Contains("left out"));
        Assert.Contains(report.Entries.Single(e => e.Key == "page/design-principles").Notes, n => n.Contains("(/blogs) isn't on the site or in the package"));
    }

    // ---- submit and undo

    [Fact]
    public async Task Submit_on_a_lite_site_publishes_in_link_order_and_the_pages_render()
    {
        var cms = await CmsReadyForBlogsAsync();
        await new ProofCMS.Services.Admin.ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        await new ProofCMS.Services.Themes.ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "learning", null, WriteOptions.Default);
        var report = await ImportAsync(cms, dryRun: false);
        Assert.False(report.HasProblems, Why(report));

        var submitted = await new ImportSubmit(cms.Ctx).ExecuteAsync(cms.Admin, report.BatchId);
        Assert.False(submitted.HasProblems, string.Join("\n", submitted.Entries.SelectMany(e => e.Notes)));
        Assert.Equal(report.Count("created"), submitted.Count("published"));

        var post = cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles/srp"));
        Assert.Contains("Single Responsibility", post);
        Assert.Contains("Open", cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles")));
        Assert.Contains("SRP Quiz", cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles/srp-quiz")));

        var status = await new ImportBatches(cms.Ctx).ListAsync(cms.Admin, "demo");
        Assert.Equal("submitted", Assert.Single(status).Status);
        var again = await new ImportSubmit(cms.Ctx).ExecuteAsync(cms.Admin, report.BatchId);
        Assert.All(again.Entries, e => Assert.Equal("kept", e.Outcome));
    }

    [Fact]
    public async Task Undo_removes_untouched_drafts_frees_their_urls_and_keeps_what_was_changed()
    {
        var cms = await CmsReadyForBlogsAsync();
        var report = await ImportAsync(cms, dryRun: false);
        var ocp = await DraftAsync(cms, "/blogs/design-principles/ocp");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(ocp["item"]!.ToString(), J("""{ "summary": "Edited by hand." }""")), WriteOptions.Default);

        var preview = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, report.BatchId, dryRun: true);
        Assert.True(preview.Count("would_remove") > 0);
        await DraftAsync(cms, "/blogs/design-principles/srp");      // still there after the dry run

        var undo = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, report.BatchId, dryRun: false);
        Assert.Equal("kept", undo.Entries.Single(e => e.Key == "post/ocp").Outcome);
        Assert.Contains(undo.Entries.Single(e => e.Key == "post/ocp").Notes, n => n.Contains("changed"));
        Assert.Equal("removed", undo.Entries.Single(e => e.Key == "post/srp").Outcome);
        Assert.Equal("removed", undo.Entries.Single(e => e.Key == "quiz/srp").Outcome);
        // The kept post sits under the series page and points at the series and the author, so those stay too.
        Assert.Equal("kept", undo.Entries.Single(e => e.Key == "page/design-principles").Outcome);
        Assert.Equal("kept", undo.Entries.Single(e => e.Key == "series/design-principles").Outcome);

        await using (var s = await cms.Store.OpenAsync())
        {
            var site = await s.Sites.GetByKeyAsync("demo");
            Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs/design-principles/srp"));
            Assert.Null(await s.Routes.GetAsync(site.Id, "en", "/blogs/design-principles/srp"));
            Assert.Equal("partly undone", (await s.Imports.GetAsync(report.BatchId))!.Status);
        }

        // The freed URL takes the post again.
        var rerun = await ImportAsync(cms, dryRun: false);
        Assert.False(rerun.HasProblems, Why(rerun));
        Assert.Equal("created", rerun.Entries.Single(e => e.Key == "post/srp").Outcome);
        Assert.Equal("kept", rerun.Entries.Single(e => e.Key == "post/ocp").Outcome);
    }

    [Fact]
    public async Task Undo_of_an_untouched_import_removes_everything_it_made()
    {
        var cms = await CmsReadyForBlogsAsync();
        var report = await ImportAsync(cms, dryRun: false);
        var undo = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, report.BatchId, dryRun: false);
        Assert.All(undo.Entries, e => Assert.Equal("removed", e.Outcome));
        Assert.Equal(report.Count("created"), undo.Count("removed"));
        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs"));
        Assert.Null(await s.Items.GetByPathAsync(site.Id, "/data/series/design-principles"));
        Assert.Equal("undone", (await s.Imports.GetAsync(report.BatchId))!.Status);
    }

    [Fact]
    public async Task An_author_without_admin_rights_imports_but_the_redirects_wait_for_an_admin()
    {
        var cms = await CmsReadyForBlogsAsync();
        var author = await cms.NewAuthorAsync("writer@demo.local");
        var report = await new PackageImport(cms.Ctx).ExecuteAsync(author, "demo", ImportPackage.Read(ExampleFiles()), dryRun: false);
        Assert.False(report.HasProblems, Why(report));
        Assert.Contains(report.Notes, n => n.Contains("needs a site Admin"));
        await using var s = await cms.Store.OpenAsync();
        Assert.Null(J((await s.Sites.GetByKeyAsync("demo"))!.Settings)["redirects"]?["/solid"]);
    }

    /// <summary>Run by hand against a package on disk: IMPORT_PACKAGE=/path dotnet test --filter Package_on_disk. Writes the report to the temp folder.</summary>
    [Fact]
    public async Task Package_on_disk_dry_run()
    {
        var folder = Environment.GetEnvironmentVariable("IMPORT_PACKAGE");
        if (string.IsNullOrEmpty(folder)) return;
        var cms = await CmsReadyForBlogsAsync();
        var package = folder.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? ImportPackage.FromZip(File.ReadAllBytes(folder)) : ImportPackage.FromFolder(folder);
        var report = await new PackageImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", package, dryRun: true);
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "import-plan.md"), report.ToMarkdown());
    }
}

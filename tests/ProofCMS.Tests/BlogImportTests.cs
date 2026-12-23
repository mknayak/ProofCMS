extern alias importer;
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
using TechWayFitFolder = importer::ProofCMS.Import.TechWayFitFolder;
using TechWayFitExport = importer::ProofCMS.Import.TechWayFitExport;
using McpHttpClient = importer::ProofCMS.Import.McpHttpClient;
using McpOAuth = importer::ProofCMS.Import.McpOAuth;

namespace ProofCMS.Tests;

/// <summary>
/// The TechWayFit importer: HTML becomes blocks that pass the content rules, a dry run writes nothing, a run writes drafts at
/// the old URLs with series order and quizzes, a second run leaves them alone, and undo takes them back.
/// </summary>
public class BlogImportTests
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

    // ---- the export folder

    private static string ExportFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "twf-" + Guid.NewGuid().ToString("N"));
        var series = Path.Combine(root, "groups", "design-principles");
        Directory.CreateDirectory(series);
        File.WriteAllText(Path.Combine(series, "_group.meta.json"), """
            { "id": "G1", "name": "Design Principles", "link": "/blogs/design-principles", "description": "SOLID and friends.", "isActive": true,
              "blogs": [ { "id": "P2", "sortOrder": 7 }, { "id": "P1", "sortOrder": 0 } ] }
            """);
        File.WriteAllText(Path.Combine(series, "srp.meta.json"), """
            { "id": "P1", "title": "Single Responsibility", "link": "/blogs/design-principles/principles/srp", "status": "Published", "isActive": true,
              "blogGroupId": "G1", "shortDescription": "One reason to change.", "author": "Tech Buddy", "category": "General",
              "tags": "[\"SOLID\",\"Design\"]", "readingTime": "6 min", "metaTitle": "", "metaDescription": "", "ogImage": "/assets/srp.png" }
            """);
        File.WriteAllText(Path.Combine(series, "srp.html"), """
            <p>A class should have one reason to change.</p><h2 class="toc-title">Why</h2><p>Less coupling.</p>
            <img src="/assets/srp-diagram.webp" alt="SRP diagram">
            """);
        File.WriteAllText(Path.Combine(series, "ocp.meta.json"), """
            { "id": "P2", "title": "Open Closed", "link": "/blogs/design-principles/principles/ocp", "status": "Draft", "isActive": true,
              "blogGroupId": "G1", "shortDescription": "Open for extension.", "author": "Tech Buddy", "tags": "[]", "readingTime": "4 min" }
            """);
        File.WriteAllText(Path.Combine(series, "ocp.html"), "<p>Extend, don't modify.</p><pre><code class=\"language-csharp\">var x = 1;</code></pre>");
        File.WriteAllText(Path.Combine(series, "gone.meta.json"), """{ "id": "P3", "title": "Gone", "link": "/blogs/design-principles/gone", "isActive": false }""");
        File.WriteAllText(Path.Combine(series, "gone.html"), "<p>Hidden</p>");
        var quizzes = Path.Combine(root, "quizzes");
        Directory.CreateDirectory(quizzes);
        File.WriteAllText(Path.Combine(quizzes, "design-principles-srp.json"), """
            { "id": "Q1", "name": "SRP Quiz", "link": "/blogs/design-principles/srp-quiz", "status": "Published", "isActive": true, "blogGroupId": "G1",
              "description": "Test your SRP.", "questionsJson": "[{\"question\":\"Key idea?\",\"options\":[\"One method\",\"One reason to change\"],\"correctIndex\":1,\"explanation\":\"One job.\"},{\"question\":\"Bad?\",\"options\":[\"Only\"],\"correctIndex\":0}]" }
            """);
        return root;
    }

    [Fact]
    public void The_export_folder_reads_into_series_posts_and_quizzes()
    {
        var bundle = TechWayFitFolder.Read(ExportFolder());
        var series = Assert.Single(bundle.Series);
        Assert.Equal(("G1", "/blogs/design-principles", true), (series.Key, series.Url, series.IsSeries));
        Assert.Equal(["Open Closed", "Single Responsibility"], bundle.Posts.Select(p => p.Title).Order());
        var srp = bundle.Posts.Single(p => p.SourceId == "P1");
        Assert.Equal(["SOLID", "Design"], srp.Tags);
        Assert.Equal(6, srp.ReadingMinutes);
        Assert.Equal(0, srp.SortOrder);                         // from the group's blogs list
        Assert.Null(srp.SeoTitle);
        Assert.Contains(bundle.ReaderNotes, n => n.Contains("\"Gone\" is switched off"));
        var quiz = Assert.Single(bundle.Quizzes);
        Assert.Equal("G1", quiz.SeriesKey);
        Assert.Equal(2, quiz.Questions.Count);
        Assert.Equal(1, quiz.Questions[0].CorrectIndex);
    }

    /// <summary>A TechWayFit CMS stand-in: answers MCP calls over HTTP, as JSON or as an event stream, and slows the client down once.</summary>
    private sealed class FakeTechWayFit : HttpMessageHandler
    {
        public int Calls;
        private bool _throttled;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var msg = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
            if (msg["id"] is null) return new HttpResponseMessage(System.Net.HttpStatusCode.Accepted);
            if (!_throttled && msg["method"]!.ToString() == "tools/call") { _throttled = true; return new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = new(TimeSpan.Zero) } }; }
            JsonNode result = msg["method"]!.ToString() switch
            {
                "initialize" => new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject() },
                _ => Tool(msg["params"]!["name"]!.ToString(), msg["params"]!["arguments"]!.AsObject()),
            };
            var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = msg["id"]!.DeepClone(), ["result"] = result }.ToJsonString();
            var events = msg["method"]!.ToString() == "tools/call" && msg["params"]!["name"]!.ToString() == "get_blog";
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(events ? $"event: message\ndata: {reply}\n\n" : reply, System.Text.Encoding.UTF8, events ? "text/event-stream" : "application/json"),
            };
            response.Headers.Add("Mcp-Session-Id", "s1");
            return response;
        }

        private static JsonObject Blog(string id) => new()
        {
            ["id"] = id, ["title"] = $"Post {id}", ["link"] = $"/blogs/design-principles/post-{id.ToLowerInvariant()}", ["status"] = "Published",
            ["isActive"] = true, ["blogGroupId"] = "G1", ["htmlContent"] = $"<p>Body of {id} with List&lt;T&gt;</p>",
        };

        private static JsonObject Tool(string name, JsonObject args)
        {
            JsonObject data = name switch
            {
                "search_blog_groups" => J("""{ "items": [ { "id": "G1", "name": "Design Principles", "link": "/blogs/design-principles" } ] }"""),
                "get_blog_group" => J("""{ "id": "G1", "name": "Design Principles", "link": "/blogs/design-principles", "description": "SOLID.", "htmlContent": "", "isActive": true, "blogs": [ { "id": "P1", "sortOrder": 0 }, { "id": "P2", "sortOrder": 1 } ] }"""),
                "get_blog" => Blog(args["id"]!.ToString()),
                "search_blogs" => J("""{ "items": [ { "id": "P1" }, { "id": "P9" } ] }"""),
                "search_quizzes" => J("""{ "items": [ { "id": "Q1" } ] }"""),
                "get_quiz" => J("""{ "id": "Q1", "name": "SRP Quiz", "link": "/blogs/design-principles/srp", "blogGroupId": "G1", "questionsJson": "[]" }"""),
                _ => throw new InvalidOperationException(name),
            };
            return new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = data.ToJsonString() }) };
        }
    }

    [Fact]
    public async Task Export_pulls_every_series_post_and_quiz_from_the_mcp_endpoint_into_the_folder_the_importer_reads()
    {
        var fake = new FakeTechWayFit();
        using var http = new HttpClient(fake);
        var client = new McpHttpClient(http, new Uri("https://twf.test/mcp"), [("Authorization", "Bearer t")]);
        var dir = Path.Combine(Path.GetTempPath(), "twf-export-" + Guid.NewGuid().ToString("N"));
        var summary = await new TechWayFitExport(client).WriteAsync(dir, TextWriter.Null, CancellationToken.None);
        Assert.Contains("1 groups, 3 posts and 1 quizzes", summary);   // P9 was in no group and still came

        Assert.Equal("<p>Body of P1 with List&lt;T&gt;</p>", File.ReadAllText(Path.Combine(dir, "groups", "design-principles", "post-p1.html")));
        Assert.True(File.Exists(Path.Combine(dir, "groups", "ungrouped", "post-p9.html")));
        Assert.True(File.Exists(Path.Combine(dir, "quizzes", "design-principles-srp.json")));

        var bundle = TechWayFitFolder.Read(dir);
        Assert.Equal(3, bundle.Posts.Count);
        Assert.Equal(1, bundle.Posts.Single(p => p.SourceId == "P2").SortOrder);
        Assert.Single(bundle.Quizzes);
    }

    /// <summary>An MCP server's sign-in, as the MCP authorization spec describes it.</summary>
    private sealed class FakeAuthServer : HttpMessageHandler
    {
        public string? Verifier, Resource, RegisteredRedirect;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            JsonObject body;
            switch (path)
            {
                case "/.well-known/oauth-protected-resource/mcp":
                    body = J("""{ "resource": "https://twf.test/mcp", "authorization_servers": ["https://auth.twf.test"] }""");
                    break;
                case "/.well-known/oauth-authorization-server":
                    body = J("""{ "authorization_endpoint": "https://auth.twf.test/authorize", "token_endpoint": "https://auth.twf.test/token", "registration_endpoint": "https://auth.twf.test/register" }""");
                    break;
                case "/register":
                    RegisteredRedirect = JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!["redirect_uris"]![0]!.ToString();
                    body = J("""{ "client_id": "c1" }""");
                    break;
                case "/token":
                    var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
                    Verifier = form["code_verifier"];
                    Resource = form["resource"];
                    body = form["code"] == "abc" ? J("""{ "access_token": "tok-1", "token_type": "Bearer" }""") : J("""{ "error": "invalid_grant" }""");
                    break;
                default:
                    return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Export_signs_in_through_the_browser_like_claude_does_when_no_token_is_given()
    {
        var auth = new FakeAuthServer();
        using var http = new HttpClient(auth);
        var log = new StringWriter();
        var signIn = McpOAuth.SignInAsync(http, new Uri("https://twf.test/mcp"),
            "Bearer resource_metadata=\"https://twf.test/.well-known/oauth-protected-resource/mcp\"", TextWriter.Synchronized(log), CancellationToken.None);

        // Play the browser: wait for the sign-in address, then come back to the loopback redirect with a code.
        string? url = null;
        for (var i = 0; i < 100 && url is null; i++) { await Task.Delay(20); url = log.ToString().Split('\n').FirstOrDefault(l => l.StartsWith("https://auth.twf.test/authorize")); }
        Assert.NotNull(url);
        var query = new Uri(url!.Trim()).Query.TrimStart('?').Split('&').Select(p => p.Split('=')).ToDictionary(p => p[0], p => Uri.UnescapeDataString(p[1]));
        Assert.Equal("S256", query["code_challenge_method"]);
        Assert.Equal("https://twf.test/mcp", query["resource"]);
        Assert.Equal(auth.RegisteredRedirect, query["redirect_uri"]);
        using var browser = new HttpClient();
        var page = await browser.GetStringAsync($"{query["redirect_uri"]}?code=abc&state={query["state"]}");
        Assert.Contains("Signed in", page);

        Assert.Equal("tok-1", await signIn);
        Assert.Equal("https://twf.test/mcp", auth.Resource);
        var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(auth.Verifier!))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(query["code_challenge"], challenge);
    }

    // ---- import, re-run and undo

    private static async Task<TestCms> CmsReadyForTechWayFitAsync()
    {
        var cms = await CreateAsync();
        var packages = new ManagePackages(cms.Ctx);
        foreach (var p in new[] { "blog", "learning", "techwayfit" })
            await packages.InstallAsync(cms.Admin, "demo", p, null, WriteOptions.Default);
        var body = PackageLibrary.Get("techwayfit").Prompts.Single(p => p.Key == "add-post-fields").Body;
        var start = body.IndexOf("{ \"x-extends\"", StringComparison.Ordinal);
        var end = body.IndexOf("} } }", start, StringComparison.Ordinal) + "} } }".Length;
        await new SaveSchemaDraft(cms.Ctx).ExecuteAsync(cms.Admin, new SaveSchemaInput("demo", "BlogPost", "Blog post", "page", J(body[start..end])), WriteOptions.Default);
        await new PromoteSchema(cms.Ctx).ExecuteAsync(cms.Admin, new PromoteSchemaInput("demo", "BlogPost"), WriteOptions.Default);
        return cms;
    }

    private static ImportOptions Options(bool dryRun) => new()
    {
        DryRun = dryRun, MediaBaseUrl = "https://techwayfit.test", IndexTitles = new Dictionary<string, string> { ["/blogs"] = "Blogs" },
    };

    private static async Task<JsonObject> DraftAsync(TestCms cms, string url)
    {
        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        var item = await s.Items.GetByPathAsync(site!.Id, Paths.UrlToTreePath(url)) ?? throw new InvalidOperationException(url);
        var v = await s.Versions.GetAsync(item.LatestVersionId!);
        return new JsonObject { ["item"] = item.Id, ["state"] = v!.State.ToString(), ["fields"] = J(v.Fields), ["meta"] = J(v.Meta), ["brief"] = J(v.Brief) };
    }

    [Fact]
    public async Task A_dry_run_checks_everything_and_writes_nothing()
    {
        var cms = await CmsReadyForTechWayFitAsync();
        var bundle = TechWayFitFolder.Read(ExportFolder());
        var plan = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", bundle, Options(dryRun: true));
        Assert.True(plan.DryRun);
        Assert.False(plan.HasProblems, string.Join("\n", plan.Entries.SelectMany(e => e.Notes)));
        Assert.Equal(2, plan.Count("would_create", "post"));
        Assert.Equal(1, plan.Count("would_create", "quiz"));
        Assert.Equal(1, plan.Count("would_create", "series"));
        Assert.Contains(plan.Entries, e => e is { Kind: "index", Url: "/blogs/design-principles/principles" });

        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs"));
        Assert.Contains("Would create", plan.ToMarkdown());
    }

    [Fact]
    public async Task A_run_writes_drafts_at_the_old_urls_in_series_order_and_a_second_run_keeps_them()
    {
        var cms = await CmsReadyForTechWayFitAsync();
        var bundle = TechWayFitFolder.Read(ExportFolder());
        var report = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", bundle, Options(dryRun: false));
        Assert.False(report.HasProblems, string.Join("\n", report.Entries.SelectMany(e => e.Notes)));
        Assert.Equal(2, report.Count("created", "post"));
        Assert.Equal(1, report.Count("created", "image"));
        Assert.All(report.Entries.Where(e => e.Outcome == "created"), e => Assert.NotNull(e.ContentHash));

        var srp = await DraftAsync(cms, "/blogs/design-principles/principles/srp");
        Assert.Equal("Draft", srp["state"]!.ToString());
        var fields = srp["fields"]!.AsObject();
        Assert.Equal(1, fields["order"]!.GetValue<int>());      // sortOrder 0 comes first and is numbered 1
        Assert.Equal(6, fields["reading_time"]!.GetValue<int>());
        Assert.Equal("One reason to change.", fields["summary"]!.ToString());
        Assert.Equal(["SOLID", "Design"], fields["tags"]!.AsArray().Select(t => t!.ToString()));
        var blocks = fields["zones"]!["body"]!.AsArray();
        Assert.Equal(["RichText", "RichText", "Figure"], blocks.Select(b => b!["type"]!.ToString()));
        Assert.StartsWith("itm_", blocks[2]!["inline"]!["image"]!["ref"]!.ToString());
        Assert.Equal("https://techwayfit.test/assets/srp.png", srp["meta"]!["seo"]!["og:image"]!.ToString());
        Assert.Equal("One reason to change.", srp["brief"]!["purpose"]!.ToString());
        Assert.Equal(["Why"], srp["brief"]!["key_points"]!.AsArray().Select(k => k!.ToString()));

        var ocp = await DraftAsync(cms, "/blogs/design-principles/principles/ocp");
        Assert.Equal(2, ocp["fields"]!["order"]!.GetValue<int>());
        Assert.Equal(srp["fields"]!["series"]!["ref"]!.ToString(), ocp["fields"]!["series"]!["ref"]!.ToString());
        Assert.Equal(srp["fields"]!["author"]!["ref"]!.ToString(), ocp["fields"]!["author"]!["ref"]!.ToString());

        var seriesPage = await DraftAsync(cms, "/blogs/design-principles");
        var list = seriesPage["fields"]!["zones"]!["main"]![0]!["inline"]!;
        Assert.Equal("series", list["source"]!.ToString());
        Assert.Equal(srp["fields"]!["series"]!["ref"]!.ToString(), list["match"]!.ToString());

        var quiz = await DraftAsync(cms, "/blogs/design-principles/srp-quiz");
        var questions = quiz["fields"]!["questions"]!.AsArray();
        Assert.Single(questions);                                 // the one-option question was left out
        Assert.Equal(1, questions[0]!["correct_index"]!.GetValue<int>());
        Assert.Contains(report.Entries, e => e.Kind == "quiz" && e.Notes.Any(n => n.Contains("question 2 was left out")));

        // The drafts are real: one submits and publishes like any page.
        await new SubmitForApproval(cms.Ctx).ExecuteAsync(cms.Admin, new SubmitInput(ocp["item"]!.ToString()), WriteOptions.Default);

        var again = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", bundle, Options(dryRun: false));
        Assert.Equal(0, again.Count("created"));
        Assert.Equal(2, again.Count("kept", "post"));
        Assert.Equal(1, again.Count("kept", "quiz"));
    }

    [Fact]
    public async Task Undo_removes_untouched_drafts_frees_their_urls_and_keeps_what_was_changed()
    {
        var cms = await CmsReadyForTechWayFitAsync();
        var bundle = TechWayFitFolder.Read(ExportFolder());
        var report = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", bundle, Options(dryRun: false));
        var saved = ImportReport.FromJson(report.ToJson());

        var ocp = await DraftAsync(cms, "/blogs/design-principles/principles/ocp");
        await new UpdateDraft(cms.Ctx).ExecuteAsync(cms.Admin, new UpdateDraftInput(ocp["item"]!.ToString(), J("""{ "summary": "Edited by hand." }""")), WriteOptions.Default);

        var preview = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, saved, dryRun: true);
        Assert.True(preview.Count("would_remove") > 0);
        await DraftAsync(cms, "/blogs/design-principles/principles/srp");      // still there after the dry run

        var undo = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, saved, dryRun: false);
        var kept = undo.Entries.Single(e => e.Url == "/blogs/design-principles/principles/ocp");
        Assert.Equal("kept", kept.Outcome);
        Assert.Contains(kept.Notes, n => n.Contains("changed"));
        Assert.Equal("removed", undo.Entries.Single(e => e.Url == "/blogs/design-principles/principles/srp").Outcome);
        Assert.Equal("removed", undo.Entries.Single(e => e.Url == "/blogs/design-principles/srp-quiz").Outcome);
        // The kept post still sits under its index page and points at its series, so those stay too.
        Assert.Equal("kept", undo.Entries.Single(e => e.Url == "/blogs/design-principles/principles").Outcome);
        Assert.Equal("kept", undo.Entries.Single(e => e.Kind == "series").Outcome);

        await using (var s = await cms.Store.OpenAsync())
        {
            var site = await s.Sites.GetByKeyAsync("demo");
            Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs/design-principles/principles/srp"));
            Assert.Null(await s.Routes.GetAsync(site.Id, "en", "/blogs/design-principles/principles/srp"));
        }

        // The freed URL takes the post again.
        var rerun = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", bundle, Options(dryRun: false));
        Assert.Equal("created", rerun.Entries.Single(e => e.Url == "/blogs/design-principles/principles/srp").Outcome);
        Assert.Equal("kept", rerun.Entries.Single(e => e.Url == "/blogs/design-principles/principles/ocp").Outcome);

        await Assert.ThrowsAsync<CmsException>(() => new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, preview, dryRun: false));
    }

    [Fact]
    public async Task Undo_of_an_untouched_import_removes_everything_it_made()
    {
        var cms = await CmsReadyForTechWayFitAsync();
        var report = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", TechWayFitFolder.Read(ExportFolder()), Options(dryRun: false));
        var undo = await new ImportUndo(cms.Ctx).ExecuteAsync(cms.Admin, report, dryRun: false);
        Assert.All(undo.Entries, e => Assert.Equal("removed", e.Outcome));
        Assert.Equal(report.Count("created"), undo.Count("removed"));
        await using var s = await cms.Store.OpenAsync();
        var site = await s.Sites.GetByKeyAsync("demo");
        Assert.Null(await s.Items.GetByPathAsync(site!.Id, "/web/blogs"));
        Assert.Null(await s.Items.GetByPathAsync(site.Id, "/data/series/design-principles"));
    }

    [Fact]
    public async Task Submitting_on_a_lite_site_publishes_in_link_order_and_the_pages_render()
    {
        var cms = await CmsReadyForTechWayFitAsync();
        await new ProofCMS.Services.Admin.ManageSite(cms.Ctx).SetEditionAsync(cms.Admin, "demo", "lite", WriteOptions.Default);
        await new ProofCMS.Services.Themes.ManageThemes(cms.Ctx).ActivateAsync(cms.Admin, "demo", "techwayfit", null, WriteOptions.Default);
        var report = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", TechWayFitFolder.Read(ExportFolder()), Options(dryRun: false));

        var submitted = await new ImportSubmit(cms.Ctx).ExecuteAsync(cms.Admin, report);
        Assert.False(submitted.HasProblems, string.Join("\n", submitted.Entries.SelectMany(e => e.Notes)));
        Assert.Equal(report.Count("created"), submitted.Count("published"));
        Assert.Equal(["image", "author", "index", "index", "index", "series", "post", "post", "quiz"], submitted.Entries.Select(e => e.Kind));

        var post = cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles/principles/srp"));
        Assert.Contains("A class should have one reason to change.", post);
        Assert.Contains("6 min read", post);
        Assert.Contains("Open Closed", post);                                   // next in the series
        var seriesPage = cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles"));
        Assert.Contains("Single Responsibility", seriesPage);
        Assert.Contains("SRP Quiz", cms.Target.Text(ProofCMS.Publishing.Keys.Html("demo", "/blogs/design-principles/srp-quiz")));

        var again = await new ImportSubmit(cms.Ctx).ExecuteAsync(cms.Admin, report);
        Assert.All(again.Entries, e => Assert.Equal("kept", e.Outcome));
    }

    [Fact]
    public async Task Import_refuses_a_site_without_the_blog_package()
    {
        var cms = await CreateAsync();
        var e = await Assert.ThrowsAsync<CmsException>(() => new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", TechWayFitFolder.Read(ExportFolder()), Options(true)));
        Assert.Contains("BlogPost", e.Message);
    }

    /// <summary>Run by hand against a real export: TWF_EXPORT=/path dotnet test --filter Real_export. Reports problems without failing.</summary>
    [Fact]
    public async Task Real_export_dry_run()
    {
        var folder = Environment.GetEnvironmentVariable("TWF_EXPORT");
        if (string.IsNullOrEmpty(folder)) return;
        var cms = await CmsReadyForTechWayFitAsync();
        var report = await new BlogImport(cms.Ctx).ExecuteAsync(cms.Admin, "demo", TechWayFitFolder.Read(folder), Options(dryRun: true));
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "twf-plan.md"), report.ToMarkdown());
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "twf-plan.json"), report.ToJson());
    }
}

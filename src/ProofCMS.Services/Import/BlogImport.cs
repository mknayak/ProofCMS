using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProofCMS.Core;
using ProofCMS.Identity;
using ProofCMS.Repository;
using ProofCMS.Services.Authoring;

namespace ProofCMS.Services.Import;

// ------------------------------------------------------------------------------------------------------------------
// Writes an ImportBundle into a site as drafts: authors, images, series (a Series item plus a blog index page that lists
// it), every post at its old URL with its place in the series, and quizzes linked to their series. Everything happens in
// one store session: a dry run makes the same writes, with every schema, zone and reference check, and then doesn't commit.
// Nothing is published, and anything already at a URL is left as it is, so a run can be repeated.
// ------------------------------------------------------------------------------------------------------------------

public sealed class BlogImport(CmsContext ctx)
{
    public async Task<ImportReport> ExecuteAsync(CallerContext caller, string siteKey, ImportBundle bundle, ImportOptions options, CancellationToken ct = default)
    {
        var report = new ImportReport { BatchId = Ids.New("imp"), DryRun = options.DryRun, At = ctx.Clock.UtcNow, Source = bundle.Source };
        report.Notes.AddRange(bundle.ReaderNotes);
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, siteKey, Permission.EditContent, ct);
        report.Site = site.Key;
        var run = new Run(ctx, s, caller, site, options, report);
        await run.ExecuteAsync(bundle, ct);
        if (!options.DryRun) await s.CommitAsync(ct);
        return report;
    }

    private sealed class Run(CmsContext ctx, IStoreSession s, CallerContext caller, Site site, ImportOptions options, ImportReport report)
    {
        private readonly ContentWriter _writer = new(ctx, s);
        private readonly Dictionary<string, string> _authors = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string?> _images = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (Item Item, ItemVersion Version, LoadedSchema Schema, JsonObject Fields)> _series = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ImportSeries> _seriesByUrl = new(StringComparer.Ordinal);
        private readonly List<(ImportEntry Entry, ItemVersion Version)> _created = [];
        private LoadedSchema _post = null!, _index = null!, _seriesSchema = null!;
        private LoadedSchema? _quiz, _author, _image;
        private bool _readingTime;
        private int _longDescriptions;

        private string Done => options.DryRun ? "would_create" : "created";

        public async Task ExecuteAsync(ImportBundle bundle, CancellationToken ct)
        {
            _post = await RequireAsync("BlogPost", SchemaKind.Page, ct);
            _index = await RequireAsync("BlogIndex", SchemaKind.Page, ct);
            _seriesSchema = await RequireAsync("Series", SchemaKind.Content, ct);
            _author = await TryAsync("Author", ct, SchemaKind.Content);
            _image = await TryAsync("Image", ct, SchemaKind.Media);
            _quiz = await TryAsync("Quiz", ct, SchemaKind.Page);
            _readingTime = _post.Doc.PropertyNames.Contains("reading_time");

            if (!_readingTime && bundle.Posts.Any(p => p.ReadingMinutes is not null))
                report.Notes.Add("Reading times were left out: this site's Blog post has no reading_time field yet. Run the techwayfit " +
                                 "package's \"Add reading time and quiz links to blog posts\" prompt, then run the import again on a fresh site.");
            if (_quiz is null && bundle.Quizzes.Count > 0)
                report.Notes.Add("Quizzes were left out: install the learning package (manage_packages) and run again.");
            if (_quiz is not null && bundle.Quizzes.Count > 0)
                report.Notes.Add("Quizzes are linked to their series. The old CMS doesn't say which post a quiz tests, so each post's quiz link is left empty.");
            if (_author is null && bundle.Posts.Any(p => p.Author is not null))
                report.Notes.Add("Authors were left out: this site has no Author schema (the blog package adds it).");

            foreach (var sr in bundle.Series) _seriesByUrl[Paths.NormalizeUrl(sr.Url)] = sr;
            foreach (var sr in bundle.Series) await SeriesAsync(sr, ct);

            var orders = new Dictionary<ImportPost, int>();
            foreach (var group in bundle.Posts.Where(p => p.SeriesKey is not null && _series.ContainsKey(p.SeriesKey)).GroupBy(p => p.SeriesKey!))
            {
                var n = 1;
                foreach (var p in group.OrderBy(p => p.SortOrder ?? double.MaxValue).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase))
                    orders[p] = n++;
            }
            foreach (var p in bundle.Posts.OrderBy(p => p.SeriesKey ?? "~").ThenBy(p => orders.GetValueOrDefault(p, int.MaxValue)).ThenBy(p => p.Url, StringComparer.Ordinal))
                await PostAsync(p, orders.TryGetValue(p, out var o) ? o : null, ct);
            foreach (var q in bundle.Quizzes) await QuizAsync(q, ct);

            if (_longDescriptions > 0)
                report.Notes.Add($"{_longDescriptions} posts have a meta description over 160 characters, which search results cut short. They came in as they were.");

            // Hashes after every write (a Series item gets its page link after the page exists).
            foreach (var (entry, version) in _created) entry.ContentHash = version.ContentHash;
        }

        // ---- schemas

        private async Task<LoadedSchema> RequireAsync(string key, SchemaKind kind, CancellationToken ct) =>
            await TryAsync(key, ct, kind) ?? throw CmsException.Invalid($"Site {site.Key} has no active {key} schema.",
                "Install the blog, learning and techwayfit packages on the site first (manage_packages, as a Developer), then run the import again.");

        private async Task<LoadedSchema?> TryAsync(string key, CancellationToken ct, params SchemaKind[] kinds)
        {
            try { return await _writer.ActiveSchemaAsync(site.Id, key, ct, kinds); }
            catch (CmsException) { return null; }
        }

        // ---- series

        private async Task SeriesAsync(ImportSeries sr, CancellationToken ct)
        {
            sr = sr with { Title = Plain(sr.Title) ?? sr.Title, Description = Plain(sr.Description) };
            var url = Paths.NormalizeUrl(sr.Url);
            string? seriesId = null;
            if (sr.IsSeries)
            {
                var slug = Paths.Slugify(Paths.LastSegment(url));
                var path = $"{Paths.DataRoot}/{Paths.Slugify(_seriesSchema.Schema.Key)}/{slug}";
                var entry = Entry("series", sr.Title, null, path, sr.Key, null);
                var existing = await s.Items.GetByPathAsync(site.Id, path, ct);
                if (existing is { ArchivedAt: null })
                {
                    entry.Outcome = "kept";
                    entry.ItemId = existing.Id;
                    seriesId = existing.Id;
                }
                else
                {
                    var fields = new JsonObject { ["title"] = Shorten(sr.Title, 120, entry, "title"), ["slug"] = slug };
                    if (!string.IsNullOrWhiteSpace(sr.Description)) fields["description"] = Shorten(sr.Description, 500, entry, "description");
                    var made = await CreateDataAsync(_seriesSchema, sr.Title, slug, fields, entry, ct);
                    if (made is { } m)
                    {
                        seriesId = m.Item.Id;
                        _series[sr.Key] = (m.Item, m.Version, _seriesSchema, fields);
                    }
                }
                if (seriesId is not null && !_series.ContainsKey(sr.Key) && existing is not null)
                    _series[sr.Key] = (existing, null!, _seriesSchema, new JsonObject());
            }

            // The series page: a blog index at the series' old URL that lists its posts in order.
            var pageEntry = Entry("index", sr.Title, url, Paths.UrlToTreePath(url), sr.Key, null);
            var page = await s.Items.GetByPathAsync(site.Id, Paths.UrlToTreePath(url), ct);
            string? pageId = null;
            if (page is { ArchivedAt: null })
            {
                pageEntry.Outcome = "kept";
                pageEntry.ItemId = page.Id;
                pageId = page.Kind == ItemKind.Page ? page.Id : null;
            }
            else if (await EnsureParentsAsync(url, pageEntry, ct))
            {
                var zones = new JsonObject();
                var notes = new List<string>();
                if (!string.IsNullOrWhiteSpace(sr.IntroHtml) && HtmlBlocks.RichOnly(sr.IntroHtml, notes) is { } intro)
                    zones["intro"] = new JsonArray(RichBlock("b1", intro));
                pageEntry.Notes.AddRange(notes);
                var list = seriesId is not null
                    ? new JsonObject { ["source"] = "series", ["schema"] = "BlogPost", ["match"] = seriesId, ["order"] = "order_asc", ["limit"] = 50 }
                    : new JsonObject { ["source"] = "children", ["order"] = "order_asc", ["limit"] = 50 };
                zones["main"] = new JsonArray(new JsonObject { ["id"] = "b2", ["type"] = "PostList", ["inline"] = list });
                var fields = new JsonObject { ["zones"] = zones };
                if (!string.IsNullOrWhiteSpace(sr.Description)) fields["summary"] = Shorten(sr.Description, 300, pageEntry, "summary");
                pageId = await CreatePageAsync(url, sr.Title, Shorten(sr.Description ?? "", 300, null, null) is { Length: > 0 } d ? d : null,
                    _index, fields, null, null, pageEntry, ct);
            }

            // Link the new Series item to its page, now that the page exists.
            if (pageId is not null && _series.TryGetValue(sr.Key, out var made2) && made2.Version is not null)
            {
                made2.Fields["page"] = new JsonObject { ["ref"] = pageId };
                await _writer.SaveAsync(made2.Item, made2.Version, Parsed(made2.Fields), null, isNew: false, made2.Schema, ct);
            }
        }

        // ---- posts

        private async Task PostAsync(ImportPost p, int? order, CancellationToken ct)
        {
            p = p with
            {
                Summary = Plain(p.Summary), Category = Plain(p.Category), Author = Plain(p.Author), SeoDescription = Plain(p.SeoDescription),
                Tags = p.Tags?.Select(t => Plain(t) ?? "").ToList(),
            };
            var url = Paths.NormalizeUrl(p.Url);
            var entry = Entry("post", p.Title, url, Paths.UrlToTreePath(url), p.SourceId, p.SourceStatus);
            if (Paths.ValidateUrl(url) is { Count: > 0 } bad) { Skip(entry, $"the URL can't be used as it is: {string.Join(" ", bad)}"); return; }
            if (await s.Items.GetByPathAsync(site.Id, Paths.UrlToTreePath(url), ct) is { ArchivedAt: null } existing)
            {
                entry.Outcome = "kept";
                entry.ItemId = existing.Id;
                return;
            }
            if (!await EnsureParentsAsync(url, entry, ct)) return;

            var body = HtmlBlocks.Convert(p.Html);
            entry.Notes.AddRange(body.Notes);
            foreach (var (blockId, img) in body.Images)
            {
                var block = body.Blocks.First(b => b["id"]?.ToString() == blockId);
                var mediaId = await ImageAsync(img, entry, ct);
                if (mediaId is null) body.Blocks.Remove(block);
                else block["inline"]!.AsObject()["image"] = new JsonObject { ["ref"] = mediaId };
            }
            if (body.Blocks.Count > 200) entry.Notes.Add($"the body has {body.Blocks.Count} blocks; a post holds 200");

            var fields = new JsonObject();
            if (!string.IsNullOrWhiteSpace(p.Summary)) fields["summary"] = Shorten(p.Summary, 300, entry, "summary");
            if (p.Author is not null && await AuthorAsync(p.Author, ct) is { } authorId) fields["author"] = new JsonObject { ["ref"] = authorId };
            if (p.SeriesKey is not null && _series.TryGetValue(p.SeriesKey, out var sr)) fields["series"] = new JsonObject { ["ref"] = sr.Item.Id };
            if (order is not null) fields["order"] = order.Value;
            if (!string.IsNullOrWhiteSpace(p.Category)) fields["category"] = Shorten(p.Category, 60, entry, "category");
            var tags = (p.Tags ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Shorten(t, 40, entry, "a tag")).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (tags.Count > 12) { entry.Notes.Add($"only the first 12 of {tags.Count} tags were kept"); tags = tags.Take(12).ToList(); }
            if (tags.Count > 0) fields["tags"] = new JsonArray(tags.Select(t => (JsonNode)JsonValue.Create(t)).ToArray());
            if (_readingTime && p.ReadingMinutes is int minutes and >= 1 and <= 600) fields["reading_time"] = minutes;
            fields["zones"] = new JsonObject { ["body"] = new JsonArray(body.Blocks.Select(b => (JsonNode)b).ToArray()) };

            var description = !string.IsNullOrWhiteSpace(p.SeoDescription) ? p.SeoDescription : p.Summary;
            description = string.IsNullOrWhiteSpace(description) ? null : Shorten(description, 300, entry, "meta description");
            if (description is { Length: > 160 }) _longDescriptions++;
            var seo = new JsonObject();
            if (!string.IsNullOrWhiteSpace(p.OgImage) && Absolute(p.OgImage) is { } og) seo["og:image"] = og;
            if (!string.IsNullOrWhiteSpace(p.SeoTitle) && !string.Equals(p.SeoTitle.Trim(), p.Title.Trim(), StringComparison.Ordinal))
            {
                seo["og:title"] = p.SeoTitle.Trim();
                entry.Notes.Add("the old meta title differs from the post title: it is kept as og:title, and the page title is the post title");
            }
            if (!string.IsNullOrWhiteSpace(p.CanonicalUrl)) entry.Notes.Add($"the old canonical URL ({p.CanonicalUrl}) was not kept: ProofCMS writes each page's own");
            if (p.NoIndex) entry.Notes.Add("the old CMS hid this post from search engines (noindex); ProofCMS has no such setting yet");
            if (!string.IsNullOrWhiteSpace(p.FocusKeyword)) entry.Notes.Add($"focus keyword \"{p.FocusKeyword}\" was not kept");

            JsonObject? brief = null;
            if (!string.IsNullOrWhiteSpace(p.Summary))
            {
                brief = new JsonObject { ["purpose"] = p.Summary.Trim() };
                var points = body.Headings.Where(h => h.Length > 0).Take(6).ToList();
                if (points.Count > 0) brief["key_points"] = new JsonArray(points.Select(h => (JsonNode)JsonValue.Create(h)).ToArray());
            }
            await CreatePageAsync(url, p.Title, description, _post, fields, seo.Count > 0 ? seo : null, brief, entry, ct);
        }

        // ---- quizzes

        private async Task QuizAsync(ImportQuiz q, CancellationToken ct)
        {
            q = q with { Description = Plain(q.Description) };
            var url = Paths.NormalizeUrl(q.Url);
            var entry = Entry("quiz", q.Title, url, Paths.UrlToTreePath(url), q.SourceId, q.SourceStatus);
            if (_quiz is null) { Skip(entry, "the learning package isn't installed, so the site has no Quiz pages"); return; }
            if (Paths.ValidateUrl(url) is { Count: > 0 } bad) { Skip(entry, $"the URL can't be used as it is: {string.Join(" ", bad)}"); return; }
            if (await s.Items.GetByPathAsync(site.Id, Paths.UrlToTreePath(url), ct) is { ArchivedAt: null } existing)
            {
                entry.Outcome = "kept";
                entry.ItemId = existing.Id;
                return;
            }
            var questions = new JsonArray();
            var number = 0;
            foreach (var question in q.Questions)
            {
                number++;
                var problem = question.Options.Count is < 2 or > 6 ? $"has {question.Options.Count} options (a quiz question takes 2 to 6)"
                    : question.CorrectIndex < 0 || question.CorrectIndex >= question.Options.Count ? "has no right answer among its options"
                    : string.IsNullOrWhiteSpace(question.Question) ? "has no question text"
                    : question.Question.Length > 500 ? "is longer than 500 characters"
                    : question.Options.Any(o => o.Length > 300) ? "has an option longer than 300 characters"
                    : null;
                if (problem is not null) { entry.Notes.Add($"question {number} was left out: it {problem}"); continue; }
                var item = new JsonObject
                {
                    ["question"] = question.Question,
                    ["options"] = new JsonArray(question.Options.Select(o => (JsonNode)JsonValue.Create(o)).ToArray()),
                    ["correct_index"] = question.CorrectIndex,
                };
                if (!string.IsNullOrWhiteSpace(question.Explanation))
                    item["explanation"] = Shorten(question.Explanation, 1000, entry, $"question {number}'s explanation");
                questions.Add(item);
            }
            if (questions.Count == 0) { Skip(entry, "no question could be brought in"); return; }
            if (questions.Count > 50) { entry.Notes.Add($"only the first 50 of {questions.Count} questions were kept"); while (questions.Count > 50) questions.RemoveAt(50); }
            if (!await EnsureParentsAsync(url, entry, ct)) return;

            var fields = new JsonObject { ["questions"] = questions };
            if (!string.IsNullOrWhiteSpace(q.Description)) fields["summary"] = Shorten(q.Description, 500, entry, "summary");
            if (q.SeriesKey is not null && _series.TryGetValue(q.SeriesKey, out var sr)) fields["series"] = new JsonObject { ["ref"] = sr.Item.Id };
            var description = string.IsNullOrWhiteSpace(q.Description) ? null : Shorten(q.Description, 300, null, null);
            await CreatePageAsync(url, q.Title, description, _quiz, fields, null, null, entry, ct);
        }

        // ---- authors and images

        private async Task<string?> AuthorAsync(string name, CancellationToken ct)
        {
            if (_author is null || string.IsNullOrWhiteSpace(name)) return null;
            name = name.Trim();
            if (_authors.TryGetValue(name, out var known)) return known;
            var slug = Paths.Slugify(name);
            var path = $"{Paths.DataRoot}/{Paths.Slugify(_author.Schema.Key)}/{slug}";
            var entry = Entry("author", name, null, path, null, null);
            if (await s.Items.GetByPathAsync(site.Id, path, ct) is { ArchivedAt: null } existing)
            {
                entry.Outcome = "kept";
                entry.ItemId = existing.Id;
                return _authors[name] = existing.Id;
            }
            var made = await CreateDataAsync(_author, name, slug, new JsonObject { ["name"] = Shorten(name, 120, entry, "name") }, entry, ct);
            return _authors[name] = made?.Item.Id!;
        }

        private async Task<string?> ImageAsync(FoundImage img, ImportEntry owner, CancellationToken ct)
        {
            if (_image is null) { owner.Notes.Add("images were left out: the site has no Image media type"); return null; }
            var url = Absolute(img.Src);
            if (url is null)
            {
                owner.Notes.Add($"an image ({img.Src}) was left out: pass the old site's address (--media-base) so its path can be found");
                return null;
            }
            if (_images.TryGetValue(url, out var known)) return known;

            var fileName = Uri.TryCreate(url, UriKind.Absolute, out var u) ? System.IO.Path.GetFileName(u.LocalPath) : "image";
            if (string.IsNullOrWhiteSpace(fileName)) fileName = "image";
            var bareName = System.IO.Path.GetFileNameWithoutExtension(fileName);
            var alt = img.Alt is null ? img.Caption : HtmlBlocks.KeepBrackets(img.Alt);
            var entry = Entry("image", alt ?? fileName, null, null, img.Src, null);
            if (string.IsNullOrWhiteSpace(alt))
            {
                alt = char.ToUpperInvariant(bareName.Replace('-', ' ').Replace('_', ' ')[0]) + bareName.Replace('-', ' ').Replace('_', ' ')[1..];
                entry.Notes.Add($"alt text \"{alt}\" was made from the file name; describe the image in the editor");
            }
            var fields = new JsonObject { ["url"] = url, ["alt"] = Shorten(alt, 250, entry, "alt text") };
            if (options.CopyMedia)
            {
                if (ctx.Media is null) entry.Notes.Add("media uploads aren't configured on this host, so the image still points at the old site");
                else if (options.Download is null) entry.Notes.Add("no downloader was given, so the image still points at the old site");
                else
                {
                    var bytes = await options.Download(url, ct);
                    if (bytes is null) entry.Notes.Add($"couldn't download {url}, so the image still points at the old site");
                    else
                    {
                        try
                        {
                            var file = await ctx.Media.SaveAsync(site.Key, fileName, bytes, options.DryRun, ct);
                            fields["url"] = file.Ref;
                            if (file.Width is int w && _image.Doc.PropertyNames.Contains("width")) fields["width"] = w;
                            if (file.Height is int h && _image.Doc.PropertyNames.Contains("height")) fields["height"] = h;
                        }
                        catch (CmsException e) { entry.Notes.Add($"{fileName} couldn't be stored ({e.Message}), so the image still points at the old site"); }
                    }
                }
            }
            var made = await CreateDataAsync(_image, Shorten(alt, 120, null, null), Paths.Slugify(bareName), fields, entry, ct);
            if (made is null) owner.Notes.Add($"an image ({img.Src}) was left out: {string.Join("; ", entry.Notes)}");
            return _images[url] = made?.Item.Id;
        }

        private string? Absolute(string src)
        {
            var t = src.Trim();
            if (t.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return t;
            if (t.StartsWith("//", StringComparison.Ordinal)) return "https:" + t;
            if (t.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) return "https://" + t[7..];
            if (string.IsNullOrWhiteSpace(options.MediaBaseUrl)) return null;
            return Uri.TryCreate(new Uri(options.MediaBaseUrl.TrimEnd('/') + "/"), t.TrimStart('/'), out var abs) && abs.Scheme == Uri.UriSchemeHttps ? abs.ToString() : null;
        }

        // ---- the tree above a post

        /// <summary>Makes sure every page above the URL exists, adding a blog index page where one is missing.</summary>
        private async Task<bool> EnsureParentsAsync(string url, ImportEntry entry, CancellationToken ct)
        {
            var segments = url.Trim('/').Split('/');
            for (var depth = 1; depth < segments.Length; depth++)
            {
                var parentUrl = "/" + string.Join('/', segments.Take(depth));
                var tree = Paths.UrlToTreePath(parentUrl);
                var item = await s.Items.GetByPathAsync(site.Id, tree, ct);
                if (item is { ArchivedAt: null })
                {
                    if (item.Kind is ItemKind.Page or ItemKind.Folder) continue;
                    Skip(entry, $"{parentUrl} is a {item.Kind.ToString().ToLowerInvariant()}, not a page");
                    return false;
                }
                if (item is not null) { Skip(entry, $"{parentUrl} was removed from ProofCMS (archived) and holds its URL"); return false; }
                if (_seriesByUrl.ContainsKey(parentUrl))
                {
                    // The series page should have been made already; if it couldn't be, its own entry says why.
                    Skip(entry, $"its series page {parentUrl} couldn't be created");
                    return false;
                }
                var title = options.IndexTitles.TryGetValue(parentUrl, out var t) ? t : Humanize(segments[depth - 1]);
                var indexEntry = Entry("index", title, parentUrl, tree, null, null);
                indexEntry.Notes.Add("added to keep the old URLs working; it lists the pages under it");
                var list = depth == 1 && segments.Length > 2
                    ? new JsonObject { ["source"] = "children", ["order"] = "title_asc", ["limit"] = 50 }
                    : new JsonObject { ["source"] = "children", ["order"] = "order_asc", ["limit"] = 50 };
                var fields = new JsonObject { ["zones"] = new JsonObject { ["main"] = new JsonArray(new JsonObject { ["id"] = "b1", ["type"] = "PostList", ["inline"] = list }) } };
                if (await CreatePageAsync(parentUrl, title, null, _index, fields, null, null, indexEntry, ct) is null)
                {
                    Skip(entry, $"the page above it ({parentUrl}) couldn't be created");
                    return false;
                }
            }
            return true;
        }

        // ---- writes

        private async Task<string?> CreatePageAsync(string url, string title, string? description, LoadedSchema schema, JsonObject fields,
            JsonObject? seo, JsonObject? brief, ImportEntry entry, CancellationToken ct)
        {
            var tree = Paths.UrlToTreePath(url);
            var parent = await s.Items.GetByPathAsync(site.Id, Paths.Parent(tree), ct);
            if (parent is null || parent.ArchivedAt is not null || parent.Kind is not (ItemKind.Folder or ItemKind.Page))
            {
                Skip(entry, $"the page above it ({Paths.TreePathToUrl(Paths.Parent(tree)) ?? Paths.Parent(tree)}) doesn't exist");
                return null;
            }
            if (!await UrlRules.IsFreeAsync(s, site, url, ct)) { Skip(entry, $"{url} is already taken in ProofCMS"); return null; }
            var now = ctx.Clock.UtcNow;
            var item = new Item
            {
                SiteId = site.Id, Kind = ItemKind.Page, SchemaId = schema.Schema.Id, ParentId = parent.Id, Slug = Paths.LastSegment(tree),
                Path = tree, Name = title.Trim(), CreatedBy = caller.UserId, CreatedAt = now,
            };
            if (schema.Doc.Zones.Count > 0 && fields["zones"] is null) fields["zones"] = new JsonObject();
            fields = Parsed(fields);
            var errors = await _writer.ValidateAsync(item, schema, fields, ct);
            if (errors.Count > 0) { Skip(entry, errors.Take(8).Select(e => e.ToString()).ToArray()); return null; }

            await s.Items.AddAsync(item, ct);
            var version = new ItemVersion
            {
                ItemId = item.Id, SiteId = site.Id, VersionNo = 1, Locale = site.DefaultLocale, CreatedBy = caller.UserId,
                Brief = brief is null ? "{}" : Review.ContentBrief.Merge("{}", brief).ToJson(),
            };
            var meta = new PageMeta { Url = url, Title = title.Trim(), Description = description?.Trim(), Seo = seo };
            var diff = await _writer.SaveAsync(item, version, fields, meta, isNew: true, schema, ct);
            await s.Routes.UpsertAsync(new Route { SiteId = site.Id, Locale = version.Locale, Path = url, ItemId = item.Id, Kind = RouteKind.Canonical, StatusCode = 200 }, ct);
            await Audit.WriteAsync(s, ctx, caller, "import", $"Imported draft page {url} \"{item.Name}\" ({schema.Schema.Key}), batch {report.BatchId}.",
                site.Id, item.Id, version.Id, diff, ct: ct);
            Created(entry, item, version);
            return item.Id;
        }

        private async Task<(Item Item, ItemVersion Version)?> CreateDataAsync(LoadedSchema schema, string name, string slug, JsonObject fields,
            ImportEntry entry, CancellationToken ct)
        {
            if (!Paths.IsValidSlug(slug)) slug = Paths.Slugify(slug);
            var folderPath = $"{Paths.DataRoot}/{Paths.Slugify(schema.Schema.Key)}";
            var path = $"{folderPath}/{slug}";
            for (var n = 2; await s.Items.GetByPathAsync(site.Id, path, ct) is not null && n < 100; n++) path = $"{folderPath}/{slug}-{n}";
            entry.Path = path;
            fields = Parsed(fields);
            var probe = new Item
            {
                SiteId = site.Id, Kind = schema.Schema.Kind == SchemaKind.Media ? ItemKind.Media : ItemKind.Content, SchemaId = schema.Schema.Id,
                Slug = Paths.LastSegment(path), Path = path, Name = name.Trim(), CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow,
            };
            var errors = await _writer.ValidateAsync(probe, schema, fields, ct);
            if (errors.Count > 0) { Skip(entry, errors.Take(8).Select(e => e.ToString()).ToArray()); return null; }

            var folder = await s.Items.GetByPathAsync(site.Id, folderPath, ct);
            if (folder is null)
            {
                var dataRoot = await s.Items.GetByPathAsync(site.Id, Paths.DataRoot, ct)
                    ?? throw CmsException.Invalid($"Site {site.Key} has no /data root.", "Ask an Admin to repair the site.");
                folder = new Item
                {
                    SiteId = site.Id, Kind = ItemKind.Folder, ParentId = dataRoot.Id, Slug = Paths.Slugify(schema.Schema.Key), Path = folderPath,
                    Name = schema.Schema.Name, CreatedBy = caller.UserId, CreatedAt = ctx.Clock.UtcNow,
                };
                await s.Items.AddAsync(folder, ct);
            }
            probe.ParentId = folder.Id;
            await s.Items.AddAsync(probe, ct);
            var version = new ItemVersion { ItemId = probe.Id, SiteId = site.Id, VersionNo = 1, Locale = site.DefaultLocale, CreatedBy = caller.UserId };
            var diff = await _writer.SaveAsync(probe, version, fields, null, isNew: true, schema, ct);
            await Audit.WriteAsync(s, ctx, caller, "import", $"Imported draft {schema.Schema.Key} \"{probe.Name}\" at {path}, batch {report.BatchId}.",
                site.Id, probe.Id, version.Id, diff, ct: ct);
            Created(entry, probe, version);
            return (probe, version);
        }

        // ---- report

        private ImportEntry Entry(string kind, string title, string? url, string? path, string? sourceId, string? status)
        {
            var e = new ImportEntry { Kind = kind, Title = title, Url = url, Path = path, SourceId = sourceId, SourceStatus = status };
            report.Entries.Add(e);
            return e;
        }

        private void Created(ImportEntry entry, Item item, ItemVersion version)
        {
            entry.ItemId = item.Id;
            entry.Path = item.Path;
            entry.Outcome = Done;
            _created.Add((entry, version));
        }

        private static void Skip(ImportEntry entry, params string[] why)
        {
            entry.Outcome = "skipped";
            entry.Notes.AddRange(why);
        }

        /// <summary>Shortens to the field's limit; says so in the entry when text was cut.</summary>
        private static string Shorten(string text, int max, ImportEntry? entry, string? what)
        {
            var t = text.Trim();
            if (t.Length <= max) return t;
            if (entry is not null && what is not null) entry.Notes.Add($"the {what} was shortened to {max} characters");
            return HtmlBlocks.Shorten(t, max);
        }

        /// <summary>Text for a plain field: tags removed, entities decoded. Null when empty.</summary>
        private static string? Plain(string? text) => string.IsNullOrWhiteSpace(text) ? null : HtmlBlocks.PlainText(text) is { Length: > 0 } t ? t : null;

        /// <summary>The validator reads values as a client would send them, so built objects go through JSON text once.</summary>
        private static JsonObject Parsed(JsonObject fields) => JsonNode.Parse(fields.ToJsonString())!.AsObject();

        private static JsonObject RichBlock(string id, string body) =>
            new() { ["id"] = id, ["type"] = "RichText", ["inline"] = new JsonObject { ["body"] = body } };

        private static string Humanize(string slug)
        {
            var words = slug.Replace('-', ' ').Trim();
            return words.Length == 0 ? slug : char.ToUpper(words[0], CultureInfo.InvariantCulture) + words[1..];
        }
    }
}

/// <summary>
/// Takes an import back: archives the items it created that nobody has published or changed since, and frees their URLs so
/// the import can run again. Anything published, edited, or linked from content added later stays, and the report says why.
/// </summary>
public sealed class ImportUndo(CmsContext ctx)
{
    public async Task<ImportReport> ExecuteAsync(CallerContext caller, ImportReport imported, bool dryRun, bool force = false, CancellationToken ct = default)
    {
        if (imported.Action != "import") throw CmsException.Invalid("That report is not from an import.", "Pass the JSON report the import wrote.");
        if (imported.DryRun) throw CmsException.Invalid("That report is from a dry run, which wrote nothing.", "Pass the report of the real run.");
        var report = new ImportReport { BatchId = imported.BatchId, Action = "undo", DryRun = dryRun, At = ctx.Clock.UtcNow, Source = imported.Source };
        await using var s = await ctx.Store.OpenAsync(ct);
        var site = await Load.SiteAsync(s, caller, imported.Site, Permission.EditContent, ct);
        report.Site = site.Key;
        var created = imported.Entries.Where(e => e.Outcome == "created" && e.ItemId is not null).ToList();

        // Last made first: posts before the images and series they point at, child pages before their parents. An item that
        // something else from the batch still links to or sits under waits for the next pass, until a pass removes nothing.
        var waiting = new List<(ImportEntry Entry, ImportEntry Source, Item Item, ItemVersion? Latest)>();
        foreach (var e in Enumerable.Reverse(created))
        {
            var entry = new ImportEntry { Kind = e.Kind, Title = e.Title, Url = e.Url, Path = e.Path, ItemId = e.ItemId, SourceId = e.SourceId, SourceStatus = e.SourceStatus };
            report.Entries.Add(entry);
            var item = await s.Items.GetAsync(e.ItemId!, ct);
            if (item is null || item.SiteId != site.Id) { Keep(entry, "it isn't on this site"); continue; }
            if (item.ArchivedAt is not null) { Keep(entry, "it was already removed"); continue; }
            if (item.LiveVersionId is not null) { Keep(entry, "it has been published since the import"); continue; }
            var latest = item.LatestVersionId is null ? null : await s.Versions.GetAsync(item.LatestVersionId, ct);
            if (!force && (latest is null || latest.VersionNo != 1 || latest.State != VersionState.Draft || latest.ContentHash != e.ContentHash))
            {
                Keep(entry, "someone has changed or submitted it since the import (run undo with --force to remove it anyway)");
                continue;
            }
            waiting.Add((entry, e, item, latest));
        }

        for (var progress = true; progress && waiting.Count > 0;)
        {
            progress = false;
            foreach (var w in waiting.ToList())
            {
                if (await LinkedFromAsync(s, w.Item, ct) is not null) continue;
                var children = await s.Items.ListChildrenAsync(site.Id, w.Item.Id, 0, 50, ct);
                if (children.Any(c => c.ArchivedAt is null)) continue;

                foreach (var r in await s.Routes.ListForItemAsync(w.Item.Id, ct))
                    if (r.Kind == RouteKind.Canonical) await s.Routes.DeleteAsync(site.Id, r.Locale, r.Path, ct);
                w.Item.ArchivedAt = ctx.Clock.UtcNow;
                w.Item.Path = $"/archive/{imported.BatchId}/{w.Item.Id}";
                await s.Items.UpdateAsync(w.Item, ct);
                if (w.Latest is not null)
                    await s.Outbox.EnqueueAsync(OutboxKinds.VersionSaved, JsonSerializer.Serialize(new { version_id = w.Latest.Id, item_id = w.Item.Id, site_id = site.Id }), ct);
                await Audit.WriteAsync(s, ctx, caller, "import_undo", $"Removed imported draft {w.Source.Url ?? w.Source.Path} (batch {imported.BatchId}).", site.Id, w.Item.Id, ct: ct);
                w.Entry.Outcome = dryRun ? "would_remove" : "removed";
                waiting.Remove(w);
                progress = true;
            }
        }
        foreach (var w in waiting)
        {
            var from = await LinkedFromAsync(s, w.Item, ct);
            var child = (await s.Items.ListChildrenAsync(site.Id, w.Item.Id, 0, 50, ct)).FirstOrDefault(c => c.ArchivedAt is null);
            Keep(w.Entry, from is not null ? $"{from} links to it" : $"{child?.Path} sits under it");
        }
        if (!dryRun) await s.CommitAsync(ct);
        return report;
    }

    private static void Keep(ImportEntry entry, string why)
    {
        entry.Outcome = "kept";
        entry.Notes.Add(why);
    }

    /// <summary>The path of a current page or item that links to this one, if any.</summary>
    private static async Task<string?> LinkedFromAsync(IStoreSession s, Item item, CancellationToken ct)
    {
        foreach (var r in await s.References.ListToItemAsync(item.Id, ct))
        {
            if (r.FromItemId == item.Id) continue;
            var from = await s.Items.GetAsync(r.FromItemId, ct);
            if (from is null || from.ArchivedAt is not null) continue;
            if (r.FromVersionId == from.LatestVersionId || r.FromVersionId == from.LiveVersionId) return from.Path;
        }
        return null;
    }
}

/// <summary>
/// Submits an import's drafts in the order their links need: images and authors, index pages from the top down, series, posts,
/// then quizzes. On a Lite site each one publishes as it is submitted; on a Proof site each goes into review or to an Approver,
/// who should approve them in the same order (a page can't go live before what it links to).
/// </summary>
public sealed class ImportSubmit(CmsContext ctx)
{
    private static readonly string[] Order = ["image", "author", "index", "series", "post", "quiz"];

    public async Task<ImportReport> ExecuteAsync(CallerContext caller, ImportReport imported, string? note = null, CancellationToken ct = default)
    {
        if (imported.Action != "import" || imported.DryRun) throw CmsException.Invalid("That report is not from a real import.", "Pass the JSON report the run wrote.");
        var report = new ImportReport { BatchId = imported.BatchId, Action = "submit", At = ctx.Clock.UtcNow, Source = imported.Source, Site = imported.Site };
        var ordered = imported.Entries
            .Where(e => e.Outcome == "created" && e.ItemId is not null)
            .OrderBy(e => Array.IndexOf(Order, e.Kind))
            .ThenBy(e => e.Kind == "index" ? (e.Url ?? "").Count(c => c == '/') : 0)
            .ToList();
        var submit = new Authoring.SubmitForApproval(ctx);
        foreach (var e in ordered)
        {
            var entry = new ImportEntry { Kind = e.Kind, Title = e.Title, Url = e.Url, Path = e.Path, ItemId = e.ItemId, SourceStatus = e.SourceStatus };
            report.Entries.Add(entry);
            try
            {
                var result = await submit.ExecuteAsync(caller, new Authoring.SubmitInput(e.ItemId!, note ?? $"Imported from {imported.Source ?? "another CMS"} (batch {imported.BatchId})."),
                    WriteOptions.Default, ct);
                entry.Outcome = result.Summary.StartsWith("Published", StringComparison.Ordinal) ? "published" : "submitted";
                if (result.Summary.Contains("failed", StringComparison.OrdinalIgnoreCase)) entry.Notes.Add(result.Summary);
            }
            catch (CmsException x) when (x.Code == ErrorCode.Conflict)
            {
                entry.Outcome = "kept";
                entry.Notes.Add("it isn't a draft any more, so it was left as it is");
            }
            catch (CmsException x)
            {
                entry.Outcome = "skipped";
                entry.Notes.Add(x.Message);
                entry.Notes.AddRange(x.Details.Take(5));
            }
        }
        return report;
    }
}

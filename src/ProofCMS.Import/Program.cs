using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProofCMS.Core;
using ProofCMS.Hosting;
using ProofCMS.Identity;
using ProofCMS.Import;
using ProofCMS.Repository;
using ProofCMS.Services;
using ProofCMS.Services.Import;

// proofcms-import: brings TechWayFit CMS content into a ProofCMS site as drafts.
//   export  pull posts, series and quizzes from TechWayFit CMS's MCP endpoint into a folder
//   plan    dry run: read the folder, check every page against the site, write the report, change nothing
//   run     the same, and write the drafts
//   submit  submit a run's drafts in the order their links need (on a Lite site they publish as they go)
//   undo    remove what a run created (only items nobody has published or changed since)
return await Cli.MainAsync(args);

internal static class Cli
{
    private const string Usage = """
        proofcms-import <command> [options]

          export  --twf-url <TechWayFit CMS MCP URL> --out <folder> [--token <bearer token> | --header "Name: value"]
                  (with neither, it opens your browser to sign in to TechWayFit CMS)
          plan    --from <export folder> --site <site key> --as <your ProofCMS email> [--media-base https://techwayfit.com]
                  [--copy-media] [--config <ProofCMS appsettings.json>]... [--report <folder>]
          run     same options as plan; writes the drafts
          submit  --report-file <import-….json> --as <email> [--config …]
          undo    --report-file <import-….json> --as <email> [--dry-run] [--force] [--config …]

        plan, run, submit and undo connect to the ProofCMS database with the settings in --config (use the MCP host's appsettings.json,
        so images land in the same media folder) and environment variables such as ConnectionStrings__ProofCMS.
        """;

    public static async Task<int> MainAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            Console.WriteLine(Usage);
            return args.Length == 0 ? 1 : 0;
        }
        var command = args[0];
        Options o;
        try { o = Options.Parse(args.Skip(1).ToArray()); }
        catch (ArgumentException e) { Console.Error.WriteLine(e.Message); Console.Error.WriteLine(Usage); return 2; }

        try
        {
            return command switch
            {
                "export" => await ExportAsync(o),
                "plan" => await ImportAsync(o, dryRun: true),
                "run" => await ImportAsync(o, dryRun: false),
                "submit" => await SubmitAsync(o),
                "undo" => await UndoAsync(o),
                _ => Fail($"Unknown command '{command}'."),
            };
        }
        catch (CmsException e)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            foreach (var d in e.Details) Console.Error.WriteLine($"  - {d}");
            if (!string.IsNullOrEmpty(e.Fix)) Console.Error.WriteLine($"  {e.Fix}");
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or InvalidOperationException
            or System.Text.Json.JsonException or System.Data.Common.DbException or System.Net.Sockets.SocketException)
        {
            Console.Error.WriteLine($"error: {e.Message}");
            return 1;
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.Error.WriteLine(Usage);
        return 2;
    }

    // ---- export

    private static async Task<int> ExportAsync(Options o)
    {
        var url = o.Required("twf-url");
        var outDir = o.Required("out");
        var headers = new List<(string, string)>();
        if (o.Get("token") is { } token) headers.Add(("Authorization", $"Bearer {token}"));
        foreach (var h in o.All("header"))
        {
            var colon = h.IndexOf(':');
            if (colon <= 0) throw new ArgumentException($"--header needs \"Name: value\", got '{h}'.");
            headers.Add((h[..colon].Trim(), h[(colon + 1)..].Trim()));
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        var endpoint = new Uri(url);
        var client = new McpHttpClient(http, endpoint, headers)
        {
            // No token given: sign in through the browser, as Claude does when it connects to TechWayFit CMS.
            SignIn = headers.Count == 0 ? (challenge, ct) => McpOAuth.SignInAsync(http, endpoint, challenge, Console.Out, ct) : null,
        };
        var summary = await new TechWayFitExport(client).WriteAsync(outDir, Console.Out, CancellationToken.None);
        Console.WriteLine(summary);
        return 0;
    }

    // ---- plan / run

    private static async Task<int> ImportAsync(Options o, bool dryRun)
    {
        var from = o.Required("from");
        var siteKey = o.Required("site");
        var email = o.Required("as");
        var bundle = TechWayFitFolder.Read(from);
        Console.WriteLine($"Read {bundle.Posts.Count} posts, {bundle.Series.Count} series and {bundle.Quizzes.Count} quizzes from {from}.");

        using var host = BuildHost(o);
        var ctx = host.Services.GetRequiredService<CmsContext>();
        var caller = await CallerAsync(ctx.Store, email);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        var options = new ImportOptions
        {
            DryRun = dryRun,
            MediaBaseUrl = o.Get("media-base"),
            CopyMedia = o.Has("copy-media"),
            Download = (u, ct) => DownloadAsync(http, u, ct),
            IndexTitles = new Dictionary<string, string> { ["/blogs"] = "Blogs" },
        };
        var report = await new BlogImport(ctx).ExecuteAsync(caller, siteKey, bundle, options, CancellationToken.None);
        var (json, md) = Save(report, o.Get("report") ?? Directory.GetCurrentDirectory(), dryRun ? "plan" : "import");
        PrintTotals(report);
        Console.WriteLine($"Report: {md}");
        if (!dryRun) Console.WriteLine($"Undo list: {json} (keep it: `undo --report-file` needs it)");
        return report.HasProblems ? 3 : 0;
    }

    // ---- submit

    private static async Task<int> SubmitAsync(Options o)
    {
        var file = o.Required("report-file");
        var email = o.Required("as");
        var imported = ImportReport.FromJson(await File.ReadAllTextAsync(file));
        using var host = BuildHost(o);
        var ctx = host.Services.GetRequiredService<CmsContext>();
        var caller = await CallerAsync(ctx.Store, email);
        var report = await new ImportSubmit(ctx).ExecuteAsync(caller, imported, null, CancellationToken.None);
        var (_, md) = Save(report, Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".", "submit");
        PrintTotals(report);
        Console.WriteLine($"Report: {md}");
        return report.HasProblems ? 3 : 0;
    }

    // ---- undo

    private static async Task<int> UndoAsync(Options o)
    {
        var file = o.Required("report-file");
        var email = o.Required("as");
        var imported = ImportReport.FromJson(await File.ReadAllTextAsync(file));
        using var host = BuildHost(o);
        var ctx = host.Services.GetRequiredService<CmsContext>();
        var caller = await CallerAsync(ctx.Store, email);
        var dryRun = o.Has("dry-run");
        var report = await new ImportUndo(ctx).ExecuteAsync(caller, imported, dryRun, o.Has("force"), CancellationToken.None);
        var (_, md) = Save(report, Path.GetDirectoryName(Path.GetFullPath(file)) ?? ".", dryRun ? "undo-plan" : "undo");
        PrintTotals(report);
        Console.WriteLine($"Report: {md}");
        return 0;
    }

    // ---- helpers

    private static IHost BuildHost(Options o)
    {
        var configs = o.All("config").Select(Path.GetFullPath).ToList();
        foreach (var c in configs)
            if (!File.Exists(c)) throw new FileNotFoundException($"Settings file not found: {c}");
        // Relative paths in the settings (PublishRoot, MediaRoot, keys) mean the same as they do for the server that uses them.
        if (configs.Count > 0) Directory.SetCurrentDirectory(Path.GetDirectoryName(configs[0])!);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ContentRootPath = configs.Count > 0 ? Path.GetDirectoryName(configs[0]) : AppContext.BaseDirectory,
        });
        if (configs.Count == 0) builder.Configuration.AddJsonFile(Path.Combine(AppContext.BaseDirectory, "appsettings.json"), optional: true);
        foreach (var c in configs) builder.Configuration.AddJsonFile(c, optional: false);
        builder.Configuration.AddEnvironmentVariables();
        builder.Configuration.UseLegacyLiteCmsSettings();
        builder.Services.AddProofCms(builder.Configuration);
        return builder.Build();
    }

    private static async Task<CallerContext> CallerAsync(IStore store, string email)
    {
        await using var s = await store.OpenAsync();
        var user = await s.Identity.GetUserByEmailAsync(email.Trim())
            ?? throw CmsException.NotFound("User", email, "Use the email you sign in to ProofCMS with.");
        if (!user.Active) throw CmsException.Invalid($"{email} is deactivated in ProofCMS.");
        return CallerFactory.Build(user, await s.Identity.ListGroupsForUserAsync(user.Id), "proofcms-import", authMethod: "cli");
    }

    private static async Task<byte[]?> DownloadAsync(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync(url, ct);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsByteArrayAsync(ct) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private static (string Json, string Markdown) Save(ImportReport report, string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var stamp = report.At.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var json = Path.Combine(folder, $"{name}-{report.Site}-{stamp}.json");
        var md = Path.ChangeExtension(json, ".md");
        File.WriteAllText(json, report.ToJson());
        File.WriteAllText(md, report.ToMarkdown());
        return (json, md);
    }

    private static void PrintTotals(ImportReport report)
    {
        var verb = report.DryRun ? "Dry run" : report.Action switch { "undo" => "Undo", "submit" => "Submit", _ => "Import" };
        var groups = report.Entries.GroupBy(e => e.Outcome).Select(g => $"{g.Count()} {g.Key.Replace('_', ' ')}");
        Console.WriteLine($"{verb} on site {report.Site}: {string.Join(", ", groups)}.");
        foreach (var e in report.Entries.Where(e => e.Outcome == "skipped").Take(20))
            Console.WriteLine($"  {(report.Action == "submit" ? "not submitted" : "not brought in")}: {e.Kind} {e.Url ?? e.Title}: {string.Join("; ", e.Notes.Take(2))}");
    }
}

/// <summary>--name value pairs and --flag switches; a name may repeat (--config a --config b).</summary>
internal sealed class Options
{
    private static readonly HashSet<string> Flags = ["copy-media", "dry-run", "force"];
    private readonly Dictionary<string, List<string>> _values = new(StringComparer.OrdinalIgnoreCase);

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (!a.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{a}'.");
            var name = a[2..];
            var eq = name.IndexOf('=');
            string value;
            if (eq > 0) { value = name[(eq + 1)..]; name = name[..eq]; }
            else if (Flags.Contains(name)) value = "true";
            else if (i + 1 < args.Length) value = args[++i];
            else throw new ArgumentException($"--{name} needs a value.");
            if (!o._values.TryGetValue(name, out var list)) o._values[name] = list = [];
            list.Add(value);
        }
        return o;
    }

    public string? Get(string name) => _values.TryGetValue(name, out var v) ? v[^1] : null;
    public IReadOnlyList<string> All(string name) => _values.TryGetValue(name, out var v) ? v : [];
    public bool Has(string name) => _values.ContainsKey(name);
    public string Required(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.");
}

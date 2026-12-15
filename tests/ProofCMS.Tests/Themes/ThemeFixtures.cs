using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Core;

namespace ProofCMS.Tests.Themes;

/// <summary>
/// Pages that exercise every built-in look. Their HTML from the C# renderer that the default theme replaced is kept
/// under Themes/Golden, so the default theme must render each one byte for byte the same.
/// </summary>
public static class ThemeFixtures
{
    public sealed record Case(string Name, PublishedPage Page, Site Site, bool Preview = false, string? CanonicalBase = null,
        IReadOnlyDictionary<string, string>? Renderers = null, string? FormsBaseUrl = null);

    public sealed record FragmentCase(string Name, PublishedBlock Block, IReadOnlyDictionary<string, string>? Renderers, string SiteKey, string? FormsBaseUrl);

    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    public static Site Site(string settings = """
        { "layout": { "nav": [ { "label": "Home", "url": "/" }, { "label": "Blog & news", "url": "/blog?x=1&y=2" } ], "footer": "© TechWayFit — 2026" },
          "theme": { "accent": "#0f766e" } }
        """) => new() { Id = "site_1", Key = "demo", Name = "Demo <Site> & Co's", Settings = settings };

    private static PublishedPage Page(string url, string? title, Dictionary<string, List<PublishedBlock>> zones, string? description = null, JsonObject? seo = null) => new()
    {
        Site = "demo", Url = url, Locale = "en", ItemId = "itm_page1", VersionId = "ver_1", Schema = "LandingPage",
        Meta = new PublishedMeta { Title = title, Description = description, Seo = seo }, Zones = zones,
    };

    private static PublishedBlock B(string id, string type, string data, string? variant = null, string source = "inline", string? itemId = null, string? include = null) =>
        new() { Id = id, Type = type, Source = source, ItemId = itemId, Include = include, Variant = variant, Data = J(data) };

    public static IEnumerable<Case> Cases()
    {
        yield return new("hero-and-zones", Page("/", "Welcome & hello", new()
        {
            ["hero"] = [B("b_hero", "Hero", """
                { "title": "Build <fast> & ship", "subtitle": "Café owners' favourite — 100% \"real\"",
                  "image": { "url": "https://cdn.example.com/a.png", "alt": "A \"hero\" image", "width": 1200, "height": 630 },
                  "cta": { "_component": "Link", "label": "Get started", "kind": "page", "href": "/start", "new_tab": true } }
                """, variant: "dark")],
            ["main"] = [
                B("b_rt1", "RichText", """{ "body": "<p>Hello <strong>there</strong> <a href=\"https://ok.example/?a=1&b=2\">ok</a> <script>x</script></p>" }"""),
                B("b_rt2", "RichText", """{ "body": "## Heading *one*\n\nSome **bold** text and [a link](/about) and [bad](javascript:alert(1)).\n\n- first\n- second item\n\nLast para é ü 😀" }"""),
                B("b_t1", "Testimonial", """{ "quote": "It's \"great\" <really>", "author": "Asha", "role": "CTO & founder" }""", variant: "centered"),
                B("b_t2", "Testimonial", """{ "quote": "Short", "author": "Ben" }"""),
            ],
            ["sidebar"] = [
                B("b_car", "Carousel", """
                    { "title": "Slides", "slides": [
                      { "title": "One", "image": { "url": "/media/1.jpg", "alt": "first" }, "link": { "_component": "Link", "label": "One", "href": "/one" } },
                      { "caption": "Two & more", "image": { "url": "/media/2.jpg" }, "link": { "url": "https://ex.com/two", "new_tab": true } },
                      { "title": "Three", "link": { "href": "javascript:alert(1)" } },
                      { "title": "Four", "link": { "label": "no href" } },
                      { "image": { "url": "/media/5.jpg", "alt": "only image" } },
                      "not an object"
                    ] }
                    """, variant: "Bad Variant!"),
            ],
        }, description: "A page about <things> & stuff", seo: J("""
            { "og:title": "OG <title>", "og:image": "https://cdn.example.com/og.png", "twitter:card": "summary", "og:nested": { "a": 1 },
              "structured_data": { "@type": "Organization", "name": "</script><script>alert(1)</script>" } }
            """)), Site(), CanonicalBase: "https://www.example.com/");

        yield return new("no-hero-preview", Page("/about/team/", "Our team", new()
        {
            ["main"] = [
                B("b_gen", "Pricing", """
                    { "id": "skip", "type": "skip", "title": "Plans & prices", "tagline": "Simple <pricing>",
                      "body": "Line one\nLine two with **bold**",
                      "long": "This text is long enough to be treated as Markdown by the generic renderer because it runs past one hundred and twenty characters in total length.",
                      "logo": { "url": "/media/logo.svg", "alt": "Logo", "type": "Image" },
                      "photo": { "url": "/media/p.jpg", "alt": "" },
                      "more": { "url": "/more", "label": "More & more" },
                      "link2": { "url": "javascript:void(0)" },
                      "tiers": [ { "title": "Free" }, { "name": "Pro" }, { "price": 10 }, "Enterprise <custom>", 42, null ],
                      "count": 3, "flag": true, "nothing": null, "obj": { "a": 1 } }
                    """),
                B("b_hidden", "Secret", """{ "title": "Should not show" }"""),
                B("b_mapped", "Banner", """{ "title": "Banner as hero", "subtitle": "via mapping", "cta": { "url": "/go" } }"""),
                B("b_inc", "Testimonial", """{ "quote": "q" }""", source: "shared", itemId: "itm_shared1", include: "itm_shared1"),
                B("b_rt3", "RichText", """{ "body": 42 }"""),
                B("b_hero2", "Hero", """{ "headline": "Fallback headline", "image": { "alt": "no url" } }"""),
            ],
        }), Site("""{ "theme": { "accent": "red; } body { x" } }"""), Preview: true,
            Renderers: new Dictionary<string, string> { ["Secret"] = "hidden", ["Banner"] = "Hero", ["Pricing"] = "generic" });

        yield return new("forms", Page("/contact", null, new()
        {
            ["main"] = [
                B("b_form", "Form", """
                    { "title": "Contact us", "intro": "We reply <fast>", "submit_label": "Send it", "success_message": "Thanks! We'll be in touch.",
                      "fields": [
                        { "name": "name", "label": "Your name", "type": "text", "required": true, "placeholder": "Jane & co" },
                        { "name": "email", "label": "Email", "type": "email", "required": true, "help": "We never share it" },
                        { "name": "phone", "label": "Phone", "type": "tel" },
                        { "name": "site", "label": "Website", "type": "url", "max_length": 200 },
                        { "name": "msg", "label": "Message", "type": "textarea", "placeholder": "Say hi" },
                        { "name": "size", "label": "Team size", "type": "select", "options": ["1-10", "11-50", "50+ <big>"], "required": true },
                        { "name": "plan", "label": "Plan", "type": "radio", "options": ["Free", "Pro"], "required": true, "help": "Pick one" },
                        { "name": "agree", "label": "I agree", "type": "checkbox", "required": true },
                        { "name": "when", "label": "Start date", "type": "date" },
                        { "name": "seats", "label": "Seats", "type": "number" },
                        { "name": "src", "label": "Source", "type": "hidden", "value": "web" }
                      ] }
                    """),
                B("b_form2", "Form", """{ "fields": [ { "name": "q", "label": "Question" } ] }""", source: "shared", itemId: "itm form/2"),
                B("b_inc2", "Form", """{ }""", source: "shared", itemId: "itm_f3", include: "itm_f3"),
            ],
        }), Site("{}"), CanonicalBase: "https://x.example", FormsBaseUrl: "https://cms.example.com/");

        yield return new("forms-preview", Page("/contact", "Contact", new()
        {
            ["main"] = [B("b_form", "Form", """{ "title": "Preview form", "fields": [ { "name": "a", "label": "A", "type": "text" } ] }""")],
        }), Site(), Preview: true);

        yield return new("empty", Page("/empty", "Nothing here", new()), Site("""{ "layout": { "nav": [ { "label": "No url" }, "bad" ] } }"""));
    }

    public static IEnumerable<FragmentCase> Fragments()
    {
        yield return new("fragment-testimonial", B("itm_t", "Testimonial", """{ "quote": "Shared & reused", "author": "Chen", "role": "PM" }""", source: "shared", itemId: "itm_t"), null, "demo", null);
        yield return new("fragment-form", B("itm_f", "Form", """{ "title": "Shared form", "fields": [ { "name": "email", "label": "Email", "type": "email" } ] }""", source: "shared", itemId: "itm_f"),
            null, "demo", "https://cms.example.com");
        yield return new("fragment-mapped", B("itm_m", "Quote", """{ "quote": "Mapped", "author": "Dee" }""", source: "shared", itemId: "itm_m"),
            new Dictionary<string, string> { ["Quote"] = "Testimonial" }, "demo", null);
        yield return new("fragment-hidden", B("itm_h", "Quote", """{ "quote": "Hidden" }""", source: "shared", itemId: "itm_h"),
            new Dictionary<string, string> { ["Quote"] = "hidden" }, "demo", null);
    }
}

using System.Text.Json.Nodes;
using ProofCMS.Contracts;
using ProofCMS.Publishing;
using ProofCMS.Publishing.Themes;
using Xunit;

namespace ProofCMS.Tests.Themes;

public class ThemeTests
{
    private static string Golden(string name)
    {
        var text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Themes", "Golden", name + ".html"));
        // A checkout with CRLF line endings shouldn't fail the comparison.
        return text.Replace("\r\n", "\n");
    }

    public static IEnumerable<object[]> PageCases() => ThemeFixtures.Cases().Select(c => new object[] { c.Name });
    public static IEnumerable<object[]> FragmentCases() => ThemeFixtures.Fragments().Select(f => new object[] { f.Name });

    [Theory]
    [MemberData(nameof(PageCases))]
    public void Default_theme_renders_pages_exactly_like_the_old_renderer(string name)
    {
        var c = ThemeFixtures.Cases().Single(x => x.Name == name);
        var html = HtmlRenderer.Render(c.Page, c.Site, c.CanonicalBase, c.Preview, c.Renderers, c.FormsBaseUrl);
        Assert.Equal(Golden(name), html);
    }

    [Theory]
    [MemberData(nameof(FragmentCases))]
    public void Default_theme_renders_fragments_exactly_like_the_old_renderer(string name)
    {
        var f = ThemeFixtures.Fragments().Single(x => x.Name == name);
        var html = HtmlRenderer.RenderFragment(f.Block, f.Renderers, f.SiteKey, f.FormsBaseUrl);
        Assert.Equal(Golden(name), html);
    }

    [Fact]
    public void Default_theme_is_built_in_and_chosen_by_site_settings()
    {
        Assert.Contains(ThemeLibrary.DefaultName, ThemeLibrary.Names);
        Assert.Same(ThemeLibrary.Default, ThemeLibrary.ForSite(new JsonObject()));
        Assert.Same(ThemeLibrary.Default, ThemeLibrary.ForSite(Settings("""{ "theme": { "name": "default" } }""")));
        // An unknown theme name falls back to the default theme rather than failing the publish.
        Assert.Same(ThemeLibrary.Default, ThemeLibrary.ForSite(Settings("""{ "theme": { "name": "no-such-theme" } }""")));
        Assert.Same(ThemeLibrary.Default, HtmlRenderer.ThemeFor(ThemeFixtures.Site()));
        Assert.Contains("Hero", ThemeLibrary.Default.Components);
    }

    [Fact]
    public void A_child_theme_uses_its_variant_template_then_falls_back_to_its_parent()
    {
        var child = Child(new()
        {
            ["components/Testimonial.quote.liquid"] = "<q>{{ data.quote }}</q>\n",
        });
        Assert.Equal("child", child.Name);
        Assert.Same(ThemeLibrary.Default, child.Parent);

        var quote = Fragment(child, Block("Testimonial", """{ "quote": "Hi & bye", "author": "Ana" }""", "quote"));
        Assert.Equal("""<div class="lc-block lc-testimonial lc-variant-quote" data-block="b1"><q>Hi &amp; bye</q></div>""" + "\n", quote);

        // No template for this variant, or an invalid variant: the parent's Testimonial template.
        var plain = Fragment(child, Block("Testimonial", """{ "quote": "Hi", "author": "Ana" }""", "card"));
        Assert.Equal(Fragment(ThemeLibrary.Default, Block("Testimonial", """{ "quote": "Hi", "author": "Ana" }""", "card")), plain);
        var invalid = Fragment(child, Block("Testimonial", """{ "quote": "Hi" }""", "../quote"));
        Assert.DoesNotContain("<q>", invalid);
    }

    [Fact]
    public void Unknown_components_render_with_the_generic_template()
    {
        var html = Fragment(ThemeLibrary.Default, Block("PriceTable", """{ "title": "Plans", "note": "Billed <yearly>" }"""));
        Assert.Contains("<h2>Plans</h2>", html);
        Assert.Contains("Billed &lt;yearly&gt;", html);

        var child = Child(new() { ["components/_generic.liquid"] = "generic:{{ block.type }}" });
        Assert.Equal("""<div class="lc-block lc-pricetable" data-block="b1">generic:PriceTable</div>""" + "\n",
            Fragment(child, Block("PriceTable", "{}")));
    }

    [Fact]
    public void Component_tag_renders_a_nested_component_with_its_own_template()
    {
        var child = Child(new()
        {
            ["components/Banner.liquid"] = "<p>{{ data.text }}</p>{% component data.cta %}{% component data.missing %}",
        });
        var html = Fragment(child, Block("Banner", """
            { "text": "Join <us>", "cta": { "_component": "Link", "label": "Sign up", "href": "/join" } }
            """));
        Assert.Equal("""<div class="lc-block lc-banner" data-block="b1"><p>Join &lt;us&gt;</p><a href="/join">Sign up</a></div>""" + "\n", html);
    }

    [Fact]
    public void Output_is_escaped_unless_a_theme_asks_for_raw()
    {
        var child = Child(new() { ["components/Note.liquid"] = "{{ data.text }}|{{ data.text | raw }}" });
        var html = Fragment(child, Block("Note", """{ "text": "<b>x</b>" }"""));
        Assert.Contains("&lt;b&gt;x&lt;/b&gt;|<b>x</b>", html);
    }

    [Fact]
    public void Loading_a_theme_checks_its_files()
    {
        Assert.Throws<InvalidOperationException>(() => Theme.Load(new Dictionary<string, string>
        {
            ["theme.json"] = """{ "name": "broken" }""",
            ["block.liquid"] = "{{ content }}",
            ["components/_generic.liquid"] = "",
        }));
        Assert.Throws<InvalidOperationException>(() => Theme.Load(new Dictionary<string, string>
        {
            ["theme.json"] = """{ "name": "bad-liquid" }""",
            ["layout.liquid"] = "{% if %}",
            ["block.liquid"] = "{{ content }}",
            ["components/_generic.liquid"] = "",
        }));
        Assert.Throws<InvalidOperationException>(() => Theme.Load(new Dictionary<string, string>
        {
            ["theme.json"] = """{ "name": "orphan", "extends": "nowhere" }""",
        }, ThemeLibrary.Find));
    }

    private static JsonObject Settings(string json) => (JsonObject)JsonNode.Parse(json)!;

    private static Theme Child(Dictionary<string, string> files)
    {
        files["theme.json"] = """{ "name": "child", "extends": "default" }""";
        return Theme.Load(files, ThemeLibrary.Find);
    }

    private static PublishedBlock Block(string type, string data, string? variant = null) =>
        new() { Id = "b1", Type = type, Source = "inline", Variant = variant, Data = Settings(data) };

    private static string Fragment(Theme theme, PublishedBlock block) => ThemeRenderer.RenderFragment(theme, block, siteKey: "demo");
}

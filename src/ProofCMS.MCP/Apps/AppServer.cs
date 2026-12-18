using System.Reflection;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ProofCMS.MCP.Apps;

/// <summary>
/// MCP Apps (extension io.modelcontextprotocol/ui, SEP-1865): ProofCMS's screens as one ui:// resource. The open_* tools
/// (open_content_tree, open_page, open_block_editor, open_item_editor) point at it through _meta.ui.resourceUri,
/// and the app picks the screen from the result's view (or editor) field, so hosts that show apps render that screen with the
/// tool's result; other hosts get the same result as text. The HTML is Studio's schema form built into one file (studio: npm run build:mcp-app)
/// and embedded in this assembly. It needs no network access of its own: it reads and saves through the host's tools/call.
/// </summary>
public static class AppServer
{
    public const string Extension = "io.modelcontextprotocol/ui";
    public const string MimeType = "text/html;profile=mcp-app";
    public const string EditorUri = "ui://proofcms/editor";
    public const string EditorToolMeta = """{ "resourceUri": "ui://proofcms/editor" }""";

    private static readonly Lazy<string> EditorHtml = new(() =>
    {
        using var stream = typeof(AppServer).Assembly.GetManifestResourceStream("ProofCMS.MCP.Apps.editor.html")
            ?? throw new InvalidOperationException("The editor app is missing from the build. Run npm run build:mcp-app in studio.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    public static string Html => EditorHtml.Value;

    public static Resource Resource => new()
    {
        Uri = EditorUri,
        Name = "proofcms_editor",
        Title = "ProofCMS",
        Description = "ProofCMS screens for authors: the content tree, a page with its blocks and Publish, the new page form, and the form editor for a block or an item. Opened by open_content_tree, open_page, open_block_editor and open_item_editor.",
        MimeType = MimeType,
    };

    public static ReadResourceResult Read() => new()
    {
        Contents =
        [
            new TextResourceContents
            {
                Uri = EditorUri, MimeType = MimeType, Text = Html,
                // Everything is inline and data comes through the host, so the default CSP (no network) is enough.
                Meta = new JsonObject { ["ui"] = new JsonObject { ["prefersBorder"] = true } },
            },
        ],
    };

    /// <summary>Adds the editor resource next to whatever else the server lists (the skills).</summary>
    public static void Configure(McpServerOptions o)
    {
        o.Capabilities ??= new();
        o.Capabilities.Resources ??= new();
        var list = o.Handlers.ListResourcesHandler;
        var read = o.Handlers.ReadResourceHandler;
        o.Handlers.ListResourcesHandler = async (request, ct) =>
        {
            var result = list is null ? new ListResourcesResult { Resources = [] } : await list(request, ct);
            return new ListResourcesResult { Resources = [Resource, .. result.Resources], NextCursor = result.NextCursor };
        };
        o.Handlers.ReadResourceHandler = (request, ct) =>
            request.Params?.Uri == EditorUri ? ValueTask.FromResult(Read())
            : read is null ? throw new ModelContextProtocol.McpProtocolException($"Resource not found: {request.Params?.Uri}.", ModelContextProtocol.McpErrorCode.InvalidParams)
            : read(request, ct);
    }
}

using System.Text.RegularExpressions;

namespace ProofCMS.Core;

/// <summary>
/// A reference to an uploaded file in content: <c>media:{file}</c>, where the file name is a slug, 16 hex characters of its
/// SHA-256 and a known extension (e.g. <c>media:team-photo-0123456789abcdef.jpg</c>). Allowed wherever a link is, including
/// Markdown links in rich text; publishing replaces it with the file's public URL.
/// </summary>
public static partial class MediaRef
{
    public const string Scheme = "media:";

    public static bool IsValidFile(string? file) => file is not null && FileRegex().IsMatch(file);

    public static bool TryParse(string? value, out string file)
    {
        file = "";
        if (value is null || !value.StartsWith(Scheme, StringComparison.Ordinal) || !IsValidFile(value[Scheme.Length..])) return false;
        file = value[Scheme.Length..];
        return true;
    }

    /// <summary>Replaces <c>media:</c> references inside Markdown links, e.g. <c>[Brochure](media:brochure-….pdf)</c>.</summary>
    public static string ReplaceInText(string text, Func<string, string> replace) =>
        !text.Contains(Scheme, StringComparison.Ordinal) ? text : InTextRegex().Replace(text, m => replace(m.Groups["file"].Value));

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*-[0-9a-f]{16}\\.(?:jpg|png|gif|webp|avif|pdf)$")]
    private static partial Regex FileRegex();

    [GeneratedRegex("(?<=\\]\\()media:(?<file>[a-z0-9]+(?:-[a-z0-9]+)*-[0-9a-f]{16}\\.(?:jpg|png|gif|webp|avif|pdf))(?=\\))")]
    private static partial Regex InTextRegex();
}

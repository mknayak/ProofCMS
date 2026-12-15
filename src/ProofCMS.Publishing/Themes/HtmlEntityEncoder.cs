using System.Net;
using System.Text.Encodings.Web;

namespace ProofCMS.Publishing.Themes;

/// <summary>
/// Escapes template output exactly like <see cref="WebUtility.HtmlEncode(string)"/>, which the rest of ProofCMS uses,
/// so a theme's HTML matches the built-in look byte for byte (for example ' becomes &amp;#39; and é becomes &amp;#233;).
/// </summary>
internal sealed class HtmlEntityEncoder : TextEncoder
{
    public static readonly HtmlEntityEncoder Instance = new();

    public override int MaxOutputCharactersPerInputCharacter => 10; // "&#1114111;"

    public override string Encode(string value) => WebUtility.HtmlEncode(value);

    public override void Encode(TextWriter output, string value, int startIndex, int characterCount) =>
        output.Write(WebUtility.HtmlEncode(value.Substring(startIndex, characterCount)));

    public override void Encode(TextWriter output, char[] value, int startIndex, int characterCount) =>
        output.Write(WebUtility.HtmlEncode(new string(value, startIndex, characterCount)));

    public override bool WillEncode(int unicodeScalar) =>
        unicodeScalar is '<' or '>' or '"' or '&' or '\'' || unicodeScalar is >= 0xA0 and <= 0xFF || unicodeScalar > 0xFFFF;

    public override unsafe int FindFirstCharacterToEncode(char* text, int textLength)
    {
        for (var i = 0; i < textLength; i++)
            if (char.IsSurrogate(text[i]) || WillEncode(text[i])) return i;
        return -1;
    }

    public override unsafe bool TryEncodeUnicodeScalar(int unicodeScalar, char* buffer, int bufferLength, out int numberOfCharactersWritten)
    {
        var encoded = WebUtility.HtmlEncode(char.ConvertFromUtf32(unicodeScalar));
        if (encoded.Length > bufferLength) { numberOfCharactersWritten = 0; return false; }
        for (var i = 0; i < encoded.Length; i++) buffer[i] = encoded[i];
        numberOfCharactersWritten = encoded.Length;
        return true;
    }
}

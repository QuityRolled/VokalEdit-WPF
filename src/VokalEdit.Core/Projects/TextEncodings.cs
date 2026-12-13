using System.Text;
using System.Text.RegularExpressions;

namespace VokalEdit.Core.Projects;

internal static class TextEncodings
{
    private static readonly Regex UstMarker = new(
        @"\[#(?:\d{4}|VERSION|SETTING|TRACK\d{4})\]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UstxMarker = new(
        @"^[ \t]*ustx_version[ \t]*:",
        RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Encoding Utf8Strict = new UTF8Encoding(false, true);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
    private static readonly Encoding Utf8Bom = new UTF8Encoding(true);

    static TextEncodings()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static bool LooksLikeUst(string text) => UstMarker.IsMatch(text);

    public static bool LooksLikeUstx(string text) => UstxMarker.IsMatch(text);

    public static string Decode(byte[] bytes, out Encoding encoding, out bool hasBom, out int bomLength)
    {
        encoding = Utf8NoBom;
        hasBom = false;
        bomLength = 0;

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = Utf8Bom;
            hasBom = true;
            bomLength = 3;
            return Utf8Strict.GetString(bytes, 3, bytes.Length - 3);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = new UnicodeEncoding(false, true);
            hasBom = true;
            bomLength = 2;
            return new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = new UnicodeEncoding(true, true);
            hasBom = true;
            bomLength = 2;
            return new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2);
        }

        var candidates = new[]
        {
            Utf8Strict,
            StrictEncoding(932),
            StrictEncoding(936)
        };

        foreach (var candidate in candidates)
        {
            try
            {
                string text = candidate.GetString(bytes);
                if (LooksLikeUst(text) || LooksLikeUstx(text))
                {
                    encoding = candidate.CodePage switch
                    {
                        65001 => Utf8NoBom,
                        932 => Encoding.GetEncoding(932),
                        936 => Encoding.GetEncoding(936),
                        _ => candidate
                    };
                    return text;
                }
            }
            catch (DecoderFallbackException)
            {
                // try the next encoding
            }
        }

        return Utf8NoBom.GetString(bytes);
    }

    public static byte[] Encode(string text, Encoding encoding, bool hasBom)
    {
        var preamble = hasBom ? encoding.GetPreamble() : Array.Empty<byte>();
        var body = encoding.GetBytes(text);
        if (preamble.Length == 0)
        {
            return body;
        }

        var bytes = new byte[preamble.Length + body.Length];
        preamble.CopyTo(bytes, 0);
        body.CopyTo(bytes, preamble.Length);
        return bytes;
    }

    private static Encoding StrictEncoding(int codePage) =>
        Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
}

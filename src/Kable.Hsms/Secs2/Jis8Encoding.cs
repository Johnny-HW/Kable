namespace Kable.Hsms.Secs2;

using System;
using System.Text;

/// <summary>
/// Minimal zero-dependency JIS X 0201 (JIS-8) encoder/decoder for SEMI E5 SECS-II format 0x44.
/// Supports ASCII (0x00..0x7F) and half-width katakana (0xA1..0xDF &lt;-&gt; U+FF61..U+FF9F).
/// </summary>
internal static class Jis8Encoding
{
    public static int GetByteCount(string text) => text.Length;

    public static void GetBytes(ReadOnlySpan<char> chars, Span<byte> destination)
    {
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (c <= 0x7F)
            {
                destination[i] = (byte)c;
            }
            else if (c is >= '\uFF61' and <= '\uFF9F')
            {
                destination[i] = (byte)(0xA1 + (c - '\uFF61'));
            }
            else if (c == '\u00A5')
            {
                destination[i] = 0x5C;
            }
            else if (c == '\u203E')
            {
                destination[i] = 0x7E;
            }
            else
            {
                destination[i] = (byte)'?';
            }
        }
    }

    public static string GetString(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return string.Empty;
        }

        return string.Create(bytes.Length, bytes.ToArray(), static (chars, src) =>
        {
            for (int i = 0; i < src.Length; i++)
            {
                byte b = src[i];
                chars[i] = b <= 0x7F
                    ? (char)b
                    : b is >= 0xA1 and <= 0xDF
                        ? (char)(0xFF61 + (b - 0xA1))
                        : '\uFFFD';
            }
        });
    }

    public static byte[] GetBytes(string text)
    {
        if (text.Length == 0)
        {
            return Array.Empty<byte>();
        }

        var result = new byte[text.Length];
        GetBytes(text.AsSpan(), result);
        return result;
    }

    public static byte[] EncodeAscii(string text) => Encoding.ASCII.GetBytes(text);
}

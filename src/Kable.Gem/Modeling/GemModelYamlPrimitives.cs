namespace Kable.Gem.Modeling;

using System;
using System.Collections.Generic;
using System.Globalization;
using Kable.Gem.Models;
using Kable.Hsms.Secs2;
using YamlDotNet.RepresentationModel;

internal static class GemModelYamlPrimitives
{
    public static bool TryGetChild(YamlMappingNode mapping, string key, out YamlNode node)
    {
        foreach (KeyValuePair<YamlNode, YamlNode> entry in mapping.Children)
        {
            if (entry.Key is YamlScalarNode scalar &&
                string.Equals(scalar.Value, key, StringComparison.OrdinalIgnoreCase))
            {
                node = entry.Value;
                return true;
            }
        }

        node = null!;
        return false;
    }

    public static bool TryGetChildAny(YamlMappingNode mapping, out YamlNode node, params string[] keys)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            if (TryGetChild(mapping, keys[i], out node))
            {
                return true;
            }
        }

        node = null!;
        return false;
    }

    public static GemId RequireGemId(YamlMappingNode mapping, string context, params string[] keys)
        => TryGetChildAny(mapping, out YamlNode node, keys)
            ? ParseGemId(node, context)
            : throw new FormatException($"{context} missing required identifier.");

    public static string RequireNonEmptyField(YamlMappingNode mapping, string context, params string[] keys)
        => TryGetChildAny(mapping, out YamlNode node, keys)
            ? RequireNonEmptyScalar(node, context)
            : throw new FormatException($"{context} missing required field.");

    public static string RequireScalar(YamlNode node, string context)
    {
        if (node is not YamlScalarNode scalar || scalar.Value is null)
        {
            throw new FormatException($"{context} (line {node.Start.Line}) must be a scalar value.");
        }

        return scalar.Value;
    }

    public static string RequireNonEmptyScalar(YamlNode node, string context)
    {
        string value = RequireScalar(node, context);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new FormatException($"{context} (line {node.Start.Line}) cannot be empty.");
        }

        return value;
    }

    public static YamlMappingNode RequireMapping(YamlNode node, string context)
        => node as YamlMappingNode
           ?? throw new FormatException($"{context} (line {node.Start.Line}) must be a YAML mapping.");

    public static YamlSequenceNode RequireSequence(YamlNode node, string context)
        => node as YamlSequenceNode
           ?? throw new FormatException($"{context} (line {node.Start.Line}) must be a YAML sequence.");

    public static GemId ParseGemId(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (!GemId.TryParse(text, out GemId id))
        {
            throw new FormatException($"{context} (line {node.Start.Line}) is not a valid GEM ID: '{text}'.");
        }

        return id;
    }

    public static List<GemId> ParseGemIdList(YamlNode node, string context)
    {
        YamlSequenceNode seq = RequireSequence(node, context);
        List<GemId> ids = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            ids.Add(ParseGemId(seq.Children[i], $"{context}[{i}]"));
        }

        return ids;
    }

    public static List<string> ParseStringList(YamlNode node, string context)
    {
        YamlSequenceNode seq = RequireSequence(node, context);
        List<string> items = new(seq.Children.Count);
        for (int i = 0; i < seq.Children.Count; i++)
        {
            items.Add(RequireNonEmptyScalar(seq.Children[i], $"{context}[{i}]"));
        }

        return items;
    }

    public static TEnum ParseEnum<TEnum>(YamlNode node, string context) where TEnum : struct, Enum
    {
        string text = RequireNonEmptyScalar(node, context);
        if (!Enum.TryParse(text, ignoreCase: true, out TEnum parsed) || !Enum.IsDefined(parsed))
        {
            throw new FormatException($"{context} (line {node.Start.Line}) has unsupported {typeof(TEnum).Name} value '{text}'.");
        }

        return parsed;
    }

    public static bool ParseBool(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (bool.TryParse(text, out bool value))
        {
            return value;
        }

        throw new FormatException($"{context} (line {node.Start.Line}) expected boolean but got '{text}'.");
    }

    public static byte ParseByte(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (TryParseHexByte(text, out byte hexByte))
        {
            return hexByte;
        }

        if (byte.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out byte decByte))
        {
            return decByte;
        }

        throw new FormatException($"{context} (line {node.Start.Line}) expected byte (0..255 or 0xHH) but got '{text}'.");
    }

    public static ushort ParseUShort(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (ushort.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out ushort value))
        {
            return value;
        }

        throw new FormatException($"{context} (line {node.Start.Line}) expected UInt16 but got '{text}'.");
    }

    public static int ParseInt(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
        {
            return value;
        }

        throw new FormatException($"{context} (line {node.Start.Line}) expected Int32 but got '{text}'.");
    }

    public static SecsItemFormat ParseSecsItemFormat(YamlNode node, string context)
    {
        string text = RequireNonEmptyScalar(node, context);
        if (string.Equals(text, "A", StringComparison.OrdinalIgnoreCase)) { return SecsItemFormat.Ascii; }
        if (string.Equals(text, "B", StringComparison.OrdinalIgnoreCase)) { return SecsItemFormat.Binary; }
        if (string.Equals(text, "Bool", StringComparison.OrdinalIgnoreCase)) { return SecsItemFormat.Boolean; }
        if (string.Equals(text, "L", StringComparison.OrdinalIgnoreCase)) { return SecsItemFormat.List; }
        if (string.Equals(text, "J", StringComparison.OrdinalIgnoreCase)) { return SecsItemFormat.Jis8; }
        return ParseEnum<SecsItemFormat>(node, context);
    }

    public static SecsItem ParseSecsItem(YamlNode node, SecsItemFormat format, string context)
    {
        if (format == SecsItemFormat.List)
        {
            YamlSequenceNode seq = RequireSequence(node, context);
            if (seq.Children.Count == 0)
            {
                return SecsItem.L();
            }

            throw new FormatException($"{context} (line {node.Start.Line}) only supports empty list defaults in YAML.");
        }

        if (format == SecsItemFormat.Binary && node is YamlSequenceNode byteSeq)
        {
            byte[] bytes = new byte[byteSeq.Children.Count];
            for (int i = 0; i < byteSeq.Children.Count; i++)
            {
                bytes[i] = ParseByte(byteSeq.Children[i], $"{context}[{i}]");
            }

            return SecsItem.B(bytes);
        }

        string text = RequireScalar(node, context);
        return format switch
        {
            SecsItemFormat.Ascii => SecsItem.A(text),
            SecsItemFormat.Jis8 => SecsItem.Jis8(text),
            SecsItemFormat.Binary => SecsItem.B(ParseByte(node, context)),
            SecsItemFormat.Boolean => SecsItem.Bool(ParseBool(node, context)),
            SecsItemFormat.I1 => ParseNumeric<sbyte>(text, node.Start.Line, context, NumberStyles.Integer, sbyte.TryParse, SecsItem.I1),
            SecsItemFormat.I2 => ParseNumeric<short>(text, node.Start.Line, context, NumberStyles.Integer, short.TryParse, SecsItem.I2),
            SecsItemFormat.I4 => ParseNumeric<int>(text, node.Start.Line, context, NumberStyles.Integer, int.TryParse, SecsItem.I4),
            SecsItemFormat.I8 => ParseNumeric<long>(text, node.Start.Line, context, NumberStyles.Integer, long.TryParse, SecsItem.I8),
            SecsItemFormat.U1 => ParseNumeric<byte>(text, node.Start.Line, context, NumberStyles.Integer, byte.TryParse, SecsItem.U1),
            SecsItemFormat.U2 => ParseNumeric<ushort>(text, node.Start.Line, context, NumberStyles.Integer, ushort.TryParse, SecsItem.U2),
            SecsItemFormat.U4 => ParseNumeric<uint>(text, node.Start.Line, context, NumberStyles.Integer, uint.TryParse, SecsItem.U4),
            SecsItemFormat.U8 => ParseNumeric<ulong>(text, node.Start.Line, context, NumberStyles.Integer, ulong.TryParse, SecsItem.U8),
            SecsItemFormat.F4 => ParseNumeric<float>(
                text, node.Start.Line, context, NumberStyles.Float | NumberStyles.AllowThousands, float.TryParse, SecsItem.F4),
            SecsItemFormat.F8 => ParseNumeric<double>(
                text, node.Start.Line, context, NumberStyles.Float | NumberStyles.AllowThousands, double.TryParse, SecsItem.F8),
            _ => throw new FormatException($"{context} (line {node.Start.Line}) has unsupported SecsItemFormat {format}.")
        };
    }

    private delegate bool NumberTryParse<T>(string? s, NumberStyles style, IFormatProvider? provider, out T result);

    private static SecsItem ParseNumeric<T>(
        string text,
        long line,
        string context,
        NumberStyles styles,
        NumberTryParse<T> parser,
        Func<T[], SecsItem> factory)
    {
        if (parser(text, styles, CultureInfo.InvariantCulture, out T parsed))
        {
            return factory([parsed]);
        }

        throw new FormatException($"{context} (line {line}) cannot parse '{text}' as {typeof(T).Name}.");
    }

    private static bool TryParseHexByte(string text, out byte value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return byte.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        value = 0;
        return false;
    }
}

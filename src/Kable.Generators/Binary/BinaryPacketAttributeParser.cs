namespace Kable.Generators.Binary;

using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class BinaryPacketAttributeParser
{
    private const string AttributeNamespace = "Kable.Generators";
    private const string BinaryPacketShort = "BinaryPacket";
    private const string BinaryPacketAttr = "BinaryPacketAttribute";
    private const string BinaryPacketFull = AttributeNamespace + "." + BinaryPacketAttr;

    private const string WireFieldShort = "WireField";
    private const string WireFieldAttr = "WireFieldAttribute";
    private const string WireFieldFull = AttributeNamespace + "." + WireFieldAttr;

    public static bool IsBinaryPacketAttribute(SemanticModel model, AttributeSyntax attrSyntax, CancellationToken ct) =>
        IsAttributeMatch(model, attrSyntax, BinaryPacketShort, BinaryPacketAttr, BinaryPacketFull, ct);

    public static bool IsWireFieldAttribute(SemanticModel model, AttributeSyntax attrSyntax, CancellationToken ct) =>
        IsAttributeMatch(model, attrSyntax, WireFieldShort, WireFieldAttr, WireFieldFull, ct);

    public static bool TryParsePacketSize(
        SemanticModel model,
        AttributeSyntax attrSyntax,
        string typeName,
        ImmutableArray<BinaryDiagnosticInfo>.Builder diagnostics,
        CancellationToken ct,
        out int declaredSize)
    {
        declaredSize = -1;
        var argList = attrSyntax.ArgumentList;
        if (argList is null || argList.Arguments.Count == 0)
        {
            return true;
        }

        ExpressionSyntax? sizeExpr = null;
        int positionalIndex = 0;

        foreach (var arg in argList.Arguments)
        {
            if (arg.NameEquals is { } nameEquals)
            {
                if (string.Equals(nameEquals.Name.Identifier.ValueText, "Size", StringComparison.Ordinal))
                {
                    sizeExpr = arg.Expression;
                }

                continue;
            }

            if (arg.NameColon is { } nameColon)
            {
                if (string.Equals(nameColon.Name.Identifier.ValueText, "size", StringComparison.Ordinal))
                {
                    sizeExpr = arg.Expression;
                }

                continue;
            }

            if (positionalIndex == 0)
            {
                sizeExpr = arg.Expression;
            }

            positionalIndex++;
        }

        if (sizeExpr is null)
        {
            return true;
        }

        if (!TryReadInt32Constant(model, sizeExpr, ct, out declaredSize))
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN005",
                CreateLocation(attrSyntax.GetLocation()),
                typeName,
                "[BinaryPacket] Size argument must be a compile-time constant integer."));
            return false;
        }

        return true;
    }

    public static bool TryParseWireFieldArgs(
        SemanticModel model,
        AttributeSyntax attrSyntax,
        string typeName,
        string memberName,
        ImmutableArray<BinaryDiagnosticInfo>.Builder diagnostics,
        CancellationToken ct,
        out int offset,
        out WireEndiannessKind endianness)
    {
        offset = 0;
        endianness = WireEndiannessKind.Big;
        var loc = CreateLocation(attrSyntax.GetLocation());
        var argList = attrSyntax.ArgumentList;
        if (argList is null || argList.Arguments.Count == 0)
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN005",
                loc,
                typeName,
                $"Member '{memberName}': [WireField] requires an int offset argument."));
            return false;
        }

        ExpressionSyntax? offsetExpr = null;
        ExpressionSyntax? endianExpr = null;
        int positionalIndex = 0;

        foreach (var arg in argList.Arguments)
        {
            if (arg.NameEquals is { } nameEquals)
            {
                if (string.Equals(nameEquals.Name.Identifier.ValueText, "Endianness", StringComparison.Ordinal))
                {
                    endianExpr = arg.Expression;
                }

                continue;
            }

            if (arg.NameColon is { } nameColon)
            {
                string param = nameColon.Name.Identifier.ValueText;
                if (string.Equals(param, "offset", StringComparison.Ordinal)) offsetExpr = arg.Expression;
                else if (string.Equals(param, "endianness", StringComparison.Ordinal)) endianExpr = arg.Expression;
                continue;
            }

            if (positionalIndex == 0) offsetExpr = arg.Expression;
            else if (positionalIndex == 1) endianExpr = arg.Expression;
            positionalIndex++;
        }

        if (offsetExpr is null || !TryReadInt32Constant(model, offsetExpr, ct, out offset))
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN005",
                loc,
                typeName,
                $"Member '{memberName}': [WireField] offset must be a compile-time constant integer."));
            return false;
        }

        if (endianExpr is not null && !TryReadEndianness(model, endianExpr, ct, out endianness))
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN005",
                loc,
                typeName,
                $"Member '{memberName}': [WireField] Endianness must be WireEndianness.Big or WireEndianness.Little."));
            return false;
        }

        return true;
    }

    public static CommandDiagnosticLocation CreateLocation(Location location)
        => new(location.SourceTree?.FilePath ?? string.Empty, location.SourceSpan, location.GetLineSpan().Span);

    private static bool IsAttributeMatch(
        SemanticModel model,
        AttributeSyntax attrSyntax,
        string shortName,
        string attrName,
        string fullName,
        CancellationToken ct)
    {
        var typeInfo = model.GetTypeInfo(attrSyntax, ct).Type;
        if (typeInfo is INamedTypeSymbol named && named.TypeKind != TypeKind.Error)
        {
            return string.Equals(named.ToDisplayString(), fullName, StringComparison.Ordinal);
        }

        string raw = attrSyntax.Name.ToString();
        if (raw.StartsWith("global::", StringComparison.Ordinal))
        {
            raw = raw.Substring("global::".Length);
        }

        return string.Equals(raw, shortName, StringComparison.Ordinal) ||
               string.Equals(raw, attrName, StringComparison.Ordinal) ||
               string.Equals(raw, AttributeNamespace + "." + shortName, StringComparison.Ordinal) ||
               string.Equals(raw, fullName, StringComparison.Ordinal);
    }

    private static bool TryReadInt32Constant(SemanticModel model, ExpressionSyntax expr, CancellationToken ct, out int value)
    {
        value = 0;
        var opt = model.GetConstantValue(expr, ct);
        if (!opt.HasValue || opt.Value is null)
        {
            return false;
        }

        switch (opt.Value)
        {
            case int i: value = i; return true;
            case byte b: value = b; return true;
            case sbyte sb: value = sb; return true;
            case short s: value = s; return true;
            case ushort us: value = us; return true;
            case uint ui when ui <= int.MaxValue: value = (int)ui; return true;
            case long l when l >= int.MinValue && l <= int.MaxValue: value = (int)l; return true;
            case ulong ul when ul <= int.MaxValue: value = (int)ul; return true;
            default: return false;
        }
    }

    private static bool TryReadEndianness(
        SemanticModel model,
        ExpressionSyntax expr,
        CancellationToken ct,
        out WireEndiannessKind endianness)
    {
        endianness = WireEndiannessKind.Big;
        if (TryReadInt32Constant(model, expr, ct, out int numeric))
        {
            if (numeric == 0) { endianness = WireEndiannessKind.Big; return true; }
            if (numeric == 1) { endianness = WireEndiannessKind.Little; return true; }
            return false;
        }

        var unwrapped = expr;
        while (unwrapped is ParenthesizedExpressionSyntax paren)
        {
            unwrapped = paren.Expression;
        }

        if (unwrapped is CastExpressionSyntax cast)
        {
            return TryReadEndianness(model, cast.Expression, ct, out endianness);
        }

        if (unwrapped is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.DefaultLiteralExpression))
        {
            endianness = WireEndiannessKind.Big;
            return true;
        }

        if (unwrapped is MemberAccessExpressionSyntax memberAccess)
        {
            string target = memberAccess.Expression.ToString();
            if (target.StartsWith("global::", StringComparison.Ordinal))
            {
                target = target.Substring("global::".Length);
            }

            if (string.Equals(target, "WireEndianness", StringComparison.Ordinal) ||
                string.Equals(target, "Kable.Generators.WireEndianness", StringComparison.Ordinal))
            {
                string memberName = memberAccess.Name.Identifier.ValueText;
                if (string.Equals(memberName, "Big", StringComparison.Ordinal))
                {
                    endianness = WireEndiannessKind.Big;
                    return true;
                }

                if (string.Equals(memberName, "Little", StringComparison.Ordinal))
                {
                    endianness = WireEndiannessKind.Little;
                    return true;
                }
            }
        }

        return false;
    }
}

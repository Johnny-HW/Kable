namespace Kable.Generators.Gem;

using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class GemHandlerAttributeParser
{
    private const string AttributeFullName = "Kable.Gem.Routing.GemHandlerAttribute";

    public static bool IsGemHandlerAttributeSyntax(
        SemanticModel semanticModel,
        AttributeSyntax attrSyntax,
        CancellationToken ct)
    {
        var typeInfo = semanticModel.GetTypeInfo(attrSyntax, ct).Type;
        if (typeInfo is INamedTypeSymbol named && named.TypeKind != TypeKind.Error)
        {
            return string.Equals(named.ToDisplayString(), AttributeFullName, StringComparison.Ordinal);
        }

        string raw = attrSyntax.Name.ToString();
        if (raw.StartsWith("global::", StringComparison.Ordinal))
        {
            raw = raw.Substring("global::".Length);
        }

        return string.Equals(raw, "GemHandler", StringComparison.Ordinal) ||
               string.Equals(raw, "GemHandlerAttribute", StringComparison.Ordinal) ||
               string.Equals(raw, "Kable.Gem.Routing.GemHandler", StringComparison.Ordinal) ||
               string.Equals(raw, AttributeFullName, StringComparison.Ordinal);
    }

    public static bool TryParseAttribute(
        SemanticModel semanticModel,
        AttributeSyntax attrSyntax,
        INamedTypeSymbol containingType,
        string methodName,
        ImmutableArray<GemHandlerDiagnostic>.Builder diagnostics,
        CancellationToken ct,
        out GemHandlerAttributeModel model)
    {
        model = default;
        var loc = CreateLocation(attrSyntax.GetLocation());
        var argList = attrSyntax.ArgumentList;
        if (argList is null)
        {
            diagnostics.Add(new GemHandlerDiagnostic(
                "KABLEGEM002", loc, methodName, containingType.Name, "[GemHandler] requires (byte stream, byte function)."));
            return false;
        }

        ExpressionSyntax? streamExpr = null;
        ExpressionSyntax? functionExpr = null;
        ExpressionSyntax? guardExpr = null;
        int positionalIndex = 0;

        foreach (var arg in argList.Arguments)
        {
            if (arg.NameEquals is { } nameEquals)
            {
                if (string.Equals(nameEquals.Name.Identifier.ValueText, "GuardProperty", StringComparison.Ordinal))
                {
                    guardExpr = arg.Expression;
                }

                continue;
            }

            if (arg.NameColon is { } nameColon)
            {
                string paramName = nameColon.Name.Identifier.ValueText;
                if (string.Equals(paramName, "stream", StringComparison.Ordinal)) streamExpr = arg.Expression;
                else if (string.Equals(paramName, "function", StringComparison.Ordinal)) functionExpr = arg.Expression;
                continue;
            }

            if (positionalIndex == 0) streamExpr = arg.Expression;
            else if (positionalIndex == 1) functionExpr = arg.Expression;
            positionalIndex++;
        }

        if (streamExpr is null || functionExpr is null ||
            !TryReadByteConstant(semanticModel, streamExpr, ct, out byte stream) ||
            !TryReadByteConstant(semanticModel, functionExpr, ct, out byte function))
        {
            diagnostics.Add(new GemHandlerDiagnostic(
                "KABLEGEM002",
                loc,
                methodName,
                containingType.Name,
                "[GemHandler] requires constant byte stream and function arguments (0..255)."));
            return false;
        }

        string? guardProperty = null;
        if (guardExpr is not null &&
            !TryReadGuardProperty(semanticModel, guardExpr, containingType, methodName, loc, diagnostics, ct, out guardProperty))
        {
            return false;
        }

        model = new GemHandlerAttributeModel(stream, function, guardProperty, loc);
        return true;
    }

    public static CommandDiagnosticLocation CreateLocation(Location location)
        => new(location.SourceTree?.FilePath ?? string.Empty, location.SourceSpan, location.GetLineSpan().Span);

    private static bool TryReadGuardProperty(
        SemanticModel semanticModel,
        ExpressionSyntax guardExpr,
        INamedTypeSymbol containingType,
        string methodName,
        CommandDiagnosticLocation loc,
        ImmutableArray<GemHandlerDiagnostic>.Builder diagnostics,
        CancellationToken ct,
        out string? guardProperty)
    {
        guardProperty = null;
        var guardConst = semanticModel.GetConstantValue(guardExpr, ct);
        if (!guardConst.HasValue)
        {
            diagnostics.Add(new GemHandlerDiagnostic("KABLEGEM004", loc, "<non-constant>", methodName, containingType.Name));
            return false;
        }

        if (guardConst.Value is string guardStr)
        {
            if (!ValidateGuardProperty(containingType, guardStr))
            {
                diagnostics.Add(new GemHandlerDiagnostic("KABLEGEM004", loc, guardStr, methodName, containingType.Name));
                return false;
            }

            guardProperty = guardStr;
            return true;
        }

        if (guardConst.Value is null)
        {
            return true;
        }

        diagnostics.Add(new GemHandlerDiagnostic(
            "KABLEGEM004", loc, guardConst.Value.ToString() ?? string.Empty, methodName, containingType.Name));
        return false;
    }

    private static bool TryReadByteConstant(SemanticModel semanticModel, ExpressionSyntax expr, CancellationToken ct, out byte value)
    {
        value = 0;
        var opt = semanticModel.GetConstantValue(expr, ct);
        if (!opt.HasValue || opt.Value is null)
        {
            return false;
        }

        return opt.Value switch
        {
            byte b => Assign(b, out value),
            sbyte sb when sb >= 0 => Assign((byte)sb, out value),
            short s when s >= 0 && s <= 255 => Assign((byte)s, out value),
            ushort us when us <= 255 => Assign((byte)us, out value),
            int i when i >= 0 && i <= 255 => Assign((byte)i, out value),
            uint ui when ui <= 255 => Assign((byte)ui, out value),
            long l when l >= 0 && l <= 255 => Assign((byte)l, out value),
            ulong ul when ul <= 255 => Assign((byte)ul, out value),
            _ => false
        };

        static bool Assign(byte v, out byte target)
        {
            target = v;
            return true;
        }
    }

    private static bool ValidateGuardProperty(INamedTypeSymbol containingType, string guardName)
    {
        if (string.IsNullOrWhiteSpace(guardName) || !SyntaxFacts.IsValidIdentifier(guardName))
        {
            return false;
        }

        for (INamedTypeSymbol? current = containingType; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers(guardName))
            {
                if (member.IsStatic)
                {
                    continue;
                }

                if (member is IPropertySymbol prop && prop.GetMethod is not null && prop.Type.SpecialType == SpecialType.System_Boolean)
                {
                    return true;
                }

                if (member is IFieldSymbol field && field.Type.SpecialType == SpecialType.System_Boolean)
                {
                    return true;
                }
            }
        }

        return false;
    }
}

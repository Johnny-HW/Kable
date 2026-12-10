namespace Kable.Generators.S7;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

internal static class S7DataBlockSyntaxProvider
{
    private const string AttributeNamespace = "Kable.Generators";
    private const string DataBlockAttrName = "S7DataBlockAttribute";
    private const string FieldAttrName = "S7FieldAttribute";

    public static void Register(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(static ctx =>
            ctx.AddSource("KableS7Attributes.g.cs", SourceText.From(S7DataBlockLayoutValidator.AttributesSource, Encoding.UTF8)));

        var targets = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (s, _) => s is TypeDeclarationSyntax tds && tds.AttributeLists.Count > 0,
                transform: static (ctx, _) => GetSemanticTarget(ctx))
            .Where(static m => m != null);

        context.RegisterSourceOutput(targets, static (spc, model) => S7DataBlockEmitter.Execute(spc, model!));
    }

    private static S7DataBlockModel? GetSemanticTarget(GeneratorSyntaxContext context)
    {
        var typeDecl = (TypeDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(typeDecl) is not INamedTypeSymbol symbol) return null;

        var dbAttr = FindAttribute(symbol, DataBlockAttrName);
        if (dbAttr == null) return null;
        if (dbAttr.ApplicationSyntaxReference?.SyntaxTree != typeDecl.SyntaxTree
            || !typeDecl.Span.Contains(dbAttr.ApplicationSyntaxReference.Span))
        {
            return null;
        }

        ushort dbNumber = dbAttr.ConstructorArguments.Length > 0 && dbAttr.ConstructorArguments[0].Value is ushort db ? db : (ushort)0;
        int? explicitLength = ResolveExplicitByteLength(dbAttr);
        var containingTypes = ProtocolSourceGenerator.CollectContainingTypes(symbol);
        bool isPartial = ProtocolSourceGenerator.HasPartialModifier(typeDecl) && containingTypes.All(static c => c.IsPartial);
        var typeLocation = CreateLocation(typeDecl.Identifier.GetLocation());

        var fields = ImmutableArray.CreateBuilder<S7FieldModel>();
        var diagnostics = ImmutableArray.CreateBuilder<S7DiagnosticInfo>();
        if (dbNumber == 0)
        {
            diagnostics.Add(new S7DiagnosticInfo("KABLES7002", typeLocation, symbol.Name, "DbNumber must be >= 1."));
        }

        if (explicitLength.HasValue && explicitLength.Value <= 0)
        {
            diagnostics.Add(new S7DiagnosticInfo("KABLES7002", typeLocation, symbol.Name, "ByteLength must be > 0 when specified."));
        }

        var byteMasks = new Dictionary<int, byte>();
        int maxEndOffset = 0;

        foreach (var member in symbol.GetMembers())
        {
            var fieldAttr = FindAttribute(member, FieldAttrName);
            if (fieldAttr == null) continue;

            var memberType = GetMemberType(member);
            if (memberType == null) continue;

            var memberLoc = CreateLocation(member.Locations.FirstOrDefault() ?? typeDecl.Identifier.GetLocation());
            if (!S7DataBlockLayoutValidator.TryMapFieldKind(memberType, out var kind))
            {
                diagnostics.Add(new S7DiagnosticInfo("KABLES7003", memberLoc, member.Name, symbol.Name, memberType.ToDisplayString()));
                continue;
            }

            (int byteOffset, byte bitOffset, int maxLength) = ReadFieldArgs(fieldAttr);
            if (!S7DataBlockLayoutValidator.ValidateFieldArgs(symbol.Name, member.Name, kind, byteOffset, bitOffset, maxLength, memberLoc, diagnostics, out int byteSize))
            {
                continue;
            }

            if (!S7DataBlockLayoutValidator.TryClaimOccupancy(byteMasks, kind, byteOffset, bitOffset, byteSize))
            {
                diagnostics.Add(new S7DiagnosticInfo("KABLES7002", memberLoc, symbol.Name, $"Field '{member.Name}' at byte {byteOffset}.{bitOffset} overlaps another field."));
                continue;
            }

            if (byteOffset + byteSize > maxEndOffset) maxEndOffset = byteOffset + byteSize;
            fields.Add(new S7FieldModel(member.Name, kind, byteOffset, bitOffset, maxLength, byteSize, memberType.IsValueType));
        }

        if (explicitLength.HasValue && maxEndOffset > explicitLength.Value)
        {
            diagnostics.Add(new S7DiagnosticInfo("KABLES7002", typeLocation, symbol.Name, $"Fields require {maxEndOffset} bytes which exceeds ByteLength ({explicitLength.Value})."));
        }

        string ns = symbol.ContainingNamespace.IsGlobalNamespace ? string.Empty : symbol.ContainingNamespace.ToDisplayString();
        return new S7DataBlockModel(
            ns,
            containingTypes,
            symbol.Name,
            ProtocolSourceGenerator.FormatTypeParameters(symbol),
            ProtocolSourceGenerator.GetTypeKind(symbol),
            symbol.IsValueType,
            isPartial,
            dbNumber,
            explicitLength ?? maxEndOffset,
            ProtocolSourceGenerator.BuildHintName(ns, containingTypes, symbol),
            typeLocation,
            fields.ToImmutable(),
            diagnostics.ToImmutable());
    }

    private static int? ResolveExplicitByteLength(AttributeData attr)
    {
        if (attr.ConstructorArguments.Length > 1 && attr.ConstructorArguments[1].Value is int ctorLen && ctorLen >= 0) return ctorLen;
        foreach (var named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "ByteLength", StringComparison.Ordinal) && named.Value.Value is int namedLen && namedLen >= 0) return namedLen;
        }
        return null;
    }

    private static (int ByteOffset, byte BitOffset, int MaxLength) ReadFieldArgs(AttributeData attr)
    {
        int byteOffset = attr.ConstructorArguments.Length > 0 && attr.ConstructorArguments[0].Value is int bo ? bo : 0;
        byte bitOffset = attr.ConstructorArguments.Length > 1 && attr.ConstructorArguments[1].Value is byte bit ? bit : (byte)0;
        int maxLen = attr.ConstructorArguments.Length > 2 && attr.ConstructorArguments[2].Value is int ml ? ml : 0;
        foreach (var named in attr.NamedArguments)
        {
            if (string.Equals(named.Key, "BitOffset", StringComparison.Ordinal) && named.Value.Value is byte nb) bitOffset = nb;
            else if (string.Equals(named.Key, "MaxLength", StringComparison.Ordinal) && named.Value.Value is int nml) maxLen = nml;
        }
        return (byteOffset, bitOffset, maxLen);
    }

    private static ITypeSymbol? GetMemberType(ISymbol member) => member switch
    {
        IPropertySymbol { IsStatic: false, IsIndexer: false, SetMethod: not null } prop => prop.Type,
        IFieldSymbol { IsStatic: false, IsReadOnly: false, IsConst: false, IsImplicitlyDeclared: false } field => field.Type,
        _ => null
    };

    private static AttributeData? FindAttribute(ISymbol symbol, string attrName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            var cls = attr.AttributeClass;
            if (cls != null && string.Equals(cls.Name, attrName, StringComparison.Ordinal)
                && string.Equals(cls.ContainingNamespace.ToDisplayString(), AttributeNamespace, StringComparison.Ordinal))
            {
                return attr;
            }
        }
        return null;
    }

    private static CommandDiagnosticLocation CreateLocation(Location location)
        => new(location.SourceTree?.FilePath ?? string.Empty, location.SourceSpan, location.GetLineSpan().Span);
}

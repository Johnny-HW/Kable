namespace Kable.Generators.Binary;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class BinaryPacketSyntaxProvider
{
    public static BinaryPacketModel? GetSemanticTarget(GeneratorSyntaxContext context, CancellationToken ct)
    {
        if (context.Node is not TypeDeclarationSyntax typeDecl || typeDecl.AttributeLists.Count == 0)
        {
            return null;
        }

        AttributeSyntax? packetAttrSyntax = FindBinaryPacketSyntax(context.SemanticModel, typeDecl, ct);
        if (packetAttrSyntax is null)
        {
            return null;
        }

        if (context.SemanticModel.GetDeclaredSymbol(typeDecl, ct) is not INamedTypeSymbol symbol)
        {
            return null;
        }

        // For multi-part partial types, emit once from the declaration carrying the first [BinaryPacket].
        AttributeSyntax? canonicalAttr = FindFirstPacketAttributeOnSymbol(symbol, context.SemanticModel.Compilation, ct);
        if (canonicalAttr is not null &&
            (canonicalAttr.SyntaxTree != packetAttrSyntax.SyntaxTree ||
             canonicalAttr.Span != packetAttrSyntax.Span))
        {
            return null;
        }

        var typeLocation = BinaryPacketAttributeParser.CreateLocation(typeDecl.Identifier.GetLocation());
        var containingTypes = ProtocolSourceGenerator.CollectContainingTypes(symbol);
        bool isStruct = symbol.TypeKind == TypeKind.Struct && symbol.IsValueType;
        bool isPartial = ProtocolSourceGenerator.HasPartialModifier(typeDecl) &&
                         containingTypes.All(static c => c.IsPartial);
        bool isValidTarget = isStruct && isPartial;

        var diagnostics = ImmutableArray.CreateBuilder<BinaryDiagnosticInfo>();
        if (!isValidTarget)
        {
            diagnostics.Add(new BinaryDiagnosticInfo("KABLEBIN001", typeLocation, symbol.Name));
        }

        BinaryPacketAttributeParser.TryParsePacketSize(
            context.SemanticModel,
            packetAttrSyntax,
            symbol.Name,
            diagnostics,
            ct,
            out int declaredSize);

        var fields = ImmutableArray.CreateBuilder<WireFieldModel>();
        var memberInfos = new List<(string Name, ITypeSymbol Type, bool IsInitializerAssignable, CommandDiagnosticLocation Loc)>();
        var claimedBytes = new Dictionary<int, string>();
        int computedSize = 0;

        foreach (var member in symbol.GetMembers())
        {
            var wireAttr = FindWireFieldSyntax(member, context.SemanticModel, ct, out var attrModel);
            if (wireAttr is null || attrModel is null)
            {
                continue;
            }

            var memberLoc = BinaryPacketAttributeParser.CreateLocation(
                member.Locations.FirstOrDefault() ?? typeDecl.Identifier.GetLocation());

            if (!BinaryPacketLayoutValidator.TryInspectMember(
                    member, symbol.Name, memberLoc, diagnostics, out var memberType, out bool initAssignable))
            {
                continue;
            }

            if (!BinaryPacketLayoutValidator.TryMapFieldKind(memberType!, out var kind, out int byteSize))
            {
                diagnostics.Add(new BinaryDiagnosticInfo(
                    "KABLEBIN003",
                    memberLoc,
                    member.Name,
                    symbol.Name,
                    memberType!.ToDisplayString()));
                continue;
            }

            if (!BinaryPacketAttributeParser.TryParseWireFieldArgs(
                    attrModel, wireAttr, symbol.Name, member.Name, diagnostics, ct,
                    out int offset, out var endianness))
            {
                continue;
            }

            if (!BinaryPacketLayoutValidator.TryClaimBytes(
                    claimedBytes, symbol.Name, member.Name, offset, byteSize, memberLoc, diagnostics))
            {
                continue;
            }

            if (offset + byteSize > computedSize)
            {
                computedSize = offset + byteSize;
            }

            fields.Add(new WireFieldModel(member.Name, kind, offset, byteSize, endianness));
            memberInfos.Add((member.Name, memberType!, initAssignable, memberLoc));
        }

        int wireSize = BinaryPacketLayoutValidator.ResolveWireSize(
            symbol.Name, declaredSize, computedSize, typeLocation, diagnostics);
        bool useConstructorInit = false;
        var constructorOrder = ImmutableArray<string>.Empty;

        if (fields.Count > 0 && memberInfos.Any(static m => !m.IsInitializerAssignable))
        {
            if (BinaryPacketLayoutValidator.TryMatchConstructor(symbol, memberInfos, out constructorOrder))
            {
                useConstructorInit = true;
            }
            else
            {
                var roMember = memberInfos.First(static m => !m.IsInitializerAssignable);
                diagnostics.Add(new BinaryDiagnosticInfo(
                    "KABLEBIN005",
                    roMember.Loc,
                    symbol.Name,
                    $"Member '{roMember.Name}' is read-only and no matching constructor was found."));
            }
        }

        string ns = symbol.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : symbol.ContainingNamespace.ToDisplayString();
        string hintBase = ProtocolSourceGenerator.BuildHintName(ns, containingTypes, symbol);
        string hintName = hintBase.EndsWith(".g.cs", StringComparison.Ordinal)
            ? hintBase.Substring(0, hintBase.Length - 5) + ".BinaryPacket.g.cs"
            : hintBase + ".BinaryPacket.g.cs";

        return new BinaryPacketModel(
            ns,
            containingTypes,
            symbol.Name,
            ProtocolSourceGenerator.FormatTypeParameters(symbol),
            ProtocolSourceGenerator.GetTypeKind(symbol),
            isValidTarget,
            hintName,
            wireSize,
            hasPadding: wireSize > claimedBytes.Count,
            useConstructorInit,
            constructorOrder,
            typeLocation,
            fields.ToImmutable(),
            diagnostics.ToImmutable());
    }

    private static AttributeSyntax? FindBinaryPacketSyntax(
        SemanticModel model,
        TypeDeclarationSyntax typeDecl,
        CancellationToken ct)
    {
        foreach (var list in typeDecl.AttributeLists)
        {
            foreach (var attr in list.Attributes)
            {
                if (BinaryPacketAttributeParser.IsBinaryPacketAttribute(model, attr, ct))
                {
                    return attr;
                }
            }
        }

        return null;
    }

    private static AttributeSyntax? FindFirstPacketAttributeOnSymbol(
        INamedTypeSymbol symbol,
        Compilation compilation,
        CancellationToken ct)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.ApplicationSyntaxReference?.GetSyntax(ct) is AttributeSyntax attrSyntax)
            {
                var model = compilation.GetSemanticModel(attrSyntax.SyntaxTree);
                if (BinaryPacketAttributeParser.IsBinaryPacketAttribute(model, attrSyntax, ct))
                {
                    return attrSyntax;
                }
            }
        }

        return null;
    }

    private static AttributeSyntax? FindWireFieldSyntax(
        ISymbol member,
        SemanticModel defaultModel,
        CancellationToken ct,
        out SemanticModel? attrModel)
    {
        attrModel = null;
        foreach (var attr in member.GetAttributes())
        {
            if (attr.ApplicationSyntaxReference?.GetSyntax(ct) is AttributeSyntax attrSyntax)
            {
                var model = attrSyntax.SyntaxTree == defaultModel.SyntaxTree
                    ? defaultModel
                    : defaultModel.Compilation.GetSemanticModel(attrSyntax.SyntaxTree);
                if (BinaryPacketAttributeParser.IsWireFieldAttribute(model, attrSyntax, ct))
                {
                    attrModel = model;
                    return attrSyntax;
                }
            }
        }

        return null;
    }
}

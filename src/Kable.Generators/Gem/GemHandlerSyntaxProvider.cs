namespace Kable.Generators.Gem;

using System;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

internal static class GemHandlerSyntaxProvider
{
    public static GemHandlerMethodModel? GetSemanticTarget(GeneratorSyntaxContext context, CancellationToken ct)
    {
        if (context.Node is not MethodDeclarationSyntax methodDecl || methodDecl.AttributeLists.Count == 0)
        {
            return null;
        }

        if (context.SemanticModel.GetDeclaredSymbol(methodDecl, ct) is not IMethodSymbol methodSymbol)
        {
            return null;
        }

        var matchedSyntaxAttrs = ImmutableArray.CreateBuilder<AttributeSyntax>();
        foreach (var list in methodDecl.AttributeLists)
        {
            foreach (var attrSyntax in list.Attributes)
            {
                if (GemHandlerAttributeParser.IsGemHandlerAttributeSyntax(context.SemanticModel, attrSyntax, ct))
                {
                    matchedSyntaxAttrs.Add(attrSyntax);
                }
            }
        }

        if (matchedSyntaxAttrs.Count == 0)
        {
            return null;
        }

        var containingType = methodSymbol.ContainingType;
        var typeDecl = methodDecl.Parent as TypeDeclarationSyntax;
        var containingTypes = ProtocolSourceGenerator.CollectContainingTypes(containingType);
        bool isValidClass = containingType.TypeKind == TypeKind.Class &&
                            !containingType.IsStatic &&
                            typeDecl is not null &&
                            ProtocolSourceGenerator.HasPartialModifier(typeDecl) &&
                            containingTypes.All(static c => c.IsPartial);

        string ns = containingType.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : containingType.ContainingNamespace.ToDisplayString();
        string typeParameters = ProtocolSourceGenerator.FormatTypeParameters(containingType);
        string hintBase = ProtocolSourceGenerator.BuildHintName(ns, containingTypes, containingType);
        string hintName = hintBase.EndsWith(".g.cs", StringComparison.Ordinal)
            ? hintBase.Substring(0, hintBase.Length - 5) + ".GemHandlers.g.cs"
            : hintBase + ".GemHandlers.g.cs";
        string typeKey = (string.IsNullOrEmpty(ns) ? string.Empty : ns + ".") +
                         string.Join(".", containingTypes.Select(static c => c.DeclarationName).Concat([containingType.Name + typeParameters]));

        var typeLoc = GemHandlerAttributeParser.CreateLocation((typeDecl?.Identifier.GetLocation()) ?? methodDecl.Identifier.GetLocation());
        var methodLoc = GemHandlerAttributeParser.CreateLocation(methodDecl.Identifier.GetLocation());

        var diagnostics = ImmutableArray.CreateBuilder<GemHandlerDiagnostic>();
        var attrs = ImmutableArray.CreateBuilder<GemHandlerAttributeModel>();

        var signatureKind = GemHandlerSignatureValidator.ClassifySignature(methodSymbol, out bool returnItemIsNullable, out string? sigError);
        if (signatureKind == GemHandlerSignatureKind.Invalid)
        {
            diagnostics.Add(new GemHandlerDiagnostic(
                "KABLEGEM002",
                methodLoc,
                methodSymbol.Name,
                containingType.Name,
                sigError ?? "Unsupported [GemHandler] method signature."));
        }

        foreach (var attrSyntax in matchedSyntaxAttrs)
        {
            if (GemHandlerAttributeParser.TryParseAttribute(
                context.SemanticModel,
                attrSyntax,
                containingType,
                methodSymbol.Name,
                diagnostics,
                ct,
                out var model))
            {
                attrs.Add(model);
            }
        }

        return new GemHandlerMethodModel(
            typeKey,
            ns,
            containingTypes,
            containingType.Name,
            typeParameters,
            isValidClass,
            hintName,
            typeLoc,
            methodSymbol.Name,
            signatureKind,
            returnItemIsNullable,
            attrs.ToImmutable(),
            diagnostics.ToImmutable());
    }
}

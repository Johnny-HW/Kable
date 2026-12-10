namespace Kable.Generators.Gem;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

[Generator]
public sealed class GemHandlerSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var gemContext = context.CompilationProvider.Select(static (compilation, _) =>
        {
            var existingAttr = compilation.GetTypeByMetadataName("Kable.Gem.Routing.GemHandlerAttribute");
            bool hasAccessibleAttr = existingAttr is not null &&
                                     compilation.IsSymbolAccessibleWithin(existingAttr, compilation.Assembly);
            return new GemCompilationState(
                hasGemStreamRouter: compilation.GetTypeByMetadataName("Kable.Gem.Routing.GemStreamRouter") is not null,
                hasGemHandlerAttribute: hasAccessibleAttr);
        });

        var handlerMethods = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is MethodDeclarationSyntax m && m.AttributeLists.Count > 0,
                transform: static (ctx, ct) => GemHandlerSyntaxProvider.GetSemanticTarget(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        context.RegisterSourceOutput(
            gemContext.Combine(handlerMethods.Collect()),
            static (spc, pair) => GemHandlerEmitter.Execute(spc, pair.Left, pair.Right));
    }
}

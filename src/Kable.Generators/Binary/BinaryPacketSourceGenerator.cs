namespace Kable.Generators.Binary;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

[Generator]
public sealed class BinaryPacketSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var compilationState = context.CompilationProvider.Select(static (compilation, _) =>
        {
            bool hasAccessibleAttr = false;
            foreach (var candidate in compilation.GetTypesByMetadataName("Kable.Generators.BinaryPacketAttribute"))
            {
                if (compilation.IsSymbolAccessibleWithin(candidate, compilation.Assembly))
                {
                    hasAccessibleAttr = true;
                    break;
                }
            }

            return new BinaryCompilationState(hasAccessibleAttr);
        });

        context.RegisterSourceOutput(
            compilationState,
            static (spc, state) => BinaryPacketEmitter.EmitAttributes(spc, state));

        var packetTypes = context.SyntaxProvider
            .CreateSyntaxProvider(
                predicate: static (node, _) => node is TypeDeclarationSyntax tds && tds.AttributeLists.Count > 0,
                transform: static (ctx, ct) => BinaryPacketSyntaxProvider.GetSemanticTarget(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        context.RegisterSourceOutput(
            packetTypes,
            static (spc, model) => BinaryPacketEmitter.Execute(spc, model));
    }
}

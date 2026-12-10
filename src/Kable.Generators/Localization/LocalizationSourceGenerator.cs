namespace Kable.Generators.Localization;

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

[Generator]
public sealed class LocalizationSourceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var translationFiles = context.AdditionalTextsProvider
            .Where(static text => IsTranslationYaml(text.Path))
            .Select(static (text, ct) => LocalizationFileInput.Capture(text, ct))
            .Collect();

        var validErrorCodes = context.CompilationProvider.Select(static (compilation, _) =>
        {
            var enumSymbol = compilation.GetTypeByMetadataName("Kable.Localization.KableErrorCode");
            if (enumSymbol is null || enumSymbol.TypeKind != TypeKind.Enum)
            {
                return null;
            }

            var builder = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
            foreach (var member in enumSymbol.GetMembers())
            {
                if (member is IFieldSymbol field && field.HasConstantValue)
                {
                    builder.Add(field.Name);
                }
            }

            return builder.ToImmutable();
        });

        context.RegisterSourceOutput(
            translationFiles.Combine(validErrorCodes),
            static (spc, pair) => LocalizationEmitter.Execute(spc, pair.Left, pair.Right));
    }

    internal static bool IsTranslationYaml(string path) =>
        path.EndsWith(".translations.yaml", StringComparison.OrdinalIgnoreCase);
}

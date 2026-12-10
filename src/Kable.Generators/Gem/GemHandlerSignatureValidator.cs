namespace Kable.Generators.Gem;

using System;
using Microsoft.CodeAnalysis;

internal static class GemHandlerSignatureValidator
{
    private const string SecsItemFullName = "Kable.Hsms.Secs2.SecsItem";
    private const string HsmsMessageFullName = "Kable.Hsms.Protocol.HsmsMessage";
    private const string CancellationTokenFullName = "System.Threading.CancellationToken";

    public static GemHandlerSignatureKind ClassifySignature(
        IMethodSymbol method,
        out bool returnItemIsNullable,
        out string? error)
    {
        returnItemIsNullable = false;
        error = null;

        if (method.Arity != 0)
        {
            error = "Generic methods are not supported.";
            return GemHandlerSignatureKind.Invalid;
        }

        if (method.ReturnsVoid)
        {
            error = "Return type must be SecsItem? or Task<SecsItem?>.";
            return GemHandlerSignatureKind.Invalid;
        }

        foreach (var p in method.Parameters)
        {
            if (p.RefKind != RefKind.None)
            {
                error = "ref/out/in parameters are not supported.";
                return GemHandlerSignatureKind.Invalid;
            }
        }

        if (IsSecsItem(method.ReturnType))
        {
            returnItemIsNullable = method.ReturnType.NullableAnnotation != NullableAnnotation.NotAnnotated;
            if (method.Parameters.Length == 0)
            {
                return GemHandlerSignatureKind.SyncNoArgs;
            }

            if (method.Parameters.Length == 1)
            {
                var p0 = method.Parameters[0];
                if (IsSecsItem(p0.Type) && p0.NullableAnnotation != NullableAnnotation.NotAnnotated)
                {
                    return GemHandlerSignatureKind.SyncBody;
                }

                if (IsHsmsMessage(p0.Type))
                {
                    return GemHandlerSignatureKind.SyncMessage;
                }
            }

            error = "Synchronous [GemHandler] methods must have (), (SecsItem?), or (HsmsMessage) parameters.";
            return GemHandlerSignatureKind.Invalid;
        }

        if (IsTaskOfSecsItem(method.ReturnType, out returnItemIsNullable))
        {
            if (method.Parameters.Length == 2 && IsCancellationToken(method.Parameters[1].Type))
            {
                var p0 = method.Parameters[0];
                if (IsHsmsMessage(p0.Type))
                {
                    return GemHandlerSignatureKind.AsyncMessage;
                }

                if (IsSecsItem(p0.Type) && p0.NullableAnnotation != NullableAnnotation.NotAnnotated)
                {
                    return GemHandlerSignatureKind.AsyncBody;
                }
            }

            error = "Asynchronous [GemHandler] methods must have (HsmsMessage, CancellationToken) or (SecsItem?, CancellationToken) parameters.";
            return GemHandlerSignatureKind.Invalid;
        }

        error = "Return type must be SecsItem? or Task<SecsItem?>.";
        return GemHandlerSignatureKind.Invalid;
    }

    private static bool IsSecsItem(ITypeSymbol type)
        => string.Equals(GetMetadataFullName(type), SecsItemFullName, StringComparison.Ordinal);

    private static bool IsHsmsMessage(ITypeSymbol type)
        => string.Equals(GetMetadataFullName(type), HsmsMessageFullName, StringComparison.Ordinal);

    private static bool IsCancellationToken(ITypeSymbol type)
        => string.Equals(GetMetadataFullName(type), CancellationTokenFullName, StringComparison.Ordinal);

    private static bool IsTaskOfSecsItem(ITypeSymbol type, out bool itemIsNullable)
    {
        itemIsNullable = false;
        if (type is not INamedTypeSymbol named || named.Arity != 1)
        {
            return false;
        }

        string defName = named.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (defName.StartsWith("global::", StringComparison.Ordinal))
        {
            defName = defName.Substring("global::".Length);
        }

        if (!string.Equals(defName, "System.Threading.Tasks.Task<TResult>", StringComparison.Ordinal))
        {
            return false;
        }

        var arg = named.TypeArguments[0];
        if (!IsSecsItem(arg))
        {
            return false;
        }

        itemIsNullable = arg.NullableAnnotation != NullableAnnotation.NotAnnotated;
        return true;
    }

    private static string GetMetadataFullName(ITypeSymbol type)
    {
        var nonNullable = type.WithNullableAnnotation(NullableAnnotation.None);
        string formatted = nonNullable.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return formatted.StartsWith("global::", StringComparison.Ordinal)
            ? formatted.Substring("global::".Length)
            : formatted;
    }
}

namespace Kable.Generators.Binary;

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

internal static class BinaryPacketLayoutValidator
{
    public static bool TryInspectMember(
        ISymbol member,
        string typeName,
        CommandDiagnosticLocation loc,
        ImmutableArray<BinaryDiagnosticInfo>.Builder diagnostics,
        out ITypeSymbol? memberType,
        out bool initAssignable)
    {
        memberType = null;
        initAssignable = false;

        if (member is IPropertySymbol prop)
        {
            if (prop.IsStatic || prop.IsIndexer || prop.GetMethod is null)
            {
                diagnostics.Add(new BinaryDiagnosticInfo(
                    "KABLEBIN005",
                    loc,
                    typeName,
                    $"Property '{member.Name}' must be a readable non-static non-indexer property."));
                return false;
            }

            memberType = prop.Type;
            initAssignable = prop.SetMethod is not null;
            return true;
        }

        if (member is IFieldSymbol field)
        {
            if (field.IsStatic || field.IsConst || field.IsImplicitlyDeclared)
            {
                diagnostics.Add(new BinaryDiagnosticInfo(
                    "KABLEBIN005",
                    loc,
                    typeName,
                    $"Field '{member.Name}' must be a non-static, non-const instance field."));
                return false;
            }

            memberType = field.Type;
            initAssignable = !field.IsReadOnly;
            return true;
        }

        diagnostics.Add(new BinaryDiagnosticInfo(
            "KABLEBIN005",
            loc,
            typeName,
            $"[WireField] is only supported on properties and fields (invalid on '{member.Name}')."));
        return false;
    }

    public static bool TryMapFieldKind(ITypeSymbol type, out WireFieldKind kind, out int byteSize)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Byte:
                kind = WireFieldKind.Byte;
                byteSize = 1;
                return true;
            case SpecialType.System_SByte:
                kind = WireFieldKind.SByte;
                byteSize = 1;
                return true;
            case SpecialType.System_UInt16:
                kind = WireFieldKind.UInt16;
                byteSize = 2;
                return true;
            case SpecialType.System_Int16:
                kind = WireFieldKind.Int16;
                byteSize = 2;
                return true;
            case SpecialType.System_UInt32:
                kind = WireFieldKind.UInt32;
                byteSize = 4;
                return true;
            case SpecialType.System_Int32:
                kind = WireFieldKind.Int32;
                byteSize = 4;
                return true;
            case SpecialType.System_UInt64:
                kind = WireFieldKind.UInt64;
                byteSize = 8;
                return true;
            case SpecialType.System_Int64:
                kind = WireFieldKind.Int64;
                byteSize = 8;
                return true;
            default:
                kind = default;
                byteSize = 0;
                return false;
        }
    }

    public static bool TryClaimBytes(
        Dictionary<int, string> claimedBytes,
        string typeName,
        string memberName,
        int offset,
        int byteSize,
        CommandDiagnosticLocation loc,
        ImmutableArray<BinaryDiagnosticInfo>.Builder diagnostics)
    {
        if (offset < 0)
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN002",
                loc,
                typeName,
                $"Field '{memberName}' has negative offset {offset}."));
            return false;
        }

        for (int i = 0; i < byteSize; i++)
        {
            int pos = offset + i;
            if (claimedBytes.TryGetValue(pos, out string? owner))
            {
                diagnostics.Add(new BinaryDiagnosticInfo(
                    "KABLEBIN002",
                    loc,
                    typeName,
                    $"Field '{memberName}' at offset {offset} (size {byteSize}) overlaps '{owner}' at byte {pos}."));
                return false;
            }
        }

        for (int i = 0; i < byteSize; i++)
        {
            claimedBytes[offset + i] = memberName;
        }

        return true;
    }

    public static int ResolveWireSize(
        string typeName,
        int declaredSize,
        int computedSize,
        CommandDiagnosticLocation loc,
        ImmutableArray<BinaryDiagnosticInfo>.Builder diagnostics)
    {
        if (declaredSize == -1)
        {
            return computedSize;
        }

        if (declaredSize < 0)
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN004",
                loc,
                typeName,
                $"Declared Size ({declaredSize}) must be >= 0 or -1 for auto-sizing."));
            return computedSize;
        }

        if (declaredSize < computedSize)
        {
            diagnostics.Add(new BinaryDiagnosticInfo(
                "KABLEBIN004",
                loc,
                typeName,
                $"Declared Size ({declaredSize}) is smaller than computed layout size ({computedSize})."));
            return computedSize;
        }

        return declaredSize;
    }

    public static bool TryMatchConstructor(
        INamedTypeSymbol symbol,
        List<(string Name, ITypeSymbol Type, bool IsInitializerAssignable, CommandDiagnosticLocation Loc)> members,
        out ImmutableArray<string> constructorMemberOrder)
    {
        foreach (var ctor in symbol.InstanceConstructors)
        {
            if (ctor.IsImplicitlyDeclared || ctor.Parameters.Length != members.Count)
            {
                continue;
            }

            var ordered = ImmutableArray.CreateBuilder<string>(members.Count);
            var used = new HashSet<string>(StringComparer.Ordinal);
            bool allMatched = true;

            foreach (var param in ctor.Parameters)
            {
                var match = members.FirstOrDefault(m =>
                    !used.Contains(m.Name) &&
                    string.Equals(m.Name, param.Name, StringComparison.OrdinalIgnoreCase) &&
                    SymbolEqualityComparer.Default.Equals(m.Type, param.Type));

                if (match.Name is null)
                {
                    allMatched = false;
                    break;
                }

                used.Add(match.Name);
                ordered.Add(match.Name);
            }

            if (allMatched)
            {
                constructorMemberOrder = ordered.ToImmutable();
                return true;
            }
        }

        constructorMemberOrder = ImmutableArray<string>.Empty;
        return false;
    }
}

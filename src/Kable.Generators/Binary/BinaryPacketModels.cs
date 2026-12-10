namespace Kable.Generators.Binary;

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

internal enum WireEndiannessKind : byte
{
    Big = 0,
    Little = 1
}

internal enum WireFieldKind : byte
{
    Byte = 0,
    SByte = 1,
    UInt16 = 2,
    Int16 = 3,
    UInt32 = 4,
    Int32 = 5,
    UInt64 = 6,
    Int64 = 7
}

internal readonly struct BinaryCompilationState : IEquatable<BinaryCompilationState>
{
    public BinaryCompilationState(bool hasAccessibleAttribute)
    {
        HasAccessibleAttribute = hasAccessibleAttribute;
    }

    public bool HasAccessibleAttribute { get; }

    public bool Equals(BinaryCompilationState other) => HasAccessibleAttribute == other.HasAccessibleAttribute;

    public override bool Equals(object? obj) => obj is BinaryCompilationState other && Equals(other);

    public override int GetHashCode() => HasAccessibleAttribute ? 1 : 0;
}

internal readonly struct WireFieldModel : IEquatable<WireFieldModel>
{
    public WireFieldModel(
        string memberName,
        WireFieldKind kind,
        int offset,
        int byteSize,
        WireEndiannessKind endianness)
    {
        MemberName = memberName;
        Kind = kind;
        Offset = offset;
        ByteSize = byteSize;
        Endianness = endianness;
    }

    public string MemberName { get; }
    public WireFieldKind Kind { get; }
    public int Offset { get; }
    public int ByteSize { get; }
    public WireEndiannessKind Endianness { get; }

    public bool Equals(WireFieldModel other) =>
        string.Equals(MemberName, other.MemberName, StringComparison.Ordinal) &&
        Kind == other.Kind &&
        Offset == other.Offset &&
        ByteSize == other.ByteSize &&
        Endianness == other.Endianness;

    public override bool Equals(object? obj) => obj is WireFieldModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(MemberName);
            hash = (hash * 31) + (int)Kind;
            hash = (hash * 31) + Offset;
            hash = (hash * 31) + ByteSize;
            hash = (hash * 31) + (int)Endianness;
            return hash;
        }
    }
}

internal readonly struct BinaryDiagnosticInfo : IEquatable<BinaryDiagnosticInfo>
{
    public BinaryDiagnosticInfo(
        string ruleId,
        CommandDiagnosticLocation location,
        string arg0,
        string arg1 = "",
        string arg2 = "")
    {
        RuleId = ruleId;
        Location = location;
        Arg0 = arg0;
        Arg1 = arg1;
        Arg2 = arg2;
    }

    public string RuleId { get; }
    public CommandDiagnosticLocation Location { get; }
    public string Arg0 { get; }
    public string Arg1 { get; }
    public string Arg2 { get; }

    public Diagnostic ToDiagnostic() => RuleId switch
    {
        "KABLEBIN001" => Diagnostic.Create(BinaryPacketDiagnostics.NonPartialOrNonStruct, Location.ToLocation(), Arg0),
        "KABLEBIN002" => Diagnostic.Create(BinaryPacketDiagnostics.InvalidOrOverlappingOffset, Location.ToLocation(), Arg0, Arg1),
        "KABLEBIN003" => Diagnostic.Create(BinaryPacketDiagnostics.UnsupportedFieldType, Location.ToLocation(), Arg0, Arg1, Arg2),
        "KABLEBIN004" => Diagnostic.Create(BinaryPacketDiagnostics.InvalidPacketSize, Location.ToLocation(), Arg0, Arg1),
        _ => Diagnostic.Create(BinaryPacketDiagnostics.InvalidUsageOrUnconstructible, Location.ToLocation(), Arg0, Arg1)
    };

    public bool Equals(BinaryDiagnosticInfo other) =>
        string.Equals(RuleId, other.RuleId, StringComparison.Ordinal) &&
        Location.Equals(other.Location) &&
        string.Equals(Arg0, other.Arg0, StringComparison.Ordinal) &&
        string.Equals(Arg1, other.Arg1, StringComparison.Ordinal) &&
        string.Equals(Arg2, other.Arg2, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is BinaryDiagnosticInfo other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(RuleId);
            hash = (hash * 31) + Location.GetHashCode();
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(Arg0);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(Arg1);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(Arg2);
            return hash;
        }
    }
}

internal sealed class BinaryPacketModel : IEquatable<BinaryPacketModel>
{
    public BinaryPacketModel(
        string @namespace,
        ImmutableArray<ContainingTypeInfo> containingTypes,
        string typeName,
        string typeParameters,
        string typeKind,
        bool isValidTarget,
        string hintName,
        int wireSize,
        bool hasPadding,
        bool useConstructorInit,
        ImmutableArray<string> constructorMemberOrder,
        CommandDiagnosticLocation typeLocation,
        ImmutableArray<WireFieldModel> fields,
        ImmutableArray<BinaryDiagnosticInfo> diagnostics)
    {
        Namespace = @namespace;
        ContainingTypes = containingTypes;
        TypeName = typeName;
        TypeParameters = typeParameters;
        TypeKind = typeKind;
        IsValidTarget = isValidTarget;
        HintName = hintName;
        WireSize = wireSize;
        HasPadding = hasPadding;
        UseConstructorInit = useConstructorInit;
        ConstructorMemberOrder = constructorMemberOrder;
        TypeLocation = typeLocation;
        Fields = fields;
        Diagnostics = diagnostics;
    }

    public string Namespace { get; }
    public ImmutableArray<ContainingTypeInfo> ContainingTypes { get; }
    public string TypeName { get; }
    public string TypeParameters { get; }
    public string TypeKind { get; }
    public bool IsValidTarget { get; }
    public string HintName { get; }
    public int WireSize { get; }
    public bool HasPadding { get; }
    public bool UseConstructorInit { get; }
    public ImmutableArray<string> ConstructorMemberOrder { get; }
    public CommandDiagnosticLocation TypeLocation { get; }
    public ImmutableArray<WireFieldModel> Fields { get; }
    public ImmutableArray<BinaryDiagnosticInfo> Diagnostics { get; }

    public bool Equals(BinaryPacketModel? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        return string.Equals(Namespace, other.Namespace, StringComparison.Ordinal) &&
               string.Equals(TypeName, other.TypeName, StringComparison.Ordinal) &&
               string.Equals(TypeParameters, other.TypeParameters, StringComparison.Ordinal) &&
               string.Equals(TypeKind, other.TypeKind, StringComparison.Ordinal) &&
               IsValidTarget == other.IsValidTarget &&
               string.Equals(HintName, other.HintName, StringComparison.Ordinal) &&
               WireSize == other.WireSize &&
               HasPadding == other.HasPadding &&
               UseConstructorInit == other.UseConstructorInit &&
               TypeLocation.Equals(other.TypeLocation) &&
               SequenceEqual(ContainingTypes, other.ContainingTypes) &&
               StringSequenceEqual(ConstructorMemberOrder, other.ConstructorMemberOrder) &&
               SequenceEqual(Fields, other.Fields) &&
               SequenceEqual(Diagnostics, other.Diagnostics);
    }

    public override bool Equals(object? obj) => Equals(obj as BinaryPacketModel);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Namespace);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(TypeName);
            hash = (hash * 31) + WireSize;
            hash = (hash * 31) + (IsValidTarget ? 1 : 0);
            hash = (hash * 31) + (HasPadding ? 2 : 0);
            hash = (hash * 31) + (UseConstructorInit ? 4 : 0);
            hash = (hash * 31) + Fields.Length;
            hash = (hash * 31) + Diagnostics.Length;
            return hash;
        }
    }

    private static bool SequenceEqual<T>(ImmutableArray<T> left, ImmutableArray<T> right) where T : IEquatable<T>
    {
        if (left.IsDefault && right.IsDefault) return true;
        if (left.IsDefault || right.IsDefault || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
        {
            if (!left[i].Equals(right[i])) return false;
        }
        return true;
    }

    private static bool StringSequenceEqual(ImmutableArray<string> left, ImmutableArray<string> right)
    {
        if (left.IsDefault && right.IsDefault) return true;
        if (left.IsDefault || right.IsDefault || left.Length != right.Length) return false;
        for (int i = 0; i < left.Length; i++)
        {
            if (!string.Equals(left[i], right[i], StringComparison.Ordinal)) return false;
        }
        return true;
    }
}

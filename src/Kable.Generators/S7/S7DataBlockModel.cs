namespace Kable.Generators.S7;

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

internal enum S7FieldKind
{
    Bool = 0,
    Byte = 1,
    Int16 = 2,
    UInt16 = 3,
    Int32 = 4,
    UInt32 = 5,
    Single = 6,
    Double = 7,
    S7String = 8,
    DateAndTime = 9,
    ByteArray = 10
}

internal readonly struct S7FieldModel : IEquatable<S7FieldModel>
{
    public string MemberName { get; }
    public S7FieldKind Kind { get; }
    public int ByteOffset { get; }
    public byte BitOffset { get; }
    public int MaxLength { get; }
    public int ByteSize { get; }
    public bool IsValueType { get; }

    public S7FieldModel(
        string memberName,
        S7FieldKind kind,
        int byteOffset,
        byte bitOffset,
        int maxLength,
        int byteSize,
        bool isValueType)
    {
        MemberName = memberName;
        Kind = kind;
        ByteOffset = byteOffset;
        BitOffset = bitOffset;
        MaxLength = maxLength;
        ByteSize = byteSize;
        IsValueType = isValueType;
    }

    public bool Equals(S7FieldModel other)
        => string.Equals(MemberName, other.MemberName, StringComparison.Ordinal)
           && Kind == other.Kind
           && ByteOffset == other.ByteOffset
           && BitOffset == other.BitOffset
           && MaxLength == other.MaxLength
           && ByteSize == other.ByteSize
           && IsValueType == other.IsValueType;

    public override bool Equals(object? obj) => obj is S7FieldModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(MemberName);
            hash = (hash * 31) + (int)Kind;
            hash = (hash * 31) + ByteOffset;
            hash = (hash * 31) + BitOffset;
            hash = (hash * 31) + MaxLength;
            hash = (hash * 31) + ByteSize;
            return hash;
        }
    }
}

internal readonly struct S7DiagnosticInfo : IEquatable<S7DiagnosticInfo>
{
    public string RuleId { get; }
    public CommandDiagnosticLocation Location { get; }
    public string Arg0 { get; }
    public string Arg1 { get; }
    public string Arg2 { get; }

    public S7DiagnosticInfo(string ruleId, CommandDiagnosticLocation location, string arg0, string arg1 = "", string arg2 = "")
    {
        RuleId = ruleId;
        Location = location;
        Arg0 = arg0;
        Arg1 = arg1;
        Arg2 = arg2;
    }

    public Diagnostic ToDiagnostic() => RuleId switch
    {
        "KABLES7002" => Diagnostic.Create(S7DataBlockDiagnostics.InvalidOrOverlappingLayout, Location.ToLocation(), Arg0, Arg1),
        "KABLES7003" => Diagnostic.Create(S7DataBlockDiagnostics.UnsupportedFieldType, Location.ToLocation(), Arg0, Arg1, Arg2),
        _ => Diagnostic.Create(S7DataBlockDiagnostics.NonPartialType, Location.ToLocation(), Arg0)
    };

    public bool Equals(S7DiagnosticInfo other)
        => string.Equals(RuleId, other.RuleId, StringComparison.Ordinal)
           && Location.Equals(other.Location)
           && string.Equals(Arg0, other.Arg0, StringComparison.Ordinal)
           && string.Equals(Arg1, other.Arg1, StringComparison.Ordinal)
           && string.Equals(Arg2, other.Arg2, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is S7DiagnosticInfo other && Equals(other);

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

internal sealed class S7DataBlockModel : IEquatable<S7DataBlockModel>
{
    public string Namespace { get; }
    public ImmutableArray<ContainingTypeInfo> ContainingTypes { get; }
    public string TypeName { get; }
    public string TypeParameters { get; }
    public string TypeKind { get; }
    public bool IsValueType { get; }
    public bool IsPartial { get; }
    public ushort DbNumber { get; }
    public int ByteLength { get; }
    public string HintName { get; }
    public CommandDiagnosticLocation Location { get; }
    public ImmutableArray<S7FieldModel> Fields { get; }
    public ImmutableArray<S7DiagnosticInfo> Diagnostics { get; }

    public S7DataBlockModel(
        string @namespace,
        ImmutableArray<ContainingTypeInfo> containingTypes,
        string typeName,
        string typeParameters,
        string typeKind,
        bool isValueType,
        bool isPartial,
        ushort dbNumber,
        int byteLength,
        string hintName,
        CommandDiagnosticLocation location,
        ImmutableArray<S7FieldModel> fields,
        ImmutableArray<S7DiagnosticInfo> diagnostics)
    {
        Namespace = @namespace;
        ContainingTypes = containingTypes;
        TypeName = typeName;
        TypeParameters = typeParameters;
        TypeKind = typeKind;
        IsValueType = isValueType;
        IsPartial = isPartial;
        DbNumber = dbNumber;
        ByteLength = byteLength;
        HintName = hintName;
        Location = location;
        Fields = fields;
        Diagnostics = diagnostics;
    }

    public bool Equals(S7DataBlockModel? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        return string.Equals(Namespace, other.Namespace, StringComparison.Ordinal)
               && string.Equals(TypeName, other.TypeName, StringComparison.Ordinal)
               && string.Equals(TypeParameters, other.TypeParameters, StringComparison.Ordinal)
               && string.Equals(TypeKind, other.TypeKind, StringComparison.Ordinal)
               && IsValueType == other.IsValueType
               && IsPartial == other.IsPartial
               && DbNumber == other.DbNumber
               && ByteLength == other.ByteLength
               && string.Equals(HintName, other.HintName, StringComparison.Ordinal)
               && Location.Equals(other.Location)
               && SequenceEqual(ContainingTypes, other.ContainingTypes)
               && SequenceEqual(Fields, other.Fields)
               && SequenceEqual(Diagnostics, other.Diagnostics);
    }

    public override bool Equals(object? obj) => Equals(obj as S7DataBlockModel);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(Namespace);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(TypeName);
            hash = (hash * 31) + DbNumber;
            hash = (hash * 31) + ByteLength;
            hash = (hash * 31) + (IsPartial ? 1 : 0);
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
}

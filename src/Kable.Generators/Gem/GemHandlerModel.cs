namespace Kable.Generators.Gem;

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

internal enum GemHandlerSignatureKind
{
    Invalid = 0,
    SyncNoArgs = 1,
    SyncBody = 2,
    SyncMessage = 3,
    AsyncMessage = 4,
    AsyncBody = 5
}

internal readonly struct GemCompilationState : IEquatable<GemCompilationState>
{
    public GemCompilationState(bool hasGemStreamRouter, bool hasGemHandlerAttribute)
    {
        HasGemStreamRouter = hasGemStreamRouter;
        HasGemHandlerAttribute = hasGemHandlerAttribute;
    }

    public bool HasGemStreamRouter { get; }
    public bool HasGemHandlerAttribute { get; }

    public bool Equals(GemCompilationState other) =>
        HasGemStreamRouter == other.HasGemStreamRouter &&
        HasGemHandlerAttribute == other.HasGemHandlerAttribute;

    public override bool Equals(object? obj) => obj is GemCompilationState other && Equals(other);

    public override int GetHashCode() => (HasGemStreamRouter ? 1 : 0) | (HasGemHandlerAttribute ? 2 : 0);
}

internal readonly struct GemHandlerAttributeModel : IEquatable<GemHandlerAttributeModel>
{
    public GemHandlerAttributeModel(
        byte stream,
        byte function,
        string? guardProperty,
        CommandDiagnosticLocation location)
    {
        Stream = stream;
        Function = function;
        GuardProperty = guardProperty;
        Location = location;
    }

    public byte Stream { get; }
    public byte Function { get; }
    public string? GuardProperty { get; }
    public CommandDiagnosticLocation Location { get; }

    public bool Equals(GemHandlerAttributeModel other) =>
        Stream == other.Stream &&
        Function == other.Function &&
        string.Equals(GuardProperty, other.GuardProperty, StringComparison.Ordinal) &&
        Location.Equals(other.Location);

    public override bool Equals(object? obj) => obj is GemHandlerAttributeModel other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = (Stream << 8) | Function;
            hash = (hash * 31) + (GuardProperty is null ? 0 : StringComparer.Ordinal.GetHashCode(GuardProperty));
            hash = (hash * 31) + Location.GetHashCode();
            return hash;
        }
    }
}

internal readonly struct GemHandlerDiagnostic : IEquatable<GemHandlerDiagnostic>
{
    public GemHandlerDiagnostic(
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
        "KABLEGEM001" => Diagnostic.Create(GemHandlerDiagnostics.NonPartialType, Location.ToLocation(), Arg0),
        "KABLEGEM002" => Diagnostic.Create(GemHandlerDiagnostics.UnsupportedSignature, Location.ToLocation(), Arg0, Arg1, Arg2),
        "KABLEGEM004" => Diagnostic.Create(GemHandlerDiagnostics.InvalidGuardProperty, Location.ToLocation(), Arg0, Arg1, Arg2),
        _ => Diagnostic.Create(GemHandlerDiagnostics.UnsupportedSignature, Location.ToLocation(), Arg0, Arg1, Arg2)
    };

    public bool Equals(GemHandlerDiagnostic other) =>
        string.Equals(RuleId, other.RuleId, StringComparison.Ordinal) &&
        Location.Equals(other.Location) &&
        string.Equals(Arg0, other.Arg0, StringComparison.Ordinal) &&
        string.Equals(Arg1, other.Arg1, StringComparison.Ordinal) &&
        string.Equals(Arg2, other.Arg2, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is GemHandlerDiagnostic other && Equals(other);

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

internal sealed class GemHandlerMethodModel : IEquatable<GemHandlerMethodModel>
{
    public GemHandlerMethodModel(
        string typeKey,
        string @namespace,
        ImmutableArray<ContainingTypeInfo> containingTypes,
        string typeName,
        string typeParameters,
        bool isPartial,
        string hintName,
        CommandDiagnosticLocation typeLocation,
        string methodName,
        GemHandlerSignatureKind signatureKind,
        bool returnItemIsNullable,
        ImmutableArray<GemHandlerAttributeModel> attributes,
        ImmutableArray<GemHandlerDiagnostic> diagnostics)
    {
        TypeKey = typeKey;
        Namespace = @namespace;
        ContainingTypes = containingTypes;
        TypeName = typeName;
        TypeParameters = typeParameters;
        IsPartial = isPartial;
        HintName = hintName;
        TypeLocation = typeLocation;
        MethodName = methodName;
        SignatureKind = signatureKind;
        ReturnItemIsNullable = returnItemIsNullable;
        Attributes = attributes;
        Diagnostics = diagnostics;
    }

    public string TypeKey { get; }
    public string Namespace { get; }
    public ImmutableArray<ContainingTypeInfo> ContainingTypes { get; }
    public string TypeName { get; }
    public string TypeParameters { get; }
    public bool IsPartial { get; }
    public string HintName { get; }
    public CommandDiagnosticLocation TypeLocation { get; }
    public string MethodName { get; }
    public GemHandlerSignatureKind SignatureKind { get; }
    public bool ReturnItemIsNullable { get; }
    public ImmutableArray<GemHandlerAttributeModel> Attributes { get; }
    public ImmutableArray<GemHandlerDiagnostic> Diagnostics { get; }

    public bool Equals(GemHandlerMethodModel? other)
    {
        if (other is null) return false;
        if (ReferenceEquals(this, other)) return true;

        return string.Equals(TypeKey, other.TypeKey, StringComparison.Ordinal) &&
               IsPartial == other.IsPartial &&
               string.Equals(MethodName, other.MethodName, StringComparison.Ordinal) &&
               SignatureKind == other.SignatureKind &&
               ReturnItemIsNullable == other.ReturnItemIsNullable &&
               TypeLocation.Equals(other.TypeLocation) &&
               SequenceEqual(ContainingTypes, other.ContainingTypes) &&
               SequenceEqual(Attributes, other.Attributes) &&
               SequenceEqual(Diagnostics, other.Diagnostics);
    }

    public override bool Equals(object? obj) => Equals(obj as GemHandlerMethodModel);

    public override int GetHashCode()
    {
        unchecked
        {
            int hash = StringComparer.Ordinal.GetHashCode(TypeKey);
            hash = (hash * 31) + StringComparer.Ordinal.GetHashCode(MethodName);
            hash = (hash * 31) + (int)SignatureKind;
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

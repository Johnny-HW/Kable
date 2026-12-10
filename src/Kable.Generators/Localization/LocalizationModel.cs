namespace Kable.Generators.Localization;

using System;
using System.Collections.Immutable;
using Microsoft.CodeAnalysis;

internal readonly struct LocalizationFileInput : IEquatable<LocalizationFileInput>
{
    public LocalizationFileInput(string path, string text)
    {
        Path = path ?? string.Empty;
        Text = text ?? string.Empty;
    }

    public string Path { get; }
    public string Text { get; }

    public bool Equals(LocalizationFileInput other) =>
        string.Equals(Path, other.Path, StringComparison.Ordinal) &&
        string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is LocalizationFileInput other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(Path) * 397) ^ StringComparer.Ordinal.GetHashCode(Text);
        }
    }

    public static LocalizationFileInput Capture(AdditionalText text, System.Threading.CancellationToken ct)
    {
        var source = text.GetText(ct);
        return new LocalizationFileInput(text.Path, source is null ? string.Empty : source.ToString());
    }
}

internal readonly struct TranslationEntry : IEquatable<TranslationEntry>
{
    public TranslationEntry(string key, string value)
    {
        Key = key;
        Value = value;
    }

    public string Key { get; }
    public string Value { get; }

    public bool Equals(TranslationEntry other) =>
        string.Equals(Key, other.Key, StringComparison.Ordinal) &&
        string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override bool Equals(object? obj) => obj is TranslationEntry other && Equals(other);

    public override int GetHashCode()
    {
        unchecked
        {
            return (StringComparer.Ordinal.GetHashCode(Key) * 397) ^ StringComparer.Ordinal.GetHashCode(Value);
        }
    }
}

internal sealed class LanguageTranslations
{
    public LanguageTranslations(
        string cultureCode,
        ImmutableArray<TranslationEntry> errors,
        ImmutableArray<TranslationEntry> strings)
    {
        CultureCode = cultureCode;
        Errors = errors;
        Strings = strings;
    }

    public string CultureCode { get; }
    public ImmutableArray<TranslationEntry> Errors { get; }
    public ImmutableArray<TranslationEntry> Strings { get; }
}

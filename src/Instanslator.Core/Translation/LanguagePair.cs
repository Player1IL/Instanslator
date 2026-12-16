namespace Instanslator.Core.Translation;

/// <summary>
/// A translation direction. Language codes are lower-case ISO 639-1 where one exists
/// ("en", "he", "ru"), which is also what Opus-MT and most other engines use.
/// </summary>
public readonly record struct LanguagePair
{
    public LanguagePair(string source, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        Source = source.Trim().ToLowerInvariant();
        Target = target.Trim().ToLowerInvariant();
        if (Source == Target)
        {
            throw new ArgumentException($"Source and target language are both '{Source}'.");
        }
    }

    public string Source { get; }

    public string Target { get; }

    /// <summary>Parses "src-tgt", e.g. "he-en".</summary>
    public static LanguagePair Parse(string value)
    {
        var parts = value.Split('-', 2, StringSplitOptions.TrimEntries);
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0
            ? new LanguagePair(parts[0], parts[1])
            : throw new FormatException($"'{value}' is not a language pair like 'he-en'.");
    }

    public override string ToString() => $"{Source}-{Target}";
}

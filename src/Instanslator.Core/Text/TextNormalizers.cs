using System.Globalization;
using System.Text;

namespace Instanslator.Core.Text;

/// <summary>Cleans OCR'd text in one language before it is translated, whatever the engine.</summary>
public interface ITextNormalizer
{
    string Normalize(string text);
}

/// <summary>Per-language normalizers. A new language with special needs gets an entry here.</summary>
public static class TextNormalizers
{
    private static readonly Dictionary<string, ITextNormalizer> ByLanguage = new(StringComparer.OrdinalIgnoreCase)
    {
        ["he"] = new HebrewTextNormalizer(),
    };

    public static ITextNormalizer Default { get; } = new DefaultTextNormalizer();

    public static ITextNormalizer For(string language) => ByLanguage.GetValueOrDefault(language, Default);
}

/// <summary>Unicode NFC, and runs of whitespace (including OCR line breaks) collapsed to single spaces.</summary>
public class DefaultTextNormalizer : ITextNormalizer
{
    public virtual string Normalize(string text) => CollapseWhitespace(text.Normalize(NormalizationForm.FormC));

    protected static string CollapseWhitespace(string text)
    {
        var sb = new StringBuilder(text.Length);
        bool pendingSpace = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                sb.Append(' ');
                pendingSpace = false;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }
}

/// <summary>
/// Also removes niqqud and cantillation marks (combining marks in U+0591–U+05C7): they hurt
/// OCR and translation models are trained on unpointed text. Hebrew punctuation in that range
/// (maqaf, paseq, sof pasuq, nun hafukha) is kept, because those are not combining marks.
/// </summary>
public sealed class HebrewTextNormalizer : DefaultTextNormalizer
{
    public override string Normalize(string text) => base.Normalize(StripPoints(text.Normalize(NormalizationForm.FormC)));

    public static string StripPoints(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            bool isPoint = c is >= '֑' and <= 'ׇ'
                && CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark;
            if (!isPoint)
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}

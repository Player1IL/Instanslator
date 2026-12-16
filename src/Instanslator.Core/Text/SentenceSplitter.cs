namespace Instanslator.Core.Text;

/// <summary>
/// Rule-based sentence splitter for normalized (single-line) text. Sentence models such as
/// Opus-MT can drop a second sentence when given two at once, so the pipeline translates one
/// sentence at a time.
/// </summary>
/// <remarks>
/// A sentence ends at . ! ? … (or a run of them, like "?!" or "..."), optionally followed by
/// closing quotes or brackets, when whitespace follows and the next word does not start with a
/// lower-case letter. Abbreviations ("e.g.", "Dr.") and initials ("J.") do not end a sentence.
/// Full-width terminators (。！？) and the Hebrew sof pasuq (׃) end a sentence without whitespace.
/// Text without case (Hebrew) always splits after a terminator.
/// </remarks>
public sealed class SentenceSplitter
{
    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        // "etc." and "no." are left out on purpose: they end sentences too often.
        "mr", "mrs", "ms", "dr", "prof", "sr", "jr", "st", "vs", "e.g", "i.e", "fig", "approx", "inc", "ltd",
    };

    public IReadOnlyList<string> Split(string text)
    {
        var sentences = new List<string>();
        int start = 0;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (IsUnspacedTerminator(c))
            {
                int end = SkipClosers(text, i + 1);
                Add(sentences, text, start, end);
                start = i = end;
                continue;
            }

            if (!IsTerminator(c))
            {
                i++;
                continue;
            }

            int afterRun = i + 1;
            while (afterRun < text.Length && IsTerminator(text[afterRun]))
            {
                afterRun++;
            }

            int boundary = SkipClosers(text, afterRun);
            bool endsSentence = boundary < text.Length
                && char.IsWhiteSpace(text[boundary])
                && !(afterRun == i + 1 && c == '.' && IsAbbreviationBefore(text, i))
                && !NextWordStartsLowercase(text, boundary);

            if (endsSentence)
            {
                Add(sentences, text, start, boundary);
                start = boundary;
            }

            i = boundary;
        }

        Add(sentences, text, start, text.Length);
        return sentences;
    }

    private static bool IsTerminator(char c) => c is '.' or '!' or '?' or '…';

    private static bool IsUnspacedTerminator(char c) => c is '。' or '！' or '？' or '׃';

    private static bool IsCloser(char c) => c is '"' or '\'' or ')' or ']' or '»' or '”' or '’' or '」' or '』';

    private static int SkipClosers(string text, int index)
    {
        while (index < text.Length && IsCloser(text[index]))
        {
            index++;
        }

        return index;
    }

    /// <summary>True when the word ending at the period is a known abbreviation or a single capital (an initial).</summary>
    private static bool IsAbbreviationBefore(string text, int periodIndex)
    {
        int j = periodIndex - 1;
        while (j >= 0 && (char.IsLetter(text[j]) || text[j] == '.'))
        {
            j--;
        }

        var word = text[(j + 1)..periodIndex];
        return (word.Length == 1 && char.IsUpper(word[0])) || Abbreviations.Contains(word);
    }

    private static bool NextWordStartsLowercase(string text, int index)
    {
        while (index < text.Length && (char.IsWhiteSpace(text[index]) || text[index] is '"' or '\'' or '(' or '«' or '“' or '‘'))
        {
            index++;
        }

        return index < text.Length && char.IsLower(text[index]);
    }

    private static void Add(List<string> sentences, string text, int start, int end)
    {
        var sentence = text[start..end].Trim();
        if (sentence.Length > 0)
        {
            sentences.Add(sentence);
        }
    }
}

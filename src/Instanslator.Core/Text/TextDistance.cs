namespace Instanslator.Core.Text;

/// <summary>Edit-distance measures, used to score OCR output against known text.</summary>
public static class TextDistance
{
    /// <summary>Levenshtein distance over UTF-16 code units.</summary>
    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0)
        {
            return b.Length;
        }

        if (b.Length == 0)
        {
            return a.Length;
        }

        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++)
        {
            previous[j] = j;
        }

        for (int i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }

            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    /// <summary>
    /// Character error rate: edits needed to turn <paramref name="actual"/> into
    /// <paramref name="expected"/>, divided by the expected length. Both are whitespace-normalized
    /// first, so line breaks vs spaces don't count. 0 is perfect; it can exceed 1.
    /// </summary>
    public static double CharacterErrorRate(string expected, string actual)
    {
        var e = TextNormalizers.Default.Normalize(expected);
        var a = TextNormalizers.Default.Normalize(actual);
        return e.Length == 0 ? (a.Length == 0 ? 0 : 1) : (double)Levenshtein(e, a) / e.Length;
    }
}

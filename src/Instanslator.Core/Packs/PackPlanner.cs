using Instanslator.Core.Text;
using Instanslator.Core.Translation;

namespace Instanslator.Core.Packs;

/// <summary>What a language pair still needs before it works.</summary>
/// <param name="Downloads">Packs to download, e.g. "translation/he-en".</param>
/// <param name="Problem">Why the pair cannot work, even after downloading; null if it can.</param>
public sealed record PackPlan(IReadOnlyList<string> Downloads, string? Problem)
{
    public bool IsReady => Downloads.Count == 0 && Problem is null;
}

/// <summary>Works out which packs a pair needs: OCR data for the source, and a model for the pair or for both halves of the way through English.</summary>
public static class PackPlanner
{
    /// <param name="readable">Languages an installed OCR engine reads.</param>
    /// <param name="translatable">Pairs the installed models translate, pairs through English included.</param>
    /// <param name="index">The pack repository's contents; null when it could not be reached.</param>
    /// <param name="ocrPack">The pack with OCR data for a language, or null if there is none.</param>
    public static PackPlan Plan(
        LanguagePair pair,
        IReadOnlyCollection<string> readable,
        IReadOnlyCollection<LanguagePair> translatable,
        PackIndex? index,
        Func<string, string?> ocrPack)
    {
        var downloads = new List<string>();
        var problems = new List<string>();
        bool Offered(string? pack) => pack is not null && index is not null && index.FilesOf(pack).Count > 0;

        if (!readable.Contains(pair.Source))
        {
            var pack = ocrPack(pair.Source);
            if (Offered(pack))
            {
                downloads.Add(pack!);
            }
            else
            {
                problems.Add($"no OCR data for {LanguageInfo.Name(pair.Source)}");
            }
        }

        if (!translatable.Contains(pair))
        {
            var direct = PackStore.TranslationPack(pair);
            var pivot = TranslationService.PivotLanguage;
            var missingHalves = pair.Source == pivot || pair.Target == pivot
                ? null
                : new[] { new LanguagePair(pair.Source, pivot), new LanguagePair(pivot, pair.Target) }
                    .Where(half => !translatable.Contains(half))
                    .Select(PackStore.TranslationPack)
                    .ToList();

            if (Offered(direct))
            {
                downloads.Add(direct);
            }
            else if (missingHalves is not null && missingHalves.All(Offered))
            {
                downloads.AddRange(missingHalves);
            }
            else
            {
                problems.Add($"no model translates {LanguageInfo.Name(pair.Source)} into {LanguageInfo.Name(pair.Target)}");
            }
        }

        if (problems.Count == 0)
        {
            return new PackPlan(downloads, null);
        }

        // Offline, "nothing offered" only means we cannot tell.
        var problem = index is null
            ? "The pack repository can't be reached, so missing language packs can't be downloaded. Check the internet connection."
            : string.Concat(problems[0][..1].ToUpperInvariant(), string.Join("; ", problems)[1..], ".");
        return new PackPlan([], problem);
    }
}

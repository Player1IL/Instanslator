using Instanslator.Core.Packs;
using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Packs;

public class PackPlannerTests
{
    private static readonly LanguagePair HeRu = new("he", "ru");

    [Fact]
    public void An_installed_pair_is_ready()
    {
        var plan = Plan(HeRu, readable: ["he"], translatable: [HeRu], offered: []);

        Assert.True(plan.IsReady);
    }

    [Fact]
    public void Missing_ocr_data_and_model_are_both_downloaded()
    {
        var plan = Plan(HeRu, readable: [], translatable: [], offered: ["ocr/tesseract/heb.traineddata", "translation/he-ru"]);

        Assert.Equal(["ocr/tesseract/heb.traineddata", "translation/he-ru"], plan.Downloads);
        Assert.Null(plan.Problem);
    }

    [Fact]
    public void Without_a_direct_model_only_the_missing_half_through_english_is_downloaded()
    {
        var plan = Plan(HeRu, readable: ["he"], translatable: [new("he", "en")], offered: ["translation/en-ru", "translation/he-en"]);

        Assert.Equal(["translation/en-ru"], plan.Downloads);
    }

    [Fact]
    public void A_pair_nothing_can_translate_says_why()
    {
        var plan = Plan(new LanguagePair("ja", "ru"), readable: ["ja"], translatable: [], offered: ["translation/ja-en"]);

        Assert.Empty(plan.Downloads);
        Assert.Equal("No model translates Japanese into Russian.", plan.Problem);
    }

    [Fact]
    public void Missing_ocr_data_is_named()
    {
        var plan = Plan(new LanguagePair("en", "ru"), readable: [], translatable: [new("en", "ru")], offered: []);

        Assert.Equal("No OCR data for English.", plan.Problem);
    }

    [Fact]
    public void Offline_a_missing_pack_is_explained_as_unreachable()
    {
        var plan = PackPlanner.Plan(HeRu, ["he"], [], index: null, OcrPack);

        Assert.Empty(plan.Downloads);
        Assert.Contains("can't be reached", plan.Problem);
    }

    private static PackPlan Plan(LanguagePair pair, string[] readable, LanguagePair[] translatable, string[] offered) =>
        PackPlanner.Plan(pair, readable, translatable, new PackIndex([.. offered.Select(p => new PackFile(p + "/file", 1, "oid", null))]), OcrPack);

    private static string? OcrPack(string language) => language switch
    {
        "he" => "ocr/tesseract/heb.traineddata",
        "en" => "ocr/tesseract/eng.traineddata",
        _ => null,
    };
}

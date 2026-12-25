using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Translation;

public class TranslationServiceTests
{
    private static readonly LanguagePair EnRu = new("en", "ru");
    private static readonly LanguagePair HeEn = new("he", "en");
    private static readonly LanguagePair HeRu = new("he", "ru");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Uses_the_model_for_the_requested_pair()
    {
        var engine = new FakeEngine("fake-a");
        using var service = Service([engine], Model("fake-a", EnRu), Model("fake-a", HeEn));

        var response = await service.TranslateAsync("שלום", HeEn, Ct);

        Assert.Equal(HeEn, response.Model.Pair);
        Assert.Equal([EnRu, HeEn, HeRu], service.AvailablePairs);
    }

    [Fact]
    public async Task Pairs_without_a_model_go_through_english()
    {
        var engine = new FakeEngine("fake-a");
        using var service = Service([engine], Model("fake-a", HeEn), Model("fake-a", EnRu));

        var response = await service.TranslateAsync("שלום. מה נשמע?", HeRu, Ct);

        Assert.Equal(HeRu, response.Model.Pair);
        Assert.Equal("pivot", response.Model.EngineId);
        Assert.Equal("fake-a/he-en + fake-a/en-ru", response.Model.ModelId);
        var (first, second) = (engine.Loaded.Single(t => t.Model.Pair == HeEn), engine.Loaded.Single(t => t.Model.Pair == EnRu));
        Assert.Equal(["שלום.", "מה נשמע?"], first.Requests.Single().Segments);
        Assert.Equal(["[fake-a/Fast] שלום.", "[fake-a/Fast] מה נשמע?"], second.Requests.Single().Segments);
        Assert.Equal(["שלום.", "מה נשמע?"], response.Segments.Select(s => s.Source));
        Assert.Equal("[fake-a/Fast] [fake-a/Fast] שלום. [fake-a/Fast] [fake-a/Fast] מה נשמע?", response.Text);
    }

    [Fact]
    public async Task A_direct_model_beats_going_through_english()
    {
        using var service = Service(
            [new FakeEngine("fake-a"), new FakeEngine("fake-b")],
            Model("fake-a", HeEn),
            Model("fake-a", EnRu),
            Model("fake-b", HeRu));

        var response = await service.TranslateAsync("שלום", HeRu, Ct);

        Assert.Equal("fake-b", response.Model.EngineId);
        Assert.Equal([EnRu, HeEn, HeRu], service.AvailablePairs);
    }

    [Fact]
    public void Going_through_english_needs_both_halves()
    {
        using var service = Service([new FakeEngine("fake-a")], Model("fake-a", HeEn), Model("fake-a", new LanguagePair("ru", "en")));

        Assert.Equal([HeEn, new LanguagePair("ru", "en")], service.AvailablePairs);
        Assert.Throws<TranslatorNotFoundException>(() => service.GetTranslator(HeRu));
    }

    [Fact]
    public async Task Without_preference_the_first_registered_engine_wins()
    {
        using var service = Service([new FakeEngine("fake-a"), new FakeEngine("fake-b")], Model("fake-b", EnRu), Model("fake-a", EnRu));

        var response = await service.TranslateAsync("Hi", EnRu, Ct);

        Assert.Equal("fake-a", response.Model.EngineId);
    }

    [Fact]
    public async Task Engine_preference_overrides_registration_order()
    {
        using var service = Service(
            [new FakeEngine("fake-a"), new FakeEngine("fake-b")],
            new TranslationServiceOptions { EnginePreference = ["FAKE-B"] },
            Model("fake-a", EnRu),
            Model("fake-b", EnRu));

        var response = await service.TranslateAsync("Hi", EnRu, Ct);

        Assert.Equal("fake-b", response.Model.EngineId);
    }

    [Fact]
    public async Task Built_in_models_from_engines_are_available()
    {
        var cloud = new FakeEngine("fake-cloud", TranslatorCapabilities.RequiresNetwork, Model("fake-cloud", HeEn, location: null));
        using var service = Service([cloud]);

        var response = await service.TranslateAsync("שלום", HeEn, Ct);

        Assert.Equal("fake-cloud", response.Model.EngineId);
    }

    [Fact]
    public void Models_for_unregistered_engines_are_reported_and_skipped()
    {
        using var service = Service([new FakeEngine("fake-a")], Model("fake-a", EnRu), Model("argos", HeEn));

        Assert.Equal([EnRu], service.AvailablePairs);
        Assert.Contains(service.Problems, p => p.Contains("argos"));
    }

    [Fact]
    public void Missing_pair_names_the_available_ones()
    {
        using var service = Service([new FakeEngine("fake-a")], Model("fake-a", EnRu));

        var ex = Assert.Throws<TranslatorNotFoundException>(() => service.GetTranslator(new LanguagePair("ru", "en")));

        Assert.Contains("ru-en", ex.Message);
        Assert.Contains("en-ru", ex.Message);
    }

    [Fact]
    public void Translators_are_loaded_once_per_quality()
    {
        var engine = new FakeEngine("fake-a");
        using var service = Service([engine], Model("fake-a", EnRu));

        var first = service.GetTranslator(EnRu);
        var again = service.GetTranslator(EnRu);
        var accurate = service.GetTranslator(EnRu, TranslationQuality.Accurate);

        Assert.Same(first, again);
        Assert.NotSame(first, accurate);
        Assert.Equal(2, engine.Loaded.Count);
    }

    [Fact]
    public async Task Sentence_engines_get_one_segment_per_sentence()
    {
        var engine = new FakeEngine("fake-a");
        using var service = Service([engine], Model("fake-a", EnRu));

        var response = await service.TranslateAsync("Are you sure? This cannot\nbe undone.", EnRu, Ct);

        Assert.Equal(["Are you sure?", "This cannot be undone."], engine.Loaded[0].Requests.Single().Segments);
        Assert.Equal("[fake-a/Fast] Are you sure? [fake-a/Fast] This cannot be undone.", response.Text);
    }

    [Fact]
    public async Task Context_engines_get_the_whole_text()
    {
        var engine = new FakeEngine("fake-llm", TranslatorCapabilities.UsesContext);
        using var service = Service([engine], Model("fake-llm", EnRu));

        await service.TranslateAsync("Are you sure? This cannot be undone.", EnRu, Ct);

        Assert.Equal(["Are you sure? This cannot be undone."], engine.Loaded[0].Requests.Single().Segments);
    }

    [Fact]
    public async Task Source_text_is_normalized_for_its_language()
    {
        var engine = new FakeEngine("fake-a");
        using var service = Service([engine], Model("fake-a", HeEn));

        await service.TranslateAsync("שָׁלוֹם", HeEn, Ct);

        Assert.Equal(["שלום"], engine.Loaded[0].Requests.Single().Segments);
    }

    [Fact]
    public async Task Blank_text_translates_to_nothing()
    {
        using var service = Service([new FakeEngine("fake-a")], Model("fake-a", EnRu));

        var response = await service.TranslateAsync(" \n ", EnRu, Ct);

        Assert.Empty(response.Segments);
        Assert.Equal("", response.Text);
    }

    [Fact]
    public void Disposing_the_service_disposes_loaded_translators()
    {
        var engine = new FakeEngine("fake-a");
        var service = Service([engine], Model("fake-a", EnRu));
        service.GetTranslator(EnRu);

        service.Dispose();

        Assert.True(engine.Loaded.Single().Disposed);
        Assert.Throws<ObjectDisposedException>(() => service.GetTranslator(EnRu));
    }

    [Fact]
    public void Duplicate_engine_ids_are_rejected() =>
        Assert.Throws<ArgumentException>(() => Service([new FakeEngine("same"), new FakeEngine("SAME")]));

    private static TranslationModel Model(string engine, LanguagePair pair, string? location = "models/x") =>
        new(engine, $"{engine}/{pair}", pair, location);

    private static TranslationService Service(ITranslationEngine[] engines, params TranslationModel[] models) =>
        Service(engines, new TranslationServiceOptions(), models);

    private static TranslationService Service(
        ITranslationEngine[] engines,
        TranslationServiceOptions options,
        params TranslationModel[] models) =>
        new(engines, new ModelCatalog(models), options);
}

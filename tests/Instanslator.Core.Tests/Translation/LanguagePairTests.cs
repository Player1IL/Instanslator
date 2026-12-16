using Instanslator.Core.Translation;

namespace Instanslator.Core.Tests.Translation;

public class LanguagePairTests
{
    [Fact]
    public void Parse_normalizes_case_and_spaces()
    {
        var pair = LanguagePair.Parse(" HE - en ");
        Assert.Equal("he", pair.Source);
        Assert.Equal("en", pair.Target);
        Assert.Equal("he-en", pair.ToString());
    }

    [Fact]
    public void Pairs_compare_by_value() =>
        Assert.Equal(new LanguagePair("en", "ru"), LanguagePair.Parse("en-ru"));

    [Theory]
    [InlineData("en")]
    [InlineData("en-")]
    [InlineData("-ru")]
    public void Parse_rejects_malformed_values(string value) =>
        Assert.Throws<FormatException>(() => LanguagePair.Parse(value));

    [Fact]
    public void Same_source_and_target_is_rejected() =>
        Assert.Throws<ArgumentException>(() => new LanguagePair("en", "EN"));
}

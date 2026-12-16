using Instanslator.Core.Text;

namespace Instanslator.Core.Tests.Text;

public class TextNormalizerTests
{
    [Fact]
    public void Default_collapses_whitespace_and_line_breaks() =>
        Assert.Equal("Click the button to continue.", TextNormalizers.Default.Normalize("  Click the\r\nbutton \t to continue.  "));

    [Fact]
    public void Default_composes_to_NFC() =>
        Assert.Equal("café", TextNormalizers.Default.Normalize("café"));

    [Fact]
    public void Hebrew_strips_niqqud_and_cantillation() =>
        Assert.Equal("שלום, מה שלומך?", TextNormalizers.For("he").Normalize("שָׁלוֹם, מַה שְּׁלוֹמְךָ?"));

    [Theory]
    [InlineData("בית־ספר")] // maqaf
    [InlineData("סוף׃")] // sof pasuq
    public void Hebrew_keeps_punctuation_in_the_points_block(string text) =>
        Assert.Equal(text, TextNormalizers.For("he").Normalize(text));

    [Fact]
    public void Other_languages_keep_combining_marks() =>
        Assert.Equal("שָׁלוֹם", TextNormalizers.For("en").Normalize("שָׁלוֹם"));
}

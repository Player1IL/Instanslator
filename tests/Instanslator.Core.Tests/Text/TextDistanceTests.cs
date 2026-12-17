using Instanslator.Core.Text;

namespace Instanslator.Core.Tests.Text;

public class TextDistanceTests
{
    [Theory]
    [InlineData("", "", 0)]
    [InlineData("abc", "", 3)]
    [InlineData("", "abc", 3)]
    [InlineData("kitten", "sitting", 3)]
    [InlineData("בטוח", "כטוח", 1)]
    public void Levenshtein(string a, string b, int expected) =>
        Assert.Equal(expected, TextDistance.Levenshtein(a, b));

    [Fact]
    public void Character_error_rate_ignores_line_breaks_and_extra_spaces() =>
        Assert.Equal(0, TextDistance.CharacterErrorRate("one two\nthree", "one  two three "));

    [Fact]
    public void Character_error_rate_is_relative_to_the_expected_length() =>
        Assert.Equal(0.25, TextDistance.CharacterErrorRate("abcd", "abxd"));

    [Fact]
    public void Empty_expected_text()
    {
        Assert.Equal(0, TextDistance.CharacterErrorRate("", " "));
        Assert.Equal(1, TextDistance.CharacterErrorRate("", "noise"));
    }

    [Theory]
    [InlineData("he", true)]
    [InlineData("AR", true)]
    [InlineData("en", false)]
    [InlineData("ru", false)]
    public void Right_to_left_languages(string language, bool expected) =>
        Assert.Equal(expected, LanguageInfo.IsRightToLeft(language));
}

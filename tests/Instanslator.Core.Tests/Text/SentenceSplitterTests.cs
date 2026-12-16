using Instanslator.Core.Text;

namespace Instanslator.Core.Tests.Text;

public class SentenceSplitterTests
{
    private readonly SentenceSplitter _splitter = new();

    public static TheoryData<string, string[]> Cases => new()
    {
        { "Settings", ["Settings"] },
        { "Hello, how are you?", ["Hello, how are you?"] },
        { "Are you sure? This cannot be undone.", ["Are you sure?", "This cannot be undone."] },
        { "Wait... Really?! Yes.", ["Wait...", "Really?!", "Yes."] },
        { "Dr. Smith arrived. He sat down.", ["Dr. Smith arrived.", "He sat down."] },
        { "Pick one, e.g. Red. Then save.", ["Pick one, e.g. Red.", "Then save."] },
        { "J. R. R. Tolkien wrote it.", ["J. R. R. Tolkien wrote it."] },
        { "Version 3.14 is out. Update now.", ["Version 3.14 is out.", "Update now."] },
        { "He said \"Stop!\" Then he left.", ["He said \"Stop!\"", "Then he left."] },
        { "Saved (see log.) Next step.", ["Saved (see log.)", "Next step."] },
        { "Loading. please wait", ["Loading. please wait"] },
        { "Привет. Как дела?", ["Привет.", "Как дела?"] },
        { "האם אתה בטוח? לא ניתן לבטל פעולה זו.", ["האם אתה בטוח?", "לא ניתן לבטל פעולה זו."] },
        { "こんにちは。元気ですか？", ["こんにちは。", "元気ですか？"] },
        { "No terminator at the end", ["No terminator at the end"] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Splits_into_sentences(string text, string[] expected) =>
        Assert.Equal(expected, _splitter.Split(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_text_has_no_sentences(string text) =>
        Assert.Empty(_splitter.Split(text));
}

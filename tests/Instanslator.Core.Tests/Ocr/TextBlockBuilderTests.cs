using Instanslator.Core.Imaging;
using Instanslator.Core.Ocr;
using static Instanslator.Core.Tests.Ocr.FakeOcrEngine;

namespace Instanslator.Core.Tests.Ocr;

public class TextBlockBuilderTests
{
    private readonly TextBlockBuilder _builder = new();

    [Fact]
    public void Wrapped_lines_of_a_paragraph_form_one_block()
    {
        var blocks = _builder.Build(
        [
            Line("Press any key to start the game,", 20, 20, 300),
            Line("or open the settings.", 20, 40, 180),
        ]);

        var block = Assert.Single(blocks);
        Assert.Equal("Press any key to start the game, or open the settings.", block.Text);
        Assert.Equal(new PixelRect(20, 20, 300, 36), block.Bounds);
    }

    [Fact]
    public void A_large_vertical_gap_starts_a_new_block()
    {
        var blocks = _builder.Build(
        [
            Line("Title", 20, 20, 100),
            Line("Body text", 20, 80, 100),
        ]);

        Assert.Equal(["Title", "Body text"], blocks.Select(b => b.Text));
    }

    [Fact]
    public void A_different_font_size_starts_a_new_block()
    {
        var blocks = _builder.Build(
        [
            Line("Big heading", 20, 20, 200, height: 32),
            Line("small print", 20, 56, 200, height: 14),
        ]);

        Assert.Equal(2, blocks.Count);
    }

    [Fact]
    public void Side_by_side_columns_are_separate_blocks_in_reading_order()
    {
        var lines = new[]
        {
            Line("left one", 10, 20, 100),
            Line("right one", 300, 20, 100),
            Line("left two", 10, 40, 100),
            Line("right two", 300, 40, 100),
        };

        Assert.Equal(["left one left two", "right one right two"], _builder.Build(lines).Select(b => b.Text));
        Assert.Equal(["right one right two", "left one left two"], _builder.Build(lines, rightToLeft: true).Select(b => b.Text));
    }

    [Fact]
    public void Rows_are_read_top_to_bottom_even_when_a_lower_block_is_further_left()
    {
        var blocks = _builder.Build(
        [
            Line("first", 200, 20, 100),
            Line("second", 10, 100, 100),
        ]);

        Assert.Equal(["first", "second"], blocks.Select(b => b.Text));
    }

    [Fact]
    public void Hyphenated_line_breaks_are_joined()
    {
        var block = Assert.Single(_builder.Build(
        [
            Line("Instant trans-", 20, 20, 150),
            Line("lation of text", 20, 40, 150),
        ]));

        Assert.Equal("Instant translation of text", block.Text);
    }

    [Fact]
    public void A_hyphen_before_a_capital_is_kept()
    {
        var block = Assert.Single(_builder.Build(
        [
            Line("Windows-", 20, 20, 150),
            Line("Only mode", 20, 40, 150),
        ]));

        Assert.Equal("Windows- Only mode", block.Text);
    }

    [Fact]
    public void Empty_lines_are_ignored() =>
        Assert.Empty(_builder.Build([Line("  ", 0, 0, 10), new OcrLine("text", default, [])]));
}

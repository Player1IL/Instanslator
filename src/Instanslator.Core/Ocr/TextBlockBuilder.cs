using Instanslator.Core.Imaging;

namespace Instanslator.Core.Ocr;

/// <summary>Consecutive OCR lines that belong together (a paragraph, a dialog message), translated as one text.</summary>
public sealed record TextBlock(string Text, PixelRect Bounds, IReadOnlyList<OcrLine> Lines);

/// <summary>
/// Groups OCR lines into blocks by layout, so a sentence that wraps over several lines is
/// translated whole and separate UI elements (a title, a button) are translated separately.
/// </summary>
/// <remarks>
/// A line joins the block above it when it starts below that block's last line with a gap under
/// <see cref="MaxGapRatio"/> line heights, is of similar height (font size), and overlaps the
/// block horizontally. Blocks come out in reading order: top to bottom, then left to right
/// (right to left for right-to-left languages).
/// </remarks>
public sealed class TextBlockBuilder
{
    /// <summary>Largest vertical gap between lines of one block, in line heights.</summary>
    public double MaxGapRatio { get; init; } = 0.8;

    /// <summary>Largest height ratio between lines of one block (bigger means a different font size).</summary>
    public double MaxHeightRatio { get; init; } = 1.5;

    public IReadOnlyList<TextBlock> Build(IReadOnlyList<OcrLine> lines, bool rightToLeft = false)
    {
        var blocks = new List<List<OcrLine>>();
        foreach (var line in lines.Where(l => !string.IsNullOrWhiteSpace(l.Text) && !l.Bounds.IsEmpty).OrderBy(l => l.Bounds.Y))
        {
            var target = blocks
                .Select(block => (block, gap: Gap(block[^1], line)))
                .Where(x => Fits(x.block, line, x.gap))
                .OrderBy(x => x.gap)
                .Select(x => x.block)
                .FirstOrDefault();

            if (target is null)
            {
                blocks.Add([line]);
            }
            else
            {
                target.Add(line);
            }
        }

        return ReadingOrder(blocks.Select(ToBlock), rightToLeft);
    }

    /// <summary>
    /// Rows top to bottom; blocks whose tops are within half a line of the row's first block share
    /// its row and are ordered across it (left to right, or right to left).
    /// </summary>
    private static List<TextBlock> ReadingOrder(IEnumerable<TextBlock> blocks, bool rightToLeft)
    {
        var ordered = new List<TextBlock>();
        var row = new List<TextBlock>();
        int rowTop = 0, rowLineHeight = 0;

        foreach (var block in blocks.OrderBy(b => b.Bounds.Y))
        {
            if (row.Count > 0 && block.Bounds.Y > rowTop + (rowLineHeight / 2))
            {
                FlushRow();
            }

            if (row.Count == 0)
            {
                rowTop = block.Bounds.Y;
                rowLineHeight = Math.Max(1, block.Lines[0].Bounds.Height);
            }

            row.Add(block);
        }

        FlushRow();
        return ordered;

        void FlushRow()
        {
            ordered.AddRange(rightToLeft ? row.OrderByDescending(b => b.Bounds.Right) : row.OrderBy(b => b.Bounds.X));
            row.Clear();
        }
    }

    private static int Gap(OcrLine above, OcrLine below) => below.Bounds.Y - above.Bounds.Bottom;

    private bool Fits(List<OcrLine> block, OcrLine line, int gap)
    {
        var last = block[^1];
        double height = Math.Max(last.Bounds.Height, line.Bounds.Height);
        double ratio = height / Math.Max(1, Math.Min(last.Bounds.Height, line.Bounds.Height));
        var blockBounds = block.Aggregate(default(PixelRect), (r, l) => r.Union(l.Bounds));

        return gap >= -0.3 * height                        // below the last line, not beside it
            && gap <= MaxGapRatio * height                 // close enough to be the next line
            && ratio <= MaxHeightRatio                     // same font size
            && blockBounds.HorizontalOverlap(line.Bounds) > 0;
    }

    private static TextBlock ToBlock(List<OcrLine> lines)
    {
        var bounds = lines.Aggregate(default(PixelRect), (r, l) => r.Union(l.Bounds));
        return new TextBlock(JoinLines(lines), bounds, lines);
    }

    /// <summary>Joins lines with spaces; "trans-" + "lation" becomes "translation".</summary>
    private static string JoinLines(List<OcrLine> lines)
    {
        var text = lines[0].Text.Trim();
        foreach (var line in lines.Skip(1))
        {
            var next = line.Text.Trim();
            bool hyphenated = text.Length > 1 && text[^1] == '-' && char.IsLetter(text[^2]) && next.Length > 0 && char.IsLower(next[0]);
            text = hyphenated ? text[..^1] + next : $"{text} {next}";
        }

        return text;
    }
}

using Instanslator.Core.Imaging;

namespace Instanslator.Core.Tests.Imaging;

public class PixelRectTests
{
    [Fact]
    public void Union_ignores_empty_rectangles()
    {
        var rect = new PixelRect(5, 5, 10, 10);

        Assert.Equal(rect, default(PixelRect).Union(rect));
        Assert.Equal(rect, rect.Union(default));
        Assert.Equal(PixelRect.FromEdges(0, 5, 15, 30), rect.Union(new PixelRect(0, 20, 4, 10)));
    }

    [Fact]
    public void Unscale_maps_back_from_a_padded_upscaled_copy()
    {
        // A 10×4 box at (3, 7) in the original, after 3× upscale and 30 px padding.
        var scaled = new PixelRect((3 * 3) + 30, (7 * 3) + 30, 30, 12);

        Assert.Equal(new PixelRect(3, 7, 10, 4), scaled.Unscale(3, 30));
    }

    [Fact]
    public void ClampTo_keeps_the_part_inside_the_image() =>
        Assert.Equal(PixelRect.FromEdges(0, 0, 50, 20), PixelRect.FromEdges(-10, -5, 80, 20).ClampTo(50, 40));

    [Fact]
    public void HorizontalOverlap_is_zero_for_disjoint_spans()
    {
        Assert.Equal(0, new PixelRect(0, 0, 10, 10).HorizontalOverlap(new PixelRect(20, 0, 10, 10)));
        Assert.Equal(5, new PixelRect(0, 0, 10, 10).HorizontalOverlap(new PixelRect(5, 50, 10, 10)));
    }
}

public class ImageOpsTests
{
    [Fact]
    public void Gray_of_white_is_255_and_of_black_is_0()
    {
        var image = Bgra(2, 1, (255, 255, 255), (0, 0, 0));

        Assert.Equal([255, 0], ImageOps.ToGray(image).Pixels);
    }

    [Fact]
    public void Green_is_brighter_than_red_which_is_brighter_than_blue()
    {
        var gray = ImageOps.ToGray(Bgra(3, 1, (0, 255, 0), (255, 0, 0), (0, 0, 255))).Pixels;

        Assert.True(gray[0] > gray[1] && gray[1] > gray[2], string.Join(",", gray));
    }

    [Fact]
    public void Invert_and_brightness()
    {
        var gray = new GrayImage(2, 1, [0, 100]);

        Assert.Equal([255, 155], ImageOps.Invert(gray).Pixels);
        Assert.Equal(50, ImageOps.MeanBrightness(gray));
    }

    [Fact]
    public void Pad_surrounds_the_image()
    {
        var padded = ImageOps.Pad(new GrayImage(1, 1, [7]), 1, 255);

        Assert.Equal((3, 3), (padded.Width, padded.Height));
        Assert.Equal([255, 255, 255, 255, 7, 255, 255, 255, 255], padded.Pixels);
    }

    [Fact]
    public void Resizing_a_flat_image_keeps_its_value()
    {
        var resized = ImageOps.Resize(new GrayImage(3, 2, [90, 90, 90, 90, 90, 90]), 2.5);

        Assert.Equal((8, 5), (resized.Width, resized.Height));
        Assert.All(resized.Pixels, p => Assert.Equal(90, p));
    }

    [Fact]
    public void Resizing_color_keeps_channels_apart()
    {
        var resized = ImageOps.Resize(Bgra(1, 1, (10, 20, 30)), 2);

        Assert.Equal(2 * 2 * PixelImage.BytesPerPixel, resized.Pixels.Length);
        Assert.Equal([30, 20, 10, 255], resized.Pixels[..4]);
    }

    [Fact]
    public void Crop_copies_the_rows_of_the_rectangle()
    {
        var image = Bgra(2, 2, (1, 1, 1), (2, 2, 2), (3, 3, 3), (4, 4, 4));

        var crop = image.Crop(new PixelRect(1, 1, 5, 5));

        Assert.Equal((1, 1), (crop.Width, crop.Height));
        Assert.Equal(4, crop.Pixels[0]);
    }

    /// <summary>An opaque image from (R, G, B) pixels, row by row.</summary>
    private static PixelImage Bgra(int width, int height, params (byte R, byte G, byte B)[] pixels)
    {
        var bytes = new byte[width * height * PixelImage.BytesPerPixel];
        for (int i = 0; i < pixels.Length; i++)
        {
            (bytes[i * 4], bytes[(i * 4) + 1], bytes[(i * 4) + 2], bytes[(i * 4) + 3]) = (pixels[i].B, pixels[i].G, pixels[i].R, 255);
        }

        return new PixelImage(width, height, bytes);
    }
}

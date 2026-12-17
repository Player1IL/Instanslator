namespace Instanslator.Core.Imaging;

/// <summary>Small, dependency-free image operations used to prepare images for OCR engines.</summary>
public static class ImageOps
{
    /// <summary>Rec. 601 luma; alpha is ignored (screen captures are opaque).</summary>
    public static GrayImage ToGray(PixelImage image)
    {
        var src = image.Pixels;
        var gray = new byte[image.Width * image.Height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += PixelImage.BytesPerPixel)
        {
            // B, G, R order. Integer weights 0.114 / 0.587 / 0.299, scaled by 1024.
            gray[i] = (byte)(((src[p] * 117) + (src[p + 1] * 601) + (src[p + 2] * 306)) >> 10);
        }

        return new GrayImage(image.Width, image.Height, gray);
    }

    public static double MeanBrightness(GrayImage image)
    {
        long sum = 0;
        foreach (var b in image.Pixels)
        {
            sum += b;
        }

        return (double)sum / image.Pixels.Length;
    }

    public static GrayImage Invert(GrayImage image)
    {
        var inverted = new byte[image.Pixels.Length];
        for (int i = 0; i < inverted.Length; i++)
        {
            inverted[i] = (byte)(255 - image.Pixels[i]);
        }

        return new GrayImage(image.Width, image.Height, inverted);
    }

    /// <summary>Adds a border of the given value on every side.</summary>
    public static GrayImage Pad(GrayImage image, int padding, byte value)
    {
        int width = image.Width + (2 * padding);
        int height = image.Height + (2 * padding);
        var pixels = new byte[width * height];
        Array.Fill(pixels, value);
        for (int row = 0; row < image.Height; row++)
        {
            Buffer.BlockCopy(image.Pixels, row * image.Width, pixels, ((row + padding) * width) + padding, image.Width);
        }

        return new GrayImage(width, height, pixels);
    }

    public static GrayImage Resize(GrayImage image, double scale)
    {
        var (width, height) = ScaledSize(image.Width, image.Height, scale);
        return new GrayImage(width, height, ResizeBilinear(image.Pixels, image.Width, image.Height, 1, width, height));
    }

    public static PixelImage Resize(PixelImage image, double scale)
    {
        var (width, height) = ScaledSize(image.Width, image.Height, scale);
        return new PixelImage(width, height, ResizeBilinear(image.Pixels, image.Width, image.Height, PixelImage.BytesPerPixel, width, height));
    }

    private static (int Width, int Height) ScaledSize(int width, int height, double scale)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);
        return (Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    /// <summary>Bilinear resampling with pixel-center alignment, for any number of interleaved 8-bit channels.</summary>
    private static byte[] ResizeBilinear(byte[] src, int srcWidth, int srcHeight, int channels, int dstWidth, int dstHeight)
    {
        var dst = new byte[dstWidth * dstHeight * channels];
        double xRatio = (double)srcWidth / dstWidth;
        double yRatio = (double)srcHeight / dstHeight;

        for (int y = 0; y < dstHeight; y++)
        {
            double sy = Math.Clamp(((y + 0.5) * yRatio) - 0.5, 0, srcHeight - 1);
            int y0 = (int)sy;
            int y1 = Math.Min(y0 + 1, srcHeight - 1);
            double fy = sy - y0;

            for (int x = 0; x < dstWidth; x++)
            {
                double sx = Math.Clamp(((x + 0.5) * xRatio) - 0.5, 0, srcWidth - 1);
                int x0 = (int)sx;
                int x1 = Math.Min(x0 + 1, srcWidth - 1);
                double fx = sx - x0;

                int o00 = ((y0 * srcWidth) + x0) * channels;
                int o01 = ((y0 * srcWidth) + x1) * channels;
                int o10 = ((y1 * srcWidth) + x0) * channels;
                int o11 = ((y1 * srcWidth) + x1) * channels;
                int d = ((y * dstWidth) + x) * channels;

                for (int c = 0; c < channels; c++)
                {
                    double top = src[o00 + c] + ((src[o01 + c] - src[o00 + c]) * fx);
                    double bottom = src[o10 + c] + ((src[o11 + c] - src[o10 + c]) * fx);
                    dst[d + c] = (byte)Math.Round(top + ((bottom - top) * fy));
                }
            }
        }

        return dst;
    }
}

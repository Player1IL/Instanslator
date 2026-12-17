namespace Instanslator.Core.Imaging;

/// <summary>A rectangle in image pixels.</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public bool IsEmpty => Width <= 0 || Height <= 0;

    public override string ToString() => $"{X},{Y} {Width}×{Height}";

    public static PixelRect FromEdges(int left, int top, int right, int bottom) =>
        new(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));

    public PixelRect Union(PixelRect other) =>
        IsEmpty ? other
        : other.IsEmpty ? this
        : FromEdges(Math.Min(X, other.X), Math.Min(Y, other.Y), Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));

    /// <summary>Width of the overlap with another rectangle's horizontal span (0 when they don't overlap).</summary>
    public int HorizontalOverlap(PixelRect other) => Math.Max(0, Math.Min(Right, other.Right) - Math.Max(X, other.X));

    /// <summary>Maps a rectangle from a scaled (and optionally padded) copy of an image back to the original.</summary>
    public PixelRect Unscale(double scale, int padding = 0) =>
        FromEdges(
            (int)Math.Floor((X - padding) / scale),
            (int)Math.Floor((Y - padding) / scale),
            (int)Math.Ceiling((Right - padding) / scale),
            (int)Math.Ceiling((Bottom - padding) / scale));

    public PixelRect ClampTo(int width, int height) =>
        FromEdges(Math.Clamp(X, 0, width), Math.Clamp(Y, 0, height), Math.Clamp(Right, 0, width), Math.Clamp(Bottom, 0, height));
}

/// <summary>
/// An image as 32-bit BGRA pixels, top row first, no row padding: the format Windows screen
/// capture produces. Engines convert it to whatever they need.
/// </summary>
public sealed class PixelImage
{
    public const int BytesPerPixel = 4;

    public PixelImage(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != width * height * BytesPerPixel)
        {
            throw new ArgumentException($"Expected {width * height * BytesPerPixel} bytes for {width}x{height} BGRA, got {pixels.Length}.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public int Stride => Width * BytesPerPixel;

    /// <summary>BGRA bytes. Treat as read-only: images are shared between pipeline steps.</summary>
    public byte[] Pixels { get; }

    public PixelImage Crop(PixelRect rect)
    {
        rect = rect.ClampTo(Width, Height);
        if (rect.IsEmpty)
        {
            throw new ArgumentException("Crop rectangle is outside the image.", nameof(rect));
        }

        var pixels = new byte[rect.Width * rect.Height * BytesPerPixel];
        for (int row = 0; row < rect.Height; row++)
        {
            Buffer.BlockCopy(Pixels, ((rect.Y + row) * Width + rect.X) * BytesPerPixel, pixels, row * rect.Width * BytesPerPixel, rect.Width * BytesPerPixel);
        }

        return new PixelImage(rect.Width, rect.Height, pixels);
    }
}

/// <summary>An 8-bit grayscale image, top row first, no row padding.</summary>
public sealed class GrayImage
{
    public GrayImage(int width, int height, byte[] pixels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (pixels.Length != width * height)
        {
            throw new ArgumentException($"Expected {width * height} bytes for {width}x{height} grayscale, got {pixels.Length}.", nameof(pixels));
        }

        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }

    public int Height { get; }

    public byte[] Pixels { get; }
}

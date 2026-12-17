using System.Runtime.InteropServices.WindowsRuntime;
using Instanslator.Core.Imaging;
using Windows.Graphics.Imaging;

namespace Instanslator.Windows;

/// <summary>Loads image files (PNG, JPEG, BMP, GIF, TIFF…) with the Windows imaging codecs.</summary>
public static class ImageFile
{
    public static async Task<PixelImage> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(cancellationToken).ConfigureAwait(false);
        using var bitmap = await decoder
            .GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied)
            .AsTask(cancellationToken)
            .ConfigureAwait(false);

        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * PixelImage.BytesPerPixel];
        bitmap.CopyToBuffer(pixels.AsBuffer());
        FlattenOntoWhite(pixels);
        return new PixelImage(bitmap.PixelWidth, bitmap.PixelHeight, pixels);
    }

    /// <summary>
    /// Premultiplied BGRA composited onto white, so transparent areas (e.g. PNG UI assets) become
    /// background rather than black. Opaque pixels are unchanged.
    /// </summary>
    private static void FlattenOntoWhite(byte[] pixels)
    {
        for (int p = 0; p < pixels.Length; p += PixelImage.BytesPerPixel)
        {
            int alpha = pixels[p + 3];
            if (alpha == 255)
            {
                continue;
            }

            int add = 255 - alpha;
            pixels[p] = (byte)Math.Min(255, pixels[p] + add);
            pixels[p + 1] = (byte)Math.Min(255, pixels[p + 1] + add);
            pixels[p + 2] = (byte)Math.Min(255, pixels[p + 2] + add);
            pixels[p + 3] = 255;
        }
    }
}

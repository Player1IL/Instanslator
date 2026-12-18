using System.Windows.Media;
using System.Windows.Media.Imaging;
using Instanslator.Core.Imaging;

namespace Instanslator.App;

internal static class Bitmaps
{
    /// <summary>A frozen WPF bitmap of an opaque BGRA image, safe to share across threads.</summary>
    public static BitmapSource ToBitmapSource(PixelImage image)
    {
        var bitmap = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgra32, null, image.Pixels, image.Stride);
        bitmap.Freeze();
        return bitmap;
    }
}

using Instanslator.Core.Imaging;
using Instanslator.Windows;

namespace Instanslator.Ocr.Tests;

/// <summary>Screen capture and monitor layout (GDI). Captures stay in memory.</summary>
public class ScreenTests
{
    [Fact]
    public void Monitors_cover_the_virtual_screen()
    {
        var monitors = Screen.GetMonitors();

        Assert.NotEmpty(monitors);
        Assert.Single(monitors, m => m.IsPrimary);
        Assert.Equal(Screen.VirtualBounds, monitors.Aggregate(default(PixelRect), (r, m) => r.Union(m.Bounds)));
        Assert.Equal((0, 0), (monitors.Single(m => m.IsPrimary).Bounds.X, monitors.Single(m => m.IsPrimary).Bounds.Y));
    }

    [Fact]
    public void Capturing_everything_matches_the_virtual_screen_and_is_opaque()
    {
        var capture = Screen.CaptureAll();
        var bounds = Screen.VirtualBounds;

        Assert.Equal((bounds.Width, bounds.Height), (capture.Image.Width, capture.Image.Height));
        Assert.Equal((bounds.X, bounds.Y), (capture.OriginX, capture.OriginY));
        for (int i = 3; i < capture.Image.Pixels.Length; i += 4 * 997)
        {
            Assert.Equal(255, capture.Image.Pixels[i]);
        }
    }

    [Fact]
    public void Cropping_uses_virtual_screen_coordinates()
    {
        var capture = Screen.CaptureAll();
        var primary = Screen.GetMonitors().Single(m => m.IsPrimary).Bounds;
        var region = new PixelRect(primary.X + 10, primary.Y + 20, 30, 40);

        var crop = capture.Crop(region);

        Assert.Equal((30, 40), (crop.Width, crop.Height));
        int sourceOffset = (((region.Y - capture.OriginY) * capture.Image.Width) + (region.X - capture.OriginX)) * 4;
        Assert.Equal(capture.Image.Pixels[sourceOffset..(sourceOffset + 4)], crop.Pixels[..4]);
    }
}

using System.ComponentModel;
using System.Runtime.InteropServices;
using Instanslator.Core.Imaging;

namespace Instanslator.Windows;

/// <param name="Bounds">The monitor in virtual-screen pixels (the primary monitor's top-left is 0,0; others can be negative).</param>
public sealed record MonitorInfo(PixelRect Bounds, bool IsPrimary);

/// <summary>A capture of the whole virtual screen and where it sits in virtual-screen coordinates.</summary>
public sealed record ScreenCapture(PixelImage Image, int OriginX, int OriginY)
{
    /// <summary>Crops a rectangle given in virtual-screen pixels.</summary>
    public PixelImage Crop(PixelRect virtualRect) =>
        Image.Crop(virtualRect with { X = virtualRect.X - OriginX, Y = virtualRect.Y - OriginY });
}

/// <summary>
/// Screen capture and monitor layout with GDI. The calling process must be per-monitor DPI aware
/// (the app's manifest declares PerMonitorV2), otherwise Windows scales the coordinates.
/// </summary>
/// <remarks>
/// GDI sees what is composed on the desktop, which covers ordinary windows, browsers and games in
/// windowed mode. DRM-protected video shows up black.
/// </remarks>
public static unsafe class Screen
{
    public static PixelRect VirtualBounds => new(
        Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN),
        Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));

    /// <summary>The mouse position in virtual-screen pixels.</summary>
    public static (int X, int Y) CursorPosition => Native.GetCursorPos(out var p) ? (p.X, p.Y) : (0, 0);

    public static IReadOnlyList<MonitorInfo> GetMonitors()
    {
        var monitors = new List<MonitorInfo>();
        var handle = GCHandle.Alloc(monitors);
        try
        {
            Native.EnumDisplayMonitors(0, 0, &OnMonitor, GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }

        return monitors;
    }

    public static ScreenCapture CaptureAll()
    {
        var bounds = VirtualBounds;
        return new ScreenCapture(Capture(bounds), bounds.X, bounds.Y);
    }

    /// <summary>Captures a rectangle in virtual-screen pixels.</summary>
    public static PixelImage Capture(PixelRect rect)
    {
        if (rect.IsEmpty)
        {
            throw new ArgumentException("Capture rectangle is empty.", nameof(rect));
        }

        nint screenDc = Native.GetDC(0);
        nint memoryDc = Native.CreateCompatibleDC(screenDc);
        nint bitmap = 0, previous = 0;
        try
        {
            var header = new Native.BITMAPINFOHEADER
            {
                biSize = (uint)sizeof(Native.BITMAPINFOHEADER),
                biWidth = rect.Width,
                biHeight = -rect.Height, // negative: top-down rows
                biPlanes = 1,
                biBitCount = 32,
            };
            bitmap = Native.CreateDIBSection(memoryDc, &header, Native.DIB_RGB_COLORS, out var bits, 0, 0);
            if (bitmap == 0)
            {
                throw new Win32Exception("CreateDIBSection failed.");
            }

            previous = Native.SelectObject(memoryDc, bitmap);
            if (!Native.BitBlt(memoryDc, 0, 0, rect.Width, rect.Height, screenDc, rect.X, rect.Y, Native.SRCCOPY | Native.CAPTUREBLT))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "BitBlt failed.");
            }

            var pixels = new byte[rect.Width * rect.Height * PixelImage.BytesPerPixel];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 3; i < pixels.Length; i += PixelImage.BytesPerPixel)
            {
                pixels[i] = 255; // GDI leaves alpha undefined; the screen is opaque.
            }

            return new PixelImage(rect.Width, rect.Height, pixels);
        }
        finally
        {
            if (previous != 0)
            {
                Native.SelectObject(memoryDc, previous);
            }

            if (bitmap != 0)
            {
                Native.DeleteObject(bitmap);
            }

            Native.DeleteDC(memoryDc);
            Native.ReleaseDC(0, screenDc);
        }
    }

    [UnmanagedCallersOnly]
    private static int OnMonitor(nint monitor, nint hdc, Native.RECT* rect, nint data)
    {
        var monitors = (List<MonitorInfo>)GCHandle.FromIntPtr(data).Target!;
        var info = new Native.MONITORINFO { cbSize = (uint)sizeof(Native.MONITORINFO) };
        if (Native.GetMonitorInfo(monitor, &info))
        {
            var r = info.rcMonitor;
            monitors.Add(new MonitorInfo(PixelRect.FromEdges(r.Left, r.Top, r.Right, r.Bottom), (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0));
        }

        return 1; // continue
    }
}

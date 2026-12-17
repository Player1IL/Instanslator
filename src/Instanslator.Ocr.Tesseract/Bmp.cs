using System.Buffers.Binary;
using Instanslator.Core.Imaging;

namespace Instanslator.Ocr.Tesseract;

/// <summary>
/// Minimal 8-bit grayscale BMP writer: the simplest format Leptonica (Tesseract's image library)
/// loads from memory, with no image-codec dependency.
/// </summary>
internal static class Bmp
{
    private const int FileHeaderSize = 14;
    private const int InfoHeaderSize = 40;
    private const int PaletteSize = 256 * 4;

    public static byte[] EncodeGray8(GrayImage image, int dpi)
    {
        int rowSize = (image.Width + 3) & ~3; // rows are padded to 4 bytes
        int pixelOffset = FileHeaderSize + InfoHeaderSize + PaletteSize;
        int fileSize = pixelOffset + (rowSize * image.Height);
        int pixelsPerMeter = (int)Math.Round(dpi / 0.0254);

        var bmp = new byte[fileSize];
        var span = bmp.AsSpan();

        // BITMAPFILEHEADER
        span[0] = (byte)'B';
        span[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(span[2..], fileSize);
        BinaryPrimitives.WriteInt32LittleEndian(span[10..], pixelOffset);

        // BITMAPINFOHEADER (positive height: rows stored bottom-up)
        var info = span[FileHeaderSize..];
        BinaryPrimitives.WriteInt32LittleEndian(info, InfoHeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(info[4..], image.Width);
        BinaryPrimitives.WriteInt32LittleEndian(info[8..], image.Height);
        BinaryPrimitives.WriteInt16LittleEndian(info[12..], 1);  // planes
        BinaryPrimitives.WriteInt16LittleEndian(info[14..], 8);  // bits per pixel
        BinaryPrimitives.WriteInt32LittleEndian(info[20..], rowSize * image.Height);
        BinaryPrimitives.WriteInt32LittleEndian(info[24..], pixelsPerMeter);
        BinaryPrimitives.WriteInt32LittleEndian(info[28..], pixelsPerMeter);
        BinaryPrimitives.WriteInt32LittleEndian(info[32..], 256); // palette entries
        BinaryPrimitives.WriteInt32LittleEndian(info[36..], 256);

        // Grayscale palette: entry i = (i, i, i).
        var palette = span[(FileHeaderSize + InfoHeaderSize)..];
        for (int i = 0; i < 256; i++)
        {
            palette[i * 4] = palette[(i * 4) + 1] = palette[(i * 4) + 2] = (byte)i;
        }

        for (int y = 0; y < image.Height; y++)
        {
            int destRow = pixelOffset + ((image.Height - 1 - y) * rowSize);
            Buffer.BlockCopy(image.Pixels, y * image.Width, bmp, destRow, image.Width);
        }

        return bmp;
    }
}

using System.Text;

namespace RuntimeLab.Imaging;

public sealed record RgbaImage(byte[] Pixels, int Width, int Height);

public static class BmpRle
{
    // BI_RLE8/BI_RLE4 per Microsoft GDI Bitmap Compression. No native graphics calls.
    // Other image formats return null with the stream rewound for the regular decoder.
    public static RgbaImage? TryDecode(Stream input)
    {
        if (!input.CanSeek) throw new ArgumentException("A seekable image stream is required.");
        input.Position = 0;
        using var reader = new BinaryReader(input, Encoding.UTF8, leaveOpen: true);
        if (input.Length < 34) return null;
        if (reader.ReadUInt16() != 0x4d42) { input.Position = 0; return null; }
        var fileSize = reader.ReadUInt32();
        input.Position = 10;
        var pixelOffset = reader.ReadUInt32();
        var headerSize = reader.ReadUInt32();
        var width = reader.ReadInt32();
        var height = reader.ReadInt32();
        var planes = reader.ReadUInt16();
        var bits = reader.ReadUInt16();
        var compression = reader.ReadUInt32();
        if (compression is not (1 or 2)) { input.Position = 0; return null; }
        if (input.Length > 128 * 1024 * 1024 || width <= 0 || height <= 0
            || (long)width * height > 16 * 1024 * 1024 || planes != 1
            || (compression == 1 ? bits != 8 : bits != 4)
            || headerSize < 40 || headerSize > 124)
            throw new InvalidDataException("Unsupported or oversized RLE bitmap header.");
        var imageSize = reader.ReadUInt32();
        input.Position = 46;
        var colorsUsed = reader.ReadUInt32();
        var colorCount = colorsUsed == 0 ? 1 << bits : checked((int)colorsUsed);
        var paletteOffset = 14L + headerSize;
        var end = fileSize == 0 ? input.Length : fileSize;
        if (colorCount < 1 || colorCount > (1 << bits) || end > input.Length
            || pixelOffset < paletteOffset + colorCount * 4L || pixelOffset >= end)
            throw new InvalidDataException("Invalid RLE bitmap offsets/palette.");
        if (imageSize != 0)
        {
            // Some legacy writers store the uncompressed size here. The RLE
            // stream must still reach its EOB escape within the available file.
            end = Math.Min(end, pixelOffset + (long)imageSize);
        }
        input.Position = paletteOffset;
        var palette = new byte[colorCount * 4];
        for (var i = 0; i < colorCount; i++)
        {
            var b = reader.ReadByte();
            var g = reader.ReadByte();
            var r = reader.ReadByte();
            reader.ReadByte(); // Reserved palette byte is not alpha.
            palette[i * 4] = r; palette[i * 4 + 1] = g; palette[i * 4 + 2] = b; palette[i * 4 + 3] = 255;
        }
        var pixels = new byte[checked(width * height * 4)];
        for (var i = 0; i < pixels.Length; i += 4) palette.AsSpan(0, 4).CopyTo(pixels.AsSpan(i, 4));
        input.Position = pixelOffset;
        var x = 0;
        var y = 0;
        byte Read()
        {
            if (input.Position >= end) throw new InvalidDataException("RLE payload ended without an end-of-bitmap escape.");
            return reader.ReadByte();
        }
        void Pixel(int index)
        {
            if (index >= colorCount || x < 0 || x >= width || y < 0 || y >= height)
                throw new InvalidDataException("RLE pixel exceeds the palette or image bounds.");
            palette.AsSpan(index * 4, 4).CopyTo(pixels.AsSpan(((height - 1 - y) * width + x) * 4, 4));
            x++;
        }
        while (true)
        {
            var count = Read();
            var value = Read();
            if (count != 0)
            {
                for (var i = 0; i < count; i++) Pixel(bits == 8 ? value : (i % 2 == 0 ? value >> 4 : value & 15));
            }
            else if (value == 0)
            {
                x = 0; y++;
                if (y > height) throw new InvalidDataException("RLE scanline exceeds image height.");
            }
            else if (value == 1) return new RgbaImage(pixels, width, height);
            else if (value == 2)
            {
                x += Read(); y += Read();
                if (x > width || y >= height) throw new InvalidDataException("RLE delta exceeds image bounds.");
            }
            else
            {
                var bytes = bits == 8 ? value : (value + 1) / 2;
                var literal = new byte[bytes];
                for (var i = 0; i < bytes; i++) literal[i] = Read();
                for (var i = 0; i < value; i++) Pixel(bits == 8 ? literal[i] :
                    (i % 2 == 0 ? literal[i / 2] >> 4 : literal[i / 2] & 15));
                if ((bytes & 1) != 0) Read();
            }
        }
    }
}

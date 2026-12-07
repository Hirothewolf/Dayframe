using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace RuntimeLab.UI;

/// <summary>
/// Programmatic vector/bitmap drawing primitives for the Dayframe Mobile theme.
/// Generates the square 4-pane window + sun mark, geometric icons, and bitmap text without
/// requiring any proprietary EA/Maxis or upstream Simitone UI PNG files.
/// </summary>
public static class DayframeDrawing
{
    private static readonly Dictionary<char, byte[]> Glyphs = new Dictionary<char, string>
    {
        ['A']="0E11111F111111", ['B']="1E11111E11111E", ['C']="0F10101010100F",
        ['D']="1E11111111111E", ['E']="1F10101E10101F", ['F']="1F10101E101010",
        ['G']="0F10101711110F", ['H']="1111111F111111", ['I']="0E04040404040E",
        ['J']="0702020212120C", ['K']="11121418141211", ['L']="1010101010101F",
        ['M']="111B1515111111", ['N']="11191513111111", ['O']="0E11111111110E",
        ['P']="1E11111E101010", ['Q']="0E11111115120D", ['R']="1E11111E141211",
        ['S']="0F10100E01011E", ['T']="1F040404040404", ['U']="1111111111110E",
        ['V']="11111111110A04", ['W']="11111115151B11", ['X']="11110A040A1111",
        ['Y']="11110A04040404", ['Z']="1F01020408101F",
        ['0']="0E11131519110E", ['1']="040C040404040E", ['2']="0E11010204081F",
        ['3']="1E01010E01011E", ['4']="02060A121F0202", ['5']="1F10101E01011E",
        ['6']="0E10101E11110E", ['7']="1F010204080808", ['8']="0E11110E11110E",
        ['9']="0E11110F01010E", ['-']="0000001F000000", ['/']="01010204081010",
        ['.']="00000000000C0C", [':']="000C0C000C0C00", ['+']="0004041F040400",
        ['#']="0A1F0A0A1F0A00", ['$']="040F140E051E04", ['(']="02040808080402",
        [')']="08040202020408", ['<']="02040810080402", ['>']="08040201020408",
        [' ']="00000000000000"
    }.ToDictionary(x => x.Key, x => Convert.FromHexString(x.Value));

    public static void DrawText(SpriteBatch batch, Texture2D pixel, string text, int x, int y, int scale, Color color)
    {
        scale = Math.Max(1, scale);
        var shadowOffset = Math.Max(1, scale / 2);
        var shadowColor = new Color(8, 14, 20, 210);
        var startX = x;

        // Pass 1: subtle dark contrast shadow for legibility at compact scales
        foreach (var character in text)
        {
            if (Glyphs.TryGetValue(char.ToUpperInvariant(character), out var rows))
            {
                for (var row = 0; row < 7; row++)
                {
                    for (var col = 0; col < 5; col++)
                    {
                        if ((rows[row] & (1 << (4 - col))) != 0)
                            batch.Draw(pixel, new Rectangle(x + col * scale + shadowOffset, y + row * scale + shadowOffset, scale, scale), shadowColor);
                    }
                }
            }
            x += 6 * scale;
        }

        // Pass 2: crisp foreground glyph pixels
        x = startX;
        foreach (var character in text)
        {
            if (Glyphs.TryGetValue(char.ToUpperInvariant(character), out var rows))
            {
                for (var row = 0; row < 7; row++)
                {
                    for (var col = 0; col < 5; col++)
                    {
                        if ((rows[row] & (1 << (4 - col))) != 0)
                            batch.Draw(pixel, new Rectangle(x + col * scale, y + row * scale, scale, scale), color);
                    }
                }
            }
            x += 6 * scale;
        }
    }

    public static int MeasureTextWidth(string text, int scale) =>
        string.IsNullOrEmpty(text) ? 0 : (text.Length * 6 - 1) * Math.Max(1, scale);

    public static void DrawPanel(SpriteBatch batch, Texture2D pixel, Rectangle bounds, Color fill, Color border, int borderThickness = 2)
    {
        batch.Draw(pixel, bounds, fill);
        var t = Math.Max(1, borderThickness);
        batch.Draw(pixel, new Rectangle(bounds.X, bounds.Y, bounds.Width, t), border);
        batch.Draw(pixel, new Rectangle(bounds.X, bounds.Bottom - t, bounds.Width, t), border);
        batch.Draw(pixel, new Rectangle(bounds.X, bounds.Y, t, bounds.Height), border);
        batch.Draw(pixel, new Rectangle(bounds.Right - t, bounds.Y, t, bounds.Height), border);
    }

    /// <summary>
    /// Draws the original Dayframe 4-pane square window with upper-right sun circle.
    /// Never rotated into a diamond/plumbob.
    /// </summary>
    public static void DrawDayframeMark(SpriteBatch batch, Texture2D pixel, Rectangle bounds, UiThemeTokens theme)
    {
        var frameSize = Math.Min(bounds.Width, bounds.Height);
        var frameX = bounds.X;
        var frameY = bounds.Y;
        var frameRect = new Rectangle(frameX, frameY, frameSize, frameSize);
        DrawPanel(batch, pixel, frameRect, theme.DeepSlate, theme.WarmPaper, Math.Max(2, frameSize / 14));

        var pad = Math.Max(3, frameSize / 6);
        var gap = Math.Max(2, frameSize / 12);
        var paneSize = Math.Max(2, (frameSize - pad * 2 - gap) / 2);

        var p00 = new Rectangle(frameX + pad, frameY + pad, paneSize, paneSize);
        var p10 = new Rectangle(frameX + pad + paneSize + gap, frameY + pad, paneSize, paneSize);
        var p01 = new Rectangle(frameX + pad, frameY + pad + paneSize + gap, paneSize, paneSize);
        var p11 = new Rectangle(frameX + pad + paneSize + gap, frameY + pad + paneSize + gap, paneSize, paneSize);

        batch.Draw(pixel, p00, theme.QuietTeal);
        batch.Draw(pixel, p10, theme.Mist);
        batch.Draw(pixel, p01, theme.Mist);
        batch.Draw(pixel, p11, theme.QuietTeal);

        // Small sun disc crossing the upper-right corner
        var sunSize = Math.Max(4, frameSize / 4);
        var sunRect = new Rectangle(frameRect.Right - sunSize / 2 - 2, frameRect.Top - sunSize / 4 + 1, sunSize, sunSize);
        batch.Draw(pixel, sunRect, theme.SunAmber);
    }

    /// <summary>
    /// Generates RGBA pixel data for the Dayframe square 4-pane window + sun icon at any size (e.g. Android launcher icon).
    /// </summary>
    public static byte[] RenderIconRgba(int size, UiThemeTokens? tokens = null)
    {
        var t = tokens ?? UiThemeRegistry.Mobile;
        var pixels = new byte[size * size * 4];
        void SetPixel(int x, int y, Color c)
        {
            if ((uint)x >= (uint)size || (uint)y >= (uint)size) return;
            var idx = (y * size + x) * 4;
            pixels[idx] = c.R;
            pixels[idx + 1] = c.G;
            pixels[idx + 2] = c.B;
            pixels[idx + 3] = c.A;
        }
        void FillRect(int x0, int y0, int w, int h, Color c)
        {
            for (var y = y0; y < y0 + h; y++)
                for (var x = x0; x < x0 + w; x++)
                    SetPixel(x, y, c);
        }
        void FillCircle(int cx, int cy, int r, Color c)
        {
            var r2 = r * r;
            for (var dy = -r; dy <= r; dy++)
                for (var dx = -r; dx <= r; dx++)
                    if (dx * dx + dy * dy <= r2)
                        SetPixel(cx + dx, cy + dy, c);
        }

        FillRect(0, 0, size, size, t.SlateSurface);
        var margin = size / 7;
        var box = size - margin * 2;
        var border = Math.Max(2, size / 24);
        FillRect(margin, margin, box, box, t.WarmPaper);
        FillRect(margin + border, margin + border, box - border * 2, box - border * 2, t.DeepSlate);

        var innerPad = margin + border * 2 + Math.Max(2, size / 24);
        var gap = Math.Max(2, size / 20);
        var pane = (size - innerPad * 2 - gap) / 2;
        FillRect(innerPad, innerPad, pane, pane, t.QuietTeal);
        FillRect(innerPad + pane + gap, innerPad, pane, pane, t.Mist);
        FillRect(innerPad, innerPad + pane + gap, pane, pane, t.Mist);
        FillRect(innerPad + pane + gap, innerPad + pane + gap, pane, pane, t.QuietTeal);

        var sunX = size - margin - border;
        var sunY = margin + border;
        var sunRadius = Math.Max(3, size / 8);
        FillCircle(sunX, sunY, sunRadius + Math.Max(1, border / 2), t.SlateSurface);
        FillCircle(sunX, sunY, sunRadius, t.SunAmber);
        return pixels;
    }

    public static void WriteIconPng(Stream output, int size = 192, UiThemeTokens? tokens = null)
    {
        var rgba = RenderIconRgba(size, tokens);
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]); // PNG signature

        var ihdr = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), size);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), size);
        ihdr[8] = 8; // 8-bit depth
        ihdr[9] = 6; // RGBA color type
        WritePngChunk(output, "IHDR"u8, ihdr);

        using var idatRaw = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(idatRaw, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            var stride = size * 4;
            for (var y = 0; y < size; y++)
            {
                zlib.WriteByte(0); // Filter type 0 (None)
                zlib.Write(rgba, y * stride, stride);
            }
        }
        WritePngChunk(output, "IDAT"u8, idatRaw.ToArray());
        WritePngChunk(output, "IEND"u8, []);
    }

    private static void WritePngChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        output.Write(lenBytes);
        output.Write(type);
        output.Write(data);

        uint crc = 0xFFFFFFFFu;
        foreach (var b in type) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (var i = 0; i < 8; i++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        return crc;
    }
}

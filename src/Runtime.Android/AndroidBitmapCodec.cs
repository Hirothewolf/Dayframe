using Android.Graphics;
using RuntimeLab.Imaging;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// Bitmap RLE + Android BitmapFactory image codec callbacks wired into FreeSO's ImageLoaderHelpers.
/// </summary>
internal static class AndroidBitmapCodec
{
    private static int rleImagesDecoded;

    public static int RleImagesDecoded => Volatile.Read(ref rleImagesDecoded);

    public static Tuple<byte[], int, int> DecodeBitmap(Stream stream)
    {
        var rle = BmpRle.TryDecode(stream);
        if (rle != null)
        {
            Interlocked.Increment(ref rleImagesDecoded);
            return Tuple.Create(rle.Pixels, rle.Width, rle.Height);
        }

        if (stream.CanSeek)
            stream.Position = 0;

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var encodedBytes = ms.ToArray();

        using var bmp = BitmapFactory.DecodeByteArray(encodedBytes, 0, encodedBytes.Length);
        if (bmp == null)
            throw new InvalidDataException("Android BitmapFactory failed to decode stream.");

        var width = bmp.Width;
        var height = bmp.Height;
        var argb = new int[width * height];
        bmp.GetPixels(argb, 0, width, 0, 0, width, height);

        var rgba = new byte[width * height * 4];
        for (int i = 0; i < argb.Length; i++)
        {
            var c = (uint)argb[i];
            var o = i * 4;
            rgba[o + 0] = (byte)((c >> 16) & 0xFF); // R
            rgba[o + 1] = (byte)((c >> 8) & 0xFF);  // G
            rgba[o + 2] = (byte)(c & 0xFF);         // B
            rgba[o + 3] = (byte)((c >> 24) & 0xFF); // A
        }
        return Tuple.Create(rgba, width, height);
    }

    public static void EncodePng(byte[] data, int width, int height, Stream outputStream)
    {
        var colors = new int[width * height];
        for (int i = 0; i < colors.Length; i++)
        {
            var o = i * 4;
            byte r = data[o + 0];
            byte g = data[o + 1];
            byte b = data[o + 2];
            byte a = data[o + 3];
            colors[i] = (a << 24) | (r << 16) | (g << 8) | b;
        }
        using var bmp = Bitmap.CreateBitmap(colors, width, height, Bitmap.Config.Argb8888!);
        bmp.Compress(Bitmap.CompressFormat.Png!, 100, outputStream);
    }

#if DEBUG
    public static byte[] EncodeScaledJpeg(byte[] rgba, int srcW, int srcH, int maxWidth, int quality)
    {
        var colors = new int[srcW * srcH];
        for (int i = 0; i < colors.Length; i++)
        {
            int o = i * 4;
            byte r = rgba[o + 0];
            byte g = rgba[o + 1];
            byte b = rgba[o + 2];
            colors[i] = unchecked((int)(0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | b));
        }

        using var srcBmp = Bitmap.CreateBitmap(colors, srcW, srcH, Bitmap.Config.Argb8888!);
        Bitmap targetBmp = srcBmp;
        Bitmap? scaledBmp = null;
        try
        {
            if (srcW > maxWidth)
            {
                int dstW = maxWidth;
                int dstH = Math.Max(1, (int)Math.Round(srcH * (double)dstW / srcW));
                scaledBmp = Bitmap.CreateScaledBitmap(srcBmp, dstW, dstH, filter: true);
                targetBmp = scaledBmp;
            }
            using var ms = new MemoryStream();
            targetBmp.Compress(Bitmap.CompressFormat.Jpeg!, Math.Clamp(quality, 30, 95), ms);
            return ms.ToArray();
        }
        finally
        {
            scaledBmp?.Dispose();
        }
    }
#endif

    internal static bool VerifySyntheticBmpRle()
    {
        var bmp = new byte[54 + 8 + 6];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
        BitConverter.TryWriteBytes(bmp.AsSpan(10), 54 + 8);
        BitConverter.TryWriteBytes(bmp.AsSpan(14), 40);
        BitConverter.TryWriteBytes(bmp.AsSpan(18), 2);
        BitConverter.TryWriteBytes(bmp.AsSpan(22), 1);
        BitConverter.TryWriteBytes(bmp.AsSpan(26), (ushort)1);
        BitConverter.TryWriteBytes(bmp.AsSpan(28), (ushort)8);
        BitConverter.TryWriteBytes(bmp.AsSpan(30), 1); // BI_RLE8
        BitConverter.TryWriteBytes(bmp.AsSpan(34), 6);
        BitConverter.TryWriteBytes(bmp.AsSpan(46), 2);
        bmp[54] = 200; bmp[55] = 100; bmp[56] = 50; bmp[57] = 255;
        bmp[58] = 40; bmp[59] = 180; bmp[60] = 90; bmp[61] = 255;
        bmp[62] = 2; bmp[63] = 1;
        bmp[64] = 0; bmp[65] = 0;
        bmp[66] = 0; bmp[67] = 1;

        using var ms = new MemoryStream(bmp, writable: false);
        var decoded = BmpRle.TryDecode(ms);
        return decoded is { Width: 2, Height: 1 } && decoded.Pixels.Length == 8;
    }
}

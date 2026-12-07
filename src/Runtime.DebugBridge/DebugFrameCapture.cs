#if DEBUG
using System.Globalization;
using Microsoft.Xna.Framework.Graphics;

namespace RuntimeLab.DebugBridge;

internal sealed class DebugFrameCapture(Func<byte[], int, int, int, int, byte[]> encodeScaledJpeg)
{
    private const int DefaultMaxWidth = 720;
    private const int DefaultQuality = 75;
    private byte[]? rgbaScratch;

    public BridgeHttpResponse Capture(GraphicsDevice gd, IReadOnlyDictionary<string, string> query)
    {
        if (gd.GetRenderTargets().Length > 0)
            gd.SetRenderTarget(null);

        var pp = gd.PresentationParameters;
        int srcW = pp.BackBufferWidth;
        int srcH = pp.BackBufferHeight;
        if (srcW <= 0 || srcH <= 0)
            return BridgeHttpResponse.Error(503, "Backbuffer size is zero.");

        int maxWidth = ParseIntQuery(query, "maxWidth", DefaultMaxWidth, 160, 1920);
        int quality = ParseIntQuery(query, "quality", DefaultQuality, 30, 95);

        int required = srcW * srcH * 4;
        if (rgbaScratch == null || rgbaScratch.Length != required)
            rgbaScratch = new byte[required];

        gd.GetBackBufferData(rgbaScratch);
        byte[] jpeg = encodeScaledJpeg(rgbaScratch, srcW, srcH, maxWidth, quality);

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["X-Source-Width"] = srcW.ToString(CultureInfo.InvariantCulture),
            ["X-Source-Height"] = srcH.ToString(CultureInfo.InvariantCulture),
            ["X-Frame-MaxWidth"] = maxWidth.ToString(CultureInfo.InvariantCulture)
        };

        return new BridgeHttpResponse(200, "image/jpeg", jpeg, headers);
    }

    private static int ParseIntQuery(IReadOnlyDictionary<string, string> query, string key, int fallback, int min, int max)
    {
        if (query.TryGetValue(key, out var raw)
            && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            return Math.Clamp(parsed, min, max);
        }
        return fallback;
    }
}
#endif

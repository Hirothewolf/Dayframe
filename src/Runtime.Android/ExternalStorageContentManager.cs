using System.Collections;
using System.Reflection;
using FSO.Common.Utils;
using FSO.LotView;
using FSO.LotView.Utils;
using Microsoft.Xna.Framework.Content;
using Microsoft.Xna.Framework.Graphics;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// Loads compiled MonoGame .xnb effects and MSDF fonts directly from the external
/// workspace directory on Android storage (without bundling upstream assets into the APK)
/// and normalizes DesktopGL/iOS XNB platform headers ('d'/'i' -> 'a') in memory.
/// </summary>
internal sealed class ExternalStorageContentManager : ContentManager
{
    private readonly string primaryRootDir;
    private readonly string fallbackRootDir;
    public Action<string, Exception>? OnLoadError;

    public ExternalStorageContentManager(IServiceProvider serviceProvider, string primaryRootDir, string fallbackRootDir)
        : base(serviceProvider, primaryRootDir)
    {
        this.primaryRootDir = primaryRootDir;
        this.fallbackRootDir = fallbackRootDir;
    }

    public override T Load<T>(string assetName)
    {
        try
        {
            return base.Load<T>(assetName);
        }
        catch (Exception ex)
        {
            OnLoadError?.Invoke(assetName, ex);
            throw;
        }
    }

    protected override Stream OpenStream(string assetName)
    {
        var rel = assetName.Replace('\\', '/');
        if (!rel.EndsWith(".xnb", StringComparison.OrdinalIgnoreCase))
        {
            rel += ".xnb";
        }

        var candidate = Path.GetFullPath(Path.Combine(primaryRootDir, rel));
        if (!File.Exists(candidate) && !string.IsNullOrWhiteSpace(fallbackRootDir))
        {
            var fallback = Path.GetFullPath(Path.Combine(fallbackRootDir, rel));
            if (File.Exists(fallback))
            {
                candidate = fallback;
            }
        }

        if (!File.Exists(candidate))
        {
            throw new ContentLoadException($"External XNB asset not found: '{assetName}' (searched '{candidate}')");
        }

        var bytes = File.ReadAllBytes(candidate);
        if (bytes.Length >= 4 &&
            bytes[0] == (byte)'X' &&
            bytes[1] == (byte)'N' &&
            bytes[2] == (byte)'B' &&
            bytes[3] != (byte)'a')
        {
            bytes[3] = (byte)'a';
        }

        return new MemoryStream(bytes, writable: false);
    }

    private static readonly FieldInfo? PpxBackbufferField =
        typeof(PPXDepthEngine).GetField("Backbuffer", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? PpxBackbufferDepthField =
        typeof(PPXDepthEngine).GetField("BackbufferDepth", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? BatchBuffersField =
        typeof(_2DWorldBatch).GetField("Buffers", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? RtDepthBufferField =
        typeof(RenderTarget2D).GetField("<Microsoft.Xna.Framework.Graphics.IRenderTarget.GLDepthBuffer>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? RtStencilBufferField =
        typeof(RenderTarget2D).GetField("<Microsoft.Xna.Framework.Graphics.IRenderTarget.GLStencilBuffer>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? GdFramebuffersField =
        typeof(GraphicsDevice).GetField("glFramebuffers", BindingFlags.Instance | BindingFlags.NonPublic);

    private static World? cachedWorld;
    private static RenderTarget2D? cachedPpxColor;
    private static RenderTarget2D? cachedPpxDepth;
    private static RenderTarget2D? cachedStaticColor;
    private static RenderTarget2D? cachedStaticDepth;
    private static RenderTarget2D? cachedThumbColor;
    private static RenderTarget2D? cachedThumbDepth;

    /// <summary>
    /// Reference-cached wrapper around EnsureSharedDepthStencilBuffers so steady-state frames pay zero reflection/LINQ cost
    /// unless PPXDepthEngine or World._2D recreates a RenderTarget2D.
    /// </summary>
    public static void EnsureSharedDepthStencilBuffersIfChanged(World? world, GraphicsDevice gd)
    {
        if (RtDepthBufferField == null || RtStencilBufferField == null) return;

        var ppxColor = PpxBackbufferField?.GetValue(null) as RenderTarget2D;
        var ppxDepth = PpxBackbufferDepthField?.GetValue(null) as RenderTarget2D;
        var buffers = world?.State?._2D != null ? BatchBuffersField?.GetValue(world.State._2D) as List<RenderTarget2D> : null;
        var staticColor = buffers is { Count: > 1 } ? buffers[0] : null;
        var staticDepth = buffers is { Count: > 1 } ? buffers[1] : null;
        var thumbColor = buffers is { Count: > 4 } ? buffers[3] : null;
        var thumbDepth = buffers is { Count: > 4 } ? buffers[4] : null;

        bool ppxValid = ppxColor != null && !ppxColor.IsDisposed && ppxDepth != null && !ppxDepth.IsDisposed;
        bool staticValid = staticColor == null || (!staticColor.IsDisposed && staticDepth != null && !staticDepth.IsDisposed);
        if (ppxValid && staticValid
            && ReferenceEquals(world, cachedWorld)
            && ReferenceEquals(ppxColor, cachedPpxColor)
            && ReferenceEquals(ppxDepth, cachedPpxDepth)
            && ReferenceEquals(staticColor, cachedStaticColor)
            && ReferenceEquals(staticDepth, cachedStaticDepth)
            && ReferenceEquals(thumbColor, cachedThumbColor)
            && ReferenceEquals(thumbDepth, cachedThumbDepth))
        {
            return;
        }

        EnsureSharedDepthStencilBuffers(world, gd);

        // Cache only once active pairs have real GL stencil renderbuffers assigned.
        bool ppxShared = !ppxValid || PairsSynced(ppxColor, ppxDepth);
        bool staticShared = staticColor == null || PairsSynced(staticColor, staticDepth);
        bool thumbShared = thumbColor == null || PairsSynced(thumbColor, thumbDepth);
        if (ppxValid && ppxShared && staticShared && thumbShared)
        {
            cachedWorld = world;
            cachedPpxColor = ppxColor;
            cachedPpxDepth = ppxDepth;
            cachedStaticColor = staticColor;
            cachedStaticDepth = staticDepth;
            cachedThumbColor = thumbColor;
            cachedThumbDepth = thumbDepth;
        }
    }

    private static bool PairsSynced(RenderTarget2D? color, RenderTarget2D? depth)
    {
        if (color == null || depth == null || RtStencilBufferField == null) return false;
        int colorStencil = (int)(RtStencilBufferField.GetValue(color) ?? 0);
        int depthStencil = (int)(RtStencilBufferField.GetValue(depth) ?? 0);
        return colorStencil != 0 && colorStencil == depthStencil;
    }

    /// <summary>
    /// Implements FreeSO's InheritDepthStencil semantics on stock MonoGame.Framework.Android
    /// so SoftwareDepth stencil passes share the stencil renderbuffer between color and depth targets.
    /// </summary>
    public static void EnsureSharedDepthStencilBuffers(World? world, GraphicsDevice gd)
    {
        if (RtDepthBufferField == null || RtStencilBufferField == null) return;

        var changed = false;
        var ppxColor = PpxBackbufferField?.GetValue(null) as RenderTarget2D;
        var ppxDepth = PpxBackbufferDepthField?.GetValue(null) as RenderTarget2D;
        changed |= SharePair(ppxColor, ppxDepth);

        if (world?.State?._2D != null && BatchBuffersField?.GetValue(world.State._2D) is List<RenderTarget2D> buffers)
        {
            if (buffers.Count > 1)
                changed |= SharePair(buffers[0], buffers[1]);
            if (buffers.Count > 4)
                changed |= SharePair(buffers[3], buffers[4]);
        }

        if (changed && GdFramebuffersField?.GetValue(gd) is IDictionary fbos)
        {
            fbos.Clear();
        }
    }

    private static bool SharePair(RenderTarget2D? color, RenderTarget2D? depth)
    {
        if (color == null || depth == null || color.IsDisposed || depth.IsDisposed) return false;
        if (RtDepthBufferField == null || RtStencilBufferField == null) return false;

        var colorDepthId = (int)(RtDepthBufferField.GetValue(color) ?? 0);
        var colorStencilId = (int)(RtStencilBufferField.GetValue(color) ?? 0);
        var depthStencilId = (int)(RtStencilBufferField.GetValue(depth) ?? 0);

        if (colorStencilId == 0 || colorStencilId == depthStencilId) return false;

        RtDepthBufferField.SetValue(depth, colorDepthId);
        RtStencilBufferField.SetValue(depth, colorStencilId);
        return true;
    }
}

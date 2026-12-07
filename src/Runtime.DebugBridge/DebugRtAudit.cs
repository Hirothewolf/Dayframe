#if DEBUG
using System.Reflection;
using System.Text.Json;
using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Emoji;
using FSO.Common.Rendering.Framework;
using FSO.Common.Utils;
using FSO.LotView;
using FSO.LotView.LMap;
using FSO.LotView.Utils;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.DebugBridge;

internal static class DebugRtAudit
{
    private static readonly FieldInfo? PpxBackbufferField =
        typeof(PPXDepthEngine).GetField("Backbuffer", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? PpxBackbufferDepthField =
        typeof(PPXDepthEngine).GetField("BackbufferDepth", BindingFlags.Static | BindingFlags.NonPublic);
    private static readonly FieldInfo? BatchBuffersField =
        typeof(_2DWorldBatch).GetField("Buffers", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? CachedTargetField =
        typeof(UICachedContainer).GetField("Target", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? ListBoxTargetField =
        typeof(UIListBox).GetField("Target", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Type? SimitoneHeadlineType =
        typeof(TS1GameScreen).Assembly.GetType("Simitone.Client.UI.Panels.WorldUI.UIHeadlineRenderer");
    private static readonly FieldInfo? SimitoneHeadlineTexField =
        SimitoneHeadlineType?.GetField("Texture", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly Type? SimitoneMoneyHeadlineType =
        typeof(TS1GameScreen).Assembly.GetType("Simitone.Client.UI.Panels.WorldUI.UIMoneyHeadline");
    private static readonly FieldInfo? SimitoneMoneyTexField =
        SimitoneMoneyHeadlineType?.GetField("MoneyTarget", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? DebugOverlayCacheTargetField =
        typeof(Simitone.Client.UI.Panels.UIDebugOverlay).GetField("CacheTarget", BindingFlags.Instance | BindingFlags.NonPublic);
    private static readonly FieldInfo? SpriteBatchEmojiField =
        typeof(UISpriteBatch).GetField("Emojis", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? typeof(UISpriteBatch).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(f => f.FieldType == typeof(EmojiProvider) || f.FieldType == typeof(EmojiCache));

    private static readonly string[] BatchBufferNames =
    [
        "BUFFER_STATIC",
        "BUFFER_STATIC_DEPTH",
        "BUFFER_OBJID",
        "BUFFER_THUMB",
        "BUFFER_THUMB_DEPTH",
        "BUFFER_LOTTHUMB"
    ];

    private sealed record RtRecord(
        string Owner,
        string Name,
        int Width,
        int Height,
        string SurfaceFormat,
        string DepthFormat,
        int MultiSampleCount,
        bool MipMap,
        string Usage,
        double EstimatedMb);

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };

    public static string BuildAuditJson()
    {
        var seen = new HashSet<RenderTarget2D>();
        var list = new List<RtRecord>();

        void Add(string owner, string name, RenderTarget2D? rt)
        {
            if (rt == null || rt.IsDisposed || !seen.Add(rt))
                return;
            list.Add(new RtRecord(
                owner,
                name,
                rt.Width,
                rt.Height,
                rt.Format.ToString(),
                rt.DepthStencilFormat.ToString(),
                rt.MultiSampleCount,
                rt.LevelCount > 1,
                rt.RenderTargetUsage.ToString(),
                Math.Round(EstimateMb(rt), 3)));
        }

        // 1. PPXDepthEngine
        Add("PPXDepthEngine", "Backbuffer", PpxBackbufferField?.GetValue(null) as RenderTarget2D);
        Add("PPXDepthEngine", "BackbufferDepth", PpxBackbufferDepthField?.GetValue(null) as RenderTarget2D);

        // 2. Active World (_2DWorldBatch + LMapBatch)
        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        var world = ts1?.LotControl?.World
            ?? ts1?.vm?.Context?.World
            ?? GameFacade.Scenes?.Scenes.OfType<World>().FirstOrDefault();

        if (world != null)
        {
            if (world.State?._2D != null && BatchBuffersField?.GetValue(world.State._2D) is List<RenderTarget2D> buffers)
            {
                for (int i = 0; i < buffers.Count; i++)
                {
                    string name = i < BatchBufferNames.Length ? BatchBufferNames[i] : $"Buffer[{i}]";
                    Add("_2DWorldBatch", name, buffers[i]);
                }
            }

            if (world.State?.Light is LMapBatch lmap)
            {
                Add("LMapBatch", nameof(LMapBatch.ShadowTarg), lmap.ShadowTarg);
                Add("LMapBatch", nameof(LMapBatch.ObjShadowTarg), lmap.ObjShadowTarg);
                Add("LMapBatch", nameof(LMapBatch.LightMap), lmap.LightMap);
                Add("LMapBatch", nameof(LMapBatch.LightMapDirection), lmap.LightMapDirection);
                Add("LMapBatch", nameof(LMapBatch.OutsideShadowTarg), lmap.OutsideShadowTarg);
                Add("LMapBatch", nameof(LMapBatch.OutsideShadowTargPost), lmap.OutsideShadowTargPost);
            }
        }

        // 3. _3DScene / _3DTargetScene
        if (GameFacade.Scenes?.Scenes != null)
        {
            int idx = 0;
            foreach (var scene in GameFacade.Scenes.Scenes)
            {
                if (scene is _3DTargetScene targetScene)
                {
                    Add("_3DTargetScene", $"Scene[{idx}]", targetScene.Target);
                }
                idx++;
            }
        }

        // 4. UI Tree (UICachedContainer, UIListBox, UIHeadlineRenderer, UIMoneyHeadline, _3DTargetScene fields)
        if (GameFacade.Screens?.Root != null)
        {
            var uiVisited = new HashSet<UIElement>();
            WalkUiTargets(GameFacade.Screens.Root, uiVisited, Add, depth: 0);
        }

        // 5. EmojiCache on UILayer.SpriteBatch
        if (GameFacade.Screens?.SpriteBatch != null && SpriteBatchEmojiField != null)
        {
            var val = SpriteBatchEmojiField.GetValue(GameFacade.Screens.SpriteBatch);
            if (val is EmojiProvider prov && prov.Cache != null)
                Add("EmojiCache", nameof(EmojiCache.EmojiTex), prov.Cache.EmojiTex);
            else if (val is EmojiCache cache)
                Add("EmojiCache", nameof(EmojiCache.EmojiTex), cache.EmojiTex);
        }

        int preserveCount = list.Count(r => r.Usage == nameof(RenderTargetUsage.PreserveContents));
        double totalMb = Math.Round(list.Sum(r => r.EstimatedMb), 3);

        var payload = new
        {
            ok = true,
            renderScale = Math.Round(PPXDepthEngine.RenderScale, 3),
            totalCount = list.Count,
            preserveContentsCount = preserveCount,
            totalEstimatedMb = totalMb,
            targets = list.Select(r => new
            {
                owner = r.Owner,
                name = r.Name,
                width = r.Width,
                height = r.Height,
                surfaceFormat = r.SurfaceFormat,
                depthFormat = r.DepthFormat,
                multiSampleCount = r.MultiSampleCount,
                mipMap = r.MipMap,
                usage = r.Usage,
                estimatedMb = r.EstimatedMb
            })
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static void WalkUiTargets(
        UIElement el,
        HashSet<UIElement> visited,
        Action<string, string, RenderTarget2D?> add,
        int depth)
    {
        if (depth > 32 || !visited.Add(el)) return;

        string ownerType = el.GetType().Name;
        if (el is UICachedContainer && CachedTargetField?.GetValue(el) is RenderTarget2D cachedRt)
            add("UI", $"{ownerType}.Target", cachedRt);
        if (el is UIListBox && ListBoxTargetField?.GetValue(el) is RenderTarget2D lbRt)
            add("UI", $"{ownerType}.Target", lbRt);
        if (SimitoneHeadlineType != null && SimitoneHeadlineType.IsInstanceOfType(el) && SimitoneHeadlineTexField?.GetValue(el) is RenderTarget2D hlRt)
            add("UI", $"{ownerType}.Texture", hlRt);
        if (SimitoneMoneyHeadlineType != null && SimitoneMoneyHeadlineType.IsInstanceOfType(el) && SimitoneMoneyTexField?.GetValue(el) is RenderTarget2D mhRt)
            add("UI", $"{ownerType}.MoneyTarget", mhRt);
        if (el is Simitone.Client.UI.Panels.UIDebugOverlay && DebugOverlayCacheTargetField?.GetValue(el) is RenderTarget2D dbgRt)
            add("UI", $"{ownerType}.CacheTarget", dbgRt);

        if (el is UIContainer container)
        {
            var children = container.GetChildren();
            for (int i = 0; i < children.Count; i++)
            {
                if (children[i] != null)
                    WalkUiTargets(children[i], visited, add, depth + 1);
            }
        }
    }

    private static double EstimateMb(RenderTarget2D rt)
    {
        int colorBpp = rt.Format switch
        {
            SurfaceFormat.Color or SurfaceFormat.Bgra32 or SurfaceFormat.Rgba1010102 or SurfaceFormat.Single or SurfaceFormat.HalfVector2 => 4,
            SurfaceFormat.HalfVector4 or SurfaceFormat.Vector2 => 8,
            SurfaceFormat.Vector4 => 16,
            SurfaceFormat.Bgr565 or SurfaceFormat.Bgra5551 or SurfaceFormat.Bgra4444 or SurfaceFormat.HalfSingle or SurfaceFormat.NormalizedByte2 => 2,
            SurfaceFormat.Alpha8 => 1,
            _ => 4
        };
        int depthBpp = rt.DepthStencilFormat switch
        {
            DepthFormat.Depth16 => 2,
            DepthFormat.Depth24 or DepthFormat.Depth24Stencil8 => 4,
            _ => 0
        };
        double pixels = (double)rt.Width * rt.Height;
        double mipFactor = rt.LevelCount > 1 ? 4.0 / 3.0 : 1.0;
        double msaa = Math.Max(1, rt.MultiSampleCount);
        double bytes = pixels * ((colorBpp * mipFactor) + depthBpp) * msaa;
        return bytes / (1024.0 * 1024.0);
    }
}
#endif

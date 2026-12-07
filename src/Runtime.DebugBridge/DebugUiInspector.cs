#if DEBUG
using System.Reflection;
using System.Text.Json;
using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Panels;

namespace RuntimeLab.DebugBridge;

internal readonly record struct BridgeRect(int X, int Y, int W, int H);

internal sealed class UiElementEntry
{
    public required UIElement Element { get; init; }
    public required string Path { get; init; }
    public required string Id { get; init; }
    public required string Type { get; init; }
    public required string Text { get; init; }
    public required string Tooltip { get; init; }
    public required bool Visible { get; init; }
    public required bool EffectiveVisible { get; init; }
    public required bool Interactive { get; init; }
    public required float Opacity { get; init; }
    public required BridgeRect LogicalRect { get; init; }
    public required BridgeRect PhysicalRect { get; init; }
}

internal sealed class DebugUiInspector
{
    private const int MaxDepth = 32;
    private static readonly FieldInfo? PieMenuCurrentItemField = typeof(UIPieMenu).GetField("m_CurrentItem", BindingFlags.Instance | BindingFlags.Public);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    public List<UiElementEntry> CollectElements()
    {
        var results = new List<UiElementEntry>();
        var root = GameFacade.Screens?.Root;
        if (root == null) return results;

        var visited = new HashSet<UIElement>();
        float dpi = Math.Max(0.01f, FSOEnvironment.DPIScaleFactor);
        Walk(root, "Root", parentVisible: true, depth: 0, dpi, visited, results);
        return results;
    }

    public string BuildUiJson(IReadOnlyDictionary<string, string> query)
    {
        bool visibleOnly = ParseBoolQuery(query, "visibleOnly");
        bool interactiveOnly = ParseBoolQuery(query, "interactiveOnly");
        query.TryGetValue("q", out var q);

        var all = CollectElements();
        var filtered = all.Where(e =>
        {
            if (visibleOnly && !e.EffectiveVisible) return false;
            if (interactiveOnly && !e.Interactive) return false;
            if (!string.IsNullOrWhiteSpace(q))
            {
                if (!ContainsIgnoreCase(e.Id, q)
                    && !ContainsIgnoreCase(e.Path, q)
                    && !ContainsIgnoreCase(e.Type, q)
                    && !ContainsIgnoreCase(e.Text, q)
                    && !ContainsIgnoreCase(e.Tooltip, q))
                {
                    return false;
                }
            }
            return true;
        }).ToList();

        var gd = GameFacade.GraphicsDevice;
        var pp = gd?.PresentationParameters;
        var payload = new
        {
            ok = true,
            screenType = GameFacade.Screens?.CurrentUIScreen?.GetType().Name ?? "none",
            dpiScale = Math.Round(FSOEnvironment.DPIScaleFactor, 3),
            backbuffer = new { w = pp?.BackBufferWidth ?? 0, h = pp?.BackBufferHeight ?? 0 },
            totalWalked = all.Count,
            count = filtered.Count,
            elements = filtered.Select(e => new
            {
                id = e.Id,
                path = e.Path,
                type = e.Type,
                text = e.Text,
                tooltip = e.Tooltip,
                visible = e.Visible,
                effectiveVisible = e.EffectiveVisible,
                interactive = e.Interactive,
                opacity = Math.Round(e.Opacity, 3),
                logicalRect = new { x = e.LogicalRect.X, y = e.LogicalRect.Y, w = e.LogicalRect.W, h = e.LogicalRect.H },
                physicalRect = new { x = e.PhysicalRect.X, y = e.PhysicalRect.Y, w = e.PhysicalRect.W, h = e.PhysicalRect.H }
            })
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private static void Walk(
        UIElement el,
        string path,
        bool parentVisible,
        int depth,
        float dpi,
        HashSet<UIElement> visited,
        List<UiElementEntry> results)
    {
        if (depth > MaxDepth || !visited.Add(el))
            return;

        bool selfVisible = el.Visible;
        bool effectiveVisible = parentVisible && selfVisible && el.Opacity > 0.001f;

        if (el.Matrix == null)
        {
            try { el.CalculateMatrix(); } catch { }
        }

        var physical = ComputePhysicalRect(el);
        var logical = new BridgeRect(
            (int)Math.Round(physical.X / dpi),
            (int)Math.Round(physical.Y / dpi),
            (int)Math.Round(physical.W / dpi),
            (int)Math.Round(physical.H / dpi));

        string text = ExtractText(el);
        string tooltip = el.Tooltip ?? "";
        bool interactive = el is UIButton or UITextEdit or UIPieMenu;

        results.Add(new UiElementEntry
        {
            Element = el,
            Path = path,
            Id = el.ID ?? "",
            Type = el.GetType().Name,
            Text = text,
            Tooltip = tooltip,
            Visible = selfVisible,
            EffectiveVisible = effectiveVisible,
            Interactive = interactive,
            Opacity = el.Opacity,
            LogicalRect = logical,
            PhysicalRect = physical
        });

        if (el is UIContainer container)
        {
            var children = container.GetChildren();
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child == null) continue;
                string seg = !string.IsNullOrWhiteSpace(child.ID)
                    ? $"{child.GetType().Name}#{child.ID}"
                    : $"{child.GetType().Name}[{i}]";
                Walk(child, path + "/" + seg, effectiveVisible, depth + 1, dpi, visited, results);
            }
        }
    }

    private static BridgeRect ComputePhysicalRect(UIElement el)
    {
        try
        {
            var b = el.GetBounds();
            float x = b.X;
            float y = b.Y;
            float w = b.Width;
            float h = b.Height;

            if (w <= 0 || h <= 0)
            {
                var sz = el.Size;
                if (sz.X > 0 && sz.Y > 0)
                {
                    x = 0;
                    y = 0;
                    w = sz.X;
                    h = sz.Y;
                }
                else if (el is UIButton btn)
                {
                    w = btn.Width > 0 ? btn.Width : (btn.Texture?.Width ?? 0);
                    h = btn.Texture?.Height ?? 0;
                    x = 0;
                    y = 0;
                }
            }

            if (w <= 0 && h <= 0)
            {
                var p = el.LocalPoint(Vector2.Zero);
                return new BridgeRect((int)Math.Round(p.X), (int)Math.Round(p.Y), 0, 0);
            }

            var tl = el.LocalPoint(new Vector2(x, y));
            var br = el.LocalPoint(new Vector2(x + w, y + h));
            int rx = (int)Math.Round(Math.Min(tl.X, br.X));
            int ry = (int)Math.Round(Math.Min(tl.Y, br.Y));
            int rw = (int)Math.Round(Math.Abs(br.X - tl.X));
            int rh = (int)Math.Round(Math.Abs(br.Y - tl.Y));
            return new BridgeRect(rx, ry, rw, rh);
        }
        catch
        {
            return default;
        }
    }

    private static string ExtractText(UIElement el) => el switch
    {
        UIButton btn => btn.Caption ?? "",
        UILabel lbl => lbl.Caption ?? "",
        UITextEdit edit => edit.CurrentText ?? "",
        UIPieMenu pie => (pie.m_Obj?.ToString() ?? "") + (PieMenuCurrentItemField?.GetValue(pie) is UIPieMenuItem item && !string.IsNullOrEmpty(item.Name) ? $" ({item.Name})" : ""),
        _ => ""
    };

    private static bool ParseBoolQuery(IReadOnlyDictionary<string, string> query, string key) =>
        query.TryGetValue(key, out var val)
        && (val.Equals("1", StringComparison.OrdinalIgnoreCase) || val.Equals("true", StringComparison.OrdinalIgnoreCase));

    private static bool ContainsIgnoreCase(string source, string term) =>
        !string.IsNullOrEmpty(source) && source.Contains(term, StringComparison.OrdinalIgnoreCase);
}
#endif

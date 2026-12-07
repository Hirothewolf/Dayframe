using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace RuntimeLab.UI;

public sealed record HudButtonBounds(string Id, string Label, Rectangle Bounds, Rectangle VisualBounds = default)
{
    public Rectangle EffectiveVisualBounds => VisualBounds.IsEmpty ? Bounds : VisualBounds;
}

/// <summary>
/// Minimalist, compact, and retractable Dayframe Mobile HUD.
/// Separates generous >= 48dp touch hit targets (Bounds) from sleek compact visual pills (VisualBounds),
/// supports retractable top/bottom tool strips and Needs drawer, and renders a compact offset popover for context actions.
/// </summary>
public sealed class DayframeMobileHud(UiThemeTokens theme, IRuntimeUiCommands commands)
{
    private readonly List<HudButtonBounds> buttons = [];
    private Rectangle needsDrawerBounds;
    private Rectangle contextCardBounds;
    private Rectangle contextHeaderBounds;

    public UiThemeTokens Theme => theme;
    public SafeAreaInsets SafeArea { get; set; } = SafeAreaInsets.Zero;
    public float DpiScale { get; set; } = 1.0f;
    public bool NeedsDrawerOpen { get; set; } = true;
    public bool TopBarExpanded { get; set; } = true;
    public bool BottomBarExpanded { get; set; } = true;
    public IReadOnlyList<HudButtonBounds> ActiveButtons => buttons;

    private int ScaleDp(int dp) => Math.Max(dp, (int)Math.Round(dp * Math.Max(1f, DpiScale)));

    private static Rectangle InsetVisual(Rectangle hitBounds, int visualWidth, int visualHeight, int alignY = 0)
    {
        var w = Math.Min(hitBounds.Width, visualWidth);
        var h = Math.Min(hitBounds.Height, visualHeight);
        var x = hitBounds.X + (hitBounds.Width - w) / 2;
        var y = alignY < 0
            ? hitBounds.Y
            : alignY > 0
                ? hitBounds.Bottom - h
                : hitBounds.Y + (hitBounds.Height - h) / 2;
        return new Rectangle(x, y, w, h);
    }

    public void UpdateLayout(int viewportWidth, int viewportHeight)
    {
        buttons.Clear();
        contextCardBounds = Rectangle.Empty;
        contextHeaderBounds = Rectangle.Empty;

        var safe = SafeArea.Apply(viewportWidth, viewportHeight);
        var pad = ScaleDp(8);
        var touchH = ScaleDp(theme.MinTouchTargetDp); // >= 48dp touch hit height
        var visH = ScaleDp(30);                        // compact 30dp visual pill height
        var gap = ScaleDp(4);

        // 1. Top-left compact bar: Dayframe mark + Sim chip + Needs drawer toggle
        var topLeftX = safe.X + pad + ScaleDp(34);
        var topY = safe.Y + pad;
        var simHitW = ScaleDp(112);
        var needsHitW = ScaleDp(68);

        var simHit = new Rectangle(topLeftX, topY, simHitW, touchH);
        var needsHit = new Rectangle(simHit.Right + gap, topY, needsHitW, touchH);
        buttons.Add(new HudButtonBounds("sim-cycle", commands.SelectedSimName, simHit, InsetVisual(simHit, ScaleDp(108), visH, alignY: -1)));
        buttons.Add(new HudButtonBounds("needs-toggle", "NEEDS", needsHit, InsetVisual(needsHit, ScaleDp(64), visH, alignY: -1)));

        // 2. Top-right retractable bar: collapse toggle + Speed / Floor / Camera reset
        var rightCursor = safe.Right - pad;
        var unitHitW = ScaleDp(theme.MinTouchTargetDp); // 48dp touch width
        var unitVisW = ScaleDp(40);                     // 40dp visual pill width

        var topToggleHit = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
        rightCursor = topToggleHit.X - ScaleDp(2);
        buttons.Add(new HudButtonBounds("top-bar-toggle", TopBarExpanded ? ">" : "<", topToggleHit, InsetVisual(topToggleHit, ScaleDp(32), visH, alignY: -1)));

        if (TopBarExpanded)
        {
            var resetHit = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
            rightCursor = resetHit.X - ScaleDp(2);
            var floorUpHit = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
            rightCursor = floorUpHit.X - ScaleDp(2);
            var floorDownHit = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
            rightCursor = floorDownHit.X - gap;

            var speedLabels = new[] { "II", "1X", "2X", "3X" };
            for (var i = 3; i >= 0; i--)
            {
                var rect = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
                rightCursor = rect.X - ScaleDp(2);
                buttons.Add(new HudButtonBounds($"speed-{i}", speedLabels[i], rect, InsetVisual(rect, unitVisW, visH, alignY: -1)));
            }
            buttons.Add(new HudButtonBounds("floor-down", "F-", floorDownHit, InsetVisual(floorDownHit, unitVisW, visH, alignY: -1)));
            buttons.Add(new HudButtonBounds("floor-up", "F+", floorUpHit, InsetVisual(floorUpHit, unitVisW, visH, alignY: -1)));
            buttons.Add(new HudButtonBounds("camera-reset", "RST", resetHit, InsetVisual(resetHit, unitVisW, visH, alignY: -1)));
        }
        else
        {
            var speedLabel = commands.SimulationSpeed == 0 ? "II" : $"{commands.SimulationSpeed}X";
            var speedHit = new Rectangle(rightCursor - unitHitW, topY, unitHitW, touchH);
            buttons.Add(new HudButtonBounds($"speed-{(commands.SimulationSpeed + 1) % 4}", speedLabel, speedHit, InsetVisual(speedHit, unitVisW, visH, alignY: -1)));
        }

        // 3. Bottom-left retractable Mode Dock
        var bottomY = safe.Bottom - pad - touchH;
        var modeHitW = ScaleDp(58);
        var modeVisW = ScaleDp(54);
        var modeX = safe.X + pad;

        if (BottomBarExpanded)
        {
            var modes = new (string Id, string Label)[]
            {
                ("mode-live", "LIVE"),
                ("mode-buy", "BUY"),
                ("mode-build", "BUILD"),
                ("mode-options", "OPT")
            };
            foreach (var (id, label) in modes)
            {
                var hit = new Rectangle(modeX, bottomY, modeHitW, touchH);
                buttons.Add(new HudButtonBounds(id, label, hit, InsetVisual(hit, modeVisW, visH, alignY: 1)));
                modeX += modeHitW + ScaleDp(2);
            }
        }
        else
        {
            var activeModeLabel = commands.CurrentMode.ToString().ToUpperInvariant();
            var hit = new Rectangle(modeX, bottomY, modeHitW, touchH);
            buttons.Add(new HudButtonBounds("mode-live", activeModeLabel, hit, InsetVisual(hit, modeVisW, visH, alignY: 1)));
            modeX += modeHitW + ScaleDp(2);
        }

        var bottomToggleHit = new Rectangle(modeX, bottomY, unitHitW, touchH);
        buttons.Add(new HudButtonBounds("bottom-bar-toggle", BottomBarExpanded ? "<" : ">", bottomToggleHit, InsetVisual(bottomToggleHit, ScaleDp(32), visH, alignY: 1)));

        // 4. Compact collapsible Needs drawer on left edge
        if (NeedsDrawerOpen)
        {
            var drawerW = ScaleDp(152);
            var drawerH = ScaleDp(132);
            needsDrawerBounds = new Rectangle(safe.X + pad, topY + visH + ScaleDp(6), drawerW, drawerH);
        }
        else
        {
            needsDrawerBounds = Rectangle.Empty;
        }

        // 5. Compact floating contextual action popover (anchored beside touch point so scene remains unobstructed)
        if (commands.ContextMenuPosition is { } menuPt && commands.ActiveContextActions.Count > 0)
        {
            var ctxTextScale = Math.Clamp((int)Math.Round(0.95f * Math.Max(1f, DpiScale)), 1, 2);
            var maxLabelW = DayframeDrawing.MeasureTextWidth(commands.SelectedTargetLabel, ctxTextScale);
            foreach (var action in commands.ActiveContextActions)
            {
                maxLabelW = Math.Max(maxLabelW, DayframeDrawing.MeasureTextWidth(action, ctxTextScale));
            }

            var itemHitW = Math.Max(ScaleDp(112), maxLabelW + ScaleDp(22));
            var itemVisW = itemHitW - ScaleDp(6);
            var itemVisH = ScaleDp(26);    // sleek 26dp visual pill height
            var rowStep = ScaleDp(30);     // tight 4dp gap between visual pills
            var headerH = ScaleDp(18);
            var count = commands.ActiveContextActions.Count;
            var totalCardH = headerH + count * rowStep + ScaleDp(4);

            // Offset popover to the right of the touch point (or left if near right screen edge)
            var offsetX = ScaleDp(18);
            var desiredX = menuPt.X + offsetX;
            if (desiredX + itemHitW > safe.Right - pad)
                desiredX = menuPt.X - offsetX - itemHitW;

            var menuX = Math.Clamp(desiredX, safe.X + pad, Math.Max(safe.X + pad, safe.Right - pad - itemHitW));
            var menuY = Math.Clamp(menuPt.Y - totalCardH / 2, safe.Y + pad + visH + gap, Math.Max(safe.Y + pad + visH + gap, safe.Bottom - pad - visH - totalCardH));

            contextHeaderBounds = new Rectangle(menuX + ScaleDp(3), menuY, itemVisW, headerH);

            for (var i = 0; i < count; i++)
            {
                var rowY = menuY + headerH + ScaleDp(2) + i * rowStep;
                var hitRect = new Rectangle(menuX, rowY, itemHitW, rowStep);
                var visRect = new Rectangle(menuX + ScaleDp(3), rowY + ScaleDp(2), itemVisW, itemVisH);
                buttons.Add(new HudButtonBounds($"ctx-{i}", commands.ActiveContextActions[i], hitRect, visRect));
            }

            contextCardBounds = new Rectangle(menuX, menuY - ScaleDp(2), itemHitW, totalCardH + ScaleDp(2));
        }
    }

    public bool IsPointOverHud(Point point)
    {
        if (needsDrawerOpenContains(point)) return true;
        if (!contextCardBounds.IsEmpty && contextCardBounds.Contains(point)) return true;
        foreach (var btn in buttons)
        {
            if (btn.Bounds.Contains(point)) return true;
        }
        return false;
    }

    private bool needsDrawerOpenContains(Point point) =>
        NeedsDrawerOpen && !needsDrawerBounds.IsEmpty && needsDrawerBounds.Contains(point);

    public bool TryConsumeTap(Point point)
    {
        for (var i = buttons.Count - 1; i >= 0; i--)
        {
            var btn = buttons[i];
            if (!btn.Bounds.Contains(point)) continue;
            ExecuteButton(btn.Id);
            return true;
        }
        if (needsDrawerOpenContains(point))
            return true;
        return false;
    }

    public void ExecuteButton(string id)
    {
        switch (id)
        {
            case "sim-cycle":
                commands.CycleSelectedSim();
                break;
            case "needs-toggle":
                NeedsDrawerOpen = !NeedsDrawerOpen;
                break;
            case "top-bar-toggle":
                TopBarExpanded = !TopBarExpanded;
                break;
            case "bottom-bar-toggle":
                BottomBarExpanded = !BottomBarExpanded;
                break;
            case "speed-0":
                commands.SetSpeed(0);
                break;
            case "speed-1":
                commands.SetSpeed(1);
                break;
            case "speed-2":
                commands.SetSpeed(2);
                break;
            case "speed-3":
                commands.SetSpeed(3);
                break;
            case "floor-down":
                commands.SetFloor(commands.CurrentFloor - 1);
                break;
            case "floor-up":
                commands.SetFloor(commands.CurrentFloor + 1);
                break;
            case "camera-reset":
                commands.ResetCamera();
                break;
            case "mode-live":
                commands.SetMode(RuntimePanelMode.Live);
                break;
            case "mode-buy":
                commands.SetMode(RuntimePanelMode.Buy);
                break;
            case "mode-build":
                commands.SetMode(RuntimePanelMode.Build);
                break;
            case "mode-options":
                commands.SetMode(RuntimePanelMode.Options);
                break;
            default:
                if (id.StartsWith("ctx-", StringComparison.Ordinal)
                    && int.TryParse(id.AsSpan(4), out var actionIdx))
                {
                    commands.ExecuteContextAction(actionIdx);
                }
                break;
        }
    }

    public void Draw(SpriteBatch batch, Texture2D pixel, int viewportWidth, int viewportHeight, string statusSubtitle)
    {
        UpdateLayout(viewportWidth, viewportHeight);
        var safe = SafeArea.Apply(viewportWidth, viewportHeight);
        var pad = ScaleDp(8);

        // Cap text scale to 2-3x on high-DPI mobile screens so pixel font stays crisp, compact, and legible
        var hudTextScale = Math.Clamp((int)Math.Round(1.25f * Math.Max(1f, DpiScale)), 2, 3);
        var compactScale = Math.Clamp((int)Math.Round(0.95f * Math.Max(1f, DpiScale)), 1, 2);

        // Top-left Dayframe mark (compact 28dp)
        var markSize = ScaleDp(28);
        DayframeDrawing.DrawDayframeMark(batch, pixel, new Rectangle(safe.X + pad, safe.Y + pad + ScaleDp(1), markSize, markSize), theme);

        // Draw context menu popover backdrop & target pointer before buttons
        if (!contextCardBounds.IsEmpty && commands.ContextMenuPosition is { } anchorPt)
        {
            // Small target reticle at the inspected object's screen position + thin connector line
            var reticleSize = ScaleDp(6);
            var reticleRect = new Rectangle(anchorPt.X - reticleSize / 2, anchorPt.Y - reticleSize / 2, reticleSize, reticleSize);
            DayframeDrawing.DrawPanel(batch, pixel, reticleRect, theme.SunAmber, theme.DeepSlate, 1);

            var lineX0 = Math.Min(anchorPt.X, contextCardBounds.X);
            var lineX1 = Math.Max(anchorPt.X, contextCardBounds.X);
            batch.Draw(pixel, new Rectangle(lineX0, anchorPt.Y, Math.Max(2, lineX1 - lineX0), Math.Max(1, ScaleDp(1))), theme.QuietTeal * 0.85f);

            DayframeDrawing.DrawPanel(batch, pixel, contextCardBounds, theme.DeepSlate * 0.90f, theme.QuietTeal * 0.85f, 1);
            if (!contextHeaderBounds.IsEmpty)
            {
                batch.Draw(pixel, contextHeaderBounds, theme.SlateSurface);
                var hdrW = DayframeDrawing.MeasureTextWidth(commands.SelectedTargetLabel, compactScale);
                var hdrX = contextHeaderBounds.X + Math.Max(4, (contextHeaderBounds.Width - hdrW) / 2);
                var hdrY = contextHeaderBounds.Y + Math.Max(2, (contextHeaderBounds.Height - 7 * compactScale) / 2);
                DayframeDrawing.DrawText(batch, pixel, commands.SelectedTargetLabel, hdrX, hdrY, compactScale, theme.SunAmber);
            }
        }

        // Draw all active HUD & context buttons using their sleek EffectiveVisualBounds
        foreach (var btn in buttons)
        {
            var vRect = btn.EffectiveVisualBounds;
            var isSelected =
                (btn.Id == "needs-toggle" && NeedsDrawerOpen) ||
                (btn.Id == $"speed-{commands.SimulationSpeed}") ||
                (btn.Id == "mode-live" && commands.CurrentMode == RuntimePanelMode.Live) ||
                (btn.Id == "mode-buy" && commands.CurrentMode == RuntimePanelMode.Buy) ||
                (btn.Id == "mode-build" && commands.CurrentMode == RuntimePanelMode.Build) ||
                (btn.Id == "mode-options" && commands.CurrentMode == RuntimePanelMode.Options);

            var isContext = btn.Id.StartsWith("ctx-", StringComparison.Ordinal);
            var isToggle = btn.Id.EndsWith("-toggle", StringComparison.Ordinal) && btn.Id != "needs-toggle";
            var fill = isSelected
                ? theme.QuietTeal
                : isContext
                    ? theme.SlateSurface * 0.95f
                    : isToggle
                        ? theme.DeepSlate * 0.88f
                        : theme.SlateSurface * 0.88f;
            var border = isSelected
                ? theme.SunAmber
                : isContext
                    ? theme.QuietTeal
                    : theme.Mist * 0.55f;

            DayframeDrawing.DrawPanel(batch, pixel, vRect, fill, border, isSelected ? 2 : 1);

            var scale = isContext ? compactScale : hudTextScale;
            var labelWidth = DayframeDrawing.MeasureTextWidth(btn.Label, scale);
            var textX = vRect.X + Math.Max(4, (vRect.Width - labelWidth) / 2);
            var textY = vRect.Y + Math.Max(3, (vRect.Height - 7 * scale) / 2);
            DayframeDrawing.DrawText(batch, pixel, btn.Label, textX, textY, scale, theme.WarmPaper);
        }

        // Draw compact collapsible Needs drawer
        if (NeedsDrawerOpen && !needsDrawerBounds.IsEmpty)
        {
            DayframeDrawing.DrawPanel(batch, pixel, needsDrawerBounds, theme.SlateSurface * 0.90f, theme.Mist * 0.45f, 1);
            var rowY = needsDrawerBounds.Y + ScaleDp(6);
            var barX = needsDrawerBounds.X + ScaleDp(64);
            var barMaxW = Math.Max(20, needsDrawerBounds.Width - ScaleDp(72));
            var barH = ScaleDp(8);
            var rowStep = ScaleDp(15);

            foreach (var motive in commands.CurrentMotives)
            {
                DayframeDrawing.DrawText(batch, pixel, motive.Name, needsDrawerBounds.X + ScaleDp(6), rowY, compactScale, theme.Mist);
                var bgRect = new Rectangle(barX, rowY + ScaleDp(1), barMaxW, barH);
                batch.Draw(pixel, bgRect, theme.DeepSlate);
                var normalized = Math.Clamp((motive.Value + 100f) / 200f, 0.05f, 1.0f);
                var fillW = Math.Max(2, (int)Math.Round(barMaxW * normalized));
                var barColor = motive.Value >= 20 ? theme.QuietTeal : motive.Value >= -30 ? theme.SunAmber : theme.CoralAlert;
                batch.Draw(pixel, new Rectangle(barX, rowY + ScaleDp(1), fillW, barH), barColor);
                rowY += rowStep;
            }
        }

        // Compact single-line bottom-right status pill
        var statusLine = $"${commands.Budget}  F{commands.CurrentFloor}/{commands.MaxFloors}  {statusSubtitle}";
        var statusTextW = DayframeDrawing.MeasureTextWidth(statusLine, compactScale);
        var pillW = Math.Max(ScaleDp(164), statusTextW + ScaleDp(18));
        var pillH = ScaleDp(26);
        var pillRect = new Rectangle(safe.Right - pad - pillW, safe.Bottom - pad - pillH, pillW, pillH);
        DayframeDrawing.DrawPanel(batch, pixel, pillRect, theme.SlateSurface * 0.88f, theme.QuietTeal * 0.85f, 1);
        var pillTextX = pillRect.X + Math.Max(6, (pillRect.Width - statusTextW) / 2);
        var pillTextY = pillRect.Y + Math.Max(3, (pillRect.Height - 7 * compactScale) / 2);
        DayframeDrawing.DrawText(batch, pixel, statusLine, pillTextX, pillTextY, compactScale, theme.WarmPaper);
    }
}

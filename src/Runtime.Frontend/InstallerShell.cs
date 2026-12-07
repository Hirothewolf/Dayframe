using System.Globalization;
using FSO.Client.GameContent;
using FSO.Client.UI.Framework;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;

namespace RuntimeLab.Frontend;

internal sealed record InstallerLayout(
    int ScreenW,
    int ScreenH,
    Rectangle PlaqueRect,
    Rectangle[] StepPills,
    Rectangle CardRect,
    Rectangle TitleRect,
    Rectangle SubtitleRect,
    int DividerY,
    Rectangle BodyRect,
    Rectangle LeftButtonRect,
    Rectangle RightButtonRect);

/// <summary>
/// DF-INST-02: Single shared visual chrome and layout authority for every installer screen (S1-S8).
/// All backdrop grid lines, outer blueprint frame, Dayframe plaque with simple house icon, 6-step pill bar,
/// central card bounds, typography and action buttons come exclusively from this class and UIBlueprintStyle.
/// </summary>
internal static class InstallerShell
{
    public const int StepCount = 6;

    private static readonly string[] StepLabelKeys =
    [
        "@inst.step.1",
        "@inst.step.2",
        "@inst.step.3",
        "@inst.step.4",
        "@inst.step.5",
        "@inst.step.6"
    ];

    public static InstallerLayout ComputeLayout(int sw, int sh, TextStyle stepFont)
    {
        sw = Math.Max(800, sw);
        sh = Math.Max(580, sh);

        int plaqueW = Math.Min(372, Math.Max(310, sw / 3));
        int plaqueH = sh >= 700 ? 88 : 72;
        int plaqueY = sh >= 700 ? 32 : 20;
        var plaqueRect = new Rectangle((sw - plaqueW) / 2, plaqueY, plaqueW, plaqueH);

        int stepY = plaqueRect.Bottom + (sh >= 700 ? 22 : 14);
        int stepH = 32;
        int stepGap = 10;
        var stepWidths = new int[StepCount];
        int totalStepW = 0;
        for (int i = 0; i < StepCount; i++)
        {
            string label = $"{i + 1}  {ContentStrings.Tr(StepLabelKeys[i])}";
            int measured = (int)Math.Ceiling(stepFont.MeasureString(label).X);
            stepWidths[i] = Math.Max(92, measured + 28);
            totalStepW += stepWidths[i];
        }
        totalStepW += stepGap * (StepCount - 1);
        int maxStepBarW = sw - 72;
        float stepScale = totalStepW > maxStepBarW ? maxStepBarW / (float)totalStepW : 1f;
        int scaledTotalW = 0;
        for (int i = 0; i < StepCount; i++)
        {
            stepWidths[i] = Math.Max(72, (int)Math.Floor(stepWidths[i] * stepScale));
            scaledTotalW += stepWidths[i];
        }
        scaledTotalW += stepGap * (StepCount - 1);

        var stepPills = new Rectangle[StepCount];
        int curX = (sw - scaledTotalW) / 2;
        for (int i = 0; i < StepCount; i++)
        {
            stepPills[i] = new Rectangle(curX, stepY, stepWidths[i], stepH);
            curX += stepWidths[i] + stepGap;
        }

        int cardW = Math.Min(880, sw - 72);
        int cardTop = stepY + stepH + (sh >= 700 ? 22 : 14);
        int bottomMargin = sh >= 700 ? 40 : 24;
        int cardH = Math.Min(492, Math.Max(396, sh - cardTop - bottomMargin));
        var cardRect = new Rectangle((sw - cardW) / 2, cardTop, cardW, cardH);

        int padX = 34;
        var titleRect = new Rectangle(cardRect.X + padX, cardRect.Y + 18, cardRect.Width - padX * 2, 34);
        var subtitleRect = new Rectangle(cardRect.X + padX, cardRect.Y + 54, cardRect.Width - padX * 2, 22);
        int dividerY = cardRect.Y + 84;

        int btnH = 42;
        int btnY = cardRect.Bottom - btnH - 20;
        var leftBtn = new Rectangle(cardRect.X + padX, btnY, 138, btnH);
        var rightBtn = new Rectangle(cardRect.Right - padX - 188, btnY, 188, btnH);

        int bodyTop = dividerY + 16;
        int bodyH = Math.Max(180, btnY - bodyTop - 16);
        var bodyRect = new Rectangle(cardRect.X + padX, bodyTop, cardRect.Width - padX * 2, bodyH);

        return new InstallerLayout(
            sw,
            sh,
            plaqueRect,
            stepPills,
            cardRect,
            titleRect,
            subtitleRect,
            dividerY,
            bodyRect,
            leftBtn,
            rightBtn);
    }

    public static void DrawChrome(
        UIElement el,
        UISpriteBatch batch,
        InstallerLayout layout,
        int activeStepIndex,
        string title,
        string subtitle,
        TextStyle brandStyle,
        TextStyle stepStyle,
        TextStyle titleStyle,
        TextStyle subtitleStyle,
        Texture2D? emblemTexture = null)
    {
        // 1. Unified blueprint backdrop (deep navy + aligned 40px grid + thin outer blueprint frame).
        UIBlueprintStyle.DrawBlueprintBackdrop(el, batch, layout.ScreenW, layout.ScreenH);

        // 2. D11: Unified ivory Dayframe brand plaque with the isometric house emblem (load_emblem.png), matching runtime startup.
        DrawDayframePlaque(el, batch, layout.PlaqueRect, brandStyle, emblemTexture);

        // 3. Unified 6-step pill bar.
        for (int i = 0; i < StepCount; i++)
        {
            var pill = layout.StepPills[i];
            string label = $"{i + 1}  {ContentStrings.Tr(StepLabelKeys[i])}";
            var st = stepStyle.Clone();

            if (i < activeStepIndex)
            {
                // Completed step: ivory fill with gold ring and navy text.
                UIBlueprintStyle.FillRingedRounded(el, batch, pill, pill.Height / 2, 2, UIBlueprintStyle.Ivory);
                st.Color = UIBlueprintStyle.NavyText;
            }
            else if (i == activeStepIndex)
            {
                // Active step: warm gold fill with navy text.
                UIBlueprintStyle.FillRounded(el, batch, pill, pill.Height / 2, UIBlueprintStyle.Gold);
                st.Color = UIBlueprintStyle.NavyText;
            }
            else
            {
                // Pending step: dark navy fill with subtle gold border and soft muted text.
                UIBlueprintStyle.FillBorderedRounded(el, batch, pill, pill.Height / 2, 1, UIBlueprintStyle.GoldDim, UIBlueprintStyle.BannerDark);
                st.Color = UIBlueprintStyle.SoftIvory * 0.72f;
            }

            string clipped = st.TruncateToWidth(label, pill.Width - 14);
            el.DrawLocalString(batch, clipped, Vector2.Zero, st, pill, TextAlignment.Center | TextAlignment.Middle);
        }

        // 4. Unified central deep-navy card with subtle grid and gold frame.
        UIBlueprintStyle.DrawBlueprintCard(el, batch, layout.CardRect);

        // 5. Title, subtitle and thin gold divider rule.
        var tStyle = titleStyle.Clone();
        tStyle.Color = UIBlueprintStyle.Ivory;
        el.DrawLocalString(batch, tStyle.TruncateToWidth(title, layout.TitleRect.Width), Vector2.Zero, tStyle, layout.TitleRect, TextAlignment.Center | TextAlignment.Middle);

        var sStyle = subtitleStyle.Clone();
        sStyle.Color = UIBlueprintStyle.SoftIvory * 0.90f;
        while (sStyle.MeasureString(subtitle).X > layout.SubtitleRect.Width && sStyle.Size > 10)
            sStyle.Size--;
        el.DrawLocalString(batch, sStyle.TruncateToWidth(subtitle, layout.SubtitleRect.Width), Vector2.Zero, sStyle, layout.SubtitleRect, TextAlignment.Center | TextAlignment.Middle);

        UIBlueprintStyle.FillRect(el, batch, new Rectangle(layout.BodyRect.X, layout.DividerY, layout.BodyRect.Width, 1), UIBlueprintStyle.Gold * 0.65f);
    }

    public static void DrawActionPill(
        UIElement el,
        UISpriteBatch batch,
        Rectangle rect,
        string caption,
        TextStyle style,
        bool primary,
        bool hovered,
        bool disabled = false)
    {
        int rad = rect.Height / 2;
        UIBlueprintStyle.FillRounded(el, batch, new Rectangle(rect.X + 2, rect.Y + 4, rect.Width, rect.Height), rad, UIBlueprintStyle.Shadow * 0.7f);

        var st = style.Clone();
        if (disabled)
        {
            UIBlueprintStyle.FillBorderedRounded(el, batch, rect, rad, 2, UIBlueprintStyle.Gold * 0.35f, UIBlueprintStyle.BannerDark);
            st.Color = UIBlueprintStyle.SoftIvory * 0.42f;
        }
        else if (primary)
        {
            var fill = hovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory;
            UIBlueprintStyle.FillRingedRounded(el, batch, rect, rad, 3, fill);
            st.Color = UIBlueprintStyle.NavyText;
        }
        else
        {
            var border = hovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Gold;
            var fill = hovered ? UIBlueprintStyle.Navy : UIBlueprintStyle.NavyDeep;
            UIBlueprintStyle.FillBorderedRounded(el, batch, rect, rad, 2, border, fill);
            st.Color = hovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory;
        }

        while (st.MeasureString(caption).X > rect.Width - 20 && st.Size > 10)
            st.Size--;
        string text = st.TruncateToWidth(caption, rect.Width - 16);
        el.DrawLocalString(batch, text, Vector2.Zero, st, rect, TextAlignment.Center | TextAlignment.Middle);
    }

    public static void DrawCheckbox(UIElement el, SpriteBatch batch, Rectangle rect, bool isChecked, bool locked, bool hovered)
    {
        if (isChecked)
        {
            var fill = locked ? UIBlueprintStyle.Gold * 0.90f : (hovered ? UIBlueprintStyle.Gold : UIBlueprintStyle.Gold * 0.95f);
            UIBlueprintStyle.FillRounded(el, batch, rect, 5, fill);
            UIBlueprintStyle.DrawCheckmark(el, batch, rect, 2.2f, UIBlueprintStyle.NavyText);
        }
        else
        {
            var border = hovered ? UIBlueprintStyle.Gold : UIBlueprintStyle.NavySubText;
            UIBlueprintStyle.FillBorderedRounded(el, batch, rect, 5, 2, border, UIBlueprintStyle.IvoryHover);
        }
    }

    /// <summary>
    /// D11: Unified ivory Dayframe brand plaque using the exact isometric load_emblem.png texture
    /// and mobile.xnb wordmark, matching LoadingGameScreen's UISimitoneLogo.
    /// </summary>
    public static void DrawDayframePlaque(UIElement el, UISpriteBatch batch, Rectangle r, TextStyle titleStyle, Texture2D? emblem, float alpha = 1f)
    {
        if (emblem == null)
        {
            UIBlueprintStyle.DrawDayframePlaque(el, batch, r, titleStyle, alpha);
            return;
        }

        UIBlueprintStyle.FillRounded(el, batch, new Rectangle(r.X + 3, r.Y + 5, r.Width, r.Height), 12, UIBlueprintStyle.Shadow * alpha);
        UIBlueprintStyle.FillRingedRounded(el, batch, r, 12, 3, UIBlueprintStyle.Ivory, alpha);

        const string brand = "Dayframe";
        var style = titleStyle.Clone();
        style.Color = UIBlueprintStyle.NavyText * alpha;

        // Match UISimitoneLogo proportions (~66% of plate height -> 58px on an 88px plaque).
        float emblemH = Math.Max(28f, (float)Math.Round(r.Height * 0.66f));
        float emblemScale = emblemH / emblem.Height;
        float emblemW = emblem.Width * emblemScale;
        float gap = Math.Max(14f, r.Height * 0.18f);
        float maxContentW = Math.Max(120f, r.Width - 44f);

        var measured = style.MeasureString(brand);
        while (emblemW + gap + measured.X > maxContentW && style.Size > 18)
        {
            style.Size--;
            emblemH = Math.Max(26f, emblemH - 1.5f);
            emblemScale = emblemH / emblem.Height;
            emblemW = emblem.Width * emblemScale;
            measured = style.MeasureString(brand);
        }

        float totalW = emblemW + gap + measured.X;
        float startX = r.X + (r.Width - totalW) * 0.5f;
        float emblemY = r.Y + (r.Height - emblemH) * 0.5f;

        el.DrawLocalTexture(batch, emblem, null, new Vector2(startX, emblemY), new Vector2(emblemScale, emblemScale), Color.White * alpha);
        el.DrawLocalString(batch, brand, new Vector2(startX + emblemW + gap, r.Y + (r.Height - measured.Y) * 0.5f - 1f), style);
    }

    // D5: consistent SI decimal units (1 GB = 1,000,000,000 B; 1 MB = 1,000,000 B; 1 KB = 1,000 B) across every screen.
    public const double DecimalGigabyte = 1_000_000_000.0;
    public const double DecimalMegabyte = 1_000_000.0;
    public const double DecimalKilobyte = 1_000.0;

    public static string FormatBytes(long bytes)
    {
        var culture = ContentStrings.Locale.NumberCulture;
        if (bytes >= (long)(0.95 * DecimalGigabyte))
            return string.Format(culture, "{0:0.00} GB", bytes / DecimalGigabyte);
        if (bytes >= (long)DecimalMegabyte)
            return string.Format(culture, "{0:0} MB", Math.Max(1, Math.Round(bytes / DecimalMegabyte)));
        return string.Format(culture, "{0:0} KB", Math.Max(1, Math.Round(bytes / DecimalKilobyte)));
    }

    public static string FormatApproxMegabytes(long bytes)
    {
        var culture = ContentStrings.Locale.NumberCulture;
        double mb = Math.Max(1.0, Math.Round(bytes / DecimalMegabyte));
        return string.Format(culture, "~{0:N0} MB", mb);
    }

    public static long RoundedMegabytes(long bytes) =>
        Math.Max(1L, (long)Math.Round(bytes / DecimalMegabyte));

    public static string FormatCount(int count) =>
        count.ToString("N0", ContentStrings.Locale.NumberCulture);
}

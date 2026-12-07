using Microsoft.Xna.Framework;
using Simitone.Client.UI.Model;

namespace RuntimeLab.UI;

public enum UiThemeKind
{
    Mobile = 0,
    Classic = 1,
    Hybrid = 2
}

public sealed record UiThemeTokens(
    UiThemeKind Kind,
    string Name,
    string PublicAppName,
    string TechnicalSubtitle,
    bool RequiresExternalGameUiAssets,
    bool IsImplemented,
    Color WarmPaper,
    Color DeepSlate,
    Color SlateSurface,
    Color Mist,
    Color QuietTeal,
    Color SunAmber,
    Color CoralAlert,
    int GridUnitDp,
    int PanelPaddingDp,
    int CornerRadiusDp,
    int MinTouchTargetDp,
    int LongPressDurationMs,
    int TapSlopDp);

public static class UiThemeRegistry
{
    public static UiThemeTokens Mobile { get; } = new(
        Kind: UiThemeKind.Mobile,
        Name: "Mobile",
        PublicAppName: "Dayframe",
        TechnicalSubtitle: "LSR - Life Simulation Runtime",
        RequiresExternalGameUiAssets: false,
        IsImplemented: true,
        WarmPaper: new Color(0xF3, 0xF1, 0xEA),
        DeepSlate: new Color(0x1D, 0x30, 0x3B),
        SlateSurface: new Color(0x16, 0x25, 0x2E),
        Mist: new Color(0xDC, 0xE5, 0xE2),
        QuietTeal: new Color(0x43, 0x89, 0x84),
        SunAmber: new Color(0xE9, 0xB7, 0x5E),
        CoralAlert: new Color(0xD9, 0x6B, 0x52),
        GridUnitDp: 4,
        PanelPaddingDp: 8,
        CornerRadiusDp: 8,
        MinTouchTargetDp: 48,
        LongPressDurationMs: 450,
        TapSlopDp: 18);

    public static UiThemeTokens Classic { get; } = Mobile with
    {
        Kind = UiThemeKind.Classic,
        Name = "Classic",
        RequiresExternalGameUiAssets = true,
        IsImplemented = false,
        DeepSlate = new Color(0x00, 0x29, 0x45),
        SlateSurface = new Color(0x00, 0x1F, 0x3F),
        QuietTeal = new Color(0x2A, 0x6F, 0x97)
    };

    public static UiThemeTokens Hybrid { get; } = Mobile with
    {
        Kind = UiThemeKind.Hybrid,
        Name = "Hybrid",
        RequiresExternalGameUiAssets = true,
        IsImplemented = false
    };

    public static UiThemeTokens Default => Mobile;

    public static IReadOnlyList<UiThemeTokens> All { get; } = [Mobile, Classic, Hybrid];

    public static UiThemeTokens Resolve(UiThemeKind requestedKind, bool hasExternalGameUiAssets = false)
    {
        var candidate = requestedKind switch
        {
            UiThemeKind.Classic => Classic,
            UiThemeKind.Hybrid => Hybrid,
            _ => Mobile
        };
        if (!candidate.IsImplemented || (candidate.RequiresExternalGameUiAssets && !hasExternalGameUiAssets))
            return Mobile;
        return candidate;
    }

    public static void ApplyToSimitoneStyle(UiThemeTokens tokens)
    {
        var style = UIStyle.Current;
        style.Bg = tokens.SlateSurface * 0.90f;
        style.TitleBg = tokens.DeepSlate * 0.95f;
        style.BtnNormal = tokens.WarmPaper;
        style.BtnActive = tokens.QuietTeal;
        style.BtnDisable = tokens.Mist * 0.55f;
        style.ActiveSelection = tokens.SunAmber;
        style.Text = tokens.WarmPaper;
        style.SecondaryText = tokens.Mist;
        style.DialogBg = tokens.DeepSlate * 0.92f;
        style.DialogText = tokens.WarmPaper;
        style.DialogTitle = tokens.SunAmber;
        style.BtnTxt = tokens.DeepSlate;
        style.GreenBtnTxt = tokens.SlateSurface;
        style.BtnTxtShadow = Color.Black * 0.35f;
        style.PosMoney = tokens.QuietTeal;
        style.NegMoney = tokens.CoralAlert;
        style.SkillInactive = tokens.Mist * 0.65f;
        style.SkillActive = tokens.QuietTeal;
        style.SkillNeeded = tokens.SunAmber;
        style.TransColor = tokens.DeepSlate;
    }
}

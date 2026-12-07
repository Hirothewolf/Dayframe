using System.Globalization;
using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Graphics.Drawables;
using Android.Util;
using Android.Views;
using Android.Widget;
using RuntimeLab.Storage;
using RuntimeLab.UI;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// Native Android Blueprint-themed first-boot setup flow (SAF folder/.zip picker,
/// validation of detected packs and free space, atomic copy with KeepScreenOn and clean Cancel).
/// Runs inside DayframeActivity before MonoGame/GLES initializes so SAF Activity transitions
/// never lose GL context and large copies keep RAM usage minimal on 3–4 GB phones.
/// </summary>
internal sealed class AndroidSetupOverlay : FrameLayout
{
    private enum SetupStep { Welcome, Inspecting, ReviewValid, ReviewError, Importing }

    // Exact UIBlueprintStyle.cs palette
    private static readonly Color ColNavy = Color.Rgb(27, 49, 96);
    private static readonly Color ColNavyDeep = Color.Rgb(10, 20, 48);
    private static readonly Color ColCardDark = Color.Argb(236, 13, 27, 56);
    private static readonly Color ColSubCard = Color.Rgb(20, 38, 80);
    private static readonly Color ColSubCardHi = Color.Rgb(24, 46, 94);
    private static readonly Color ColFrame = Color.Argb(135, 116, 152, 216);
    private static readonly Color ColGold = Color.Rgb(229, 169, 59);
    private static readonly Color ColGoldLight = Color.Rgb(249, 214, 122);
    private static readonly Color ColIvory = Color.Rgb(246, 240, 226);
    private static readonly Color ColSoftIvory = Color.Rgb(220, 226, 240);
    private static readonly Color ColHint = Color.Rgb(164, 186, 228);
    private static readonly Color ColNavyText = Color.Rgb(20, 36, 82);
    private static readonly Color ColMint = Color.Rgb(110, 212, 166);
    private static readonly Color ColMintBg = Color.Rgb(22, 62, 72);
    private static readonly Color ColErr = Color.Rgb(228, 108, 108);
    private static readonly Color ColErrBg = Color.Rgb(66, 24, 42);
    private static readonly Color ColDisabledBg = Color.Rgb(44, 58, 90);
    private static readonly Color ColDisabledText = Color.Rgb(140, 154, 182);

    private readonly Activity activity;
    private readonly string workspaceDir;
    private readonly Action onPickFolder;
    private readonly Action onPickZip;
    private readonly Action onImportCompleted;

    private string langTag;
    private SetupStep currentStep = SetupStep.Welcome;
    private SafInspectionResult? currentInspection;
    private string? transientErrorKey;
    private string? transientErrorDetail;

    private CancellationTokenSource? activeCts;
    private bool cancelling;
    private SafImportProgress lastProgress = new("phase_copying", 0f, 0, 1);

    private readonly LinearLayout rootColumn;
    private readonly TextView stepPillText;
    private readonly Dictionary<string, TextView> langButtons = new(StringComparer.OrdinalIgnoreCase);
    private readonly FrameLayout bodyHost;
    private readonly Bitmap? emblemBitmap;

    // Live progress UI refs (updated during Step 3 without rebuilding view tree)
    private TextView? progressTitleView;
    private TextView? progressDetailView;
    private ProgressFillBar? progressBarView;
    private TextView? cancelBtnView;

    public bool IsBusy => currentStep is SetupStep.Inspecting or SetupStep.Importing;

    public AndroidSetupOverlay(
        Activity activity,
        string workspaceDir,
        SafeAreaInsets safeArea,
        Action onPickFolder,
        Action onPickZip,
        Action onImportCompleted)
        : base(activity)
    {
        this.activity = activity;
        this.workspaceDir = workspaceDir;
        this.onPickFolder = onPickFolder;
        this.onPickZip = onPickZip;
        this.onImportCompleted = onImportCompleted;

        var resolved = WorkspaceLanguage.Resolve(workspaceDir, null, allowSystemLanguage: true);
        langTag = resolved.Tag;

        emblemBitmap = TryLoadEmblem(workspaceDir);

        KeepScreenOn = true;
        Background = new BlueprintGridDrawable();

        int padL = Math.Max(Dp(20), safeArea.Left + Dp(12));
        int padT = Math.Max(Dp(12), safeArea.Top + Dp(8));
        int padR = Math.Max(Dp(20), safeArea.Right + Dp(12));
        int padB = Math.Max(Dp(12), safeArea.Bottom + Dp(8));

        rootColumn = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        rootColumn.SetPadding(padL, padT, padR, padB);
        AddView(rootColumn);

        // Shared Blueprint Header (brand plaque left | step pill center | PT-BR/EN/ES switcher right)
        var header = new RelativeLayout(activity)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(44))
        };
        rootColumn.AddView(header);

        // Left: Ivory Dayframe plaque with load_emblem.png
        var plaque = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRounded(ColIvory, ColGold, Dp(9), Dp(2))
        };
        plaque.SetGravity(GravityFlags.CenterVertical);
        plaque.SetPadding(Dp(12), Dp(4), Dp(14), Dp(4));
        var plaqueLp = new RelativeLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, Dp(40));
        plaqueLp.AddRule(LayoutRules.AlignParentLeft);
        plaqueLp.AddRule(LayoutRules.CenterVertical);
        header.AddView(plaque, plaqueLp);

        if (emblemBitmap != null)
        {
            var embView = new ImageView(activity);
            embView.SetImageBitmap(emblemBitmap);
            embView.SetScaleType(ImageView.ScaleType.FitCenter);
            var embLp = new LinearLayout.LayoutParams(Dp(24), Dp(24)) { RightMargin = Dp(8) };
            plaque.AddView(embView, embLp);
        }
        var brandText = new TextView(activity)
        {
            Text = "Dayframe",
            Typeface = Typeface.DefaultBold
        };
        brandText.SetTextSize(ComplexUnitType.Sp, 17);
        brandText.SetTextColor(ColNavyText);
        plaque.AddView(brandText);

        // Center: Step pill
        stepPillText = new TextView(activity)
        {
            Typeface = Typeface.DefaultBold,
            Background = MakeRounded(ColCardDark, ColFrame, Dp(14), Dp(1))
        };
        stepPillText.SetTextSize(ComplexUnitType.Sp, 11);
        stepPillText.SetTextColor(ColSoftIvory);
        stepPillText.SetPadding(Dp(14), Dp(5), Dp(14), Dp(5));
        var stepLp = new RelativeLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        stepLp.AddRule(LayoutRules.CenterInParent);
        header.AddView(stepPillText, stepLp);

        // Right: Language switcher pill (PT-BR / EN / ES)
        var langStrip = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRounded(ColCardDark, ColFrame, Dp(11), Dp(1))
        };
        langStrip.SetPadding(Dp(3), Dp(3), Dp(3), Dp(3));
        var langLp = new RelativeLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        langLp.AddRule(LayoutRules.AlignParentRight);
        langLp.AddRule(LayoutRules.CenterVertical);
        header.AddView(langStrip, langLp);

        foreach (var (tag, shortLbl) in new[] { ("pt-BR", "PT-BR"), ("en", "EN"), ("es", "ES") })
        {
            var tv = new TextView(activity)
            {
                Text = shortLbl,
                Typeface = Typeface.DefaultBold,
                Gravity = GravityFlags.Center
            };
            tv.SetTextSize(ComplexUnitType.Sp, 11);
            tv.SetPadding(Dp(10), Dp(5), Dp(10), Dp(5));
            tv.Click += (_, _) => SelectLanguage(tag);
            langButtons[tag] = tv;
            langStrip.AddView(tv);
        }

        // Main Blueprint Card Container
        bodyHost = new FrameLayout(activity)
        {
            Background = MakeRounded(ColCardDark, ColFrame, Dp(14), Dp(2))
        };
        var bodyLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        {
            TopMargin = Dp(10)
        };
        rootColumn.AddView(bodyHost, bodyLp);

        UpdateLanguagePills();
        RenderCurrentStep();
    }

    public void UpdateSafeArea(SafeAreaInsets safeArea)
    {
        int padL = Math.Max(Dp(20), safeArea.Left + Dp(12));
        int padT = Math.Max(Dp(12), safeArea.Top + Dp(8));
        int padR = Math.Max(Dp(20), safeArea.Right + Dp(12));
        int padB = Math.Max(Dp(12), safeArea.Bottom + Dp(8));
        rootColumn.SetPadding(padL, padT, padR, padB);
    }

    public void HandleFolderSelected(Android.Net.Uri treeUri) =>
        StartInspection(treeUri, isZip: false);

    public void HandleZipSelected(Android.Net.Uri zipUri) =>
        StartInspection(zipUri, isZip: true);

    public void CancelActiveWork()
    {
        cancelling = true;
        try { activeCts?.Cancel(); } catch { }
        if (cancelBtnView != null)
            cancelBtnView.Text = Tr("cancelling");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelActiveWork();
            try { activeCts?.Dispose(); } catch { }
            try { emblemBitmap?.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }

    private void SelectLanguage(string newTag)
    {
        if (string.Equals(langTag, newTag, StringComparison.OrdinalIgnoreCase)) return;
        langTag = newTag;
        try { WorkspaceLanguage.WriteSettings(workspaceDir, newTag); } catch { }
        UpdateLanguagePills();
        if (currentStep == SetupStep.Importing)
        {
            stepPillText.Text = Tr("step_3");
            if (progressTitleView != null) progressTitleView.Text = Tr("s3_title");
            UpdateProgressText(lastProgress);
        }
        else
        {
            RenderCurrentStep();
        }
    }

    private void UpdateLanguagePills()
    {
        foreach (var (tag, tv) in langButtons)
        {
            bool active = string.Equals(tag, langTag, StringComparison.OrdinalIgnoreCase);
            tv.Background = active ? MakeRounded(ColGold, ColGold, Dp(8), 0) : null;
            tv.SetTextColor(active ? ColNavyText : ColSoftIvory);
        }
    }

    private void StartInspection(Android.Net.Uri uri, bool isZip)
    {
        if (IsBusy) return;
        transientErrorKey = null;
        transientErrorDetail = null;
        cancelling = false;
        activeCts?.Dispose();
        activeCts = new CancellationTokenSource();
        var ct = activeCts.Token;

        currentStep = SetupStep.Inspecting;
        RenderCurrentStep();

        Task.Run(() =>
        {
            try
            {
                var result = isZip
                    ? AndroidSafImporter.InspectZipUri(activity, uri, workspaceDir, ct)
                    : AndroidSafImporter.InspectFolderUri(activity, uri, workspaceDir, ct);

                activity.RunOnUiThread(() =>
                {
                    currentInspection = result;
                    currentStep = result.IsValid ? SetupStep.ReviewValid : SetupStep.ReviewError;
                    RenderCurrentStep();
                });
            }
            catch (System.OperationCanceledException)
            {
                activity.RunOnUiThread(() =>
                {
                    currentStep = SetupStep.Welcome;
                    RenderCurrentStep();
                });
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("DayframeSetup", $"Inspection failed: {ex}");
                activity.RunOnUiThread(() =>
                {
                    currentInspection = null;
                    transientErrorKey = isZip ? "err_zip_unreadable" : "err_folder_unreadable";
                    transientErrorDetail = null;
                    currentStep = SetupStep.ReviewError;
                    RenderCurrentStep();
                });
            }
        }, ct);
    }

    private void StartImport()
    {
        if (IsBusy || currentInspection == null || !currentInspection.IsValid || !currentInspection.HasEnoughSpace)
            return;

        var snap = currentInspection;
        cancelling = false;
        activeCts?.Dispose();
        activeCts = new CancellationTokenSource();
        var ct = activeCts.Token;

        lastProgress = new SafImportProgress("phase_copying", 0.01f, 0, Math.Max(1, snap.EstimatedBytes));
        currentStep = SetupStep.Importing;
        RenderCurrentStep();

        Task.Run(() =>
        {
            try
            {
                AndroidSafImporter.ExecuteImport(
                    activity,
                    snap,
                    workspaceDir,
                    prog => activity.RunOnUiThread(() =>
                    {
                        lastProgress = prog;
                        UpdateProgressText(prog);
                    }),
                    ct);

                activity.RunOnUiThread(() => onImportCompleted());
            }
            catch (System.OperationCanceledException)
            {
                AndroidSafImporter.CleanupStaleStaging(workspaceDir);
                activity.RunOnUiThread(() =>
                {
                    currentStep = currentInspection != null ? SetupStep.ReviewValid : SetupStep.Welcome;
                    RenderCurrentStep();
                });
            }
            catch (Exception ex)
            {
                Android.Util.Log.Error("DayframeSetup", $"Import failed: {ex}");
                AndroidSafImporter.CleanupStaleStaging(workspaceDir);
                activity.RunOnUiThread(() =>
                {
                    transientErrorKey = ex.Message == "INSUFFICIENT_SPACE" ? "err_space_low" : "err_import_failed";
                    transientErrorDetail = null;
                    currentStep = SetupStep.ReviewError;
                    RenderCurrentStep();
                });
            }
        }, ct);
    }

    private void RenderCurrentStep()
    {
        bodyHost.RemoveAllViews();
        progressTitleView = null;
        progressDetailView = null;
        progressBarView = null;
        cancelBtnView = null;

        switch (currentStep)
        {
            case SetupStep.Welcome:
                stepPillText.Text = Tr("step_1");
                BuildWelcomeView();
                break;
            case SetupStep.Inspecting:
                stepPillText.Text = Tr("step_2_verify");
                BuildProgressOrInspectingView(isImport: false);
                break;
            case SetupStep.ReviewValid:
                stepPillText.Text = Tr("step_2_confirm");
                BuildReviewValidView();
                break;
            case SetupStep.ReviewError:
                stepPillText.Text = Tr("step_2_verify");
                BuildReviewErrorView();
                break;
            case SetupStep.Importing:
                stepPillText.Text = Tr("step_3");
                BuildProgressOrInspectingView(isImport: true);
                break;
        }
    }

    // =========================================================================
    // Screen 1 — Welcome & SAF Source Selection (with Android 11+ subfolder tip)
    // =========================================================================
    private void BuildWelcomeView()
    {
        var split = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        split.SetPadding(Dp(18), Dp(14), Dp(18), Dp(14));
        bodyHost.AddView(split);

        // Left hero column (~30% width)
        var left = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 0.30f)
        };
        left.SetGravity(GravityFlags.Center);
        left.SetPadding(Dp(6), Dp(6), Dp(14), Dp(6));
        split.AddView(left);

        var heroIcon = new ImageView(activity);
        heroIcon.SetImageResource(Resource.Mipmap.ic_launcher_foreground);
        heroIcon.SetScaleType(ImageView.ScaleType.CenterCrop);
        left.AddView(heroIcon, new LinearLayout.LayoutParams(Dp(116), Dp(116)));

        var heroTitle = MakeText(Tr("s1_hero_title"), 14, bold: true, ColGold);
        heroTitle.Gravity = GravityFlags.Center;
        left.AddView(heroTitle, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) });

        var heroSub = MakeText(Tr("s1_hero_sub"), 12, bold: false, ColSoftIvory);
        heroSub.Gravity = GravityFlags.Center;
        left.AddView(heroSub, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) });

        // Vertical hairline divider
        var divider = new View(activity)
        {
            Background = new ColorDrawable(Color.Argb(110, 104, 140, 206)),
            LayoutParameters = new LinearLayout.LayoutParams(Dp(1), ViewGroup.LayoutParams.MatchParent) { TopMargin = Dp(6), BottomMargin = Dp(6) }
        };
        split.AddView(divider);

        // Right interactive column (~70% width)
        var rightScroll = new ScrollView(activity)
        {
            FillViewport = true,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MatchParent, 0.70f)
        };
        split.AddView(rightScroll);

        var right = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical
        };
        right.SetGravity(GravityFlags.CenterVertical);
        right.SetPadding(Dp(20), Dp(4), Dp(6), Dp(4));
        rightScroll.AddView(right, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        right.AddView(MakeText(Tr("s1_title"), 18, bold: true, ColIvory));
        var sub = MakeText(Tr("s1_subtitle"), 12.5f, bold: false, ColSoftIvory);
        right.AddView(sub, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(3), BottomMargin = Dp(10) });

        // Option Card 1: Folder (SAF ACTION_OPEN_DOCUMENT_TREE)
        right.AddView(MakeSourceCard(
            Tr("s1_btn_folder_title"),
            Tr("s1_btn_folder_desc"),
            isPrimary: true,
            isZipIcon: false,
            onClick: onPickFolder),
            new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(8) });

        // Option Card 2: ZIP (SAF ACTION_OPEN_DOCUMENT)
        right.AddView(MakeSourceCard(
            Tr("s1_btn_zip_title"),
            Tr("s1_btn_zip_desc"),
            isPrimary: false,
            isZipIcon: true,
            onClick: onPickZip),
            new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(8) });

        // Android 11+ subfolder guidance tip
        var tip = MakeText(Tr("s1_android11_tip"), 11.5f, bold: false, ColHint);
        right.AddView(tip);
    }

    private LinearLayout MakeSourceCard(string title, string desc, bool isPrimary, bool isZipIcon, Action onClick)
    {
        var card = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRounded(isPrimary ? ColSubCardHi : ColSubCard, isPrimary ? ColGold : ColFrame, Dp(11), Dp(2)),
            Clickable = true
        };
        card.SetGravity(GravityFlags.CenterVertical);
        card.SetPadding(Dp(12), Dp(10), Dp(14), Dp(10));
        card.Click += (_, _) => onClick();

        var badge = new SourceIconBadge(activity, isZipIcon, isPrimary)
        {
            LayoutParameters = new LinearLayout.LayoutParams(Dp(40), Dp(40)) { RightMargin = Dp(12) }
        };
        card.AddView(badge);

        var col = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
        };
        col.AddView(MakeText(title, 14.5f, bold: true, ColIvory));
        col.AddView(MakeText(desc, 12f, bold: false, ColSoftIvory));
        card.AddView(col);
        return card;
    }

    // =========================================================================
    // Screen 2 — Valid Source Review (Packs + Free Space + Save Preservation)
    // =========================================================================
    private void BuildReviewValidView()
    {
        var info = currentInspection!;
        var col = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        col.SetPadding(Dp(16), Dp(12), Dp(16), Dp(12));
        bodyHost.AddView(col);

        // Mint status banner
        var banner = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRounded(ColMintBg, ColMint, Dp(10), Dp(2))
        };
        banner.SetGravity(GravityFlags.CenterVertical);
        banner.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));
        banner.AddView(new StatusCircleBadge(activity, isOk: true), new LinearLayout.LayoutParams(Dp(24), Dp(24)) { RightMargin = Dp(10) });

        var bText = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        string headline = info.DetectedPacks.Count >= 8
            ? string.Format(Tr("s2_valid_complete"), info.DetectedPacks.Count)
            : string.Format(Tr("s2_valid_partial"), info.DetectedPacks.Count);
        bText.AddView(MakeText(headline, 14f, bold: true, ColIvory));
        bText.AddView(MakeText(string.Format(Tr("s2_origin"), info.SourceLabel), 11.5f, bold: false, Color.Rgb(186, 226, 212)));
        banner.AddView(bText);
        col.AddView(banner, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(8) });

        // Middle scrollable section (detected packs + storage bar)
        var scroll = new ScrollView(activity)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        col.AddView(scroll);

        var mid = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        scroll.AddView(mid, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        mid.AddView(MakeText(Tr("s2_detected_header"), 11.5f, bold: true, ColGold),
            new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(6) });

        // 4-column pack chip rows
        int perRow = 4;
        for (int i = 0; i < info.DetectedPacks.Count; i += perRow)
        {
            var row = new LinearLayout(activity) { Orientation = Orientation.Horizontal };
            for (int c = 0; c < perRow; c++)
            {
                int idx = i + c;
                if (idx < info.DetectedPacks.Count)
                {
                    var p = info.DetectedPacks[idx];
                    var name = p.DisplayName == "@pack.base" ? Tr("pack_base") : p.DisplayName;
                    var chip = new LinearLayout(activity)
                    {
                        Orientation = Orientation.Horizontal,
                        Background = MakeRounded(ColSubCardHi, ColFrame, Dp(7), Dp(1))
                    };
                    chip.SetGravity(GravityFlags.CenterVertical);
                    chip.SetPadding(Dp(8), Dp(5), Dp(8), Dp(5));
                    var dot = new View(activity) { Background = MakeRounded(ColMint, ColMint, Dp(5), 0) };
                    chip.AddView(dot, new LinearLayout.LayoutParams(Dp(8), Dp(8)) { RightMargin = Dp(6) });
                    var lbl = MakeText(name, 11.5f, bold: true, ColIvory);
                    lbl.SetSingleLine(true);
                    chip.AddView(lbl);
                    var lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WrapContent, 1f)
                    {
                        RightMargin = c < perRow - 1 ? Dp(6) : 0
                    };
                    row.AddView(chip, lp);
                }
                else
                {
                    row.AddView(new View(activity), new LinearLayout.LayoutParams(0, 1, 1f));
                }
            }
            mid.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(6) });
        }

        // Storage check card
        var storageCard = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            Background = MakeRounded(info.HasEnoughSpace ? ColSubCard : ColErrBg, info.HasEnoughSpace ? ColFrame : ColErr, Dp(9), Dp(1))
        };
        storageCard.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));

        string reqStr = FormatBytes(info.EstimatedBytes);
        string availStr = info.AvailableBytes >= 0 ? FormatBytes(info.AvailableBytes) : "—";
        string storageText = info.HasEnoughSpace
            ? string.Format(Tr("s2_space_ok"), reqStr, availStr)
            : string.Format(Tr("s2_space_low"), FormatBytes(info.RequiredWithMarginBytes), availStr);
        storageCard.AddView(MakeText(storageText, 12f, bold: true, info.HasEnoughSpace ? ColIvory : Color.Rgb(255, 210, 210)));

        float ratio = info.AvailableBytes > 0
            ? Math.Clamp(info.EstimatedBytes / (float)info.AvailableBytes, 0.04f, 1f)
            : 0.25f;
        var bar = new ProgressFillBar(activity, info.HasEnoughSpace ? ColMint : ColErr);
        bar.SetFraction(ratio);
        storageCard.AddView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, Dp(8)) { TopMargin = Dp(5), BottomMargin = Dp(4) });

        if (info.ExistingSavesPreserved)
            storageCard.AddView(MakeText(Tr("s2_saves_preserved"), 11f, bold: false, Color.Rgb(176, 216, 200)));
        else
            storageCard.AddView(MakeText(Tr("s2_original_untouched"), 11f, bold: false, ColHint));

        mid.AddView(storageCard, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) });

        // Footer (Secondary Left | Primary Gold Right)
        var footer = MakeFooter(
            leftLabel: Tr("btn_change_source"),
            leftPrimary: false,
            leftEnabled: true,
            onLeft: () => { currentStep = SetupStep.Welcome; RenderCurrentStep(); },
            rightLabel: Tr("btn_import_play"),
            rightPrimary: true,
            rightEnabled: info.HasEnoughSpace,
            onRight: StartImport);
        col.AddView(footer, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(10) });
    }

    // =========================================================================
    // Screen 2B — Error / Incomplete Source View
    // =========================================================================
    private void BuildReviewErrorView()
    {
        var col = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        col.SetPadding(Dp(16), Dp(12), Dp(16), Dp(12));
        bodyHost.AddView(col);

        var banner = new LinearLayout(activity)
        {
            Orientation = Orientation.Horizontal,
            Background = MakeRounded(ColErrBg, ColErr, Dp(10), Dp(2))
        };
        banner.SetGravity(GravityFlags.CenterVertical);
        banner.SetPadding(Dp(12), Dp(9), Dp(12), Dp(9));
        banner.AddView(new StatusCircleBadge(activity, isOk: false), new LinearLayout.LayoutParams(Dp(24), Dp(24)) { RightMargin = Dp(10) });

        var bText = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        string errHead = transientErrorKey != null ? Tr(transientErrorKey + "_title") : Tr("s2b_err_title");
        string errSub = transientErrorKey != null ? Tr(transientErrorKey + "_desc") : Tr("s2b_err_desc");
        bText.AddView(MakeText(errHead, 14.5f, bold: true, ColIvory));
        bText.AddView(MakeText(errSub, 12f, bold: false, Color.Rgb(248, 200, 200)));
        banner.AddView(bText);
        col.AddView(banner, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(10) });

        var scroll = new ScrollView(activity)
        {
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        col.AddView(scroll);

        var list = new LinearLayout(activity) { Orientation = Orientation.Vertical };
        scroll.AddView(list, new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent));

        if (currentInspection != null)
        {
            list.AddView(MakeText(Tr("s2b_checked_header"), 11.5f, bold: true, ColGold),
                new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(6) });

            foreach (var item in currentInspection.Checks)
            {
                var row = new LinearLayout(activity)
                {
                    Orientation = Orientation.Horizontal,
                    Background = MakeRounded(ColSubCard, item.Ok ? ColMint : ColErr, Dp(8), Dp(1))
                };
                row.SetGravity(GravityFlags.CenterVertical);
                row.SetPadding(Dp(12), Dp(8), Dp(12), Dp(8));
                var dot = new View(activity) { Background = MakeRounded(item.Ok ? ColMint : ColErr, item.Ok ? ColMint : ColErr, Dp(6), 0) };
                row.AddView(dot, new LinearLayout.LayoutParams(Dp(10), Dp(10)) { RightMargin = Dp(10) });

                string line = item.Key switch
                {
                    "check_space_ok" => string.Format(Tr("check_space_ok"), currentInspection.AvailableBytes >= 0 ? FormatBytes(currentInspection.AvailableBytes) : "—"),
                    "check_space_low" => string.Format(Tr("check_space_low"), FormatBytes(currentInspection.RequiredWithMarginBytes), FormatBytes(Math.Max(0, currentInspection.AvailableBytes))),
                    _ => Tr(item.Key)
                };
                row.AddView(MakeText(line, 12.5f, bold: false, ColIvory));
                list.AddView(row, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = Dp(7) });
            }
        }
        else if (!string.IsNullOrWhiteSpace(transientErrorDetail))
        {
            list.AddView(MakeText(transientErrorDetail, 12f, bold: false, ColSoftIvory));
        }

        // Consistent footer hierarchy: Secondary left (Choose .zip) | Primary gold right (Choose another folder)
        var footer = MakeFooter(
            leftLabel: Tr("btn_pick_zip"),
            leftPrimary: false,
            leftEnabled: true,
            onLeft: onPickZip,
            rightLabel: Tr("btn_pick_other_folder"),
            rightPrimary: true,
            rightEnabled: true,
            onRight: onPickFolder);
        col.AddView(footer, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(10) });
    }

    // =========================================================================
    // Screen 3 — Inspecting / Importing Progress (KeepScreenOn active)
    // =========================================================================
    private void BuildProgressOrInspectingView(bool isImport)
    {
        var col = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent)
        };
        col.SetPadding(Dp(20), Dp(12), Dp(20), Dp(12));
        bodyHost.AddView(col);

        var center = new LinearLayout(activity)
        {
            Orientation = Orientation.Vertical,
            LayoutParameters = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, 0, 1f)
        };
        center.SetGravity(GravityFlags.Center);
        col.AddView(center);

        var house = new ImageView(activity);
        house.SetImageResource(Resource.Mipmap.ic_launcher_foreground);
        house.SetScaleType(ImageView.ScaleType.CenterCrop);
        center.AddView(house, new LinearLayout.LayoutParams(Dp(92), Dp(92)));

        progressTitleView = MakeText(Tr(isImport ? "s3_title" : "s2_inspecting_title"), 17f, bold: true, ColIvory);
        progressTitleView.Gravity = GravityFlags.Center;
        center.AddView(progressTitleView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4) });

        progressDetailView = MakeText(Tr(isImport ? "phase_copying" : "s2_inspecting_desc"), 12.5f, bold: false, ColSoftIvory);
        progressDetailView.Gravity = GravityFlags.Center;
        center.AddView(progressDetailView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(4), BottomMargin = Dp(12) });

        progressBarView = new ProgressFillBar(activity, ColGold);
        progressBarView.SetFraction(isImport ? lastProgress.Fraction : 0.25f);
        center.AddView(progressBarView, new LinearLayout.LayoutParams(Dp(460), Dp(14)));

        var note = MakeText(Tr("s3_keep_screen_note"), 11.5f, bold: false, Color.Rgb(174, 214, 198));
        note.Gravity = GravityFlags.Center;
        center.AddView(note, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(10) });

        if (isImport)
            UpdateProgressText(lastProgress);

        // Footer: Cancel on left (consistent slot)
        var footer = new RelativeLayout(activity);
        cancelBtnView = MakeActionButton(cancelling ? Tr("cancelling") : Tr("btn_cancel"), isPrimary: false, enabled: !cancelling, CancelActiveWork);
        var cancelLp = new RelativeLayout.LayoutParams(Dp(150), Dp(38));
        cancelLp.AddRule(LayoutRules.AlignParentLeft);
        footer.AddView(cancelBtnView, cancelLp);
        col.AddView(footer, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { TopMargin = Dp(6) });
    }

    private void UpdateProgressText(SafImportProgress p)
    {
        if (progressBarView != null)
            progressBarView.SetFraction(p.Fraction);
        if (progressDetailView != null)
        {
            int pct = (int)Math.Round(Math.Clamp(p.Fraction, 0f, 1f) * 100);
            string phase = Tr(p.PhaseKey);
            progressDetailView.Text = p.BytesTotal > 0
                ? $"{phase} · {pct}%  ({FormatBytes(p.BytesDone)} / {FormatBytes(p.BytesTotal)})"
                : $"{phase} · {pct}%";
        }
    }

    private RelativeLayout MakeFooter(
        string leftLabel, bool leftPrimary, bool leftEnabled, Action onLeft,
        string rightLabel, bool rightPrimary, bool rightEnabled, Action onRight)
    {
        var row = new RelativeLayout(activity);
        var leftBtn = MakeActionButton(leftLabel, leftPrimary, leftEnabled, onLeft);
        var leftLp = new RelativeLayout.LayoutParams(Dp(196), Dp(38));
        leftLp.AddRule(LayoutRules.AlignParentLeft);
        row.AddView(leftBtn, leftLp);

        var rightBtn = MakeActionButton(rightLabel, rightPrimary, rightEnabled, onRight);
        var rightLp = new RelativeLayout.LayoutParams(Dp(208), Dp(38));
        rightLp.AddRule(LayoutRules.AlignParentRight);
        row.AddView(rightBtn, rightLp);
        return row;
    }

    private TextView MakeActionButton(string label, bool isPrimary, bool enabled, Action onClick)
    {
        var tv = new TextView(activity)
        {
            Text = label,
            Typeface = Typeface.DefaultBold,
            Gravity = GravityFlags.Center,
            Clickable = enabled,
            Enabled = enabled
        };
        tv.SetTextSize(ComplexUnitType.Sp, 13.5f);
        if (!enabled)
        {
            tv.Background = MakeRounded(ColDisabledBg, ColFrame, Dp(9), Dp(1));
            tv.SetTextColor(ColDisabledText);
        }
        else if (isPrimary)
        {
            tv.Background = MakeRounded(ColGold, ColGoldLight, Dp(9), Dp(2));
            tv.SetTextColor(ColNavyText);
        }
        else
        {
            tv.Background = MakeRounded(ColIvory, ColFrame, Dp(9), Dp(2));
            tv.SetTextColor(ColNavyText);
        }
        if (enabled) tv.Click += (_, _) => onClick();
        return tv;
    }

    private TextView MakeText(string text, float sp, bool bold, Color color)
    {
        var tv = new TextView(activity)
        {
            Text = text,
            Typeface = bold ? Typeface.DefaultBold : Typeface.Default
        };
        tv.SetTextSize(ComplexUnitType.Sp, sp);
        tv.SetTextColor(color);
        return tv;
    }

    private static GradientDrawable MakeRounded(Color fill, Color stroke, int radiusPx, int strokePx)
    {
        var gd = new GradientDrawable();
        gd.SetShape(ShapeType.Rectangle);
        gd.SetCornerRadius(radiusPx);
        gd.SetColor(fill);
        if (strokePx > 0) gd.SetStroke(strokePx, stroke);
        return gd;
    }

    private int Dp(int dp) => (int)Math.Round(dp * (Resources?.DisplayMetrics?.Density ?? 2f));

    private static Bitmap? TryLoadEmblem(string workspaceDir)
    {
        try
        {
            var path = System.IO.Path.Combine(workspaceDir, "Content", "uigraphics", "load", "load_emblem.png");
            if (File.Exists(path))
                return BitmapFactory.DecodeFile(path);
        }
        catch { }
        return null;
    }

    private string FormatBytes(long bytes)
    {
        var culture = langTag.Equals("en", StringComparison.OrdinalIgnoreCase)
            ? CultureInfo.InvariantCulture
            : CultureInfo.GetCultureInfo("pt-BR");
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.0", culture) + " GB";
        return Math.Max(1, (int)Math.Round(bytes / (1024.0 * 1024))).ToString(culture) + " MB";
    }

    // =========================================================================
    // Localized strings (pt-BR, en, es) — player-friendly, zero raw filenames
    // =========================================================================
    private string Tr(string key)
    {
        var lang = langTag.ToLowerInvariant();
        if (lang.StartsWith("es")) return StringsEs.TryGetValue(key, out var es) ? es : key;
        if (lang.StartsWith("en")) return StringsEn.TryGetValue(key, out var en) ? en : key;
        return StringsPt.TryGetValue(key, out var pt) ? pt : key;
    }

    private static readonly Dictionary<string, string> StringsPt = new()
    {
        ["step_1"] = "PASSO 1 DE 3 · INÍCIO",
        ["step_2_confirm"] = "PASSO 2 DE 3 · CONFIRMAR",
        ["step_2_verify"] = "PASSO 2 DE 3 · VERIFICAÇÃO",
        ["step_3"] = "PASSO 3 DE 3 · IMPORTANDO",
        ["s1_hero_title"] = "Sua cópia, no celular",
        ["s1_hero_sub"] = "Os arquivos originais nunca são alterados.\nSem conta, sem PC.",
        ["s1_title"] = "Importar arquivos do The Sims 1",
        ["s1_subtitle"] = "Escolha onde está sua cópia legítima do jogo neste aparelho:",
        ["s1_btn_folder_title"] = "Escolher pasta do jogo",
        ["s1_btn_folder_desc"] = "Pasta instalada ou mídia original no aparelho",
        ["s1_btn_zip_title"] = "Escolher arquivo compactado (.zip)",
        ["s1_btn_zip_desc"] = "Pacote único da instalação ou da coleção completa",
        ["s1_android11_tip"] = "Dica (Android 11+): selecione uma subpasta (ex.: Downloads/The Sims) — o Android não permite escolher a raiz de Downloads diretamente. Um .zip em Downloads funciona normalmente.",
        ["s2_inspecting_title"] = "Analisando arquivos selecionados...",
        ["s2_inspecting_desc"] = "Verificando dados do jogo e expansões disponíveis...",
        ["s2_valid_complete"] = "Cópia válida encontrada — Coleção Completa ({0} pacotes)",
        ["s2_valid_partial"] = "Cópia válida encontrada ({0} pacote(s) detectado(s))",
        ["s2_origin"] = "Origem selecionada: {0}",
        ["s2_detected_header"] = "CONTEÚDO DETECTADO",
        ["pack_base"] = "Jogo Base",
        ["s2_space_ok"] = "Espaço no aparelho:  Necessário {0}  ·  Disponível {1}",
        ["s2_space_low"] = "Espaço insuficiente:  Necessário {0} (com margem)  ·  Disponível {1}",
        ["s2_saves_preserved"] = "Jogos salvos existentes no aparelho serão preservados automaticamente.",
        ["s2_original_untouched"] = "Seus arquivos originais permanecem intactos; a cópia fica isolada no app.",
        ["s2b_err_title"] = "Pasta incompleta ou incorreta",
        ["s2b_err_desc"] = "Faltam arquivos essenciais do jogo na origem escolhida.",
        ["s2b_checked_header"] = "O QUE FOI VERIFICADO",
        ["check_base_ok"] = "Dados principais do jogo — encontrados (OK)",
        ["check_base_missing"] = "Dados principais do jogo (objetos, paredes e pisos) — não encontrados",
        ["check_neigh_ok"] = "Bairro inicial — encontrado (OK)",
        ["check_neigh_missing"] = "Bairro inicial — não encontrado",
        ["check_space_ok"] = "Espaço livre no aparelho — {0} disponíveis (OK)",
        ["check_space_low"] = "Espaço insuficiente — precisa de {0}, disponíveis {1}",
        ["err_zip_unreadable_title"] = "Não foi possível ler o arquivo .zip",
        ["err_zip_unreadable_desc"] = "Copie o arquivo .zip para o armazenamento local (ex.: Downloads) e tente novamente.",
        ["err_folder_unreadable_title"] = "Não foi possível ler a pasta selecionada",
        ["err_folder_unreadable_desc"] = "Escolha uma subpasta com os arquivos do jogo (ex.: Downloads/The Sims).",
        ["err_space_low_title"] = "Espaço livre insuficiente",
        ["err_space_low_desc"] = "Libere espaço no armazenamento interno e tente importar novamente.",
        ["err_import_failed_title"] = "A importação não pôde ser concluída",
        ["err_import_failed_desc"] = "Os arquivos temporários foram limpos com segurança. Verifique a origem e tente novamente.",
        ["s3_title"] = "Preparando sua cópia do jogo...",
        ["phase_copying"] = "Copiando arquivos do jogo",
        ["phase_neighborhoods"] = "Preparando bairros",
        ["phase_verifying"] = "Verificando instalação",
        ["phase_done"] = "Concluído! Abrindo o jogo...",
        ["s3_keep_screen_note"] = "A tela permanece ligada durante a importação · Ao concluir, o jogo abre direto.",
        ["btn_change_source"] = "Trocar origem",
        ["btn_import_play"] = "Importar e jogar",
        ["btn_pick_zip"] = "Escolher arquivo .zip",
        ["btn_pick_other_folder"] = "Escolher outra pasta",
        ["btn_cancel"] = "Cancelar",
        ["cancelling"] = "Cancelando..."
    };

    private static readonly Dictionary<string, string> StringsEn = new()
    {
        ["step_1"] = "STEP 1 OF 3 · START",
        ["step_2_confirm"] = "STEP 2 OF 3 · CONFIRM",
        ["step_2_verify"] = "STEP 2 OF 3 · CHECK",
        ["step_3"] = "STEP 3 OF 3 · IMPORTING",
        ["s1_hero_title"] = "Your copy, on mobile",
        ["s1_hero_sub"] = "Your original files are never modified.\nNo account, no PC needed.",
        ["s1_title"] = "Import The Sims 1 files",
        ["s1_subtitle"] = "Choose where your legitimate copy of the game is stored on this device:",
        ["s1_btn_folder_title"] = "Choose game folder",
        ["s1_btn_folder_desc"] = "Installed game folder or original media on this device",
        ["s1_btn_zip_title"] = "Choose archive (.zip)",
        ["s1_btn_zip_desc"] = "Single zip package of the installation or complete collection",
        ["s1_android11_tip"] = "Tip (Android 11+): select a subfolder (e.g., Downloads/The Sims) — Android blocks picking the Downloads root directly. Picking a .zip inside Downloads works normally.",
        ["s2_inspecting_title"] = "Checking selected files...",
        ["s2_inspecting_desc"] = "Verifying game data and available expansions...",
        ["s2_valid_complete"] = "Valid copy found — Complete Collection ({0} packs)",
        ["s2_valid_partial"] = "Valid copy found ({0} pack(s) detected)",
        ["s2_origin"] = "Selected source: {0}",
        ["s2_detected_header"] = "DETECTED CONTENT",
        ["pack_base"] = "Base Game",
        ["s2_space_ok"] = "Device storage:  Required {0}  ·  Available {1}",
        ["s2_space_low"] = "Not enough storage:  Required {0} (with margin)  ·  Available {1}",
        ["s2_saves_preserved"] = "Your existing saved games on this device will be preserved automatically.",
        ["s2_original_untouched"] = "Your original files remain untouched; the copy is isolated inside the app.",
        ["s2b_err_title"] = "Incomplete or invalid folder",
        ["s2b_err_desc"] = "Essential game files are missing from the selected source.",
        ["s2b_checked_header"] = "VERIFICATION DETAILS",
        ["check_base_ok"] = "Core game data — found (OK)",
        ["check_base_missing"] = "Core game data (objects, walls, and floors) — not found",
        ["check_neigh_ok"] = "Starting neighborhood — found (OK)",
        ["check_neigh_missing"] = "Starting neighborhood — not found",
        ["check_space_ok"] = "Free device storage — {0} available (OK)",
        ["check_space_low"] = "Not enough free storage — needs {0}, available {1}",
        ["err_zip_unreadable_title"] = "Could not read the .zip file",
        ["err_zip_unreadable_desc"] = "Copy the .zip archive to local storage (e.g., Downloads) and try again.",
        ["err_folder_unreadable_title"] = "Could not read the selected folder",
        ["err_folder_unreadable_desc"] = "Pick a subfolder containing your game files (e.g., Downloads/The Sims).",
        ["err_space_low_title"] = "Insufficient free space",
        ["err_space_low_desc"] = "Free up internal storage space and try importing again.",
        ["err_import_failed_title"] = "Import could not be completed",
        ["err_import_failed_desc"] = "Temporary files were cleaned up safely. Check your source and try again.",
        ["s3_title"] = "Preparing your copy of the game...",
        ["phase_copying"] = "Copying game files",
        ["phase_neighborhoods"] = "Preparing neighborhoods",
        ["phase_verifying"] = "Verifying installation",
        ["phase_done"] = "Ready! Launching game...",
        ["s3_keep_screen_note"] = "Screen stays awake during import · The game opens automatically when done.",
        ["btn_change_source"] = "Change source",
        ["btn_import_play"] = "Import & play",
        ["btn_pick_zip"] = "Choose .zip file",
        ["btn_pick_other_folder"] = "Choose another folder",
        ["btn_cancel"] = "Cancel",
        ["cancelling"] = "Cancelling..."
    };

    private static readonly Dictionary<string, string> StringsEs = new()
    {
        ["step_1"] = "PASO 1 DE 3 · INICIO",
        ["step_2_confirm"] = "PASO 2 DE 3 · CONFIRMAR",
        ["step_2_verify"] = "PASO 2 DE 3 · VERIFICACIÓN",
        ["step_3"] = "PASO 3 DE 3 · IMPORTANDO",
        ["s1_hero_title"] = "Tu copia, en el móvil",
        ["s1_hero_sub"] = "Los archivos originales nunca se modifican.\nSin cuenta, sin PC.",
        ["s1_title"] = "Importar archivos de Los Sims 1",
        ["s1_subtitle"] = "Elige dónde está tu copia legítima del juego en este dispositivo:",
        ["s1_btn_folder_title"] = "Elegir carpeta del juego",
        ["s1_btn_folder_desc"] = "Carpeta instalada o copia original en el dispositivo",
        ["s1_btn_zip_title"] = "Elegir archivo comprimido (.zip)",
        ["s1_btn_zip_desc"] = "Paquete único de la instalación o la colección completa",
        ["s1_android11_tip"] = "Consejo (Android 11+): elige una subcarpeta (ej.: Downloads/The Sims) — Android bloquea seleccionar la raíz de Downloads directamente. Un .zip en Downloads funciona normal.",
        ["s2_inspecting_title"] = "Analizando archivos seleccionados...",
        ["s2_inspecting_desc"] = "Verificando datos del juego y expansiones disponibles...",
        ["s2_valid_complete"] = "Copia válida encontrada — Colección Completa ({0} paquetes)",
        ["s2_valid_partial"] = "Copia válida encontrada ({0} paquete(s) detectado(s))",
        ["s2_origin"] = "Origen seleccionado: {0}",
        ["s2_detected_header"] = "CONTENIDO DETECTADO",
        ["pack_base"] = "Juego Base",
        ["s2_space_ok"] = "Espacio en el dispositivo:  Necesario {0}  ·  Disponible {1}",
        ["s2_space_low"] = "Espacio insuficiente:  Necesario {0} (con margen)  ·  Disponible {1}",
        ["s2_saves_preserved"] = "Tus partidas guardadas existentes en el dispositivo se conservarán automáticamente.",
        ["s2_original_untouched"] = "Tus archivos originales quedan intactos; la copia se aísla dentro de la app.",
        ["s2b_err_title"] = "Carpeta incompleta o incorrecta",
        ["s2b_err_desc"] = "Faltan archivos esenciales del juego en el origen seleccionado.",
        ["s2b_checked_header"] = "LO QUE SE VERIFICÓ",
        ["check_base_ok"] = "Datos principales del juego — encontrados (OK)",
        ["check_base_missing"] = "Datos principales del juego (objetos, paredes y suelos) — no encontrados",
        ["check_neigh_ok"] = "Barrio inicial — encontrado (OK)",
        ["check_neigh_missing"] = "Barrio inicial — no encontrado",
        ["check_space_ok"] = "Espacio libre en el dispositivo — {0} disponibles (OK)",
        ["check_space_low"] = "Espacio insuficiente — necesita {0}, disponibles {1}",
        ["err_zip_unreadable_title"] = "No se pudo leer el archivo .zip",
        ["err_zip_unreadable_desc"] = "Copia el archivo .zip al almacenamiento local (ej.: Downloads) e inténtalo de nuevo.",
        ["err_folder_unreadable_title"] = "No se pudo leer la carpeta seleccionada",
        ["err_folder_unreadable_desc"] = "Elige una subcarpeta con los archivos del juego (ej.: Downloads/The Sims).",
        ["err_space_low_title"] = "Espacio libre insuficiente",
        ["err_space_low_desc"] = "Libera espacio en el almacenamiento interno e intenta importar de nuevo.",
        ["err_import_failed_title"] = "No se pudo completar la importación",
        ["err_import_failed_desc"] = "Los archivos temporales se limpiaron con seguridad. Revisa el origen e inténtalo de nuevo.",
        ["s3_title"] = "Preparando tu copia del juego...",
        ["phase_copying"] = "Copiando archivos del juego",
        ["phase_neighborhoods"] = "Preparando barrios",
        ["phase_verifying"] = "Verificando instalación",
        ["phase_done"] = "¡Listo! Abriendo el juego...",
        ["s3_keep_screen_note"] = "La pantalla permanece encendida durante la importación · Al terminar, el juego se abre directo.",
        ["btn_change_source"] = "Cambiar origen",
        ["btn_import_play"] = "Importar y jugar",
        ["btn_pick_zip"] = "Elegir archivo .zip",
        ["btn_pick_other_folder"] = "Elegir otra carpeta",
        ["btn_cancel"] = "Cancelar",
        ["cancelling"] = "Cancelando..."
    };

    // =========================================================================
    // Custom lightweight vector Drawables/Views (exact Blueprint style)
    // =========================================================================
    private sealed class BlueprintGridDrawable : Drawable
    {
        private readonly Paint bgPaint = new() { Color = ColNavy };
        private readonly Paint gridPaint = new() { Color = Color.Argb(52, 104, 140, 206), StrokeWidth = 2f };
        private readonly Paint vigPaint = new() { AntiAlias = true };
        private int lastW, lastH;

        public override int Opacity => (int)Format.Opaque;
        public override void SetAlpha(int alpha) { }
        public override void SetColorFilter(ColorFilter? colorFilter) { }

        public override void Draw(Canvas canvas)
        {
            var b = Bounds;
            if (b.Width() <= 0 || b.Height() <= 0) return;
            canvas.DrawRect(b, bgPaint);

            if (lastW != b.Width() || lastH != b.Height())
            {
                lastW = b.Width();
                lastH = b.Height();
                float radius = MathF.Sqrt(lastW * lastW + lastH * lastH) * 0.55f;
                vigPaint.SetShader(new RadialGradient(
                    lastW * 0.5f, lastH * 0.5f, Math.Max(1f, radius),
                    [Color.Transparent, Color.Argb(96, ColNavyDeep.R, ColNavyDeep.G, ColNavyDeep.B)],
                    [0.35f, 1.0f],
                    Shader.TileMode.Clamp!));
            }
            canvas.DrawRect(b, vigPaint);

            float step = Math.Max(36f, Math.Min(b.Width(), b.Height()) / 14f);
            for (float x = step * 0.5f; x < b.Width(); x += step)
                canvas.DrawLine(x, 0, x, b.Height(), gridPaint);
            for (float y = step * 0.5f; y < b.Height(); y += step)
                canvas.DrawLine(0, y, b.Width(), y, gridPaint);
        }
    }

    private sealed class StatusCircleBadge : View
    {
        private readonly bool isOk;
        private readonly Paint fillPaint;
        private readonly Paint strokePaint;

        public StatusCircleBadge(Context ctx, bool isOk) : base(ctx)
        {
            this.isOk = isOk;
            fillPaint = new Paint { AntiAlias = true, Color = isOk ? ColMint : ColErr };
            strokePaint = new Paint
            {
                AntiAlias = true,
                Color = ColNavyText,
                StrokeCap = Paint.Cap.Round,
                StrokeJoin = Paint.Join.Round
            };
            strokePaint.SetStyle(Paint.Style.Stroke);
        }

        protected override void OnDraw(Canvas canvas)
        {
            float w = Width, h = Height;
            float r = Math.Min(w, h) * 0.48f;
            float cx = w * 0.5f, cy = h * 0.5f;
            canvas.DrawCircle(cx, cy, r, fillPaint);
            strokePaint.StrokeWidth = Math.Max(3f, r * 0.22f);

            if (isOk)
            {
                using var path = new Android.Graphics.Path();
                path.MoveTo(cx - r * 0.42f, cy + r * 0.04f);
                path.LineTo(cx - r * 0.12f, cy + r * 0.34f);
                path.LineTo(cx + r * 0.46f, cy - r * 0.30f);
                canvas.DrawPath(path, strokePaint);
            }
            else
            {
                canvas.DrawLine(cx, cy - r * 0.40f, cx, cy + r * 0.10f, strokePaint);
                using var dotPaint = new Paint { AntiAlias = true, Color = ColNavyText };
                canvas.DrawCircle(cx, cy + r * 0.38f, Math.Max(2f, r * 0.12f), dotPaint);
            }
        }
    }

    private sealed class SourceIconBadge : View
    {
        private readonly bool isZip;
        private readonly bool isPrimary;

        public SourceIconBadge(Context ctx, bool isZip, bool isPrimary) : base(ctx)
        {
            this.isZip = isZip;
            this.isPrimary = isPrimary;
        }

        protected override void OnDraw(Canvas canvas)
        {
            float w = Width, h = Height;
            using var bg = new Paint { AntiAlias = true, Color = isPrimary ? ColGold : ColIvory };
            canvas.DrawRoundRect(0, 0, w, h, w * 0.22f, w * 0.22f, bg);

            using var fg = new Paint { AntiAlias = true, Color = ColNavyText };
            if (!isZip)
            {
                using var p = new Android.Graphics.Path();
                p.MoveTo(w * 0.22f, h * 0.30f);
                p.LineTo(w * 0.44f, h * 0.30f);
                p.LineTo(w * 0.52f, h * 0.39f);
                p.LineTo(w * 0.78f, h * 0.39f);
                p.LineTo(w * 0.78f, h * 0.72f);
                p.LineTo(w * 0.22f, h * 0.72f);
                p.Close();
                canvas.DrawPath(p, fg);
            }
            else
            {
                fg.SetStyle(Paint.Style.Stroke);
                fg.StrokeWidth = Math.Max(3f, w * 0.07f);
                canvas.DrawRoundRect(w * 0.28f, h * 0.22f, w * 0.72f, h * 0.78f, w * 0.08f, w * 0.08f, fg);
                using var txt = new Paint { AntiAlias = true, Color = ColNavyText, TextSize = h * 0.36f, TextAlign = Paint.Align.Center };
                txt.SetTypeface(Typeface.DefaultBold);
                canvas.DrawText("Z", w * 0.5f, h * 0.62f, txt);
            }
        }
    }

    private sealed class ProgressFillBar : View
    {
        private float fraction;
        private readonly Paint trackPaint = new() { AntiAlias = true, Color = ColNavyDeep };
        private readonly Paint borderPaint = new() { AntiAlias = true, Color = ColFrame };
        private readonly Paint fillPaint;

        public ProgressFillBar(Context ctx, Color fillColor) : base(ctx)
        {
            borderPaint.SetStyle(Paint.Style.Stroke);
            borderPaint.StrokeWidth = 2f;
            fillPaint = new Paint { AntiAlias = true, Color = fillColor };
        }

        public void SetFraction(float f)
        {
            fraction = Math.Clamp(f, 0f, 1f);
            Invalidate();
        }

        protected override void OnDraw(Canvas canvas)
        {
            float w = Width, h = Height;
            float r = h * 0.5f;
            canvas.DrawRoundRect(1, 1, w - 1, h - 1, r, r, trackPaint);
            float fw = Math.Max(h, (w - 4) * fraction);
            if (fraction > 0.001f)
                canvas.DrawRoundRect(2, 2, Math.Min(w - 2, 2 + fw), h - 2, r, r, fillPaint);
            canvas.DrawRoundRect(1, 1, w - 1, h - 1, r, r, borderPaint);
        }
    }
}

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

    private static readonly (string Tag, string NativeName, string ShortCode)[] AllLanguages =
    [
        ("pt-BR", "Português", "PT-BR"),
        ("en", "English", "EN"),
        ("es", "Español", "ES"),
        ("fr", "Français", "FR"),
        ("de", "Deutsch", "DE"),
        ("it", "Italiano", "IT"),
        ("nl", "Nederlands", "NL"),
        ("da", "Dansk", "DA"),
        ("sv", "Svenska", "SV"),
        ("no", "Norsk", "NO"),
        ("fi", "Suomi", "FI"),
        ("pl", "Polski", "PL")
    ];

    private readonly LinearLayout rootColumn;
    private readonly TextView stepPillText;
    private readonly TextView languageButton;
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

        // Shared Blueprint Header (brand plaque left | step pill center | compact language selector right)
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

        // Right: one compact pill opens the complete language list, avoiding header overflow.
        languageButton = new TextView(activity)
        {
            Typeface = Typeface.DefaultBold,
            Gravity = GravityFlags.Center,
            Background = MakeRounded(ColCardDark, ColFrame, Dp(11), Dp(1)),
            Clickable = true
        };
        languageButton.SetTextSize(ComplexUnitType.Sp, 11);
        languageButton.SetTextColor(ColSoftIvory);
        languageButton.SetSingleLine(true);
        languageButton.Ellipsize = Android.Text.TextUtils.TruncateAt.End;
        languageButton.SetMaxWidth(Dp(112));
        languageButton.SetPadding(Dp(10), Dp(5), Dp(10), Dp(5));
        languageButton.Click += (_, _) => ShowLanguageDialog();
        var langLp = new RelativeLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent);
        langLp.AddRule(LayoutRules.AlignParentRight);
        langLp.AddRule(LayoutRules.CenterVertical);
        header.AddView(languageButton, langLp);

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

    private void ShowLanguageDialog()
    {
        var nativeNames = Array.ConvertAll(AllLanguages, option => option.NativeName);
        // The managed-handler SetItems overload is typed to return a nullable Builder (binding quirk: it always
        // returns the same instance), so the fluent chain is avoided; each call is a statement on the builder.
        var builder = new AlertDialog.Builder(activity);
        builder.SetTitle(Tr("language_dialog_title"));
        builder.SetItems(nativeNames, (_, e) => SelectLanguage(AllLanguages[e.Which].Tag));
        builder.Show();
    }

    private void UpdateLanguagePills()
    {
        var index = Array.FindIndex(AllLanguages, option =>
            string.Equals(option.Tag, langTag, StringComparison.OrdinalIgnoreCase));
        var current = AllLanguages[index >= 0 ? index : 0];
        languageButton.Text = $"{current.NativeName} ▾";
        languageButton.ContentDescription = $"{Tr("language_dialog_title")}: {current.NativeName}";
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
    // Localized strings for all languages exposed by the selector.
    // =========================================================================
    private string Tr(string key)
    {
        var lang = langTag.ToLowerInvariant();
        if (lang.StartsWith("en")) return StringsEn.TryGetValue(key, out var en) ? en : key;
        if (lang.StartsWith("es")) return StringsEs.TryGetValue(key, out var es) ? es : key;
        if (lang.StartsWith("fr")) return StringsFr.TryGetValue(key, out var fr) ? fr : key;
        if (lang.StartsWith("de")) return StringsDe.TryGetValue(key, out var de) ? de : key;
        if (lang.StartsWith("it")) return StringsIt.TryGetValue(key, out var it) ? it : key;
        if (lang.StartsWith("nl")) return StringsNl.TryGetValue(key, out var nl) ? nl : key;
        if (lang.StartsWith("da")) return StringsDa.TryGetValue(key, out var da) ? da : key;
        if (lang.StartsWith("sv")) return StringsSv.TryGetValue(key, out var sv) ? sv : key;
        if (lang.StartsWith("no")) return StringsNo.TryGetValue(key, out var no) ? no : key;
        if (lang.StartsWith("fi")) return StringsFi.TryGetValue(key, out var fi) ? fi : key;
        if (lang.StartsWith("pl")) return StringsPl.TryGetValue(key, out var pl) ? pl : key;
        return StringsPt.TryGetValue(key, out var pt) ? pt : key;
    }

    private static readonly Dictionary<string, string> StringsPt = new()
    {
        ["language_dialog_title"] = "Idioma",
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
        ["language_dialog_title"] = "Language",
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
        ["language_dialog_title"] = "Idioma",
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

    private static readonly Dictionary<string, string> StringsFr = new()
    {
        ["language_dialog_title"] = "Langue",
        ["step_1"] = "ÉTAPE 1 SUR 3 · DÉBUT",
        ["step_2_confirm"] = "ÉTAPE 2 SUR 3 · CONFIRMER",
        ["step_2_verify"] = "ÉTAPE 2 SUR 3 · VÉRIFICATION",
        ["step_3"] = "ÉTAPE 3 SUR 3 · IMPORTATION",
        ["s1_hero_title"] = "Votre copie, sur mobile",
        ["s1_hero_sub"] = "Vos fichiers d’origine ne sont jamais modifiés.\nAucun compte, aucun PC requis.",
        ["s1_title"] = "Importer les fichiers des Sims 1",
        ["s1_subtitle"] = "Choisissez où se trouve votre copie légitime du jeu sur cet appareil :",
        ["s1_btn_folder_title"] = "Choisir le dossier du jeu",
        ["s1_btn_folder_desc"] = "Dossier du jeu installé ou support d’origine sur cet appareil",
        ["s1_btn_zip_title"] = "Choisir une archive (.zip)",
        ["s1_btn_zip_desc"] = "Archive unique de l’installation ou de la collection complète",
        ["s1_android11_tip"] = "Conseil (Android 11+) : sélectionnez un sous-dossier (ex. : Downloads/The Sims) — Android ne permet pas de sélectionner directement la racine de Downloads. Une archive .zip dans Downloads fonctionne normalement.",
        ["s2_inspecting_title"] = "Analyse des fichiers sélectionnés...",
        ["s2_inspecting_desc"] = "Vérification des données du jeu et des extensions disponibles...",
        ["s2_valid_complete"] = "Copie valide trouvée — Collection complète ({0} packs)",
        ["s2_valid_partial"] = "Copie valide trouvée ({0} pack(s) détecté(s))",
        ["s2_origin"] = "Source sélectionnée : {0}",
        ["s2_detected_header"] = "CONTENU DÉTECTÉ",
        ["pack_base"] = "Jeu de base",
        ["s2_space_ok"] = "Stockage de l’appareil :  Requis {0}  ·  Disponible {1}",
        ["s2_space_low"] = "Stockage insuffisant :  Requis {0} (marge incluse)  ·  Disponible {1}",
        ["s2_saves_preserved"] = "Vos parties sauvegardées existantes sur cet appareil seront automatiquement préservées.",
        ["s2_original_untouched"] = "Vos fichiers d’origine restent intacts ; la copie est isolée dans l’application.",
        ["s2b_err_title"] = "Dossier incomplet ou incorrect",
        ["s2b_err_desc"] = "Des fichiers essentiels du jeu sont absents de la source sélectionnée.",
        ["s2b_checked_header"] = "ÉLÉMENTS VÉRIFIÉS",
        ["check_base_ok"] = "Données principales du jeu — trouvées (OK)",
        ["check_base_missing"] = "Données principales du jeu (objets, murs et sols) — introuvables",
        ["check_neigh_ok"] = "Quartier de départ — trouvé (OK)",
        ["check_neigh_missing"] = "Quartier de départ — introuvable",
        ["check_space_ok"] = "Espace libre sur l’appareil — {0} disponibles (OK)",
        ["check_space_low"] = "Espace libre insuffisant — {0} requis, {1} disponibles",
        ["err_zip_unreadable_title"] = "Impossible de lire le fichier .zip",
        ["err_zip_unreadable_desc"] = "Copiez l’archive .zip sur le stockage local (ex. : Downloads), puis réessayez.",
        ["err_folder_unreadable_title"] = "Impossible de lire le dossier sélectionné",
        ["err_folder_unreadable_desc"] = "Choisissez un sous-dossier contenant les fichiers du jeu (ex. : Downloads/The Sims).",
        ["err_space_low_title"] = "Espace libre insuffisant",
        ["err_space_low_desc"] = "Libérez de l’espace sur le stockage interne, puis relancez l’importation.",
        ["err_import_failed_title"] = "L’importation n’a pas pu être terminée",
        ["err_import_failed_desc"] = "Les fichiers temporaires ont été nettoyés en toute sécurité. Vérifiez la source et réessayez.",
        ["s3_title"] = "Préparation de votre copie du jeu...",
        ["phase_copying"] = "Copie des fichiers du jeu",
        ["phase_neighborhoods"] = "Préparation des quartiers",
        ["phase_verifying"] = "Vérification de l’installation",
        ["phase_done"] = "Terminé ! Ouverture du jeu...",
        ["s3_keep_screen_note"] = "L’écran reste allumé pendant l’importation · Le jeu s’ouvre automatiquement à la fin.",
        ["btn_change_source"] = "Changer de source",
        ["btn_import_play"] = "Importer et jouer",
        ["btn_pick_zip"] = "Choisir un fichier .zip",
        ["btn_pick_other_folder"] = "Choisir un autre dossier",
        ["btn_cancel"] = "Annuler",
        ["cancelling"] = "Annulation..."
    };

    private static readonly Dictionary<string, string> StringsDe = new()
    {
        ["language_dialog_title"] = "Sprache",
        ["step_1"] = "SCHRITT 1 VON 3 · START",
        ["step_2_confirm"] = "SCHRITT 2 VON 3 · BESTÄTIGEN",
        ["step_2_verify"] = "SCHRITT 2 VON 3 · PRÜFUNG",
        ["step_3"] = "SCHRITT 3 VON 3 · IMPORTIEREN",
        ["s1_hero_title"] = "Deine Kopie, auf dem Smartphone",
        ["s1_hero_sub"] = "Deine Originaldateien werden niemals verändert.\nKein Konto, kein PC erforderlich.",
        ["s1_title"] = "The Sims 1-Dateien importieren",
        ["s1_subtitle"] = "Wähle aus, wo sich deine rechtmäßige Kopie des Spiels auf diesem Gerät befindet:",
        ["s1_btn_folder_title"] = "Spielordner auswählen",
        ["s1_btn_folder_desc"] = "Installierter Spielordner oder Originaldatenträger auf diesem Gerät",
        ["s1_btn_zip_title"] = "Archiv (.zip) auswählen",
        ["s1_btn_zip_desc"] = "Ein ZIP-Archiv der Installation oder der Complete Collection",
        ["s1_android11_tip"] = "Tipp (Android 11+): Wähle einen Unterordner (z. B. Downloads/The Sims) — Android erlaubt die direkte Auswahl des Downloads-Stammordners nicht. Eine .zip-Datei in Downloads funktioniert normal.",
        ["s2_inspecting_title"] = "Ausgewählte Dateien werden geprüft...",
        ["s2_inspecting_desc"] = "Spieldaten und verfügbare Erweiterungen werden überprüft...",
        ["s2_valid_complete"] = "Gültige Kopie gefunden — Complete Collection ({0} Pakete)",
        ["s2_valid_partial"] = "Gültige Kopie gefunden ({0} Paket(e) erkannt)",
        ["s2_origin"] = "Ausgewählte Quelle: {0}",
        ["s2_detected_header"] = "ERKANNTER INHALT",
        ["pack_base"] = "Basisspiel",
        ["s2_space_ok"] = "Gerätespeicher:  Benötigt {0}  ·  Verfügbar {1}",
        ["s2_space_low"] = "Nicht genügend Speicherplatz:  Benötigt {0} (mit Reserve)  ·  Verfügbar {1}",
        ["s2_saves_preserved"] = "Vorhandene Spielstände auf diesem Gerät werden automatisch beibehalten.",
        ["s2_original_untouched"] = "Deine Originaldateien bleiben unverändert; die Kopie ist in der App isoliert.",
        ["s2b_err_title"] = "Unvollständiger oder ungültiger Ordner",
        ["s2b_err_desc"] = "In der ausgewählten Quelle fehlen wichtige Spieldateien.",
        ["s2b_checked_header"] = "PRÜFDETAILS",
        ["check_base_ok"] = "Zentrale Spieldaten — gefunden (OK)",
        ["check_base_missing"] = "Zentrale Spieldaten (Objekte, Wände und Böden) — nicht gefunden",
        ["check_neigh_ok"] = "Startnachbarschaft — gefunden (OK)",
        ["check_neigh_missing"] = "Startnachbarschaft — nicht gefunden",
        ["check_space_ok"] = "Freier Gerätespeicher — {0} verfügbar (OK)",
        ["check_space_low"] = "Nicht genügend freier Speicher — {0} benötigt, {1} verfügbar",
        ["err_zip_unreadable_title"] = "Die .zip-Datei konnte nicht gelesen werden",
        ["err_zip_unreadable_desc"] = "Kopiere das ZIP-Archiv in den lokalen Speicher (z. B. Downloads) und versuche es erneut.",
        ["err_folder_unreadable_title"] = "Der ausgewählte Ordner konnte nicht gelesen werden",
        ["err_folder_unreadable_desc"] = "Wähle einen Unterordner mit den Spieldateien (z. B. Downloads/The Sims).",
        ["err_space_low_title"] = "Nicht genügend freier Speicherplatz",
        ["err_space_low_desc"] = "Gib internen Speicherplatz frei und versuche den Import erneut.",
        ["err_import_failed_title"] = "Der Import konnte nicht abgeschlossen werden",
        ["err_import_failed_desc"] = "Temporäre Dateien wurden sicher entfernt. Überprüfe die Quelle und versuche es erneut.",
        ["s3_title"] = "Deine Spielkopie wird vorbereitet...",
        ["phase_copying"] = "Spieldateien werden kopiert",
        ["phase_neighborhoods"] = "Nachbarschaften werden vorbereitet",
        ["phase_verifying"] = "Installation wird überprüft",
        ["phase_done"] = "Fertig! Das Spiel wird gestartet...",
        ["s3_keep_screen_note"] = "Der Bildschirm bleibt während des Imports aktiv · Das Spiel öffnet sich automatisch, wenn der Import abgeschlossen ist.",
        ["btn_change_source"] = "Quelle ändern",
        ["btn_import_play"] = "Importieren und spielen",
        ["btn_pick_zip"] = ".zip-Datei auswählen",
        ["btn_pick_other_folder"] = "Anderen Ordner auswählen",
        ["btn_cancel"] = "Abbrechen",
        ["cancelling"] = "Wird abgebrochen..."
    };

    private static readonly Dictionary<string, string> StringsIt = new()
    {
        ["language_dialog_title"] = "Lingua",
        ["step_1"] = "PASSO 1 DI 3 · INIZIO",
        ["step_2_confirm"] = "PASSO 2 DI 3 · CONFERMA",
        ["step_2_verify"] = "PASSO 2 DI 3 · VERIFICA",
        ["step_3"] = "PASSO 3 DI 3 · IMPORTAZIONE",
        ["s1_hero_title"] = "La tua copia, sul cellulare",
        ["s1_hero_sub"] = "I file originali non vengono mai modificati.\nNessun account, nessun PC.",
        ["s1_title"] = "Importa i file di The Sims 1",
        ["s1_subtitle"] = "Scegli dove si trova la tua copia legittima del gioco su questo dispositivo:",
        ["s1_btn_folder_title"] = "Scegli la cartella del gioco",
        ["s1_btn_folder_desc"] = "Cartella del gioco installato o supporto originale sul dispositivo",
        ["s1_btn_zip_title"] = "Scegli un archivio (.zip)",
        ["s1_btn_zip_desc"] = "Unico pacchetto ZIP dell'installazione o della collezione completa",
        ["s1_android11_tip"] = "Suggerimento (Android 11+): scegli una sottocartella (ad es. Downloads/The Sims) — Android non consente di selezionare direttamente la cartella principale Downloads. Un file .zip in Downloads funziona normalmente.",
        ["s2_inspecting_title"] = "Analisi dei file selezionati...",
        ["s2_inspecting_desc"] = "Verifica dei dati di gioco e delle espansioni disponibili...",
        ["s2_valid_complete"] = "Copia valida trovata — Collezione completa ({0} pacchetti)",
        ["s2_valid_partial"] = "Copia valida trovata ({0} pacchetto/i rilevato/i)",
        ["s2_origin"] = "Fonte selezionata: {0}",
        ["s2_detected_header"] = "CONTENUTO RILEVATO",
        ["pack_base"] = "Gioco base",
        ["s2_space_ok"] = "Spazio sul dispositivo:  Necessari {0}  ·  Disponibili {1}",
        ["s2_space_low"] = "Spazio insufficiente:  Necessari {0} (con margine)  ·  Disponibili {1}",
        ["s2_saves_preserved"] = "I salvataggi esistenti su questo dispositivo verranno conservati automaticamente.",
        ["s2_original_untouched"] = "I tuoi file originali restano intatti; la copia è isolata nell'app.",
        ["s2b_err_title"] = "Cartella incompleta o non valida",
        ["s2b_err_desc"] = "Nella fonte selezionata mancano file essenziali del gioco.",
        ["s2b_checked_header"] = "ELEMENTI VERIFICATI",
        ["check_base_ok"] = "Dati principali del gioco — trovati (OK)",
        ["check_base_missing"] = "Dati principali del gioco (oggetti, pareti e pavimenti) — non trovati",
        ["check_neigh_ok"] = "Quartiere iniziale — trovato (OK)",
        ["check_neigh_missing"] = "Quartiere iniziale — non trovato",
        ["check_space_ok"] = "Spazio libero sul dispositivo — {0} disponibili (OK)",
        ["check_space_low"] = "Spazio libero insufficiente — necessari {0}, disponibili {1}",
        ["err_zip_unreadable_title"] = "Impossibile leggere il file .zip",
        ["err_zip_unreadable_desc"] = "Copia l'archivio .zip nella memoria locale (ad es. Downloads) e riprova.",
        ["err_folder_unreadable_title"] = "Impossibile leggere la cartella selezionata",
        ["err_folder_unreadable_desc"] = "Scegli una sottocartella contenente i file del gioco (ad es. Downloads/The Sims).",
        ["err_space_low_title"] = "Spazio libero insufficiente",
        ["err_space_low_desc"] = "Libera spazio nella memoria interna e prova di nuovo a importare.",
        ["err_import_failed_title"] = "Impossibile completare l'importazione",
        ["err_import_failed_desc"] = "I file temporanei sono stati eliminati in modo sicuro. Controlla la fonte e riprova.",
        ["s3_title"] = "Preparazione della tua copia del gioco...",
        ["phase_copying"] = "Copia dei file di gioco",
        ["phase_neighborhoods"] = "Preparazione dei quartieri",
        ["phase_verifying"] = "Verifica dell'installazione",
        ["phase_done"] = "Fatto! Apertura del gioco...",
        ["s3_keep_screen_note"] = "Lo schermo resta acceso durante l'importazione · Al termine, il gioco si apre automaticamente.",
        ["btn_change_source"] = "Cambia fonte",
        ["btn_import_play"] = "Importa e gioca",
        ["btn_pick_zip"] = "Scegli file .zip",
        ["btn_pick_other_folder"] = "Scegli un'altra cartella",
        ["btn_cancel"] = "Annulla",
        ["cancelling"] = "Annullamento..."
    };

    private static readonly Dictionary<string, string> StringsNl = new()
    {
        ["language_dialog_title"] = "Taal",
        ["step_1"] = "STAP 1 VAN 3 · START",
        ["step_2_confirm"] = "STAP 2 VAN 3 · BEVESTIGEN",
        ["step_2_verify"] = "STAP 2 VAN 3 · CONTROLE",
        ["step_3"] = "STAP 3 VAN 3 · IMPORTEREN",
        ["s1_hero_title"] = "Jouw kopie, op je mobiel",
        ["s1_hero_sub"] = "Je originele bestanden worden nooit gewijzigd.\nGeen account, geen pc nodig.",
        ["s1_title"] = "The Sims 1-bestanden importeren",
        ["s1_subtitle"] = "Kies waar jouw legitieme kopie van het spel op dit apparaat is opgeslagen:",
        ["s1_btn_folder_title"] = "Spelmap kiezen",
        ["s1_btn_folder_desc"] = "Geïnstalleerde spelmap of originele media op dit apparaat",
        ["s1_btn_zip_title"] = "Archief (.zip) kiezen",
        ["s1_btn_zip_desc"] = "Eén zip-pakket van de installatie of de complete collectie",
        ["s1_android11_tip"] = "Tip (Android 11+): selecteer een submap (bijv. Downloads/The Sims) — Android staat niet toe dat je de hoofdmap Downloads rechtstreeks kiest. Een .zip-bestand in Downloads werkt normaal.",
        ["s2_inspecting_title"] = "Geselecteerde bestanden controleren...",
        ["s2_inspecting_desc"] = "Spelgegevens en beschikbare uitbreidingen verifiëren...",
        ["s2_valid_complete"] = "Geldige kopie gevonden — Complete Collection ({0} pakketten)",
        ["s2_valid_partial"] = "Geldige kopie gevonden ({0} pakket(ten) gedetecteerd)",
        ["s2_origin"] = "Geselecteerde bron: {0}",
        ["s2_detected_header"] = "GEDETECTEERDE INHOUD",
        ["pack_base"] = "Basisspel",
        ["s2_space_ok"] = "Opslag op apparaat:  Vereist {0}  ·  Beschikbaar {1}",
        ["s2_space_low"] = "Onvoldoende opslagruimte:  Vereist {0} (met marge)  ·  Beschikbaar {1}",
        ["s2_saves_preserved"] = "Bestaande opgeslagen spellen op dit apparaat worden automatisch bewaard.",
        ["s2_original_untouched"] = "Je originele bestanden blijven ongewijzigd; de kopie is geïsoleerd in de app.",
        ["s2b_err_title"] = "Onvolledige of ongeldige map",
        ["s2b_err_desc"] = "Er ontbreken essentiële spelbestanden in de geselecteerde bron.",
        ["s2b_checked_header"] = "CONTROLEDETAILS",
        ["check_base_ok"] = "Belangrijkste spelgegevens — gevonden (OK)",
        ["check_base_missing"] = "Belangrijkste spelgegevens (objecten, muren en vloeren) — niet gevonden",
        ["check_neigh_ok"] = "Startbuurt — gevonden (OK)",
        ["check_neigh_missing"] = "Startbuurt — niet gevonden",
        ["check_space_ok"] = "Vrije opslag op apparaat — {0} beschikbaar (OK)",
        ["check_space_low"] = "Onvoldoende vrije opslag — {0} vereist, {1} beschikbaar",
        ["err_zip_unreadable_title"] = "Kan het .zip-bestand niet lezen",
        ["err_zip_unreadable_desc"] = "Kopieer het .zip-archief naar lokale opslag (bijv. Downloads) en probeer het opnieuw.",
        ["err_folder_unreadable_title"] = "Kan de geselecteerde map niet lezen",
        ["err_folder_unreadable_desc"] = "Kies een submap met de spelbestanden (bijv. Downloads/The Sims).",
        ["err_space_low_title"] = "Onvoldoende vrije ruimte",
        ["err_space_low_desc"] = "Maak ruimte vrij in de interne opslag en probeer opnieuw te importeren.",
        ["err_import_failed_title"] = "Het importeren kon niet worden voltooid",
        ["err_import_failed_desc"] = "Tijdelijke bestanden zijn veilig opgeruimd. Controleer de bron en probeer het opnieuw.",
        ["s3_title"] = "Jouw kopie van het spel voorbereiden...",
        ["phase_copying"] = "Spelbestanden kopiëren",
        ["phase_neighborhoods"] = "Buurten voorbereiden",
        ["phase_verifying"] = "Installatie verifiëren",
        ["phase_done"] = "Klaar! Het spel wordt geopend...",
        ["s3_keep_screen_note"] = "Het scherm blijft aan tijdens het importeren · Het spel wordt automatisch geopend wanneer dit klaar is.",
        ["btn_change_source"] = "Bron wijzigen",
        ["btn_import_play"] = "Importeren en spelen",
        ["btn_pick_zip"] = ".zip-bestand kiezen",
        ["btn_pick_other_folder"] = "Andere map kiezen",
        ["btn_cancel"] = "Annuleren",
        ["cancelling"] = "Bezig met annuleren..."
    };

    private static readonly Dictionary<string, string> StringsDa = new()
    {
        ["language_dialog_title"] = "Sprog",
        ["step_1"] = "TRIN 1 AF 3 · START",
        ["step_2_confirm"] = "TRIN 2 AF 3 · BEKRÆFT",
        ["step_2_verify"] = "TRIN 2 AF 3 · KONTROL",
        ["step_3"] = "TRIN 3 AF 3 · IMPORTERER",
        ["s1_hero_title"] = "Din kopi, på mobilen",
        ["s1_hero_sub"] = "Dine originale filer ændres aldrig.\nIngen konto, ingen pc nødvendig.",
        ["s1_title"] = "Importér filer fra The Sims 1",
        ["s1_subtitle"] = "Vælg, hvor din lovlige kopi af spillet er gemt på denne enhed:",
        ["s1_btn_folder_title"] = "Vælg spilmappe",
        ["s1_btn_folder_desc"] = "Installeret spilmappe eller originalt medie på denne enhed",
        ["s1_btn_zip_title"] = "Vælg arkiv (.zip)",
        ["s1_btn_zip_desc"] = "Én zip-pakke med installationen eller hele samlingen",
        ["s1_android11_tip"] = "Tip (Android 11+): vælg en undermappe (f.eks. Downloads/The Sims) — Android tillader ikke, at du vælger roden af Downloads direkte. En .zip-fil i Downloads fungerer normalt.",
        ["s2_inspecting_title"] = "Kontrollerer valgte filer...",
        ["s2_inspecting_desc"] = "Kontrollerer spildata og tilgængelige udvidelser...",
        ["s2_valid_complete"] = "Gyldig kopi fundet — Complete Collection ({0} pakker)",
        ["s2_valid_partial"] = "Gyldig kopi fundet ({0} pakke(r) registreret)",
        ["s2_origin"] = "Valgt kilde: {0}",
        ["s2_detected_header"] = "REGISTRERET INDHOLD",
        ["pack_base"] = "Grundspil",
        ["s2_space_ok"] = "Lagerplads på enheden:  Krævet {0}  ·  Tilgængelig {1}",
        ["s2_space_low"] = "Ikke nok lagerplads:  Krævet {0} (med margen)  ·  Tilgængelig {1}",
        ["s2_saves_preserved"] = "Dine eksisterende gemte spil på denne enhed bevares automatisk.",
        ["s2_original_untouched"] = "Dine originale filer forbliver uændrede; kopien er isoleret i appen.",
        ["s2b_err_title"] = "Ufuldstændig eller ugyldig mappe",
        ["s2b_err_desc"] = "Der mangler vigtige spilfiler i den valgte kilde.",
        ["s2b_checked_header"] = "KONTROLDETALJER",
        ["check_base_ok"] = "Vigtigste spildata — fundet (OK)",
        ["check_base_missing"] = "Vigtigste spildata (objekter, vægge og gulve) — ikke fundet",
        ["check_neigh_ok"] = "Startkvarter — fundet (OK)",
        ["check_neigh_missing"] = "Startkvarter — ikke fundet",
        ["check_space_ok"] = "Ledig plads på enheden — {0} tilgængelig (OK)",
        ["check_space_low"] = "Ikke nok ledig plads — {0} påkrævet, {1} tilgængelig",
        ["err_zip_unreadable_title"] = "Kunne ikke læse .zip-filen",
        ["err_zip_unreadable_desc"] = "Kopiér .zip-arkivet til lokal lagring (f.eks. Downloads), og prøv igen.",
        ["err_folder_unreadable_title"] = "Kunne ikke læse den valgte mappe",
        ["err_folder_unreadable_desc"] = "Vælg en undermappe med spilfilerne (f.eks. Downloads/The Sims).",
        ["err_space_low_title"] = "Ikke nok ledig plads",
        ["err_space_low_desc"] = "Frigør plads på den interne lagring, og prøv at importere igen.",
        ["err_import_failed_title"] = "Importen kunne ikke gennemføres",
        ["err_import_failed_desc"] = "Midlertidige filer blev fjernet sikkert. Kontrollér kilden, og prøv igen.",
        ["s3_title"] = "Forbereder din kopi af spillet...",
        ["phase_copying"] = "Kopierer spilfiler",
        ["phase_neighborhoods"] = "Forbereder kvarterer",
        ["phase_verifying"] = "Kontrollerer installationen",
        ["phase_done"] = "Færdig! Spillet åbnes...",
        ["s3_keep_screen_note"] = "Skærmen forbliver tændt under importen · Spillet åbnes automatisk, når importen er færdig.",
        ["btn_change_source"] = "Skift kilde",
        ["btn_import_play"] = "Importér og spil",
        ["btn_pick_zip"] = "Vælg .zip-fil",
        ["btn_pick_other_folder"] = "Vælg en anden mappe",
        ["btn_cancel"] = "Annullér",
        ["cancelling"] = "Annullerer..."
    };

    private static readonly Dictionary<string, string> StringsSv = new()
    {
        ["language_dialog_title"] = "Språk",
        ["step_1"] = "STEG 1 AV 3 · START",
        ["step_2_confirm"] = "STEG 2 AV 3 · BEKRÄFTA",
        ["step_2_verify"] = "STEG 2 AV 3 · KONTROLL",
        ["step_3"] = "STEG 3 AV 3 · IMPORTERAR",
        ["s1_hero_title"] = "Din kopia, på mobilen",
        ["s1_hero_sub"] = "Dina originalfiler ändras aldrig.\nInget konto, ingen dator behövs.",
        ["s1_title"] = "Importera filer från The Sims 1",
        ["s1_subtitle"] = "Välj var din lagliga kopia av spelet finns på den här enheten:",
        ["s1_btn_folder_title"] = "Välj spelmapp",
        ["s1_btn_folder_desc"] = "Installerad spelmapp eller originalmedia på den här enheten",
        ["s1_btn_zip_title"] = "Välj arkiv (.zip)",
        ["s1_btn_zip_desc"] = "Ett zip-paket med installationen eller hela samlingen",
        ["s1_android11_tip"] = "Tips (Android 11+): välj en undermapp (t.ex. Downloads/The Sims) — Android tillåter inte att du väljer roten i Downloads direkt. En .zip-fil i Downloads fungerar som vanligt.",
        ["s2_inspecting_title"] = "Kontrollerar valda filer...",
        ["s2_inspecting_desc"] = "Verifierar speldata och tillgängliga expansioner...",
        ["s2_valid_complete"] = "Giltig kopia hittades — Complete Collection ({0} paket)",
        ["s2_valid_partial"] = "Giltig kopia hittades ({0} paket identifierade)",
        ["s2_origin"] = "Vald källa: {0}",
        ["s2_detected_header"] = "IDENTIFIERAT INNEHÅLL",
        ["pack_base"] = "Grundspel",
        ["s2_space_ok"] = "Enhetslagring:  Krävs {0}  ·  Tillgängligt {1}",
        ["s2_space_low"] = "Otillräckligt lagringsutrymme:  Krävs {0} (med marginal)  ·  Tillgängligt {1}",
        ["s2_saves_preserved"] = "Dina befintliga sparade spel på den här enheten bevaras automatiskt.",
        ["s2_original_untouched"] = "Dina originalfiler förblir orörda; kopian isoleras i appen.",
        ["s2b_err_title"] = "Ofullständig eller ogiltig mapp",
        ["s2b_err_desc"] = "Viktiga spelfiler saknas i den valda källan.",
        ["s2b_checked_header"] = "KONTROLLDETALJER",
        ["check_base_ok"] = "Centrala speldata — hittades (OK)",
        ["check_base_missing"] = "Centrala speldata (objekt, väggar och golv) — hittades inte",
        ["check_neigh_ok"] = "Startgrannskap — hittades (OK)",
        ["check_neigh_missing"] = "Startgrannskap — hittades inte",
        ["check_space_ok"] = "Ledigt utrymme på enheten — {0} tillgängligt (OK)",
        ["check_space_low"] = "Otillräckligt ledigt utrymme — {0} krävs, {1} tillgängligt",
        ["err_zip_unreadable_title"] = "Det gick inte att läsa .zip-filen",
        ["err_zip_unreadable_desc"] = "Kopiera .zip-arkivet till lokal lagring (t.ex. Downloads) och försök igen.",
        ["err_folder_unreadable_title"] = "Det gick inte att läsa den valda mappen",
        ["err_folder_unreadable_desc"] = "Välj en undermapp som innehåller spelfilerna (t.ex. Downloads/The Sims).",
        ["err_space_low_title"] = "Otillräckligt ledigt utrymme",
        ["err_space_low_desc"] = "Frigör utrymme i den interna lagringen och försök importera igen.",
        ["err_import_failed_title"] = "Importen kunde inte slutföras",
        ["err_import_failed_desc"] = "Temporära filer rensades säkert. Kontrollera källan och försök igen.",
        ["s3_title"] = "Förbereder din kopia av spelet...",
        ["phase_copying"] = "Kopierar spelfiler",
        ["phase_neighborhoods"] = "Förbereder grannskap",
        ["phase_verifying"] = "Verifierar installationen",
        ["phase_done"] = "Klart! Spelet öppnas...",
        ["s3_keep_screen_note"] = "Skärmen hålls tänd under importen · Spelet öppnas automatiskt när det är klart.",
        ["btn_change_source"] = "Byt källa",
        ["btn_import_play"] = "Importera och spela",
        ["btn_pick_zip"] = "Välj .zip-fil",
        ["btn_pick_other_folder"] = "Välj en annan mapp",
        ["btn_cancel"] = "Avbryt",
        ["cancelling"] = "Avbryter..."
    };

    private static readonly Dictionary<string, string> StringsNo = new()
    {
        ["language_dialog_title"] = "Språk",
        ["step_1"] = "TRINN 1 AV 3 · START",
        ["step_2_confirm"] = "TRINN 2 AV 3 · BEKREFT",
        ["step_2_verify"] = "TRINN 2 AV 3 · KONTROLL",
        ["step_3"] = "TRINN 3 AV 3 · IMPORTERER",
        ["s1_hero_title"] = "Din kopi, på mobilen",
        ["s1_hero_sub"] = "De originale filene dine endres aldri.\nIngen konto, ingen PC nødvendig.",
        ["s1_title"] = "Importer filer fra The Sims 1",
        ["s1_subtitle"] = "Velg hvor den lovlige kopien din av spillet er lagret på denne enheten:",
        ["s1_btn_folder_title"] = "Velg spillmappe",
        ["s1_btn_folder_desc"] = "Installert spillmappe eller originalt medium på denne enheten",
        ["s1_btn_zip_title"] = "Velg arkiv (.zip)",
        ["s1_btn_zip_desc"] = "Én zip-pakke med installasjonen eller hele samlingen",
        ["s1_android11_tip"] = "Tips (Android 11+): velg en undermappe (f.eks. Downloads/The Sims) — Android lar deg ikke velge roten i Downloads direkte. En .zip-fil i Downloads fungerer som vanlig.",
        ["s2_inspecting_title"] = "Kontrollerer valgte filer...",
        ["s2_inspecting_desc"] = "Kontrollerer spilldata og tilgjengelige utvidelser...",
        ["s2_valid_complete"] = "Gyldig kopi funnet — Complete Collection ({0} pakker)",
        ["s2_valid_partial"] = "Gyldig kopi funnet ({0} pakke(r) registrert)",
        ["s2_origin"] = "Valgt kilde: {0}",
        ["s2_detected_header"] = "REGISTRERT INNHOLD",
        ["pack_base"] = "Grunnspill",
        ["s2_space_ok"] = "Lagring på enheten:  Kreves {0}  ·  Tilgjengelig {1}",
        ["s2_space_low"] = "Ikke nok lagringsplass:  Kreves {0} (med margin)  ·  Tilgjengelig {1}",
        ["s2_saves_preserved"] = "Eksisterende lagrede spill på denne enheten beholdes automatisk.",
        ["s2_original_untouched"] = "De originale filene dine forblir urørte; kopien er isolert i appen.",
        ["s2b_err_title"] = "Ufullstendig eller ugyldig mappe",
        ["s2b_err_desc"] = "Viktige spillfiler mangler i den valgte kilden.",
        ["s2b_checked_header"] = "KONTROLLDETALJER",
        ["check_base_ok"] = "Sentrale spilldata — funnet (OK)",
        ["check_base_missing"] = "Sentrale spilldata (objekter, vegger og gulv) — ikke funnet",
        ["check_neigh_ok"] = "Startnabolag — funnet (OK)",
        ["check_neigh_missing"] = "Startnabolag — ikke funnet",
        ["check_space_ok"] = "Ledig plass på enheten — {0} tilgjengelig (OK)",
        ["check_space_low"] = "Ikke nok ledig plass — {0} kreves, {1} tilgjengelig",
        ["err_zip_unreadable_title"] = "Kunne ikke lese .zip-filen",
        ["err_zip_unreadable_desc"] = "Kopier .zip-arkivet til lokal lagring (f.eks. Downloads), og prøv igjen.",
        ["err_folder_unreadable_title"] = "Kunne ikke lese den valgte mappen",
        ["err_folder_unreadable_desc"] = "Velg en undermappe som inneholder spillfilene (f.eks. Downloads/The Sims).",
        ["err_space_low_title"] = "Ikke nok ledig plass",
        ["err_space_low_desc"] = "Frigjør plass i internlagringen, og prøv å importere på nytt.",
        ["err_import_failed_title"] = "Importen kunne ikke fullføres",
        ["err_import_failed_desc"] = "Midlertidige filer ble slettet på en sikker måte. Kontroller kilden, og prøv igjen.",
        ["s3_title"] = "Gjør klar kopien din av spillet...",
        ["phase_copying"] = "Kopierer spillfiler",
        ["phase_neighborhoods"] = "Gjør klar nabolag",
        ["phase_verifying"] = "Kontrollerer installasjonen",
        ["phase_done"] = "Ferdig! Spillet åpnes...",
        ["s3_keep_screen_note"] = "Skjermen holdes på under importen · Spillet åpnes automatisk når det er ferdig.",
        ["btn_change_source"] = "Bytt kilde",
        ["btn_import_play"] = "Importer og spill",
        ["btn_pick_zip"] = "Velg .zip-fil",
        ["btn_pick_other_folder"] = "Velg en annen mappe",
        ["btn_cancel"] = "Avbryt",
        ["cancelling"] = "Avbryter..."
    };

    private static readonly Dictionary<string, string> StringsFi = new()
    {
        ["language_dialog_title"] = "Kieli",
        ["step_1"] = "VAIHE 1/3 · ALOITUS",
        ["step_2_confirm"] = "VAIHE 2/3 · VAHVISTUS",
        ["step_2_verify"] = "VAIHE 2/3 · TARKISTUS",
        ["step_3"] = "VAIHE 3/3 · TUONTI",
        ["s1_hero_title"] = "Pelikopiosi puhelimessa",
        ["s1_hero_sub"] = "Alkuperäisiä tiedostojasi ei koskaan muuteta.\nEi tiliä, ei tietokonetta.",
        ["s1_title"] = "Tuo The Sims 1 -tiedostot",
        ["s1_subtitle"] = "Valitse, missä laillinen pelikopiosi sijaitsee tällä laitteella:",
        ["s1_btn_folder_title"] = "Valitse pelikansio",
        ["s1_btn_folder_desc"] = "Asennettu pelikansio tai alkuperäinen tallennusväline tällä laitteella",
        ["s1_btn_zip_title"] = "Valitse arkisto (.zip)",
        ["s1_btn_zip_desc"] = "Yksi zip-paketti, joka sisältää asennuksen tai koko kokoelman",
        ["s1_android11_tip"] = "Vinkki (Android 11+): valitse alikansio (esim. Downloads/The Sims) — Android ei salli Downloads-pääkansion valitsemista suoraan. Downloads-kansiossa oleva .zip-tiedosto toimii normaalisti.",
        ["s2_inspecting_title"] = "Tarkistetaan valittuja tiedostoja...",
        ["s2_inspecting_desc"] = "Varmennetaan pelin tiedostoja ja saatavilla olevia laajennuksia...",
        ["s2_valid_complete"] = "Kelvollinen kopio löytyi — Complete Collection ({0} pakettia)",
        ["s2_valid_partial"] = "Kelvollinen kopio löytyi ({0} pakettia havaittu)",
        ["s2_origin"] = "Valittu lähde: {0}",
        ["s2_detected_header"] = "HAVAITTU SISÄLTÖ",
        ["pack_base"] = "Peruspeli",
        ["s2_space_ok"] = "Laitteen tallennustila:  Tarvitaan {0}  ·  Käytettävissä {1}",
        ["s2_space_low"] = "Tallennustila ei riitä:  Tarvitaan {0} (varauksen kanssa)  ·  Käytettävissä {1}",
        ["s2_saves_preserved"] = "Laitteella olevat aiemmat tallennukset säilytetään automaattisesti.",
        ["s2_original_untouched"] = "Alkuperäiset tiedostosi pysyvät koskemattomina; kopio on eristetty sovelluksen sisään.",
        ["s2b_err_title"] = "Kansio on epätäydellinen tai virheellinen",
        ["s2b_err_desc"] = "Valitusta lähteestä puuttuu olennaisia pelitiedostoja.",
        ["s2b_checked_header"] = "TARKISTUKSEN TIEDOT",
        ["check_base_ok"] = "Pelin päätiedot — löytyivät (OK)",
        ["check_base_missing"] = "Pelin päätiedot (esineet, seinät ja lattiat) — ei löytynyt",
        ["check_neigh_ok"] = "Aloitusnaapurusto — löytyi (OK)",
        ["check_neigh_missing"] = "Aloitusnaapurusto — ei löytynyt",
        ["check_space_ok"] = "Vapaa tallennustila laitteella — {0} käytettävissä (OK)",
        ["check_space_low"] = "Vapaa tila ei riitä — tarvitaan {0}, käytettävissä {1}",
        ["err_zip_unreadable_title"] = ".zip-tiedostoa ei voitu lukea",
        ["err_zip_unreadable_desc"] = "Kopioi .zip-arkisto paikalliseen tallennustilaan (esim. Downloads) ja yritä uudelleen.",
        ["err_folder_unreadable_title"] = "Valittua kansiota ei voitu lukea",
        ["err_folder_unreadable_desc"] = "Valitse alikansio, jossa on pelitiedostot (esim. Downloads/The Sims).",
        ["err_space_low_title"] = "Vapaata tilaa ei ole tarpeeksi",
        ["err_space_low_desc"] = "Vapauta sisäistä tallennustilaa ja yritä tuontia uudelleen.",
        ["err_import_failed_title"] = "Tuontia ei voitu suorittaa loppuun",
        ["err_import_failed_desc"] = "Väliaikaistiedostot poistettiin turvallisesti. Tarkista lähde ja yritä uudelleen.",
        ["s3_title"] = "Valmistellaan pelikopiotasi...",
        ["phase_copying"] = "Kopioidaan pelitiedostoja",
        ["phase_neighborhoods"] = "Valmistellaan naapurustoja",
        ["phase_verifying"] = "Varmennetaan asennusta",
        ["phase_done"] = "Valmis! Peli avautuu...",
        ["s3_keep_screen_note"] = "Näyttö pysyy päällä tuonnin ajan · Peli avautuu automaattisesti, kun tuonti on valmis.",
        ["btn_change_source"] = "Vaihda lähdettä",
        ["btn_import_play"] = "Tuo ja pelaa",
        ["btn_pick_zip"] = "Valitse .zip-tiedosto",
        ["btn_pick_other_folder"] = "Valitse toinen kansio",
        ["btn_cancel"] = "Peruuta",
        ["cancelling"] = "Peruutetaan..."
    };

    private static readonly Dictionary<string, string> StringsPl = new()
    {
        ["language_dialog_title"] = "Język",
        ["step_1"] = "KROK 1 Z 3 · POCZĄTEK",
        ["step_2_confirm"] = "KROK 2 Z 3 · POTWIERDZENIE",
        ["step_2_verify"] = "KROK 2 Z 3 · WERYFIKACJA",
        ["step_3"] = "KROK 3 Z 3 · IMPORTOWANIE",
        ["s1_hero_title"] = "Twoja kopia na telefonie",
        ["s1_hero_sub"] = "Oryginalne pliki nigdy nie są modyfikowane.\nBez konta i komputera.",
        ["s1_title"] = "Importuj pliki The Sims 1",
        ["s1_subtitle"] = "Wybierz, gdzie na tym urządzeniu znajduje się Twoja legalna kopia gry:",
        ["s1_btn_folder_title"] = "Wybierz folder gry",
        ["s1_btn_folder_desc"] = "Folder zainstalowanej gry lub oryginalny nośnik na tym urządzeniu",
        ["s1_btn_zip_title"] = "Wybierz archiwum (.zip)",
        ["s1_btn_zip_desc"] = "Pojedynczy pakiet ZIP instalacji lub pełnej kolekcji",
        ["s1_android11_tip"] = "Wskazówka (Android 11+): wybierz podfolder (np. Downloads/The Sims) — Android nie pozwala bezpośrednio wybrać katalogu głównego Downloads. Plik .zip w Downloads działa normalnie.",
        ["s2_inspecting_title"] = "Sprawdzanie wybranych plików...",
        ["s2_inspecting_desc"] = "Weryfikowanie danych gry i dostępnych dodatków...",
        ["s2_valid_complete"] = "Znaleziono prawidłową kopię — Complete Collection (pakiety: {0})",
        ["s2_valid_partial"] = "Znaleziono prawidłową kopię (wykryte pakiety: {0})",
        ["s2_origin"] = "Wybrane źródło: {0}",
        ["s2_detected_header"] = "WYKRYTA ZAWARTOŚĆ",
        ["pack_base"] = "Gra podstawowa",
        ["s2_space_ok"] = "Pamięć urządzenia:  Wymagane {0}  ·  Dostępne {1}",
        ["s2_space_low"] = "Za mało miejsca:  Wymagane {0} (z zapasem)  ·  Dostępne {1}",
        ["s2_saves_preserved"] = "Istniejące zapisy gier na tym urządzeniu zostaną automatycznie zachowane.",
        ["s2_original_untouched"] = "Twoje oryginalne pliki pozostają nienaruszone, a kopia jest odizolowana w aplikacji.",
        ["s2b_err_title"] = "Folder jest niekompletny lub nieprawidłowy",
        ["s2b_err_desc"] = "W wybranym źródle brakuje niezbędnych plików gry.",
        ["s2b_checked_header"] = "SZCZEGÓŁY WERYFIKACJI",
        ["check_base_ok"] = "Podstawowe dane gry — znaleziono (OK)",
        ["check_base_missing"] = "Podstawowe dane gry (obiekty, ściany i podłogi) — nie znaleziono",
        ["check_neigh_ok"] = "Początkowa dzielnica — znaleziono (OK)",
        ["check_neigh_missing"] = "Początkowa dzielnica — nie znaleziono",
        ["check_space_ok"] = "Wolna pamięć urządzenia — dostępne: {0} (OK)",
        ["check_space_low"] = "Za mało wolnego miejsca — wymagane: {0}, dostępne: {1}",
        ["err_zip_unreadable_title"] = "Nie można odczytać pliku .zip",
        ["err_zip_unreadable_desc"] = "Skopiuj archiwum .zip do pamięci lokalnej (np. Downloads) i spróbuj ponownie.",
        ["err_folder_unreadable_title"] = "Nie można odczytać wybranego folderu",
        ["err_folder_unreadable_desc"] = "Wybierz podfolder zawierający pliki gry (np. Downloads/The Sims).",
        ["err_space_low_title"] = "Za mało wolnego miejsca",
        ["err_space_low_desc"] = "Zwolnij miejsce w pamięci wewnętrznej i spróbuj zaimportować ponownie.",
        ["err_import_failed_title"] = "Nie udało się ukończyć importu",
        ["err_import_failed_desc"] = "Pliki tymczasowe zostały bezpiecznie usunięte. Sprawdź źródło i spróbuj ponownie.",
        ["s3_title"] = "Przygotowywanie Twojej kopii gry...",
        ["phase_copying"] = "Kopiowanie plików gry",
        ["phase_neighborhoods"] = "Przygotowywanie dzielnic",
        ["phase_verifying"] = "Weryfikowanie instalacji",
        ["phase_done"] = "Gotowe! Uruchamianie gry...",
        ["s3_keep_screen_note"] = "Ekran pozostaje włączony podczas importu · Po zakończeniu gra otworzy się automatycznie.",
        ["btn_change_source"] = "Zmień źródło",
        ["btn_import_play"] = "Importuj i graj",
        ["btn_pick_zip"] = "Wybierz plik .zip",
        ["btn_pick_other_folder"] = "Wybierz inny folder",
        ["btn_cancel"] = "Anuluj",
        ["cancelling"] = "Anulowanie..."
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

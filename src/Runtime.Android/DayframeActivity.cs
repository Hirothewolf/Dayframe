using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using Microsoft.Xna.Framework;
using RuntimeLab.Storage;
using RuntimeLab.UI;

namespace RuntimeLab.AndroidHost;

[Activity(
    Name = "org.dayframe.lsr.DayframeActivity",
    Label = "@string/app_name",
    MainLauncher = true,
    Exported = true,
    Icon = "@mipmap/ic_launcher",
    RoundIcon = "@mipmap/ic_launcher_round",
    Theme = "@style/Theme.Dayframe",
    AlwaysRetainTaskState = true,
    LaunchMode = LaunchMode.SingleInstance,
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.Keyboard | ConfigChanges.KeyboardHidden | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.UiMode | ConfigChanges.Density)]
public sealed class DayframeActivity : AndroidGameActivity
{
    private const int RequestCodePickFolder = 4101;
    private const int RequestCodePickZip = 4102;

    private IDayframeAndroidHostGame? game;
    private View? gameView;
    private AndroidImeBridge? imeBridge;
    private AndroidSetupOverlay? setupOverlay;
    private readonly AndroidRunReport report = new();

    /// <summary>
    /// SPEC-BETA2: the hidden IME commit target attached next to the game view; null until the game launches
    /// (or when the view hierarchy is not a content frame). The soft-keyboard handler and the game's per-frame
    /// text drain both go through it.
    /// </summary>
    internal AndroidImeBridge? ImeBridge => imeBridge;

    private string externalWorkspace = "";
    private string diagnosticsDir = "";
    private bool smokeMode;
    private bool hwDepthMode;
    private bool gameLaunched;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);

        Window?.AddFlags(WindowManagerFlags.Fullscreen | WindowManagerFlags.KeepScreenOn);
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && Window?.Attributes != null)
        {
            Window.Attributes.LayoutInDisplayCutoutMode = LayoutInDisplayCutoutMode.ShortEdges;
        }

        report.DeviceModel = $"{Build.Manufacturer} {Build.Model}".Trim();
        report.DeviceHardware = $"{Build.Hardware} ({Build.Board} / {Build.Device})".Trim();
        report.AndroidRelease = Build.VERSION.Release ?? "";
        report.SdkInt = (int)Build.VERSION.SdkInt;

        smokeMode = Intent?.GetBooleanExtra("smoke", false) ?? false;
        hwDepthMode = Intent?.GetBooleanExtra("hw_depth", false) ?? false;

        var externalDiag = GetExternalFilesDir("diagnostics")?.AbsolutePath;
        diagnosticsDir = !string.IsNullOrWhiteSpace(externalDiag)
            ? externalDiag
            : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Personal), "diagnostics");

        externalWorkspace = GetExternalFilesDir("workspace")?.AbsolutePath
            ?? Path.Combine(Path.GetDirectoryName(diagnosticsDir) ?? diagnosticsDir, "workspace");

        // 1. Clean up any interrupted staging directory from a previous run (never touches base/ or user/).
        AndroidSafImporter.CleanupStaleStaging(externalWorkspace);

        // 2. Unpack Dayframe's bundled open/own assets from APK AndroidAssets (idempotent; skips in <5 ms when up to date).
        try
        {
            AndroidAssetExtractor.EnsureExtracted(this, externalWorkspace);
        }
        catch (Exception ex)
        {
            Android.Util.Log.Error("DayframeAssets", $"Bundled asset extraction failed: {ex}");
        }

        // 3. Check whether valid TS1 data is already present; if not (clean 1st boot), guide the user via SAF.
        var baseDataDir = Path.Combine(externalWorkspace, "base", "data");
        var userDataDir = Path.Combine(externalWorkspace, "user", "data");
        var preflight = Ts1ContentPreflight.Check(baseDataDir, userDataDir, externalWorkspace, caseSensitive: true);

        if (preflight.Ok || smokeMode)
        {
            LaunchGame();
        }
        else
        {
            ShowFirstBootSetup();
        }
    }

    private void ShowFirstBootSetup()
    {
        var (_, _, safeArea) = ReadDisplayMetricsAndInsets();
        setupOverlay = new AndroidSetupOverlay(
            this,
            externalWorkspace,
            safeArea,
            onPickFolder: LaunchSafFolderPicker,
            onPickZip: LaunchSafZipPicker,
            onImportCompleted: OnSetupCompleted);
        SetContentView(setupOverlay);
    }

    private void LaunchSafFolderPicker()
    {
        try
        {
            using var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
            intent.PutExtra("android.content.extra.SHOW_ADVANCED", true);
#pragma warning disable CA1422
            StartActivityForResult(intent, RequestCodePickFolder);
#pragma warning restore CA1422
        }
        catch (Exception ex)
        {
            Android.Util.Log.Error("DayframeSetup", $"Failed to launch SAF folder picker: {ex}");
        }
    }

    private void LaunchSafZipPicker()
    {
        try
        {
            using var intent = new Intent(Intent.ActionOpenDocument);
            intent.AddCategory(Intent.CategoryOpenable);
            intent.SetType("*/*");
            intent.PutExtra(Intent.ExtraMimeTypes, new[]
            {
                "application/zip",
                "application/x-zip-compressed",
                "application/octet-stream"
            });
            intent.AddFlags(ActivityFlags.GrantReadUriPermission);
#pragma warning disable CA1422
            StartActivityForResult(intent, RequestCodePickZip);
#pragma warning restore CA1422
        }
        catch (Exception ex)
        {
            Android.Util.Log.Error("DayframeSetup", $"Failed to launch SAF zip picker: {ex}");
        }
    }

#pragma warning disable CA1422
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (resultCode != Result.Ok || data?.Data == null || setupOverlay == null)
            return;

        if (requestCode == RequestCodePickFolder)
            setupOverlay.HandleFolderSelected(data.Data);
        else if (requestCode == RequestCodePickZip)
            setupOverlay.HandleZipSelected(data.Data);
    }
#pragma warning restore CA1422

    private void OnSetupCompleted()
    {
        if (gameLaunched) return;
        gameLaunched = true;
        setupOverlay?.Dispose();
        setupOverlay = null;
        // Recreate the Activity so MonoGame's AndroidGameActivity runs its canonical
        // OnCreate -> OnStart -> OnResume lifecycle (guaranteed active GLES surface & audio).
        Recreate();
    }

    private void LaunchGame()
    {
        if (gameLaunched) return;
        gameLaunched = true;

        var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
        DayframeMobileGame.PrepareEnvironment(externalWorkspace, diagnosticsDir, screenWidthPx, screenHeightPx, smokeMode, report, hwDepthMode);
        game = new DayframeMobileGame(smokeMode, externalWorkspace, diagnosticsDir, report, safeArea, this);
        gameView = game.Services.GetService(typeof(View)) as View;
        if (gameView != null)
        {
            SetContentView(gameView);
            // SPEC-BETA2: the hidden IME target sits inside the content frame next to the game view; the native
            // soft keyboard commits into it and DayframeMobileGame drains the queued text each frame.
            if (gameView.Parent is FrameLayout contentFrame)
            {
                imeBridge = new AndroidImeBridge(this);
                contentFrame.AddView(imeBridge, new FrameLayout.LayoutParams(1, 1)
                {
                    Gravity = GravityFlags.Bottom | GravityFlags.End,
                });
            }
        }
        game.Run();
    }

    /// <summary>
    /// SPEC-BETA2: routes the hardware/gesture Back button through the game first (close open dialogs, pause
    /// gameplay). When the game does not consume it — error screen, or no game running yet — the platform default
    /// handling exits the activity, which is the existing behaviour.
    /// </summary>
    /// <remarks>
    /// OnBackPressed is the back path for the whole supported range (minSdk 26); the API-33 deprecation only applies
    /// to the newer OnBackPressedDispatcher, which this app does not adopt.
    /// </remarks>
#pragma warning disable CA1422 // OnBackPressed remains the active back path below API 33, which the app supports.
    public override void OnBackPressed()
    {
        if (game != null && game.HandleAndroidBack())
            return;
        base.OnBackPressed();
    }
#pragma warning restore CA1422

    protected override void OnResume()
    {
        base.OnResume();
        ApplyImmersiveMode();
        var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
        if (game != null)
        {
            game.UpdateDisplayMetrics(screenWidthPx, screenHeightPx, safeArea);
            game.OnHostResumed();
        }
        else
        {
            setupOverlay?.UpdateSafeArea(safeArea);
        }
    }

    protected override void OnPause()
    {
        game?.OnHostPaused();
        base.OnPause();
    }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus)
        {
            ApplyImmersiveMode();
            var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
            if (game != null)
                game.UpdateDisplayMetrics(screenWidthPx, screenHeightPx, safeArea);
            else
                setupOverlay?.UpdateSafeArea(safeArea);
        }
    }

    protected override void OnDestroy()
    {
        setupOverlay?.CancelActiveWork();
        setupOverlay?.Dispose();
        setupOverlay = null;
        game?.Dispose();
        game = null;
        base.OnDestroy();
    }

    private void ApplyImmersiveMode()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(30) && Window?.InsetsController != null)
            {
                Window.InsetsController.SystemBarsBehavior = (int)WindowInsetsControllerBehavior.ShowTransientBarsBySwipe;
                Window.InsetsController.Hide(WindowInsets.Type.SystemBars());
            }
        }
        catch
        {
            // Ignore platform-specific inset controller quirks
        }
    }

    private (int WidthPx, int HeightPx, SafeAreaInsets SafeArea) ReadDisplayMetricsAndInsets()
    {
        var metrics = Resources?.DisplayMetrics;
        int widthPx = metrics?.WidthPixels ?? 1280;
        int heightPx = metrics?.HeightPixels ?? 720;
        int left = 0, top = 0, right = 0, bottom = 0;

        var rootInsets = Window?.DecorView?.RootWindowInsets;
        if (OperatingSystem.IsAndroidVersionAtLeast(30) && rootInsets != null)
        {
            var mask = WindowInsets.Type.SystemBars() | WindowInsets.Type.DisplayCutout();
            var vis = rootInsets.GetInsets(mask);
            var ign = rootInsets.GetInsetsIgnoringVisibility(mask);
            left = Math.Max(vis.Left, ign.Left);
            top = Math.Max(vis.Top, ign.Top);
            right = Math.Max(vis.Right, ign.Right);
            bottom = Math.Max(vis.Bottom, ign.Bottom);
        }
        else if (OperatingSystem.IsAndroidVersionAtLeast(28) && rootInsets?.DisplayCutout != null)
        {
            var cutout = rootInsets.DisplayCutout;
            left = cutout.SafeInsetLeft;
            top = cutout.SafeInsetTop;
            right = cutout.SafeInsetRight;
            bottom = cutout.SafeInsetBottom;
        }

        return (widthPx, heightPx, new SafeAreaInsets(left, top, right, bottom));
    }
}

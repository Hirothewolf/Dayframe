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
    // SPEC-BETA2 (U2): the soft keyboard must never pan, scroll or resize the window — the game renders into a
    // full-screen SurfaceView and any layout adjustment pushes it off-screen or forces a surface re-layout.
    WindowSoftInputMode = SoftInput.AdjustNothing,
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
        // SPEC-BETA2 (U2): reinforce the manifest-level WindowSoftInputMode at runtime — the keyboard must
        // never displace or resize the game's SurfaceView (AdjustNothing); this explicit call guards against
        // any platform/runtime override of the window's soft input mode.
        Window?.SetSoftInputMode(SoftInput.AdjustNothing);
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
    /// Back routing architecture: the MonoGame game view consumes raw KEYCODE_BACK before the activity's key
    /// fallback runs, so <see cref="DispatchKeyEvent"/> (Up action only) is the active hook on device. This
    /// <see cref="OnBackPressed"/> override remains the legacy fallback (API &lt; 33 devices, minSdk 23, and any
    /// path where back is routed through the activity lifecycle). Predictive Back is intentionally not adopted:
    /// AndroidManifest.xml has no android:enableOnBackInvokedCallback opt-in, so on API 33+ the
    /// OnBackInvokedDispatcher never invokes callbacks registered by this app. The practical result is that
    /// every supported release (API 23–32 and 33+) delivers Back through the legacy key-event route
    /// (<see cref="DispatchKeyEvent"/>, with this override as the activity-lifecycle fallback).
    /// </remarks>
#pragma warning disable CA1422 // OnBackPressed remains a supported legacy back fallback below API 33 (minSdk 23).
    public override void OnBackPressed()
    {
        if (HandleBackKey())
            return;
        base.OnBackPressed();
    }
#pragma warning restore CA1422

    /// <summary>Shared Back handling: the game consumes first, otherwise the platform default exits.</summary>
    private bool HandleBackKey()
    {
        return game != null && game.HandleAndroidBack();
    }

    // SPEC-BETA2 (F1/F2): the MonoGame game view consumes raw KEYCODE_BACK before the activity key fallback
    // runs, so the game's Back routing is hooked at the window-callback dispatch stage instead.
    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        if (e?.KeyCode == Keycode.Back && e.Action == KeyEventActions.Up)
        {
            var consumed = HandleBackKey();
            if (consumed) return true;
        }
        return base.DispatchKeyEvent(e);
    }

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
            else if (Window?.DecorView != null)
            {
                // SPEC-BETA2 (API 23 compat floor): pre-API 30 immersive mode via the legacy system-ui visibility
                // flags. .NET Android exposes them through the View.SystemUiFlags property (the SystemUiVisibility
                // property is additionally marked CS0618-obsolete by the binding for an incorrect enumeration
                // type, so SystemUiFlags is the member used here). The flags are deprecated in API 30 — the
                // scoped pragma below suppresses CA1422 for this branch only, which never executes on API 30+;
                // those devices take the WindowInsetsController path above.
#pragma warning disable CA1422 // View.SystemUiFlags is deprecated in API 30; this branch only runs on API 23–29.
                Window.DecorView.SystemUiFlags =
                    SystemUiFlags.ImmersiveSticky | SystemUiFlags.HideNavigation | SystemUiFlags.Fullscreen |
                    SystemUiFlags.LayoutStable | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutFullscreen;
#pragma warning restore CA1422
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

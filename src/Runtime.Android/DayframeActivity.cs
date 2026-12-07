using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Microsoft.Xna.Framework;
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
    private IDayframeAndroidHostGame? game;
    private View? gameView;
    private readonly AndroidRunReport report = new();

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

        var smoke = Intent?.GetBooleanExtra("smoke", false) ?? false;
        var hwDepth = Intent?.GetBooleanExtra("hw_depth", false) ?? false;

        var externalDiag = GetExternalFilesDir("diagnostics")?.AbsolutePath;
        var diagnosticsDir = !string.IsNullOrWhiteSpace(externalDiag)
            ? externalDiag
            : Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.Personal), "diagnostics");

        var externalWorkspace = GetExternalFilesDir("workspace")?.AbsolutePath
            ?? Path.Combine(Path.GetDirectoryName(diagnosticsDir) ?? diagnosticsDir, "workspace");

        var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
        DayframeMobileGame.PrepareEnvironment(externalWorkspace, diagnosticsDir, screenWidthPx, screenHeightPx, smoke, report, hwDepth);
        game = new DayframeMobileGame(smoke, externalWorkspace, diagnosticsDir, report, safeArea, this);
        gameView = game.Services.GetService(typeof(View)) as View;
        if (gameView != null)
        {
            SetContentView(gameView);
        }
        game.Run();
    }

    protected override void OnResume()
    {
        base.OnResume();
        ApplyImmersiveMode();
        if (game != null)
        {
            var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
            game.UpdateDisplayMetrics(screenWidthPx, screenHeightPx, safeArea);
            game.OnHostResumed();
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
            if (game != null)
            {
                var (screenWidthPx, screenHeightPx, safeArea) = ReadDisplayMetricsAndInsets();
                game.UpdateDisplayMetrics(screenWidthPx, screenHeightPx, safeArea);
            }
        }
    }

    protected override void OnDestroy()
    {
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

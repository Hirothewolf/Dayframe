using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using FSO.Client;
using FSO.Common;
using FSO.Files;
using FSO.Files.Formats.IFF.Chunks;
using FSO.HIT;
using FSO.LotView;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;
using RuntimeLab.Storage;
using RuntimeLab.UI;
using Simitone.Client;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

#if DEBUG
[assembly: Android.App.UsesPermission(Android.Manifest.Permission.Internet)]
[assembly: Android.App.Application(Debuggable = true)]
#endif

namespace RuntimeLab.AndroidHost;

internal interface IDayframeAndroidHostGame : IDisposable
{
    GameServiceContainer Services { get; }
    void Run();
    void UpdateDisplayMetrics(int screenWidthPx, int screenHeightPx, SafeAreaInsets safeArea);
    void OnHostPaused();
    void OnHostResumed();
    /// <summary>SPEC-BETA2: routes the Android Back button; true when the press was consumed.</summary>
    bool HandleAndroidBack();
}

/// <summary>
/// Clean Android host inheriting SimitoneGame directly so startup, Dayframe LoadingScreen,
/// localization, audio, input, and SimAntics lifecycle match the desktop host without M5 scaffolding.
/// </summary>
internal sealed class DayframeMobileGame : SimitoneGame, IDayframeAndroidHostGame
{
    private readonly bool smoke;
    private readonly string workspaceDir;
    private readonly string diagnosticsDir;
    private readonly string baseDataDir;
    private readonly string userDataDir;
    private readonly AndroidRunReport report;
    private readonly Android.App.Activity? hostActivity;
    private readonly object reportSync = new();
    private readonly Stopwatch uptime = Stopwatch.StartNew();
    private readonly Stopwatch lotUptime = new();

    private volatile bool startupFailed;
    private string? failureStage;
    private string? failureHeadline;
    private bool nativeErrorDialogShown;
    private bool initCompleted;
    private SpriteBatch? statusSpriteBatch;
    private Texture2D? statusPixel;
    private Rectangle retryButtonRect;
    private Rectangle exitButtonRect;

    private Action<VM>? savedThreadsHandler;
    private Action<VMFailureReport>? simulationFailureHandler;
    private Action<Exception>? loadFailedHandler;

    private int neighborhoodFrames;
    private bool loadingLot;
    private bool lotInitialRecorded;
    private int readyFrames;
    private int lotFrames;
#if DEBUG
    private RuntimeLab.DebugBridge.DebugBridgeServer? debugBridge;
    private bool? debugFixedTimeStepOverride;
#endif

    // Lightweight 2s perf log (memory only, zero disk I/O in normal play)
    private const double PerfWindowSeconds = 2.0;
    private long perfWindowStart = Stopwatch.GetTimestamp();
    private long perfUpdateTicks;
    private long perfDrawTicks;
    private int perfUpdateCount;
    private int perfDrawCount;
    private long perfWorstIntervalTicks;
    private long perfLastDrawEnd;

    // SPEC-BETA2 stutter diagnostics (instrumentation only): frametime distribution per window,
    // plus one DayframeHitch line per frame over the hitch threshold with cause attribution.
    // Ring buffer is preallocated and written with a circular index — no per-frame allocations.
    private const int FrameTimeRingCapacity = 512;
    // Adaptive hitch threshold: 1.5x the vsync frame budget in use, floored at 33.34 ms so a
    // 60 Hz vsync keeps the spec's ~33 ms semantics (16.67 * 1.5 = 25.0 stays below the floor).
    // The budget comes from FSOEnvironment.RefreshRate — the same source the engine already uses
    // for stream digest budgeting (AssetStreaming), kept in sync with settings.TargetRefreshRate
    // at boot and with the DEBUG loop override. hitch100 stays fixed at 100 ms.
    private const double HitchThresholdFloorMs = 33.34;
    private const double HitchSevereMs = 100.0;
    private double hitchThresholdMs = HitchThresholdFloorMs;
    private readonly long[] frameTimeRing = new long[FrameTimeRingCapacity];
    private readonly long[] frameTimeSortScratch = new long[FrameTimeRingCapacity];
    private int frameTimeHead;
    private int frameTimeCount;
    private int windowHitch33;
    private int windowHitch100;
    private long perfFrameUpdateTicks;
    private long perfFrameDrawTicks;
    private int lastGCCount0;
    private int lastGCCount1;
    private int lastGCCount2;

    public static float ComputeMobileDpiScale(int screenWidthPx, int screenHeightPx)
    {
        int lw = Math.Max(1, Math.Max(screenWidthPx, screenHeightPx));
        int lh = Math.Max(1, Math.Min(screenWidthPx, screenHeightPx));
        return Math.Clamp(Math.Min(lw / 960f, lh / 720f), 1.0f, 2.0f);
    }

    public static void PrepareEnvironment(
        string workspaceDir,
        string diagnosticsDir,
        int screenWidthPx,
        int screenHeightPx,
        bool smoke,
        AndroidRunReport report,
        bool experimentalHardwareDepth = false)
    {
        Directory.CreateDirectory(workspaceDir);
        Directory.CreateDirectory(diagnosticsDir);

        var baseDataDir = Path.Combine(workspaceDir, "base", "data");
        var userDataDir = Path.Combine(workspaceDir, "user", "data");
        Directory.CreateDirectory(userDataDir);

        var contentDir = Path.Combine(workspaceDir, "Content");
        var oglContentDir = Path.Combine(contentDir, "OGL");

        Directory.SetCurrentDirectory(workspaceDir);

        FSOEnvironment.GameThread = Thread.CurrentThread;
        FSO.Common.Utils.GameThread.Game = Thread.CurrentThread;
        // SPEC-BETA2 stutter probe: arm the hitch instrumentation counters before any world content can
        // load. Android host only — desktop builds never set this, so every probe stays a no-op there.
        FSO.Common.Utils.HitchProbeMetrics.Enabled = true;
        FSOEnvironment.ContentDir = contentDir.Replace('\\', '/').TrimEnd('/') + "/";
        FSOEnvironment.GFXContentDir = oglContentDir.Replace('\\', '/').TrimEnd('/') + "/";
        FSOEnvironment.UserDir = userDataDir.Replace('\\', '/').TrimEnd('/') + "/";
        FSOEnvironment.Linux = true;
        FSOEnvironment.DirectX = false;
        GameFacade.DirectX = false;
        World.DirectX = false;
        FSO.LotView.Model.ScrollBuffer.BUFFER_PADDING = 512;
        FSOEnvironment.SoftwareKeyboard = true;
        FSOEnvironment.DisableMinMaxBlend = true;
        // SPEC-BETA2 telemetry: GLES has no native Min/Max blend; the lightmap passes run additive approximations.
        report.BlendMode = FSOEnvironment.DisableMinMaxBlend ? "MinMaxEmulated" : "Native";
        FSOEnvironment.UseMRT = false;
        if (experimentalHardwareDepth)
        {
            FSOEnvironment.SoftwareDepth = false;
            FSOEnvironment.GLVer = 3;
            FSO.Common.Utils.PPXDepthEngine.UseDiscardBackbuffer = true;
            Android.Util.Log.Info("DayframePerf", "Opt-in hw_depth enabled: SoftwareDepth=false, UseMRT=false, GLVer=3, UseDiscardBackbuffer=true, DisableMinMaxBlend=true");
        }
        else
        {
            FSOEnvironment.SoftwareDepth = true;
            FSOEnvironment.GLVer = 2;
            FSO.Common.Utils.PPXDepthEngine.UseDiscardBackbuffer = false;
        }
        FSOEnvironment.Enable3D = false;
        FSOEnvironment.TexCompress = false;
        FSOEnvironment.MSAASupport = false; // DF-ANDROID-03: GLES 2 cannot resolve multisampled targets.
        FSOEnvironment.NoSound = false;
        HITVM.DISABLE_SOUND = false;
        FSOEnvironment.Args = "nosimantics-exc";
        FSOEnvironment.DPIScaleFactor = ComputeMobileDpiScale(screenWidthPx, screenHeightPx);
        FSOEnvironment.UIZoomFactor = 1f;

        VMTranslator.INSTANCE = new VMTranslator();

        var resolvedLang = WorkspaceLanguage.Resolve(workspaceDir, null, allowSystemLanguage: true);
        UIMainPanel.SavedWorkspaceLanguageTag = resolvedLang.Tag;
        UIMainPanel.SaveWorkspaceLanguage = tag =>
        {
            try
            {
                WorkspaceLanguage.WriteSettings(workspaceDir, tag);
                return true;
            }
            catch (Exception ex)
            {
                Android.Util.Log.Warn("DayframeBoot", $"Failed to save workspace language '{tag}': {ex.Message}");
                return false;
            }
        };
        STR.DisplayLangCode = (STRLangCode)resolvedLang.Code;
        STR.DefaultLangCode = STRLangCode.EnglishUS;

        var settings = GlobalSettings.Default;
        var prevLangCode = settings.LanguageCode;
        settings.LanguageCode = resolvedLang.Code;
        if (prevLangCode != settings.LanguageCode)
            settings.Save();

        settings.TS1HybridEnable = true;
        settings.StartupPath = settings.TS1HybridPath = baseDataDir.Replace('\\', '/').TrimEnd('/') + "/";
        settings.Windowed = true;
        settings.ClientVersion = "0";
        settings.TargetRefreshRate = settings.FrameRateLimit is 30 or 60 or 120 ? settings.FrameRateLimit : 60;
        FSOEnvironment.RefreshRate = settings.TargetRefreshRate;
        settings.AntiAlias = 0;
        var prevLightingMode = settings.LightingMode;
        if (FSOEnvironment.SoftwareDepth)
            settings.LightingMode = 0;
        else if (settings.LightingMode is not (0 or 1))
            settings.LightingMode = 0;
        if (prevLightingMode != settings.LightingMode)
            settings.Save();
        settings.SurroundingLotMode = 0;
        settings.ComplexShaders = false;
        settings.EnableTransitions = false;
        settings.SmoothZoom = false;
        settings.EdgeScroll = false;
        if (settings.UIMode is not (0 or 1 or 2)) settings.UIMode = 0;
        if (settings.MobileUIScale is not (75 or 85 or 100 or 115 or 125)) settings.MobileUIScale = 100;

        UITravelTransition.Enabled = !smoke;
        FSO.Content.Content.Target = FSO.Content.FSOEngineMode.TS1;
        FSO.Content.Content.TS1Hybrid = true;
        FSO.Content.Content.TS1HybridBasePath = settings.TS1HybridPath;

        ImageLoaderHelpers.BitmapFunction = AndroidBitmapCodec.DecodeBitmap;
        ImageLoaderHelpers.SavePNGFunc = AndroidBitmapCodec.EncodePng;
        UIDebugOverlay.HardwareInfoProvider = AndroidHardwareInfoReader.ReadAndroid;

        report.SmokeMode = smoke;
        report.WorldMode = true;
        report.Stage = "boot";
        report.TargetFps = settings.TargetRefreshRate;
        report.DpiScale = FSOEnvironment.DPIScaleFactor;
        report.ProcessArchitecture = RuntimeInformation.ProcessArchitecture.ToString();
        report.Interpreter = VMTranslator.INSTANCE.GetType().FullName!;
        report.FrontendAssembly = typeof(SimitoneGame).Assembly.GetName().Name!;
        report.IffValuesVerified = SyntheticIffVerifier.ReadRoomParameters().SequenceEqual(new ushort[] { 8, 6 });
        report.BmpRleVerified = AndroidBitmapCodec.VerifySyntheticBmpRle();
    }

    public DayframeMobileGame(
        bool smoke,
        string workspaceDir,
        string diagnosticsDir,
        AndroidRunReport report,
        SafeAreaInsets safeArea = default,
        Android.App.Activity? hostActivity = null)
        : base()
    {
        this.smoke = smoke;
        this.workspaceDir = workspaceDir;
        this.diagnosticsDir = diagnosticsDir;
        this.baseDataDir = Path.Combine(workspaceDir, "base", "data");
        this.userDataDir = Path.Combine(workspaceDir, "user", "data");
        this.report = report;
        this.hostActivity = hostActivity;
        // SPEC-BETA2: the native soft keyboard follows UI text focus on Android.
        if (hostActivity != null)
            FSO.Common.Rendering.Framework.IO.PlatformTextInputHandler.Default = new AndroidTextInputHandler(hostActivity);

        report.SafeAreaInsetsPx = [safeArea.Left, safeArea.Top, safeArea.Right, safeArea.Bottom];
        report.SafeAreaApplied = true;

        var contentDir = Path.Combine(workspaceDir, "Content");
        var oglContentDir = Path.Combine(contentDir, "OGL");
        var iosContentDir = Path.Combine(contentDir, "iOS");
        var contentMgr = new ExternalStorageContentManager(Services, oglContentDir, iosContentDir);
        contentMgr.OnLoadError = RecordShaderLoadError;
        Content = contentMgr;

        Graphics.GraphicsProfile = GraphicsProfile.HiDef;
        Graphics.PreferMultiSampling = false;
        Graphics.PreferredDepthStencilFormat = DepthFormat.Depth24Stencil8;
        Graphics.SynchronizeWithVerticalRetrace = GlobalSettings.Default.TargetRefreshRate <= 60;
        Graphics.SupportedOrientations = DisplayOrientation.LandscapeLeft | DisplayOrientation.LandscapeRight;
        InactiveSleepTime = TimeSpan.FromMilliseconds(100);
        FSO.Common.Rendering.Framework.GameScreen.ClearColor = new Color(14, 34, 82);

        RegisterHandlers();
    }

    private void RegisterHandlers()
    {
        savedThreadsHandler = vm =>
        {
            // SPEC-BETA2 W6 recovery policy: never pass an unresolved saved routine into the interpreter. Causes are
            // differentiated: a stack whose invalid frames all trace to an absent code owner (removed custom content)
            // resets silently; anything else is a save schema mismatch. Deserialization already adapts frames to the
            // current schema through the version fields of the thread/frame marshals, so a reset here means that
            // adaptation could not fully resolve the routine, and it is reported and counted.
            var recovery = vm.Entities.Where(entity => NeedsSavedThreadReset(entity.Thread?.Stack)).ToArray();
            foreach (var entity in recovery)
            {
                var silent = OnlyOwnerMissingSavedThread(entity.Thread?.Stack);
                var warning = $"Reinitialized object {entity.ObjectID} ({entity}): unavailable or invalid saved routine.";
                lock (reportSync)
                {
                    report.ReinitializedCount++;
                    if (!silent)
                    {
                        report.ReinitializedByVersionMismatch++;
                        if (!report.CompatibilityWarnings.Contains(warning))
                            report.CompatibilityWarnings.Add(warning);
                    }
                }
                entity.Reset(vm.Context);
            }
        };
        VMTS1ActivatorNew.SavedThreadsLoaded += savedThreadsHandler;

        simulationFailureHandler = failure =>
        {
            if (failure.Severity == VMFailureSeverity.Error)
            {
                lock (reportSync)
                {
                    report.SimulationErrorCount++;
                    var text = failure.ToText();
                    if (report.SimulationErrors.Count < 32 && !report.SimulationErrors.Contains(text))
                        report.SimulationErrors.Add(text);
                }
                Android.Util.Log.Warn("DayframeVM", failure.Summary());
            }
        };
        VMThread.SimulationFailure += simulationFailureHandler;

        loadFailedHandler = ex => EnterFailureState("content-init", "Falha ao carregar o conteudo do jogo.", "Content.Init: " + ex);
        LoadingScreen.OnLoadFailed += loadFailedHandler;
    }

    private static bool NeedsSavedThreadReset(IEnumerable<VMStackFrame>? frames) =>
        frames != null && frames.Any(frame => frame is not VMDirectControlFrame && NeedsFrameResetSavedThread(frame));

    private static bool NeedsFrameResetSavedThread(VMStackFrame frame) =>
        frame.Routine?.Instructions == null || frame.InstructionPointer >= frame.Routine.Instructions.Length;

    // SPEC-BETA2 W6: true when every invalid frame of the stack traces to an absent code owner (removed custom
    // content), with no save schema mismatch involved. The cause marker comes from the early validation in
    // VMStackFrame.Load, which runs before the SavedThreadsLoaded hook.
    private static bool OnlyOwnerMissingSavedThread(IEnumerable<VMStackFrame>? frames) => frames != null
        && frames.Where(frame => frame is not VMDirectControlFrame && NeedsFrameResetSavedThread(frame))
                 .All(frame => frame.SavedRoutineOwnerMissing);

    public void UpdateDisplayMetrics(int screenWidthPx, int screenHeightPx, SafeAreaInsets safeArea)
    {
        lock (reportSync)
        {
            report.SafeAreaInsetsPx = [safeArea.Left, safeArea.Top, safeArea.Right, safeArea.Bottom];
            report.DpiScale = FSOEnvironment.DPIScaleFactor;
        }
    }

    public void OnHostPaused()
    {
        uptime.Stop();
        lotUptime.Stop();
        report.LifecyclePauses++;
        perfLastDrawEnd = 0; // stutter probe: never measure the pause gap as a frame interval
        FinalizeReportState();
        WriteReportCheckpoint();
    }

    public void OnHostResumed()
    {
        uptime.Start();
        if (readyFrames > 0)
            lotUptime.Start();
        report.LifecycleResumes++;
        if (report.LifecyclePauses > 0)
            report.PauseResumeVerified = true;
        perfLastDrawEnd = 0; // stutter probe: never measure the resume gap as a frame interval
        ResetElapsedTime();
        UIDebugOverlay.ResetFrameTiming();
        FinalizeReportState();
        WriteReportCheckpoint();
    }

    /// <summary>
    /// SPEC-BETA2: Android Back button routing.
    /// Error screen: not consumed — the activity's default handling exits (existing behaviour).
    /// Open popup dialog: a lot VM blocking dialog is resolved with a cancel response so the VM unblocks
    /// (F1); the CAS confirmation is cancelled like its "No" button (F2); any other topmost dialog is closed
    /// (a travel transition curtain is never cancelled by Back).
    /// Travel transition: consumed — the screen is switching and Back must not finish the app.
    /// CAS: Back is always consumed; it goes to the previous CAS level instead of exiting the app (F2).
    /// Gameplay: the lot is paused/resumed through the existing speed control (there is no dedicated pause-menu
    /// widget); a blocked VM (mid-transition) is consumed without state change.
    /// </summary>
    public bool HandleAndroidBack()
    {
        if (failureStage != null) return false;

        var screens = GameFacade.Screens;
        if (screens != null && screens.HasOpenDialog && !UITravelTransition.Active)
        {
            // SPEC-BETA2 (F2): cancel the CAS confirmation through the same path as its "No" button (close the
            // dialog UI and clear the reference). Without this check the generic CloseTopDialog fallback below
            // would remove the dialog UI but leave ConfirmDialog non-null, and a later Back in CAS would run
            // ClearFamily() directly (family data loss).
            if (screens.CurrentUIScreen is TS1CASScreen casConfirm
                && casConfirm.TryCancelConfirmDialogFromBack(screens.IsTopDialog))
            {
                return true;
            }
            // SPEC-BETA2 (F1): resolve a VM blocking dialog through its response path instead of only removing
            // its UI — otherwise the VM stays blocked forever and the simulation soft-locks.
            if (screens.CurrentUIScreen is TS1GameScreen lotScreen
                && lotScreen.LotControl != null
                && lotScreen.LotControl.TryCancelBlockingDialog(screens.IsTopDialog))
            {
                return true;
            }
            screens.CloseTopDialog();
            return true;
        }

        // SPEC-BETA2 (F2): a travel transition is in control — consume the press so Back never finishes the app
        // mid-transition (the curtain is not cancellable by design).
        if (UITravelTransition.Active)
        {
            return true;
        }

        // SPEC-BETA2 (F2): Back inside CAS is always consumed; TryGoBack() itself is a no-op while the screen is
        // exiting (Dead), so Back can never finish the app inside CAS or during a travel transition.
        if (screens?.CurrentUIScreen is TS1CASScreen casScreen)
        {
            casScreen.TryGoBack();
            return true;
        }

        if (screens?.CurrentUIScreen is TS1GameScreen ts1)
        {
            ts1.TogglePauseForBackButton();
            return true;
        }

        return false;
    }

    protected override void Initialize()
    {
        // DF-ANDROID-01: write an initial checkpoint before LoadContent so a stale report never remains on failure.
        lock (reportSync) { report.Stage = "init"; }
        WriteReportCheckpoint();

        try
        {
#if DEBUG
            debugBridge ??= new RuntimeLab.DebugBridge.DebugBridgeServer(
                AndroidBitmapCodec.EncodeScaledJpeg,
                msg => Android.Util.Log.Info("DayframeDebugBridge", msg),
                msg => Android.Util.Log.Warn("DayframeDebugBridge", msg),
                getGlVersionRaw: AndroidHardwareInfoReader.ReadRawGlVersion,
                applyLoopSettings: ApplyLoopSettings,
                onResScaleChanged: (world, gd) =>
                {
                    if (FSOEnvironment.SoftwareDepth)
                    {
                        ExternalStorageContentManager.EnsureSharedDepthStencilBuffers(world, gd);
                        ExternalStorageContentManager.EnsureSharedDepthStencilBuffersIfChanged(world, gd);
                    }
                },
                getVsync: () => Graphics.SynchronizeWithVerticalRetrace,
                getFixedTimeStep: () => IsFixedTimeStep,
                getTargetElapsedMs: () => TargetElapsedTime.TotalMilliseconds);
#endif
            statusSpriteBatch ??= new SpriteBatch(GraphicsDevice);
            if (statusPixel == null)
            {
                statusPixel = new Texture2D(GraphicsDevice, 1, 1);
                statusPixel.SetData([Color.White]);
            }

            // DF-ANDROID-01: strict case-sensitive preflight BEFORE base.Initialize() / LoadContent() / Content.Init.
            var compiled = Ts1ContentPreflight.CheckAndroidCompiledAssets(workspaceDir, caseSensitive: true, allowIosFallback: true);
            if (compiled.Any(i => i.Severity == "error"))
            {
                RecordPreflightFailure("compiled-assets", compiled.Where(i => i.Severity == "error").ToList());
                return;
            }

            var preflight = Ts1ContentPreflight.Check(baseDataDir, userDataDir, workspaceDir, caseSensitive: true);
            lock (reportSync)
            {
                report.PreflightOk = preflight.Ok;
                report.PreflightIssues = preflight.Issues.Concat(compiled)
                    .Select(i => $"[{i.Severity}] {i.Code} {i.Path}: {i.Message}")
                    .ToList();
            }
            if (!preflight.Ok)
            {
                RecordPreflightFailure("preflight", preflight.Issues.Where(i => i.Severity == "error").ToList());
                return;
            }

            base.Initialize();
            Android.Util.Log.Info("DayframeAudio", $"Audio init complete: NoSound={FSOEnvironment.NoSound}, HITVM.DISABLE_SOUND={HITVM.DISABLE_SOUND}");

            var desc = GraphicsDevice.Adapter.Description;
            if (string.IsNullOrWhiteSpace(desc))
            {
                var vendor = Android.Opengl.GLES20.GlGetString(Android.Opengl.GLES20.GlVendor);
                var renderer = Android.Opengl.GLES20.GlGetString(Android.Opengl.GLES20.GlRenderer);
                desc = $"{vendor} {renderer}".Trim();
            }
            lock (reportSync) { report.Adapter = desc; }
            uptime.Restart();
            initCompleted = true;
        }
        catch (Exception ex)
        {
            EnterFailureState("init", "Falha ao inicializar recursos graficos.", "Initialize: " + ex);
        }
    }

    protected override void InitWorldContent()
    {
        try
        {
            WorldContent.ContentManager = Content;
            WorldContent.LoadEffects(false);
        }
        catch (Exception ex)
        {
            RecordShaderLoadError("WorldContent.LoadEffects", ex);
            EnterFailureState("world-content", "Falha ao carregar shaders do mundo.", "WorldContent: " + ex);
            throw;
        }
    }

    private void RecordShaderLoadError(string assetName, Exception ex)
    {
        try
        {
            var entry = $"[{DateTime.UtcNow:O}] asset={assetName} GLVer={FSOEnvironment.GLVer} SoftwareDepth={FSOEnvironment.SoftwareDepth}{Environment.NewLine}{ex}{Environment.NewLine}---{Environment.NewLine}";
            Android.Util.Log.Error("DayframeShader", entry);
            Directory.CreateDirectory(diagnosticsDir);
            File.AppendAllText(Path.Combine(diagnosticsDir, "shader-error.log"), entry);
        }
        catch { }
    }

    protected override void OnLoadContentFailed(Exception e)
    {
        EnterFailureState("load-content", "Falha ao carregar fontes ou efeitos de interface.", "LoadContent: " + e);
    }

    protected override void EnterInitialScreen()
    {
        Android.Util.Log.Info("DayframeBoot", $"Entering Dayframe LoadingScreen (NoSound={FSOEnvironment.NoSound}, DPI={FSOEnvironment.DPIScaleFactor:0.##}, Refresh={GlobalSettings.Default.TargetRefreshRate}Hz)");
        lock (reportSync) { report.Stage = "loading"; }
        WriteReportCheckpoint();
        GameController.EnterLoading();
    }

    private void RecordPreflightFailure(string stageName, IReadOnlyList<ContentPreflightIssue> issues)
    {
        var formatted = issues.Select(i => $"[{i.Severity}] {i.Code} {i.Path}: {i.Message}").ToList();
        lock (reportSync)
        {
            report.PreflightOk = false;
            report.PreflightIssues = formatted;
            foreach (var line in formatted)
            {
                if (!report.LoadErrors.Contains(line))
                    report.LoadErrors.Add(line);
            }
        }
        foreach (var line in formatted)
            Android.Util.Log.Error("DayframeLoad", line);

        EnterFailureState(stageName, "Conteudo obrigatorio ausente ou invalido.", null);
    }

    private void EnterFailureState(string stageName, string headline, string? detailError)
    {
        startupFailed = true;
        failureStage = stageName;
        failureHeadline = headline;
        lock (reportSync)
        {
            report.Stage = "failed";
            report.Error = headline;
            if (!string.IsNullOrWhiteSpace(detailError) && !report.LoadErrors.Contains(detailError))
                report.LoadErrors.Add(detailError);
        }
        if (!string.IsNullOrWhiteSpace(detailError))
            Android.Util.Log.Error("DayframeLoad", detailError);
        WriteReportCheckpoint();
        ShowNativeErrorDialogIfNeeded();
    }

    private void ShowNativeErrorDialogIfNeeded()
    {
        if (smoke || nativeErrorDialogShown || statusSpriteBatch != null) return;
        nativeErrorDialogShown = true;
        try
        {
            var activity = hostActivity;
            if (activity == null) return;
            string body;
            lock (reportSync)
            {
                body = (failureHeadline ?? "Erro ao carregar conteudo.") + "\n\n"
                    + string.Join("\n", report.LoadErrors.Take(5))
                    + "\n\nRelatorio: files/diagnostics/android-run.json";
            }
            activity.RunOnUiThread(() =>
            {
                try
                {
                    // The managed-handler Set*Button overloads are typed to return a nullable Builder (binding quirk:
                    // they always return the same instance), so the fluent chain is avoided; each call is a statement
                    // on the builder.
                    var builder = new Android.App.AlertDialog.Builder(activity);
                    builder.SetTitle("Dayframe");
                    builder.SetMessage(body);
                    builder.SetCancelable(false);
                    builder.SetPositiveButton("Tentar novamente", (_, _) => { nativeErrorDialogShown = false; RetryStartup(); });
                    builder.SetNegativeButton("Sair", (_, _) => RequestExit());
                    builder.Show();
                }
                catch { }
            });
        }
        catch { }
    }

    private void RetryStartup()
    {
        startupFailed = false;
        nativeErrorDialogShown = false;
        lock (reportSync)
        {
            report.LoadErrors.Clear();
            report.PreflightIssues.Clear();
            report.Error = null;
        }
        if (!initCompleted)
            Initialize();
        else
            EnterInitialScreen();
    }

    private void RequestExit()
    {
        try { hostActivity?.Finish(); } catch { }
        try { Exit(); } catch { }
    }

#if DEBUG
    private (bool Vsync, bool FixedTimeStep, double TargetElapsedMs) ApplyLoopSettings(bool? vsync, bool? fixedTimeStep, int? targetFps)
    {
        if (vsync.HasValue)
        {
            Graphics.SynchronizeWithVerticalRetrace = vsync.Value;
            Graphics.ApplyChanges();
        }
        if (fixedTimeStep.HasValue)
        {
            debugFixedTimeStepOverride = fixedTimeStep.Value;
            IsFixedTimeStep = fixedTimeStep.Value;
        }
        if (targetFps.HasValue && targetFps.Value is >= 15 and <= 240)
        {
            TargetElapsedTime = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / targetFps.Value);
            FSOEnvironment.RefreshRate = targetFps.Value;
        }
        return (Graphics.SynchronizeWithVerticalRetrace, IsFixedTimeStep, TargetElapsedTime.TotalMilliseconds);
    }
#endif

    private readonly List<char> imeTextBuffer = new();

    /// <summary>
    /// SPEC-BETA2: drains characters committed by the native IME (via the hidden AndroidImeBridge) into the
    /// engine's per-frame text channel — the same channel the desktop Window.TextInput event feeds. Runs on
    /// the game thread, before the screen consumes the frame's text; backspace arrives as '\b'.
    /// </summary>
    private void DrainImeTextInput()
    {
        if (hostActivity is not DayframeActivity activity) return;
        var bridge = activity.ImeBridge;
        if (bridge == null) return;
        imeTextBuffer.Clear();
        if (bridge.TryDequeueAll(imeTextBuffer))
        {
            foreach (var character in imeTextBuffer)
                FSO.Common.Rendering.Framework.GameScreen.TextInputChar(character);
        }
    }

    protected override void Update(GameTime gameTime)
    {
        if (startupFailed)
        {
            UpdateFailureScreenInput();
            report.Updates++;
#if DEBUG
            debugBridge?.ProcessUpdate(gameTime, 0, report.SimulationErrorCount);
#endif
            return;
        }

        DrainImeTextInput();

        var perfUpdateStart = Stopwatch.GetTimestamp();
        try
        {
            base.Update(gameTime);
#if DEBUG
            if (debugFixedTimeStepOverride.HasValue)
                IsFixedTimeStep = debugFixedTimeStepOverride.Value;
#endif
        }
        catch (Exception ex)
        {
            EnterFailureState("update", "Erro inesperado durante a execucao.", "Update: " + ex);
            return;
        }
        finally
        {
            var updateTicks = Stopwatch.GetTimestamp() - perfUpdateStart;
            perfUpdateTicks += updateTicks;
            perfFrameUpdateTicks += updateTicks; // stutter probe: this frame's update cost
            perfUpdateCount++;
#if DEBUG
            debugBridge?.ProcessUpdate(gameTime, updateTicks * 1000.0 / Stopwatch.Frequency, report.SimulationErrorCount);
#endif
        }

        report.Updates++;
        TrackProgression();
    }

    private void TrackProgression()
    {
        var activeScreen = GameFacade.Screens?.CurrentUIScreen;
        if (activeScreen is TS1GameScreen ts1)
        {
            if (!report.GameContentInitialized && FSO.Content.Content.Get() != null)
            {
                report.GameContentInitialized = true;
            }

            if (ts1.vm == null)
            {
                if (lotInitialRecorded)
                {
                    lotInitialRecorded = false;
                    readyFrames = 0;
                    loadingLot = false;
                    lotUptime.Reset();
                }
                neighborhoodFrames++;
                if (neighborhoodFrames >= 30 && !report.NeighborhoodDrawn)
                {
                    report.NeighborhoodDrawn = true;
                    report.Stage = "neighborhood";
                    FinalizeReportState();
                    WriteReportCheckpoint();
                }
                if (smoke && report.NeighborhoodDrawn && neighborhoodFrames >= 90 && !loadingLot)
                {
                    EnterDefaultOccupiedHouse(ts1);
                }
                return;
            }

            foreach (var err in ts1.vm.LoadErrors.Select(x => x.ToString()))
            {
                lock (reportSync)
                {
                    if (!report.LoadErrors.Contains(err))
                        report.LoadErrors.Add(err);
                }
            }

            if (!ts1.vm.Ready) return;

            if (!lotInitialRecorded)
            {
                lotInitialRecorded = true;
                lotUptime.Restart();
                lotFrames = 0;
                readyFrames = 1;
                report.VmReady = true;
                report.LotId = ts1.vm.GetGlobalValue(10);
                report.Entities = ts1.vm.Entities.Count;
                report.Avatars = ts1.vm.Context?.ObjectQueries?.Avatars?.Count ?? 0;
                report.FirstTick = ts1.vm.Scheduler.CurrentTickID;
                report.LastTick = report.FirstTick;
                report.LotDrawn = true;
                report.Stage = "lot-initial";
                FinalizeReportState();
                WriteReportCheckpoint();
                return;
            }

            readyFrames++;
            report.ReadyFrames = readyFrames;
            report.LastTick = ts1.vm.Scheduler.CurrentTickID;
            if (smoke && readyFrames == 180)
            {
                report.Stage = "lot-complete";
                FinalizeReportState();
                WriteReportCheckpoint();
            }
        }
    }

    private void EnterDefaultOccupiedHouse(TS1GameScreen ts1)
    {
        if (loadingLot) return;
        loadingLot = true;
        var family = FSO.Content.Content.Get().Neighborhood.MainResource.List<FAMI>()
            .Where(x => x.HouseNumber > 0 && x.HouseNumber < 90 && x.FamilyGUIDs.Length > 0)
            .OrderBy(x => x.HouseNumber)
            .FirstOrDefault()
            ?? throw new InvalidDataException("No occupied residential lot is available.");
        report.LotId = family.HouseNumber;
        report.Stage = "loading-lot";
        WriteReportCheckpoint();

        var switcher = ts1.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
        FSO.Common.Utils.GameThread.NextUpdate(_ => ts1.PlayHouse((short)report.LotId, switcher));
    }

    protected override void Draw(GameTime gameTime)
    {
        var perfDrawStart = Stopwatch.GetTimestamp();
        try
        {
            if (startupFailed)
            {
                DrawErrorScreen();
            }
            else
            {
                var activeWorld = (GameFacade.Screens?.CurrentUIScreen as TS1GameScreen)?.LotControl?.World
                    ?? SceneMgr?.Scenes.OfType<World>().FirstOrDefault();
                if (FSOEnvironment.SoftwareDepth)
                    ExternalStorageContentManager.EnsureSharedDepthStencilBuffersIfChanged(activeWorld, GraphicsDevice);
                base.Draw(gameTime);
            }
        }
        catch (Exception ex)
        {
            RecordShaderLoadError("Draw", ex);
            lock (reportSync)
            {
                var err = "Draw: " + ex;
                if (!report.LoadErrors.Contains(err))
                    report.LoadErrors.Add(err);
            }
            Android.Util.Log.Error("DayframeLoad", "Draw exception: " + ex);
        }
        finally
        {
            if (GraphicsDevice.GetRenderTargets().Length > 0)
                GraphicsDevice.SetRenderTarget(null);
        }

        var drawTicks = Stopwatch.GetTimestamp() - perfDrawStart;
        perfDrawTicks += drawTicks;
        perfFrameDrawTicks = drawTicks; // stutter probe: this frame's draw cost
        perfDrawCount++;
        UIDebugOverlay.RecordGpuMetrics(
            GraphicsDevice.Metrics.DrawCount,
            GraphicsDevice.Metrics.TargetCount,
            FSO.Common.Utils.LotViewDebugHooks.StaticSurfaceRebuilds);
#if DEBUG
        debugBridge?.ProcessDraw(GraphicsDevice, drawTicks * 1000.0 / Stopwatch.Frequency);
#endif
        ReportPerfIfDue();

        report.Frames++;
        if (readyFrames > 0)
            lotFrames++;
        var pp = GraphicsDevice.PresentationParameters;
        report.Width = pp.BackBufferWidth;
        report.Height = pp.BackBufferHeight;
    }

    private void ReportPerfIfDue()
    {
        var now = Stopwatch.GetTimestamp();
        long interval = 0;
        if (perfLastDrawEnd != 0)
        {
            interval = now - perfLastDrawEnd;
            if (interval > perfWorstIntervalTicks) perfWorstIntervalTicks = interval;
        }
        perfLastDrawEnd = now;

        // Adaptive hitch threshold for this frame (see field docs). Recomputed per frame — one
        // integer read plus one double divide — because FSOEnvironment.RefreshRate can change at
        // runtime through the DEBUG loop override. At the device's 30 Hz vsync this yields 50.0 ms.
        hitchThresholdMs = Math.Max(HitchThresholdFloorMs, (1000.0 / Math.Max(1, FSOEnvironment.RefreshRate)) * 1.5);

        // Stutter probe: GC.CollectionCount reads are cheap icalls; GetTotalMemory is never sampled here.
        var gc0 = GC.CollectionCount(0);
        var gc1 = GC.CollectionCount(1);
        var gc2 = GC.CollectionCount(2);

        if (interval != 0)
        {
            var frameMs = interval * (1000.0 / Stopwatch.Frequency);
            frameTimeRing[frameTimeHead] = interval;
            frameTimeHead = (frameTimeHead + 1) % FrameTimeRingCapacity;
            if (frameTimeCount < FrameTimeRingCapacity) frameTimeCount++;

            if (frameMs > hitchThresholdMs)
            {
                windowHitch33++;
                if (frameMs > HitchSevereMs) windowHitch100++;
                // One line per hitched frame; texture counters are read+reset so the line
                // reports the synchronous decode/upload work accumulated since the last hitch.
                EmitHitchLine(frameMs,
                    gc0 - lastGCCount0, gc1 - lastGCCount1, gc2 - lastGCCount2,
                    FSO.Common.Utils.HitchProbeMetrics.TakeTextureOps(), FSO.Common.Utils.HitchProbeMetrics.TakeTextureTicks(),
                    FSO.Common.Utils.HitchProbeMetrics.StaticEventsThisFrame > 0);
            }
        }
        lastGCCount0 = gc0;
        lastGCCount1 = gc1;
        lastGCCount2 = gc2;

        // Frame boundary: the interval above spans this frame's Update(s) plus Draw, so the
        // per-frame probes are closed out here, after the hitch evaluation.
        FSO.Common.Utils.HitchProbeMetrics.ResetStaticEvents();
        perfFrameUpdateTicks = 0;

        var elapsed = (now - perfWindowStart) / (double)Stopwatch.Frequency;
        if (elapsed < PerfWindowSeconds) return;

        double toMs = 1000.0 / Stopwatch.Frequency;
        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        var vm = ts1?.vm;
        var pp = GraphicsDevice.PresentationParameters;

        // Percentiles of the window's frametime distribution: copy the valid ring region into the
        // preallocated scratch and sort it — an every-2s cost, off the per-frame hot path.
        double p50Ms = 0, p95Ms = 0, p99Ms = 0, maxMs = 0;
        var count = frameTimeCount;
        if (count > 0)
        {
            if (count >= FrameTimeRingCapacity)
            {
                Array.Copy(frameTimeRing, frameTimeHead, frameTimeSortScratch, 0, FrameTimeRingCapacity - frameTimeHead);
                Array.Copy(frameTimeRing, 0, frameTimeSortScratch, FrameTimeRingCapacity - frameTimeHead, frameTimeHead);
                count = FrameTimeRingCapacity;
            }
            else
            {
                Array.Copy(frameTimeRing, frameTimeSortScratch, count);
            }
            Array.Sort(frameTimeSortScratch, 0, count);
            p50Ms = frameTimeSortScratch[PercentileIndex(50, count)] * toMs;
            p95Ms = frameTimeSortScratch[PercentileIndex(95, count)] * toMs;
            p99Ms = frameTimeSortScratch[PercentileIndex(99, count)] * toMs;
            maxMs = frameTimeSortScratch[count - 1] * toMs;
        }

        // hitch33 counts frames above the adaptive hitch threshold (hitch_thr) — the field name is
        // kept for log-format stability; hitch100 remains the fixed 100 ms severe count.
        var msg = string.Format(
            CultureInfo.InvariantCulture,
            "fps={0:F1} ups={1:F1} update_avg_ms={2:F2} draw_avg_ms={3:F2} worst_frame_ms={4:F1} lot={5} speed={6} res={7}x{8} p50={9:F1} p95={10:F1} p99={11:F1} max={12:F1} hitch33={13} hitch100={14} hitch_thr={15:F1}",
            perfDrawCount / elapsed,
            perfUpdateCount / elapsed,
            perfUpdateCount > 0 ? perfUpdateTicks * toMs / perfUpdateCount : 0,
            perfDrawCount > 0 ? perfDrawTicks * toMs / perfDrawCount : 0,
            perfWorstIntervalTicks * toMs,
            vm != null,
            vm != null ? vm.SpeedMultiplier : -2,
            pp.BackBufferWidth,
            pp.BackBufferHeight,
            p50Ms,
            p95Ms,
            p99Ms,
            maxMs,
            windowHitch33,
            windowHitch100,
            hitchThresholdMs);
        Android.Util.Log.Info("DayframePerf", msg);

        perfWindowStart = now;
        perfUpdateTicks = perfDrawTicks = perfWorstIntervalTicks = 0;
        perfUpdateCount = perfDrawCount = 0;
        windowHitch33 = windowHitch100 = 0;
        frameTimeHead = frameTimeCount = 0;
        // Window reset also drops any texture work accumulated since the last hitch, keeping
        // successive window reads independent.
        FSO.Common.Utils.HitchProbeMetrics.TakeTextureOps();
        FSO.Common.Utils.HitchProbeMetrics.TakeTextureTicks();
    }

    /// <summary>Nearest-rank percentile index (0-based) of a sorted sample set.</summary>
    private static int PercentileIndex(int percentile, int count)
    {
        return Math.Min(count - 1, Math.Max(0, (int)Math.Ceiling(percentile / 100.0 * count) - 1));
    }

    /// <summary>
    /// SPEC-BETA2 stutter diagnostics: emits ONE DayframeHitch line for a frame whose interval
    /// exceeded the hitch threshold, attributing it to garbage collection, synchronous texture
    /// decode/upload, static-layer rebuild, and the update/draw split of the frame itself.
    /// </summary>
    private void EmitHitchLine(double frameMs, int gc0, int gc1, int gc2, long textureOps, long textureTicks, bool staticRebuilt)
    {
        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        var vm = ts1?.vm;
        double toMs = 1000.0 / Stopwatch.Frequency;
        var msg = string.Format(
            CultureInfo.InvariantCulture,
            "dt={0:F1}ms gc0=+{1} gc1=+{2} gc2=+{3} upload_ms={4:F1} uploads={5} static={6} update_ms={7:F1} draw_ms={8:F1} speed={9} lot={10}",
            frameMs,
            gc0,
            gc1,
            gc2,
            textureTicks * toMs,
            textureOps,
            staticRebuilt ? 1 : 0,
            perfFrameUpdateTicks * toMs,
            perfFrameDrawTicks * toMs,
            vm != null ? vm.SpeedMultiplier : -2,
            vm != null ? 1 : 0);
        Android.Util.Log.Info("DayframeHitch", msg);
    }

    private void UpdateFailureScreenInput()
    {
        if (GamePad.GetState(PlayerIndex.One).Buttons.Back == ButtonState.Pressed)
        {
            RequestExit();
            return;
        }
        var touches = TouchPanel.GetState();
        foreach (var t in touches)
        {
            if (t.State != TouchLocationState.Released) continue;
            var pt = new Point((int)t.Position.X, (int)t.Position.Y);
            if (retryButtonRect.Contains(pt))
            {
                RetryStartup();
                return;
            }
            if (exitButtonRect.Contains(pt))
            {
                RequestExit();
                return;
            }
        }
    }

    private void DrawErrorScreen()
    {
        if (statusSpriteBatch == null || statusPixel == null) return;
        var vp = GraphicsDevice.Viewport;
        int w = Math.Max(1, vp.Width);
        int h = Math.Max(1, vp.Height);

        var navyBg = new Color(14, 34, 82);
        var gridCol = new Color(36, 66, 128, 96);
        var cardBg = new Color(10, 24, 60, 238);
        var gold = new Color(216, 163, 68);
        var errRed = new Color(218, 86, 86);
        var ivory = new Color(245, 240, 227);
        var muted = new Color(176, 184, 204);

        GraphicsDevice.Clear(navyBg);

        statusSpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
        for (int gx = 0; gx < w; gx += 40)
            statusSpriteBatch.Draw(statusPixel, new Rectangle(gx, 0, 1, h), gridCol);
        for (int gy = 0; gy < h; gy += 40)
            statusSpriteBatch.Draw(statusPixel, new Rectangle(0, gy, w, 1), gridCol);

        int cardW = Math.Min(w - 64, 920);
        int cardH = Math.Min(h - 64, 420);
        int cx = (w - cardW) / 2;
        int cy = (h - cardH) / 2;
        var card = new Rectangle(cx, cy, cardW, cardH);

        DayframeDrawing.DrawPanel(statusSpriteBatch, statusPixel, card, cardBg, errRed, borderThickness: 2);
        DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, "DAYFRAME // LOAD FAILED", cx + 24, cy + 20, scale: 3, errRed);
        DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, $"{(failureHeadline ?? "MISSING OR INVALID CONTENT").ToUpperInvariant()} [{(failureStage ?? "FAILED").ToUpperInvariant()}]", cx + 24, cy + 56, scale: 2, ivory);

        string[] lines;
        lock (reportSync)
        {
            lines = report.LoadErrors.Take(5)
                .Select(l => l.Replace("\r", " ").Replace("\n", " ").Trim())
                .Select(l => l.Length > 72 ? l[..69] + "..." : l)
                .ToArray();
        }
        int ly = cy + 92;
        foreach (var line in lines)
        {
            DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, line.ToUpperInvariant(), cx + 24, ly, scale: 2, muted);
            ly += 28;
        }
        DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, "LOG: FILES/DIAGNOSTICS/ANDROID-RUN.JSON", cx + 24, cy + cardH - 102, scale: 2, gold);

        int btnW = 220;
        int btnH = 52;
        int btnY = cy + cardH - btnH - 22;
        retryButtonRect = new Rectangle(cx + cardW - btnW * 2 - 40, btnY, btnW, btnH);
        exitButtonRect = new Rectangle(cx + cardW - btnW - 20, btnY, btnW, btnH);

        DayframeDrawing.DrawPanel(statusSpriteBatch, statusPixel, retryButtonRect, ivory, gold, borderThickness: 2);
        DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, "RETRY", retryButtonRect.X + 76, retryButtonRect.Y + 18, scale: 2, navyBg);
        DayframeDrawing.DrawPanel(statusSpriteBatch, statusPixel, exitButtonRect, navyBg, gold, borderThickness: 2);
        DayframeDrawing.DrawText(statusSpriteBatch, statusPixel, "EXIT", exitButtonRect.X + 82, exitButtonRect.Y + 18, scale: 2, ivory);

        statusSpriteBatch.End();
    }

    public void FinalizeReportState()
    {
        lock (reportSync)
        {
            if (lotFrames > 0 && lotUptime.Elapsed.TotalSeconds > 0.1)
                report.MeasuredFps = Math.Round(lotFrames / lotUptime.Elapsed.TotalSeconds, 2);
            else
                report.MeasuredFps = Math.Round(report.Frames / Math.Max(0.1, uptime.Elapsed.TotalSeconds), 2);

            report.RleImagesDecoded = AndroidBitmapCodec.RleImagesDecoded;
            report.GameContentInitialized = FSO.Content.Content.Get() != null;

            var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
            if (ts1?.vm != null)
            {
                report.VmReady = ts1.vm.Ready;
                report.Entities = ts1.vm.Entities.Count;
                report.Avatars = ts1.vm.Context?.ObjectQueries?.Avatars?.Count ?? 0;
                report.LastTick = ts1.vm.Scheduler.CurrentTickID;
                report.SimulationSpeed = ts1.vm.SpeedMultiplier;
                report.SelectedSimName = ts1.LotControl?.ActiveEntity?.ToString() ?? "";
            }

            report.LoadedAssemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetName().Name ?? "")
                .Where(n => !string.IsNullOrEmpty(n))
                .Order()
                .ToArray();
            report.ForbiddenAssemblies = report.LoadedAssemblies.Where(AndroidRunReport.IsForbidden).ToArray();

            report.Success =
                !startupFailed &&
                report.Frames > 0 &&
                report.IffValuesVerified &&
                report.BmpRleVerified &&
                report.ForbiddenAssemblies.Length == 0 &&
                report.GameContentInitialized &&
                report.NeighborhoodDrawn &&
                (!smoke || (report.LotDrawn && report.VmReady && report.Entities > 0 && report.Avatars > 0 && report.LastTick > report.FirstTick));
        }
    }

    public void WriteReportCheckpoint()
    {
        try
        {
            lock (reportSync)
            {
                var path = Path.Combine(diagnosticsDir, "android-run.json");
                File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            }
        }
        catch
        {
            // Ignore transient IO failures during backgrounding
        }
    }

    public new void Run() => base.Run(GameRunBehavior.Asynchronous);

    protected override void OnExiting(object sender, ExitingEventArgs args)
    {
        if (startupFailed || GameFacade.Screens == null)
        {
            FSO.Common.Utils.GameThread.SetKilled();
            return;
        }
        base.OnExiting(sender, args);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
#if DEBUG
            debugBridge?.Dispose();
            debugBridge = null;
#endif
            if (savedThreadsHandler != null)
            {
                VMTS1ActivatorNew.SavedThreadsLoaded -= savedThreadsHandler;
                savedThreadsHandler = null;
            }
            if (simulationFailureHandler != null)
            {
                VMThread.SimulationFailure -= simulationFailureHandler;
                simulationFailureHandler = null;
            }
            if (loadFailedHandler != null)
            {
                LoadingScreen.OnLoadFailed -= loadFailedHandler;
                loadFailedHandler = null;
            }
            report.CleanShutdown = true;
            FinalizeReportState();
            WriteReportCheckpoint();
            FSO.Common.Utils.GameThread.SetKilled();
            statusSpriteBatch?.Dispose();
            statusPixel?.Dispose();
        }
        base.Dispose(disposing);
    }
}

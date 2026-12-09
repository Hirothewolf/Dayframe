using System.Diagnostics;
using System.Text.Json;
using FSO.Client;
using FSO.Common;
using FSO.Files;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView;
using FSO.SimAntics.Engine;
using RuntimeLab.Frontend;
using RuntimeLab.Storage;
using Simitone.Client.UI.Panels;

// Stage 3 (Plug-and-Play Desktop): zero-argument launch (double-click) or standalone --installer
// automatically resolves Content/ adjacent to the binary and the per-user Dayframe workspace
// (%LocalAppData%/Dayframe on Windows, $XDG_DATA_HOME/dayframe or ~/.local/share/dayframe on Linux).
if (args.Length == 0 || (args.Length == 1 && args[0] == "--installer"))
{
    var defaultWorkspace = PlatformPaths.ResolveDefaultWorkspace();
    var defaultAssets = PlatformPaths.ResolveAssetDirectory();
    var defaultOutput = PlatformPaths.ResolveDefaultOutputDirectory(defaultWorkspace);
    Directory.CreateDirectory(defaultWorkspace);

    bool forceInstaller = args.Length == 1 && args[0] == "--installer";
    if (!forceInstaller
        && new DataWorkspace(defaultWorkspace).TryReadFrontendSessionPointer(out var existingSession)
        && existingSession != null
        && Ts1ContentPreflight.Check(existingSession.BasePath, existingSession.UserPath, defaultAssets).Ok)
    {
        args = [defaultWorkspace, existingSession.Id, defaultAssets, defaultOutput];
    }
    else
    {
        args = ["--installer", defaultWorkspace, defaultAssets, defaultOutput];
    }
}

// DF-INST-02: Desktop installer mode (pre-Content.Init, zero EA files required until import completes).
// Accepted forms:
//   RuntimeLab.Frontend (0 args -> auto-resolves workspace & Content/, launches game or installer)
//   RuntimeLab.Frontend --installer (1 arg -> opens installer on default user workspace)
//   RuntimeLab.Frontend --installer WORKSPACE ASSET_DIRECTORY OUTPUT_DIRECTORY
//   RuntimeLab.Frontend WORKSPACE --installer ASSET_DIRECTORY OUTPUT_DIRECTORY
//   RuntimeLab.Frontend WORKSPACE "" ASSET_DIRECTORY OUTPUT_DIRECTORY (when frontend-session.json is absent)
var explicitInstaller =
    (args.Length == 4 && args[0] == "--installer")
    || (args.Length == 4 && args[1] == "--installer")
    || (args.Length == 4 && string.IsNullOrWhiteSpace(args[1]) && !File.Exists(Path.Combine(Path.GetFullPath(args[0]), "frontend-session.json")));

if (explicitInstaller)
{
    var instWorkspace = Path.GetFullPath(args[0] == "--installer" ? args[1] : args[0]);
    var instAssets = Path.GetFullPath(args[2]);
    var instOutput = Path.GetFullPath(args[3]);
    var a12Check = Environment.GetEnvironmentVariable("DAYFRAME_INSTALLER_A12_CHECK") == "1";
    var a12Source = Environment.GetEnvironmentVariable("DAYFRAME_A12_SOURCE");
    var a12Lang = Environment.GetEnvironmentVariable("DAYFRAME_A12_LANG");
    var a12Captures = Environment.GetEnvironmentVariable("DAYFRAME_A12_CAPTURES");

    if (!File.Exists(Path.Combine(instAssets, "Content", "Fonts", "mobile.xnb"))
        || !File.Exists(Path.Combine(instAssets, "Content", "OGL", "Effects", "MSDFFont.xnb")))
    {
        Console.Error.WriteLine("Prepared Simitone UI font/shader assets are missing.");
        return 1;
    }

    Directory.CreateDirectory(instWorkspace);
    Directory.CreateDirectory(instOutput);
    Directory.SetCurrentDirectory(instAssets);

    var instStateDir = Path.Combine(instOutput, "installer-state");
    Directory.CreateDirectory(instStateDir);
    FSOEnvironment.UserDir = instStateDir.Replace('\\', '/') + "/";
    FSOEnvironment.ContentDir = "Content/";
    FSOEnvironment.GFXContentDir = Path.Combine(instAssets, "Content", "OGL").Replace('\\', '/') + "/";
    FSOEnvironment.DirectX = false;
    FSOEnvironment.Linux = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    FSOEnvironment.Enable3D = false;
    FSOEnvironment.SoftwareDepth = false;
    FSOEnvironment.UseMRT = true;
    FSOEnvironment.DPIScaleFactor = 1;
    FSOEnvironment.NoSound = true;
    FSOEnvironment.Args = "nosound";
    FSOEnvironment.GameThread = Thread.CurrentThread;
    GameFacade.DirectX = false;
    World.DirectX = false;
    FSO.Common.Rendering.Framework.IO.ClipboardHandler.Default = new PlatformClipboardHandler();
    FSO.Common.Rendering.Framework.GameScreen.IgnoreDeviceInput = a12Check;

    bool launchGame;
    string? completedSessionId;
    bool a12Ok;
    using (var installer = new InstallerGame(new InstallerRunOptions(
        instWorkspace,
        instAssets,
        instOutput,
        a12Check,
        a12Source,
        a12Lang,
        string.IsNullOrWhiteSpace(a12Captures) ? instOutput : Path.GetFullPath(a12Captures))))
    {
        installer.Run();
        launchGame = installer.LaunchGameAfterExit;
        completedSessionId = installer.CompletedSessionId;
        a12Ok = installer.A12CheckPassed;
    }

    if (a12Check && !a12Ok)
    {
        Console.Error.WriteLine("[a12-installer] Installer automation failed.");
        return 1;
    }

    if (launchGame && !string.IsNullOrWhiteSpace(completedSessionId))
    {
        // Clean process handoff (dfinst02-scout.md §1.3 Caminho A): fresh singletons, audio, cursor & Content.Init.
        var hostExe = Environment.ProcessPath ?? "dotnet";
        var dllPath = typeof(FrontendGame).Assembly.Location;
        var gameOut = Path.Combine(instOutput, "game-handoff");
        Directory.CreateDirectory(gameOut);

        var psi = new ProcessStartInfo { FileName = hostExe, UseShellExecute = false };
        if (Path.GetFileNameWithoutExtension(hostExe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(dllPath);
        psi.ArgumentList.Add(instWorkspace);
        psi.ArgumentList.Add(completedSessionId);
        psi.ArgumentList.Add(instAssets);
        psi.ArgumentList.Add(gameOut);
        if (a12Check)
        {
            psi.ArgumentList.Add("--smoke");
            psi.Environment["DAYFRAME_I18N_CHECK"] = "1";
            psi.Environment["DAYFRAME_I18N_ANY_LOT"] = "1";
            psi.Environment.Remove("DAYFRAME_LANG");
            psi.Environment.Remove("DAYFRAME_SETTINGS_ROOT");
        }
        else
        {
            // D6: ask the child game process to raise and focus its window on startup.
            psi.Environment["DAYFRAME_FOCUS_ON_START"] = "1";
        }
        using var child = Process.Start(psi) ?? throw new InvalidOperationException("Failed to launch game after installer.");
        if (!a12Check)
            PlatformHelpers.GrantForegroundPermission(child.Id);
        child.WaitForExit();
        if (a12Check)
        {
            var lotPng = Path.Combine(gameOut, "lot.png");
            var capDir = string.IsNullOrWhiteSpace(a12Captures) ? instOutput : Path.GetFullPath(a12Captures);
            if (File.Exists(lotPng))
                File.Copy(lotPng, Path.Combine(capDir, "a12-s8-lot-loaded.png"), overwrite: true);
        }
        return child.ExitCode;
    }

    return 0;
}

if (args.Length < 4 || args.Length > 5)
{
    Console.Error.WriteLine("Usage: Dayframe [WORKSPACE SESSION_ID ASSET_DIRECTORY OUTPUT_DIRECTORY [--smoke|--interaction|--nap|--food|--social|--transition|--buy-build|--navigation|--persistence|--character-creation|--npc-expansion|--fame|--vm-diagnostics|--switch-neighbourhood|--pets|--residents|--travel]]");
    Console.Error.WriteLine("   or: Dayframe --installer [WORKSPACE ASSET_DIRECTORY OUTPUT_DIRECTORY]");
    return 2;
}
if (args.Length == 5 && args[4] is not ("--smoke" or "--interaction" or "--nap" or "--food" or "--social" or "--transition" or "--buy-build" or "--navigation" or "--persistence" or "--character-creation" or "--npc-expansion" or "--fame" or "--vm-diagnostics" or "--switch-neighbourhood" or "--pets" or "--residents" or "--travel")) return 2;
// DF-UI-02: on disposable copies of UserData/UserData2, switches neighbourhood through the real chooser and back.
var testSwitchNeighbourhood = args.Length == 5 && args[4] == "--switch-neighbourhood";
var testPets = args.Length == 5 && args[4] == "--pets";
// DF-SAVE-04 / TP-03: loads the lot in DAYFRAME_LOT on disposable copies and checks its residents stay residents for 2 game days.
var testResidents = args.Length == 5 && args[4] == "--residents";
// Phone travel acceptance: the real pie entry, dialogs, lot selector and lot switch (DAYFRAME_LOT, DAYFRAME_TRAVEL_LOT, DAYFRAME_TRAVEL_ENTRY).
var testTravel = args.Length == 5 && args[4] == "--travel";
// Exit code of an interactive session (no test flag) that closed normally after the VM recovered from failures.
const int ExitCompletedWithSimulationFailures = 3;
var interactive = args.Length == 4;
// DF-VM-DIAG-01: loads the lot like --smoke, makes six synthetic routines fail and checks each failure report.
var testVmDiagnostics = args.Length == 5 && args[4] == "--vm-diagnostics";
var testNpc = args.Length == 5 && args[4] == "--npc-expansion";
// DF-FAME-01: loads the lot like --smoke, then runs the real Generic TS1 Calls 34/36 (FameScenario) and exits.
var testFame = args.Length == 5 && args[4] == "--fame";
var testCharacters = args.Length == 5 && args[4] == "--character-creation";
var testPersistence = args.Length == 5 && args[4] == "--persistence";
var testNavigation = args.Length == 5 && args[4] == "--navigation";
// SPEC-OPT-01: --smoke opt-in checks that save config.ini run on disposable copies of the saves.
var testFreeWill = (args.Length == 5 && args[4] == "--smoke" && Environment.GetEnvironmentVariable("DAYFRAME_FREEWILL_CHECK") == "1"
    || args.Length == 5 && args[4] == "--smoke" && Environment.GetEnvironmentVariable("DAYFRAME_PLAYOPTIONS_CHECK") == "1"
    || args.Length == 5 && args[4] == "--smoke" && Environment.GetEnvironmentVariable("DAYFRAME_A13B_CHECK") == "1"
    || args.Length == 5 && args[4] == "--smoke" && (Dfui08Check.Enabled || Dfui08F5Check.Enabled || I18nCheck.Enabled)); // SPEC-OPT-02 / DF-UI-08 / DF-I18N-01a/b checks also save config.ini
var testNap = args.Length == 5 && args[4] == "--nap";
var testFood = args.Length == 5 && args[4] == "--food";
var testSocial = args.Length == 5 && args[4] == "--social";
var testTransition = args.Length == 5 && args[4] == "--transition";
var testBuyBuild = args.Length == 5 && args[4] == "--buy-build";
var testInteraction = args.Length == 5 && args[4] is "--interaction" or "--nap" or "--food" or "--social" or "--transition";
var output = Path.GetFullPath(args[3]);
// --vm-diagnostics saves and reloads its lot (TP-02, P-05), so it also runs on disposable copies of the saves.
if (testNavigation || testPersistence || testCharacters || testNpc || testSwitchNeighbourhood || testPets || testResidents || testVmDiagnostics || testTravel || testFreeWill)
{
    try { NavigationScenario.RequireExternalOutput(output); }
    catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 2; }
}
if (testNpc && (Directory.Exists(output) || File.Exists(output)))
{
    Console.Error.WriteLine("NPC observations require a new output directory; existing evidence was not changed.");
    return 2;
}
Directory.CreateDirectory(output);
var report = new FrontendReport();
if (testTravel) report.Milestone = "Phone travel through the Simitone UI on disposable saves";
if (testNpc) report.Milestone = "M10 genuine expansion controller and NPC observation on disposable saves";
if (testFame) report.Milestone = "DF-FAME-01 fame Generic TS1 Calls 34/36 in game";
if (testVmDiagnostics) report.Milestone = "DF-VM-DIAG-01 SimAntics failure reports in game";
if (testSwitchNeighbourhood) report.Milestone = "DF-UI-02 neighbourhood switch through the chooser on disposable saves";
if (testPets) report.Milestone = "DF-PET-01 pet animation compatibility on disposable saves";
if (testResidents) report.Milestone = "DF-SAVE-04 TP-03 residents stay residents for 2 game days on disposable saves";
if (testCharacters) report.Milestone = "M9 actual character creation, move-in and reload on disposable external saves";
if (testPersistence) report.Milestone = "M8 real save/discard/cancel on authorized disposable external saves";
if (testNavigation) report.Milestone = "M7 directed region navigation; private external output";
if (testInteraction) report.Milestone = testSocial ? "Supplemental Sim-to-Sim interaction test" : "M3 real object interaction";
if (testBuyBuild) report.Milestone = "Supplemental Buy/Build mode test";
void WriteReport() => File.WriteAllText(Path.Combine(output, "frontend.json"),
    JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    report.Error = e.ExceptionObject.ToString();
    WriteReport();
    Console.Error.WriteLine(report.Error);
    // Avoid the platform crash dialog on an upstream loading-thread exception.
    Environment.Exit(1);
};
var failureLog = new SimulationFailureLog(output);
var sessionCompleted = false;
try
{
    var session = new DataWorkspace(args[0]).OpenLegacySession(args[1]);
    report.SessionId = session.Id;
    var assetDirectory = Path.GetFullPath(args[2]);
    if (!File.Exists(Path.Combine(assetDirectory, "Content", "OGL", "Effects", "2DWorldBatch.xnb")))
        throw new DirectoryNotFoundException("Prepared upstream assets are missing.");
    // DF-INIT-01: fail here, on the main thread and with a precise list, instead of deep inside
    // FreeSO's Content.Init on the unguarded loading thread (docs/ASSET_PIPELINE.md §3, §7).
    var preflight = Ts1ContentPreflight.Check(session.BasePath, session.UserPath, assetDirectory);
    report.ContentPreflight = preflight;
    foreach (var issue in preflight.Issues) Console.Error.WriteLine($"[content-preflight] {issue.Severity} {issue.Code} {issue.Path}: {issue.Message}");
    if (!preflight.Ok) throw new InvalidDataException(preflight.Summary());
    Directory.SetCurrentDirectory(assetDirectory);
    var persistenceUsers = testPersistence || testCharacters || testNpc || testSwitchNeighbourhood || testPets || testResidents || testVmDiagnostics || testTravel || testFreeWill ? PersistenceTestData.Prepare(session.UserPath, output) : null;
    FSOEnvironment.UserDir = (persistenceUsers ?? session.UserPath).Replace('\\', '/') + "/";
    FSOEnvironment.ContentDir = "Content/";
    FSOEnvironment.GFXContentDir = Path.Combine(assetDirectory, "Content", "OGL").Replace('\\', '/') + "/";
    // FS-02: DAYFRAME_DEBUG_OBJECTS=1 is the original game's debug_objects startup option; only with it do SimAntics
    // object errors show a dialog in TS1 (read by SimitoneGame, like nosimantics-exc).
    report.DebugObjects = Environment.GetEnvironmentVariable("DAYFRAME_DEBUG_OBJECTS")?.Trim().ToLowerInvariant() is "1" or "true";
    // ADR-019: audio enabled by default on desktop; opt-out via DAYFRAME_NOSOUND=1 for headless/CI runs.
    var noSound = Environment.GetEnvironmentVariable("DAYFRAME_NOSOUND")?.Trim().ToLowerInvariant() is "1" or "true";
    FSOEnvironment.Args = (noSound, report.DebugObjects) switch
    {
        (true, true) => "nosound debug_objects",
        (true, false) => "nosound",
        (false, true) => "debug_objects",
        _ => ""
    };
    FSOEnvironment.Enable3D = false;
    FSOEnvironment.SoftwareDepth = false;
    FSOEnvironment.UseMRT = true;
    FSOEnvironment.NoSound = noSound;
    FSOEnvironment.DirectX = false;
    FSOEnvironment.Linux = OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    FSOEnvironment.GameThread = Thread.CurrentThread;
    FSOEnvironment.RefreshRate = 30;
    GameFacade.DirectX = false;
    World.DirectX = false;
    FSO.Common.Rendering.Framework.IO.ClipboardHandler.Default = new PlatformClipboardHandler();
    VMTranslator.INSTANCE = new VMTranslator();
    FSO.SimAntics.Utils.VMTS1ActivatorNew.SavedThreadsLoaded += vm =>
    {
        // SPEC-BETA2 W6 recovery policy: never pass an unresolved saved routine into the interpreter. Kept in the host
        // so upstream consumers retain their original load behavior. Causes are differentiated: a stack whose invalid
        // frames all trace to an absent code owner (removed custom content) resets silently; anything else is a save
        // schema mismatch. Deserialization already adapts frames to the current schema through the version fields of
        // the thread/frame marshals, so a reset in this branch means that adaptation could not fully resolve the
        // routine, and it is reported and counted for the W6 regression check.
        var recovery = vm.Entities.Where(entity => SavedThreadRecovery.NeedsReset(entity.Thread?.Stack)).ToArray();
        foreach (var entity in recovery)
        {
            report.ReinitializedCount++;
            if (SavedThreadRecovery.OnlyOwnerMissing(entity.Thread?.Stack))
            {
                entity.Reset(vm.Context); // removed custom content: silent reset, no compatibility warning
                continue;
            }
            report.ReinitializedByVersionMismatch++;
            var warning = $"Reinitialized object {entity.ObjectID} ({entity}): an unavailable or invalid saved routine prevents exact resume.";
            report.CompatibilityWarnings.Add(warning);
            Console.Error.WriteLine(warning);
            entity.Reset(vm.Context);
        }
    };
    // DF-VM-DIAG-01: every failure the VM detects, with routine names, the loop cycle and a hint
    // (FreeSO patch 0020, docs/VM_DIAGNOSTICS.md). Each distinct failure is printed and logged once.
    report.SimulationFailureLog = failureLog.TextFile;
    VMThread.SimulationFailure += failure =>
    {
        var first = failureLog.Add(failure);
        if (failure.Severity == FSO.SimAntics.Engine.Diagnostics.VMFailureSeverity.Error)
        {
            report.SimulationErrorCount++;
            if (first && report.SimulationErrors.Count < 32) report.SimulationErrors.Add(failure.ToText());
        }
        else
        {
            report.SimulationWarningCount++;
            if (first && report.SimulationWarnings.Count < 64) report.SimulationWarnings.Add(failure.Summary());
        }
        if (first) Console.Error.WriteLine(failure.ToText());
    };
    // DF-I18N-01a/b: resolve language before the first GlobalSettings.Default access and before ContentStrings.
    // Automated runs keep allowSystemLanguage: false (deterministic pt-BR default); interactive runs follow Spec §7.3.
    var settingsRootOverride = Environment.GetEnvironmentVariable("DAYFRAME_SETTINGS_ROOT");
    var languageSettingsRoot = !string.IsNullOrWhiteSpace(settingsRootOverride)
        ? Path.GetFullPath(settingsRootOverride)
        : (interactive ? Path.GetFullPath(args[0]) : Path.Combine(output, "disposable-settings"));
    var languageReadRoot = !string.IsNullOrWhiteSpace(settingsRootOverride)
        ? Path.GetFullPath(settingsRootOverride)
        : args[0];
    var resolvedLanguage = WorkspaceLanguage.Resolve(
        languageReadRoot,
        Environment.GetEnvironmentVariable("DAYFRAME_LANG"),
        allowSystemLanguage: interactive);
    UIMainPanel.SavedWorkspaceLanguageTag = resolvedLanguage.Tag;
    UIMainPanel.SaveWorkspaceLanguage = tag =>
    {
        try
        {
            WorkspaceLanguage.WriteSettings(languageSettingsRoot, tag);
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[i18n] Failed to save workspace language '{tag}': {ex.Message}");
            return false;
        }
    };
    STR.DisplayLangCode = (STRLangCode)resolvedLanguage.Code;
    var settings = GlobalSettings.Default;
    var previousLanguageCode = settings.LanguageCode;
    settings.LanguageCode = resolvedLanguage.Code;
    // Persist LanguageCode into the session config.ini BEFORE overwriting display/refresh fields below,
    // and ONLY for interactive runs or disposable test copies (never mutate read-only local-data/sessions/).
    if ((interactive || persistenceUsers != null) && previousLanguageCode != settings.LanguageCode)
        settings.Save();
    settings.StartupPath = settings.TS1HybridPath = session.BasePath.Replace('\\', '/') + "/";
    settings.TS1HybridEnable = true;
    settings.TargetRefreshRate = 30;
    settings.GraphicsWidth = 1280;
    settings.GraphicsHeight = 800;
    settings.Windowed = true;
    // Legacy simulation resources mix STR tables with machine-readable data.
    // UI text selects settings.LanguageCode explicitly in the compatibility patch.
    STR.DefaultLangCode = STRLangCode.EnglishUS;
    settings.ClientVersion = "0";
    // DF-UI-03: automated runs force lighting on and anti-alias off (deterministic captures); an interactive session keeps
    // the values the Graphics options saved in config.ini, with anything outside 0/1 reset (lighting 1, anti-alias 0).
    if (!interactive || settings.LightingMode is not (0 or 1)) settings.LightingMode = 1;
    if (!interactive || settings.AntiAlias is not (0 or 1)) settings.AntiAlias = 0;
    // DF-UI-05: an interactive session runs at the frame rate chosen in the Graphics options (config.ini FrameRateLimit:
    // 30, 60 or 120) and with the interface chosen in the Play options; automated runs keep 30 frames per second and the
    // platform's interface, as before the options existed.
    if (interactive && settings.FrameRateLimit is 30 or 60 or 120) settings.TargetRefreshRate = settings.FrameRateLimit;
    if (!interactive || settings.UIMode is not (0 or 1 or 2)) settings.UIMode = 0;
    if (!interactive || settings.MobileUIScale is not (75 or 85 or 100 or 115 or 125)) settings.MobileUIScale = 100;
    settings.ComplexShaders = false;
    settings.EnableTransitions = false;
    // SPEC-OPT-02: automated runs keep simulating without window focus; an interactive session uses the stored setting.
    if (!interactive) settings.SimInBackground = true;
    // DF-UI-06: an interactive session plays the travel transitions (lots, travel, maps, neighbourhoods); automated runs skip
    // them, so the scenarios keep the direct timing they were written for. DAYFRAME_TRANSITIONS=1 turns them on to check them.
    Simitone.Client.UI.Panels.UITravelTransition.Enabled = interactive || Environment.GetEnvironmentVariable("DAYFRAME_TRANSITIONS") == "1";
    // Automated runs read no mouse/keyboard/touch from the device (patch 0062): a click or key from the person at the
    // computer once paused a --smoke run (tick stuck at 394, 2026-11-17). Scenarios inject their input directly; Esc still aborts.
    FSO.Common.Rendering.Framework.GameScreen.IgnoreDeviceInput = !interactive;
    var hudMoneyFreeLot = args.Length == 5 && args[4] == "--smoke" && Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_FREE_LOT") == "1";
    var hudMoneyCheck = Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_CHECK") == "1";
    var hudMoneyOk = true;
    var dfui08Ok = true;
    var i18nCheckOk = true;
    var a13bCheckOk = true;
    using (var game = new FrontendGame(args.Length == 5 && !testInteraction && !testBuyBuild && !testNavigation && !testPersistence && !testCharacters && !testNpc && !testSwitchNeighbourhood && !testPets && !testResidents && !testTravel, output, report, testInteraction, testNap, testTransition, testFood, testSocial, testBuyBuild, testNavigation, testFreeWill ? null : persistenceUsers, testCharacters, testNpc, testFame, testVmDiagnostics, testSwitchNeighbourhood, testPets, testResidents, testTravel, resolvedLanguage))
    {
        ImageLoaderHelpers.BitmapFunction = game.DecodeBitmap;
        ImageLoaderHelpers.SavePNGFunc = game.EncodePng;
        game.Run();
        hudMoneyOk = game.HudMoneyCheckOk;
        dfui08Ok = game.Dfui08CheckOk;
        i18nCheckOk = game.I18nCheckOk;
        a13bCheckOk = game.A13bCheckOk;
    }
    report.CleanShutdown = true;
    report.LoadedAssemblies = AppDomain.CurrentDomain.GetAssemblies().Select(x => x.GetName().Name!).Order().ToArray();
    report.ForbiddenAssemblies = report.LoadedAssemblies.Where(x => x == "FSO.Client" || x == "FSO.IDE"
        || x == "FSO.Windows" || x.StartsWith("FSO.Server") || x.StartsWith("FSO.SimAntics.JIT")).ToArray();
    // The session did what was asked; simulation errors are judged separately below.
    sessionCompleted = report.ForbiddenAssemblies.Length == 0
        && (!hudMoneyCheck || hudMoneyOk)
        && ((Dfui08Check.Enabled || Dfui08F5Check.Enabled) && args.Length == 5 && args[4] == "--smoke" ? dfui08Ok
            : I18nCheck.Enabled && args.Length == 5 && args[4] == "--smoke" ? i18nCheckOk
            : Environment.GetEnvironmentVariable("DAYFRAME_A13B_CHECK") == "1" && args.Length == 5 && args[4] == "--smoke" ? a13bCheckOk
            : testTravel ? report.Travel?.Success == true : testResidents ? report.Residents?.Success == true : testPets ? report.Pets?.Success == true : testSwitchNeighbourhood ? report.NeighbourhoodSwitch?.Success == true : testVmDiagnostics ? report.VmDiagnostics?.Success == true : testFame ? report.Fame?.Success == true : testNpc ? report.NpcExpansion?.Success == true : testCharacters ? report.CharacterCreation?.Success == true : testPersistence ? report.Persistence?.Success == true : testNavigation ? report.Navigation?.Success == true : report.NeighborhoodDrawn
        && (testInteraction ? report.Interaction?.Success == true || report.NeedInteraction?.Success == true || report.FoodInteraction?.Success == true || report.SocialInteraction?.Success == true || report.Transition?.Success == true : testBuyBuild ? report.BuyBuildMode?.Success == true : hudMoneyFreeLot ? (report.LotDrawn && report.VmReady && report.Entities > 0 && report.LoadErrors.Length == 0) : args.Length != 5 || (report.LotDrawn && report.VmReady && report.Entities > 0
            && report.Avatars > 0 && report.LastTick > report.FirstTick && report.LoadErrors.Length == 0
            && report.ReadyFrames >= FrontendGame.SmokeReadyFrames && report.FinalLotDrawn && report.OptionsPanelOpened
            // ADR-015: at 500/21 (~23.81) ticks/s and 30 Hz RefreshRate, 1800 ready frames advance ~1428 ticks.
            && report.LastTick - report.FirstTick >= ((FrontendGame.SmokeReadyFrames * 500) / (21 * 30)) - 2)));
    // --vm-diagnostics causes errors on purpose; any error beyond those still fails the run.
    var unexpectedErrors = report.SimulationErrorCount - (testVmDiagnostics ? report.VmDiagnostics?.ExpectedErrors ?? 0 : 0);
    report.Success = sessionCompleted && unexpectedErrors == 0;
}
catch (Exception e) { report.Error = e.ToString(); Console.Error.WriteLine(e); }
failureLog.Close();
WriteReport();
if (failureLog.Errors + failureLog.Warnings > 0)
    Console.Error.WriteLine($"SimAntics: {failureLog.Errors} erro(s) e {failureLog.Warnings} aviso(s) de simulacao. Detalhes: {failureLog.TextFile}");
if (interactive && sessionCompleted && !report.Success)
{
    // The game ran and closed normally; the VM reset the failing objects and went on.
    Console.Error.WriteLine("A sessao terminou normalmente, mas o motor reiniciou objetos que falharam durante o jogo.");
    return ExitCompletedWithSimulationFailures;
}
return report.Success ? 0 : 1;

using System.Diagnostics;
using FSO.Client;
using FSO.Common.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client;
using Simitone.Client.UI.Screens;
using RuntimeLab.Imaging;
using RuntimeLab.Storage;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using Simitone.Client.UI.Panels;

namespace RuntimeLab.Frontend;

internal sealed class FrontendGame(bool smoke, string output, FrontendReport report, bool testInteraction = false, bool testNap = false, bool testTransition = false, bool testFood = false, bool testSocial = false, bool testBuyBuild = false, bool testNavigation = false, string? persistenceUsers = null, bool testCharacters = false, bool testNpc = false, bool testFame = false, bool testVmDiagnostics = false, bool testSwitchNeighbourhood = false, bool testPets = false, bool testResidents = false, bool testTravel = false, ResolvedLanguage? resolvedLanguage = null) : SimitoneGame
{
    private readonly TravelScenario? travelScenario = testTravel ? new() : null;
    private readonly ResidentsScenario? residentsScenario = testResidents ? new() : null;
    private readonly VmDiagnosticsScenario? vmDiagnosticsScenario = testVmDiagnostics ? new() : null;
    private readonly NeighbourhoodSwitchScenario? neighbourhoodSwitchScenario = testSwitchNeighbourhood ? new() : null;
    private readonly PetScenario? petScenario = testPets ? new(output) : null;
    private readonly PersistenceScenario? persistenceScenario = persistenceUsers != null && !testCharacters && !testNpc && !testSwitchNeighbourhood && !testPets && !testResidents && !testVmDiagnostics && !testTravel ? new(output, persistenceUsers) : null;
    private readonly NpcExpansionScenario? npcScenario = testNpc ? new(output) : null;
    private readonly FameScenario? fameScenario = testFame ? new() : null;
    private readonly CharacterCreationScenario? characterScenario = testCharacters && !CasUiCheck.Enabled ? new(output, persistenceUsers!) : null;
    private readonly CasUiCheck? casUiCheck = testCharacters && CasUiCheck.Enabled ? new() : null;
    private readonly Dfui08Check? dfui08Check = smoke && Dfui08Check.Enabled ? new() : null;
    private readonly Dfui08F5Check? dfui08F5Check = smoke && !Dfui08Check.Enabled && Dfui08F5Check.Enabled ? new(output) : null;
    private readonly I18nCheck? i18nCheck = smoke && !Dfui08Check.Enabled && !Dfui08F5Check.Enabled && I18nCheck.Enabled && resolvedLanguage != null ? new(resolvedLanguage) : null;
    private readonly NavigationScenario? navigationScenario = testNavigation ? new(output) : null;
    private readonly InteractionScenario? interactionScenario = testInteraction && !testNap && !testTransition && !testFood && !testSocial ? new(output) : null;
    private readonly NeedInteractionScenario? needScenario = testNap ? new(output) : null;
    private readonly FoodInteractionScenario? foodScenario = testFood ? new(output) : null;
    private readonly SocialInteractionScenario? socialScenario = testSocial ? new(output) : null;
    private readonly TransitionScenario? transitionScenario = testTransition ? new(output) : null;
    private readonly BuyBuildModeScenario? buyBuildScenario = testBuyBuild ? new(output) : null;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly HangWatchdog? hangWatchdog = HangWatchdog.StartIfRequested(output);
    private readonly VmStallProbe? vmStallProbe = VmStallProbe.StartIfRequested(output);
    private readonly MotiveTrace? motiveTrace = MotiveTrace.StartIfRequested(output);
    private int neighborhoodFrames;
    private int readyFrames;
    private int optionsCheckFrames;
    private int speedBeforeOptions;
    private bool panelActiveBeforeOptions;
    private int pipExpFrames;
    private int speedBeforePipExp;
    private bool loadingLot;
    private bool forceExit;
    private readonly Dictionary<short, FSO.LotView.Model.LotTilePos> initialAvatarPositions = [];
    private readonly HashSet<short> movedAvatars = [];
    public const int SmokeReadyFrames = 1800;
    private readonly HashSet<UIMobileAlert> handledNotices = [];
    private readonly Dictionary<UIMobileAlert, int> openAlertFrames = [];
    // Dialog titles come from the game's STR# tables in the UI language (Portuguese since the 2026-11-01 STR changes).
    // Portuguese titles as found in GameData/Objects/Objects.far: "Ônibus Escolar", "Carro da Empresa", "Parabéns!".
    private static bool IsTransportTitle(string label) => label is "School Bus" or "Car Pool" or "Ônibus Escolar" or "Carro da Empresa";
    private static bool IsSkillTitle(string label) => label is "Congratulations!" or "Parabéns!";

    // DF-PERF-01 (desktop): CPU time and main-thread allocation of the engine's own Update/Draw,
    // sampled on the lot from ready frame 150 until the final capture. GPU time and Present are not included.
    private readonly FramePerfSampler perf = new();
    private bool PerfWindow => smoke && report.Stage == "lot" && readyFrames > 150 && !report.FinalLotDrawn;

    private bool cursorCheckDone;
    private bool hardwareProviderWired;
    private bool dfdbg01CheckDone;
    private bool focusOnStartPending = Environment.GetEnvironmentVariable("DAYFRAME_FOCUS_ON_START") == "1";
    private int focusRetryFrames;
#if DEBUG
    private RuntimeLab.DebugBridge.DebugBridgeServer? debugBridge;
    private bool? debugFixedTimeStepOverride;

    protected override void Initialize()
    {
        base.Initialize();
        debugBridge ??= new RuntimeLab.DebugBridge.DebugBridgeServer(
            EncodeScaledJpeg,
            msg => Console.WriteLine($"[debug-bridge] {msg}"),
            msg => Console.Error.WriteLine($"[debug-bridge] {msg}"),
            applyLoopSettings: ApplyLoopSettings,
            getVsync: () => Graphics.SynchronizeWithVerticalRetrace,
            getFixedTimeStep: () => IsFixedTimeStep,
            getTargetElapsedMs: () => TargetElapsedTime.TotalMilliseconds);
    }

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
            FSO.Common.FSOEnvironment.RefreshRate = targetFps.Value;
        }
        return (Graphics.SynchronizeWithVerticalRetrace, IsFixedTimeStep, TargetElapsedTime.TotalMilliseconds);
    }

    private byte[] EncodeScaledJpeg(byte[] rgba, int srcW, int srcH, int maxWidth, int quality)
    {
        int dstW = srcW > maxWidth ? maxWidth : srcW;
        int dstH = srcW > maxWidth ? Math.Max(1, (int)Math.Round(srcH * (double)dstW / srcW)) : srcH;

        byte[] scaled = new byte[dstW * dstH * 4];
        if (dstW == srcW && dstH == srcH)
        {
            Buffer.BlockCopy(rgba, 0, scaled, 0, scaled.Length);
            for (int i = 3; i < scaled.Length; i += 4)
                scaled[i] = 255;
        }
        else
        {
            for (int dy = 0; dy < dstH; dy++)
            {
                int y0 = (int)((long)dy * srcH / dstH);
                int y1 = Math.Max(y0 + 1, (int)((long)(dy + 1) * srcH / dstH));
                for (int dx = 0; dx < dstW; dx++)
                {
                    int x0 = (int)((long)dx * srcW / dstW);
                    int x1 = Math.Max(x0 + 1, (int)((long)(dx + 1) * srcW / dstW));
                    long r = 0, g = 0, b = 0;
                    int count = 0;
                    for (int sy = y0; sy < y1; sy++)
                    {
                        int rowOffset = sy * srcW * 4;
                        for (int sx = x0; sx < x1; sx++)
                        {
                            int o = rowOffset + sx * 4;
                            r += rgba[o];
                            g += rgba[o + 1];
                            b += rgba[o + 2];
                            count++;
                        }
                    }
                    int dstIdx = (dy * dstW + dx) * 4;
                    scaled[dstIdx] = (byte)(r / count);
                    scaled[dstIdx + 1] = (byte)(g / count);
                    scaled[dstIdx + 2] = (byte)(b / count);
                    scaled[dstIdx + 3] = 255;
                }
            }
        }

        using var tex = new Texture2D(GraphicsDevice, dstW, dstH);
        tex.SetData(scaled);
        using var ms = new MemoryStream();
        tex.SaveAsJpeg(ms, dstW, dstH);
        return ms.ToArray();
    }
#endif

    // Opt-in (DAYFRAME_CURSOR_CHECK=1): each cursor built from the game's .cur files must keep its transparent mask.
    // A cursor with no transparent pixel is drawn as a solid square.
    private void RunCursorCheck()
    {
        cursorCheckDone = true;
        var cursors = GameFacade.Cursor;
        if (cursors == null)
        {
            Console.WriteLine("[cursor-check] FAIL: no cursor manager");
            return;
        }
        int pass = 0, fail = 0;
        var types = new[]
        {
            FSO.Common.Rendering.Framework.CursorType.LiveNothing, FSO.Common.Rendering.Framework.CursorType.LiveObjectAvail,
            FSO.Common.Rendering.Framework.CursorType.LiveObjectUnavail, FSO.Common.Rendering.Framework.CursorType.LivePerson,
            FSO.Common.Rendering.Framework.CursorType.LiveObject3Star, FSO.Common.Rendering.Framework.CursorType.SimsRotate,
            FSO.Common.Rendering.Framework.CursorType.SimsMove, FSO.Common.Rendering.Framework.CursorType.SimsPlace,
            FSO.Common.Rendering.Framework.CursorType.Hourglass, FSO.Common.Rendering.Framework.CursorType.ArrowUp,
            FSO.Common.Rendering.Framework.CursorType.ArrowDownLeft,
        };
        foreach (var type in types)
        {
            cursors.SetCursor(type);
            var texture = cursors.GetCurrentGroup().Texture;
            if (texture == null)
            {
                fail++;
                Console.WriteLine($"[cursor-check] FAIL {type}: no texture");
                continue;
            }
            // Only the base 32x32 cursor area: the star variants draw it at (0,0) of a larger, transparent texture.
            var area = new Rectangle(0, 0, Math.Min(32, texture.Width), Math.Min(32, texture.Height));
            var pixels = new Color[area.Width * area.Height];
            texture.GetData(0, area, pixels, 0, pixels.Length);
            int clear = pixels.Count(p => p.A == 0), solid = pixels.Count(p => p.A == 255);
            var ok = clear > 0 && solid > 0;
            if (ok) pass++; else fail++;
            Console.WriteLine($"[cursor-check] {(ok ? "PASS" : "FAIL")} {type}: {texture.Width}x{texture.Height} transparent={clear} opaque={solid}");
            using (var png = File.Create(Path.Combine(output, $"cursor-{type}.png"))) texture.SaveAsPng(png, texture.Width, texture.Height);
        }
        cursors.SetCursor(FSO.Common.Rendering.Framework.CursorType.Normal);
        Console.WriteLine($"[cursor-check] {pass} PASS, {fail} FAIL");
    }

    protected override void Update(GameTime gameTime)
    {
        if (!hardwareProviderWired)
        {
            hardwareProviderWired = true;
            UIDebugOverlay.HardwareInfoProvider = HardwareInfoReader.ReadDesktop;
        }
        var sample = PerfWindow;
        var updateStart = perf.Begin(sample);
#if DEBUG
        var bridgeUpdStart = Stopwatch.GetTimestamp();
#endif
        base.Update(gameTime);
        perf.EndUpdate(sample, updateStart);
#if DEBUG
        if (debugFixedTimeStepOverride.HasValue)
            IsFixedTimeStep = debugFixedTimeStepOverride.Value;
        debugBridge?.ProcessUpdate(gameTime, (Stopwatch.GetTimestamp() - bridgeUpdStart) * 1000.0 / Stopwatch.Frequency, report.SimulationErrors.Count);
#endif
        if (focusOnStartPending)
        {
            focusRetryFrames++;
            if (Window.Handle != IntPtr.Zero)
            {
                Win32Helpers.FocusWindow(Window.Handle);
                if (IsActive || focusRetryFrames >= 20)
                    focusOnStartPending = false;
            }
        }
        if (!cursorCheckDone && Environment.GetEnvironmentVariable("DAYFRAME_CURSOR_CHECK") == "1") RunCursorCheck();
        hangWatchdog?.Mark((GameFacade.Screens?.CurrentUIScreen as TS1GameScreen)?.vm);
        Window.Title = "Laboratório TS1 - sessão isolada";
        if (GameFacade.Screens?.CurrentUIScreen is LoadingScreen loading)
        {
            // D12: the loading lines come from the language tables (LoadingScreen.LoadText), not from fixed Portuguese text.
            report.Stage = "content-" + FSO.Content.Content.LoadProgress;
        }
        if (casUiCheck != null)
        {
            casUiCheck.Update();
            if (casUiCheck.Finished)
            {
                report.CharacterCreation = new CharacterCreationReport { Success = casUiCheck.Passed, Phase = "cas-check" };
                forceExit = true;
                Exit();
            }
        }
        if (GameFacade.Screens?.CurrentUIScreen is TS1GameScreen screen)
        {
            if (dfui08F5Check != null)
            {
                dfui08F5Check.Update(screen);
                if (dfui08F5Check.Finished)
                {
                    Dfui08CheckOk = dfui08F5Check.Passed;
                    forceExit = true;
                    Exit();
                }
                return;
            }
            if (dfui08Check != null)
            {
                dfui08Check.Update(screen);
                if (dfui08Check.Finished)
                {
                    Dfui08CheckOk = dfui08Check.Passed;
                    if (!dfui08Check.Passed) throw new InvalidOperationException("DF-UI-08 verification failed.");
                    forceExit = true;
                    Exit();
                }
                return;
            }
            if (npcScenario != null)
            {
                report.NpcExpansion = npcScenario.Report;
                npcScenario.Update(screen);
            }
            if (petScenario != null)
            {
                report.Pets = petScenario.Report;
                petScenario.Update(screen);
            }
            if (residentsScenario != null)
            {
                report.Residents = residentsScenario.Report;
                residentsScenario.Update(screen);
            }
            if (travelScenario != null)
            {
                report.Travel = travelScenario.Report;
                travelScenario.Update(screen);
            }
            if (characterScenario != null)
            {
                report.CharacterCreation = characterScenario.Report;
                characterScenario.Update(screen);
            }
            if (persistenceScenario != null)
            {
                report.Persistence = persistenceScenario.Report;
                persistenceScenario.Update(screen);
            }
            if (testNavigation)
            {
                report.Navigation = navigationScenario!.Report;
                navigationScenario.Update(screen);
            }
            if (smoke || testInteraction || persistenceScenario != null || testCharacters || testNpc || testPets || testResidents || testTravel)
            {
                var notice = screen.GetChildren().OfType<UIMobileAlert>().FirstOrDefault(x =>
                {
                    if (handledNotices.Contains(x) || x.InterpolatedAnimation < 1f
                        || x.ButtonMap.Count != 1 || !x.ButtonMap.ContainsKey(FSO.Client.UI.Controls.UIAlertButtonType.OK))
                        return false;
                    var labels = x.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>()
                        .Select(label => label.Caption ?? "")
                        .ToArray();
                    var supportedTransportNotice = labels.Any(IsTransportTitle);
                    var supportedSkillNotice = labels.Any(IsSkillTitle)
                        && labels.Any(label => (label.Contains("received one ", StringComparison.OrdinalIgnoreCase)
                                && label.EndsWith(" Skill Point.", StringComparison.OrdinalIgnoreCase))
                            || (label.Contains("recebeu ", StringComparison.Ordinal) && label.Contains(" ponto de ", StringComparison.Ordinal)));
                    // SPEC-CTRL-01: the expansion controllers created on lot load show OK-only help notices (taxi company,
                    // Old Town, Studio Town, "Você está desanimado?"); the player dismisses them with OK, so does the fixture.
                    return supportedTransportNotice || supportedSkillNotice || labels.Any(label => label.Length > 0);
                });
                if (notice != null)
                {
                    var labels = notice.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>()
                        .Select(label => label.Caption ?? "")
                        .ToArray();
                    var title = labels.FirstOrDefault(label => IsTransportTitle(label) || IsSkillTitle(label));
                    var skillNotice = title != null && IsSkillTitle(title);
                    if (title == null) title = "help notice: " + string.Join(" | ", labels.Where(label => label.Length > 0)).Replace('\n', ' ');
                    else Capture(skillNotice ? "skill-point-notice.png"
                        : title is "School Bus" or "Ônibus Escolar" ? "school-bus-notice.png" : "car-pool-notice.png");
                    var button = notice.ButtonMap[FSO.Client.UI.Controls.UIAlertButtonType.OK];
                    button.OnButtonClick += _ => report.InformationalDialogsAcknowledged.Add(
                        skillNotice ? "Congratulations! (skill point)" : title);
                    // Smoke fixture only: exercise the real OK button handler, including a blocking response if needed.
                    var dispatch = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? throw new MissingMethodException("UIButton mouse dispatch is unavailable.");
                    GameThread.NextUpdate(state =>
                    {
                        dispatch.Invoke(button, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, state]);
                        dispatch.Invoke(button, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, state]);
                    });
                    handledNotices.Add(notice);
                }
                // The help-system offer ("Sistema de Ajuda" / "Help System" / "Sistema de ayuda", Yes/No) blocks the VM until answered; a controller
                // created on lot load can show it as early as tick 4. The fixture answers No, as a player would.
                var helpOffer = screen.GetChildren().OfType<UIMobileAlert>().FirstOrDefault(x => !handledNotices.Contains(x)
                    && x.InterpolatedAnimation >= 1f && x.ButtonMap.ContainsKey(FSO.Client.UI.Controls.UIAlertButtonType.No)
                    && x.ButtonMap.ContainsKey(FSO.Client.UI.Controls.UIAlertButtonType.Yes)
                    && x.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().Any(l =>
                        string.Equals(l.Caption, "Sistema de Ajuda", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(l.Caption, "Help System", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(l.Caption, "Sistema de ayuda", StringComparison.OrdinalIgnoreCase)));
                if (helpOffer != null)
                {
                    var no = helpOffer.ButtonMap[FSO.Client.UI.Controls.UIAlertButtonType.No];
                    var dispatchNo = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? throw new MissingMethodException("UIButton mouse dispatch is unavailable.");
                    GameThread.NextUpdate(state =>
                    {
                        dispatchNo.Invoke(no, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, state]);
                        dispatchNo.Invoke(no, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, state]);
                    });
                    report.InformationalDialogsAcknowledged.Add("help system offer: No");
                    handledNotices.Add(helpOffer);
                }
                foreach (var alert in screen.GetChildren().OfType<UIMobileAlert>())
                {
                    // Only alerts left open and unacknowledged for 300 frames (10 s at 30 FPS) count as stuck.
                    if (handledNotices.Contains(alert) || report.UnhandledDialogs.Count >= 10) continue;
                    openAlertFrames[alert] = openAlertFrames.GetValueOrDefault(alert) + 1;
                    if (openAlertFrames[alert] != 300) continue;
                    var text = string.Join(" | ", alert.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>()
                        .Select(label => label.Caption ?? "").Where(caption => caption.Length > 0));
                    text += " [buttons: " + string.Join(",", alert.ButtonMap.Keys) + "]";
                    if (!report.UnhandledDialogs.Contains(text)) report.UnhandledDialogs.Add(text);
                }
            }
            if (screen.vm == null)
            {
                report.Stage = "neighborhood";
                neighborhoodFrames++;
                if (PetMeshCheck.Enabled && neighborhoodFrames == 60) PetMeshCheck.Run();
                if (neighbourhoodSwitchScenario != null)
                {
                    report.NeighbourhoodSwitch = neighbourhoodSwitchScenario.Report;
                    neighbourhoodSwitchScenario.Update(screen, neighborhoodFrames);
                }
                if ((smoke || testInteraction || testBuyBuild) && report.NeighborhoodDrawn && neighborhoodFrames >= 100 && !loadingLot)
                {
                    loadingLot = true;
                    if (smoke && Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_FREE_LOT") == "1")
                    {
                        var neigh = FSO.Content.Content.Get().Neighborhood;
                        var occupied = neigh.MainResource.List<FAMI>()
                            .Where(x => x.HouseNumber > 0)
                            .Select(x => (short)x.HouseNumber)
                            .ToHashSet();
                        var freeLot = neigh.ZoningDictionary.Keys
                            .Where(h => h > 0 && h < 90 && !occupied.Contains(h) && File.Exists(neigh.GetHousePath(h)))
                            .OrderBy(h => h)
                            .FirstOrDefault();
                        if (freeLot <= 0) throw new InvalidDataException("No empty registered residential lot is available for DAYFRAME_HUD_MONEY_FREE_LOT.");
                        report.LotId = freeLot;
                    }
                    else if (smoke && i18nCheck != null)
                    {
                        report.LotId = 7;
                    }
                    else
                    {
                        var family = FSO.Content.Content.Get().Neighborhood.MainResource.List<FAMI>()
                            .Where(x => x.HouseNumber > 0 && x.HouseNumber < 90 && x.FamilyGUIDs.Length > 0)
                            .OrderBy(x => x.HouseNumber).FirstOrDefault()
                            ?? throw new InvalidDataException("No occupied residential lot is available for the smoke test.");
                        report.LotId = family.HouseNumber;
                    }
                    report.Stage = "loading-lot";
                    // Opt-in check (simitone/0014): open a lot info panel (Enter/More) first, as a user click on the map would,
                    // then enter the lot directly; the panel must not stay over the live lot.
                    if (Environment.GetEnvironmentVariable("DAYFRAME_HOUSESELECT_CHECK") == "1" && screen.TS1NeighPanel != null)
                    {
                        screen.TS1NeighPanel.SelectHouse(report.LotId);
                        Console.WriteLine($"[house-select] opened before entry: {screen.TS1NeighPanel.LastHS != null}");
                    }
                    GameThread.NextUpdate(_ => screen.PlayHouse((short)report.LotId,
                        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault()));
                }
            }
            else
            {
                report.VmReady = screen.vm.Ready;
                report.Entities = screen.vm.Entities.Count;
                report.Avatars = screen.vm.Entities.OfType<VMAvatar>().Count();
                report.LoadErrors = screen.vm.LoadErrors.Select(x => x.ToString()).ToArray();
                if (report.VmReady)
                {
                    report.Stage = "lot";
                    if (!ReferenceEquals(loopLimitVm, screen.vm))
                    {
                        loopLimitVm = screen.vm;
                        LogLoopLimit("lot ready");
                        if (Environment.GetEnvironmentVariable("DAYFRAME_ZOOM_CHECK") == "1")
                        {
                            // Opt-in check (simitone/0016): 100 wheel notches toward the camera must not zoom past the nearest
                            // level (TargetZoom 1, the zoom buttons' maximum). Fed through the lot's own touch/wheel helper.
                            var touch = screen.LotControl.Touch;
                            screen.LotControl.TargetZoom = 1f;
                            FSO.Common.Rendering.Framework.Model.UpdateState Wheel(int value) => new FSO.Common.Rendering.Framework.Model.UpdateState
                            {
                                Time = new GameTime(), WindowFocused = true, MouseOverWindow = true,
                                MouseState = new Microsoft.Xna.Framework.Input.MouseState(400, 300, value, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released, ButtonState.Released),
                            };
                            touch.Update(Wheel(0));
                            for (int notch = 1; notch <= 100; notch++) touch.Update(Wheel(notch * 120));
                            Console.WriteLine($"[zoom-check] after 100 wheel notches: TargetZoom={screen.LotControl.TargetZoom:F2} (max level 1.00)");
                            screen.LotControl.TargetZoom = 1f;
                        }
                        if (Environment.GetEnvironmentVariable("DAYFRAME_HOUSESELECT_CHECK") == "1")
                            Console.WriteLine($"[house-select] lot info panels on the live lot screen: {screen.GetChildren().OfType<Simitone.Client.UI.Panels.UIHouseSelectPanel>().Count()}");
                    }
                    if (readyFrames == 0) report.FirstTick = screen.vm.Scheduler.CurrentTickID;
                    report.LastTick = screen.vm.Scheduler.CurrentTickID;
                    readyFrames++;
                    report.ReadyFrames = readyFrames;
                    foreach (var avatar in screen.vm.Entities.OfType<VMAvatar>())
                    {
                        var position = avatar.Position;
                        if (!initialAvatarPositions.TryAdd(avatar.ObjectID, position)
                            && initialAvatarPositions[avatar.ObjectID] != position) movedAvatars.Add(avatar.ObjectID);
                    }
                    report.AvatarsMoved = movedAvatars.Count;
                    if (fameScenario != null)
                    {
                        report.Fame = fameScenario.Report;
                        fameScenario.Update(screen, readyFrames);
                    }
                    if (vmDiagnosticsScenario != null)
                    {
                        report.VmDiagnostics = vmDiagnosticsScenario.Report;
                        vmDiagnosticsScenario.Update(screen, readyFrames);
                    }
                    if (i18nCheck != null && !i18nCheck.Finished && report.LotDrawn)
                    {
                        i18nCheck.Run(screen, report);
                        I18nCheckOk = i18nCheck.Passed;
                        forceExit = true;
                        Exit();
                        return;
                    }
                    if (smoke && Environment.GetEnvironmentVariable("DAYFRAME_A13B_CHECK") == "1" && report.LotDrawn && screen.Frontend?.MainPanel is { } a13bMainPanel)
                    {
                        if (StepA13bCheck(screen, a13bMainPanel))
                        {
                            forceExit = true;
                            Exit();
                            return;
                        }
                    }
                    var hudMoneyFreeLot = smoke && Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_FREE_LOT") == "1";
                    var hudMoneyCheck = Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_CHECK") == "1";
                    if (hudMoneyCheck && smoke && !hudMoneyCheckDone && report.LotDrawn && readyFrames >= 75)
                    {
                        hudMoneyCheckDone = true;
                        RunHudMoneyCheck(screen, hudMoneyFreeLot);
                    }
                    if (hudMoneyCheck && smoke && !hudMoneyFreeLot && readyFrames == 180 && pendingCapture == null)
                    {
                        pendingCapture = "hud-normal-money.png";
                    }
                    var playOptionsCheck = Environment.GetEnvironmentVariable("DAYFRAME_PLAYOPTIONS_CHECK") == "1";
                    var optionsEndFrame = playOptionsCheck ? 290 : 90; // the Play/Graphics/Mobile Options checks need time for their captures
                    if (smoke && !hudMoneyFreeLot && optionsCheckFrames <= optionsEndFrame && screen.Frontend?.MainPanel is { } mainPanel
                        && !(optionsCheckFrames == 29 && (screen.vm.GlobalBlockingDialog != null // open Options only with no blocking dialog: the restore below would undo its OK
                            || screen.GetChildren().OfType<UIMobileAlert>().Any() // nor while a lot-start notice is on screen or still due:
                            || screen.vm.Scheduler.CurrentTickID < 60))) // the speed read between two notices is paused and would be restored as paused
                    {
                        // DF-UI-01: building the Options panel loads every option icon; a missing one threw in UIButtonSubpanel.
                        // Simitone pauses outside Live (SpeedMultiplier -1) and returns paused (0), so restore the prior speed.
                        optionsCheckFrames++;
                        if (optionsCheckFrames == 30)
                        {
                            speedBeforeOptions = screen.vm.SpeedMultiplier;
                            mainPanel.SetMode(UIMainPanelMode.OPTIONS);
                            if (playOptionsCheck)
                            {
                                // Show the panel as the Options button does (open, then strip category 0, as its click does) for the captures.
                                panelActiveBeforeOptions = mainPanel.PanelActive;
                                if (!mainPanel.PanelActive) mainPanel.Open();
                                mainPanel.Switcher.Select(0);
                            }
                        }
                        else if (optionsCheckFrames == 45 && Environment.GetEnvironmentVariable("DAYFRAME_FREEWILL_CHECK") == "1")
                            FreeWillOptionCheck(screen, mainPanel);
                        else if (optionsCheckFrames == 50 && playOptionsCheck)
                            mainPanel.Switcher.Open(); // expand the category strip (as its button does) so the capture shows both icons
                        else if (optionsCheckFrames == 75 && playOptionsCheck)
                            pendingCapture = "options-panel.png"; // 45 frames after opening: panel, subpanel and strip slide-ins done
                        else if (optionsCheckFrames == 78 && playOptionsCheck)
                            PlayOptionsCheck(screen, mainPanel); // ends on strip category 1 (Play Options), for the capture below
                        else if (optionsCheckFrames == 80 && playOptionsCheck && noBlinkPanel != null)
                            Console.WriteLine($"[play-options] {(noBlinkPanel.Opacity == 1 ? "PASS" : "FAIL")} no-blink: panel rebuilt by a toggle has opacity {noBlinkPanel.Opacity} two frames later (expected 1)");
                        else if (optionsCheckFrames == 120 && playOptionsCheck)
                            pendingCapture = "play-options-panel.png";
                        else if (optionsCheckFrames == 122 && playOptionsCheck)
                            GraphicsOptionsCheck(screen, mainPanel); // ends on strip category 2 (Graphics) with the settings restored
                        else if (optionsCheckFrames == 160 && playOptionsCheck && mainPanel.GraphicsOptionsPanel != null)
                            pendingCapture = "graphics-options-panel.png";
                        else if (optionsCheckFrames == 162 && playOptionsCheck)
                        {
                            lightingBeforeCaptures = GlobalSettings.Default.LightingMode;
                            if (GlobalSettings.Default.LightingMode == 0) mainPanel.ToggleLighting();
                            if (mainPanel.GraphicsOptionsPanel != null) mainPanel.ShowGraphicsOptions(false);
                        }
                        else if (optionsCheckFrames == 180 && playOptionsCheck)
                            pendingCapture = "lighting-on.png"; // the lot is paused in Options: the two captures differ only in lighting
                        else if (optionsCheckFrames == 182 && playOptionsCheck)
                        {
                            mainPanel.ToggleLighting();
                            if (mainPanel.GraphicsOptionsPanel != null) mainPanel.ShowGraphicsOptions(false); // the icon shows lighting off
                        }
                        else if (optionsCheckFrames == 200 && playOptionsCheck)
                        {
                            Console.WriteLine($"[graphics-options] lighting captures: on (LightingMode 1), off (setting {GlobalSettings.Default.LightingMode}, world config {FSO.LotView.WorldConfig.Current.LightingMode}, ForceAdvLight {screen.vm.Context.World.ForceAdvLight})");
                            pendingCapture = "lighting-off.png";
                        }
                        else if (optionsCheckFrames == 202 && playOptionsCheck)
                        {
                            if (GlobalSettings.Default.LightingMode != lightingBeforeCaptures) mainPanel.ToggleLighting();
                            if (mainPanel.GraphicsOptionsPanel != null) mainPanel.ShowGraphicsOptions(false); // icons match the restored value
                        }
                        else if (optionsCheckFrames == 210 && playOptionsCheck)
                        {
                            // DF-UI-07: verify Graphics options are available in Mobile mode AND Mobile UI Scale cycles/persists cleanly.
                            screen.SwitchInterface(false);
                            var mMain = screen.Frontend!.MainPanel;
                            var mCats = string.Join(",", mMain.Switcher.Categories.Select(c => $"{c.ID}:{c.IconName}"));
                            bool hasGfx = mMain.Switcher.Categories.Any(c => c.ID == 2 && c.IconName == "cat_opt_graphics.png");
                            mMain.Switcher.Select(1);
                            mMain.ShowPlayOptions(false);
                            var mPlay = mMain.PlayOptionsPanel;
                            bool hasScaleBtn = mPlay != null && mPlay.Funcs.Any(f => f.IconName == "df_opt_uiscale.png");
                            Console.WriteLine($"[mobile-options] {(hasGfx ? "PASS" : "FAIL")} mobile-graphics-cat: categories={mCats}");
                            Console.WriteLine($"[mobile-options] {(hasScaleBtn ? "PASS" : "FAIL")} mobile-uiscale-btn: count={mPlay?.Buttons.Count}, labels={string.Join(" | ", mPlay?.Funcs.Select(f => $"{f.Name} [{f.IconName}]") ?? [])}");
                            screen.ApplyMobileUIScale(125);
                            var stored125 = new GlobalSettings(GlobalSettings.Default.ActivePath).MobileUIScale;
                            bool ok125 = Math.Abs(screen.Frontend!.ScaleX - 1.25f) < 0.001f && stored125 == 125;
                            Console.WriteLine($"[mobile-options] {(ok125 ? "PASS" : "FAIL")} mobile-uiscale-125: scale={screen.Frontend.ScaleX:0.00}, stored={stored125}, ui={screen.UiWidth}x{screen.UiHeight}");
                        }
                        else if (optionsCheckFrames == 228 && playOptionsCheck)
                            pendingCapture = "mobile-uiscale-125.png";
                        else if (optionsCheckFrames == 232 && playOptionsCheck)
                        {
                            screen.ApplyMobileUIScale(75);
                            var stored75 = new GlobalSettings(GlobalSettings.Default.ActivePath).MobileUIScale;
                            bool ok75 = Math.Abs(screen.Frontend!.ScaleX - 0.75f) < 0.001f && stored75 == 75;
                            Console.WriteLine($"[mobile-options] {(ok75 ? "PASS" : "FAIL")} mobile-uiscale-75: scale={screen.Frontend.ScaleX:0.00}, stored={stored75}, ui={screen.UiWidth}x{screen.UiHeight}");
                        }
                        else if (optionsCheckFrames == 248 && playOptionsCheck)
                            pendingCapture = "mobile-uiscale-75.png";
                        else if (optionsCheckFrames == 252 && playOptionsCheck)
                        {
                            screen.ApplyMobileUIScale(100);
                            var mMain = screen.Frontend!.MainPanel;
                            mMain.Switcher.Select(2);
                            mMain.ShowGraphicsOptions(false);
                            var gPanel = mMain.GraphicsOptionsPanel;
                            Console.WriteLine($"[mobile-options] {(gPanel != null && gPanel.Buttons.Count >= 2 ? "PASS" : "FAIL")} mobile-graphics-panel: buttons={gPanel?.Buttons.Count}, labels={string.Join(" | ", gPanel?.Funcs.Select(f => f.Name) ?? [])}");
                        }
                        else if (optionsCheckFrames == 268 && playOptionsCheck)
                            pendingCapture = "mobile-graphics-options.png";
                        else if (optionsCheckFrames == 272 && playOptionsCheck)
                        {
                            screen.SwitchInterface(true);
                            GlobalSettings.Default.UIMode = 0;
                            GlobalSettings.Default.MobileUIScale = 100;
                            GlobalSettings.Default.Save();
                        }
                        else if (optionsCheckFrames == 60 && Environment.GetEnvironmentVariable("DAYFRAME_OPTIONS_PICKUP_CHECK") == "1")
                        {
                            // Opt-in check (simitone/0015): with Options open, a mouse press on the lot must not reach the object
                            // holder (the buy/build pick-up path). Sends the press through the lot control's own mouse handler.
                            var lotControl = screen.LotControl;
                            var onMouse = typeof(Simitone.Client.UI.Panels.UILotControl).GetMethod("OnMouse",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                            var mouseIsDown = typeof(Simitone.Client.UI.Panels.UIObjectHolder).GetField("MouseIsDown",
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
                            var press = new FSO.Common.Rendering.Framework.Model.UpdateState();
                            onMouse.Invoke(lotControl, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, press]);
                            var received = (bool)mouseIsDown.GetValue(lotControl.ObjectHolder)!;
                            onMouse.Invoke(lotControl, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, press]);
                            Console.WriteLine($"[options-pickup] mode OPTIONS, liveMode={lotControl.LiveMode}, buildMode={lotControl.World.State.BuildMode}, object holder received the press: {received}, holding: {lotControl.ObjectHolder.Holding != null}");
                        }
                        else if (optionsCheckFrames == optionsEndFrame)
                        {
                            if (playOptionsCheck && !panelActiveBeforeOptions) mainPanel.Close();
                            mainPanel.SetMode(UIMainPanelMode.LIVE);
                            screen.vm.SpeedMultiplier = speedBeforeOptions;
                            report.OptionsPanelOpened = true;
                        }
                    }
                    if (smoke && !hudMoneyFreeLot && report.OptionsPanelOpened && report.LotDrawn
                        && Environment.GetEnvironmentVariable("DAYFRAME_PIP_EXP_CHECK") == "1"
                        && pipExpFrames <= 180 && screen.Frontend?.MainPanel is { } pipMainPanel)
                    {
                        StepPipExpCheck(screen, pipMainPanel);
                    }
                    if (testInteraction && !testTransition && report.LotDrawn)
                    {
                        if (needScenario != null)
                        {
                            report.NeedInteraction = needScenario.Report;
                            needScenario.Update(screen);
                        }
                        else if (foodScenario != null)
                        {
                            report.FoodInteraction = foodScenario.Report;
                            foodScenario.Update(screen);
                        }
                        else if (socialScenario != null)
                        {
                            report.SocialInteraction = socialScenario.Report;
                            socialScenario.Update(screen);
                        }
                        else
                        {
                            interactionScenario!.Update(screen);
                            report.Interaction = interactionScenario.Report;
                        }
                    }
                    if (testBuyBuild && report.LotDrawn)
                    {
                        report.BuyBuildMode = buyBuildScenario!.Report;
                        buyBuildScenario.Update(screen);
                    }
                }
            }
            if (vmStallProbe != null)
            {
                vmStallProbe.Update(screen, readyFrames, IsActive, $"optionsFrame={optionsCheckFrames} speedBeforeOptions={speedBeforeOptions} handledNotices={handledNotices.Count}");
                report.VmStallProbe ??= vmStallProbe.DumpFile;
            }
            motiveTrace?.Update(screen);
            if (testTransition && report.LotDrawn)
            {
                report.Transition = transitionScenario!.Report;
                transitionScenario.Update(screen);
            }
        }
        if (smoke && Environment.GetEnvironmentVariable("DAYFRAME_DFDBG01_CHECK") == "1" && GameFacade.Screens?.CurrentUIScreen is TS1GameScreen dbgScreen && dbgScreen.DebugOverlay != null && report.Stage == "lot")
        {
            if (readyFrames == 30)
            {
                dbgScreen.DebugOverlay.SetMode(DebugOverlayMode.Full);
            }
            else if (readyFrames == 60 && pendingCapture == null)
            {
                pendingCapture = "dfdbg01-full-real.png";
            }
            else if (readyFrames == 68)
            {
                var hw = UIDebugOverlay.GetCachedHardwareInfo();
                int p = 0, f = 0;
                void Chk(string tag, bool ok, string detail)
                {
                    if (ok) p++; else f++;
                    Console.WriteLine($"[dfdbg01-check] {(ok ? "PASS" : "FAIL")} {tag}: {detail}");
                }
                Chk("cached-non-null", hw != null, hw == null ? "null" : "ok");
                Chk("cpu-real", hw != null && !string.IsNullOrWhiteSpace(hw.CpuName) && hw.CpuName != "—", $"cpu='{hw?.CpuName}'");
                Chk("gpu-real", hw != null && !string.IsNullOrWhiteSpace(hw.GpuName) && hw.GpuName != "—", $"gpu='{hw?.GpuName}'");
                Chk("drv-real", hw != null && !string.IsNullOrWhiteSpace(hw.DriverVersion) && hw.DriverVersion != "—", $"drv='{hw?.DriverVersion}'");
                Chk("no-dup-vendor", HardwareInfoReader.FormatGpuName("Intel", "Intel(R) Graphics") == "Intel(R) Graphics"
                    && HardwareInfoReader.FormatGpuName("NVIDIA", "GeForce RTX 4080") == "NVIDIA GeForce RTX 4080", "vendor dedup");
                Console.WriteLine($"[dfdbg01-check] {p} PASS, {f} FAIL");
                dbgScreen.DebugOverlay.SetMode(DebugOverlayMode.Compact);
            }
            else if (readyFrames == 88 && pendingCapture == null)
            {
                pendingCapture = "dfdbg01-compact-real.png";
                dfdbg01CheckDone = true;
            }
        }
        if (smoke && Environment.GetEnvironmentVariable("DAYFRAME_DFDBG01_CHECK") == "1" && dfdbg01CheckDone && readyFrames >= 95 && pendingCapture == null) { forceExit = true; Exit(); }
        if (smoke && Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_FREE_LOT") == "1" && hudMoneyCheckDone && readyFrames >= 90 && pendingCapture == null) { forceExit = true; Exit(); }
        if (smoke && report.FinalLotDrawn && readyFrames >= SmokeReadyFrames) { forceExit = true; Exit(); }
        if (interactionScenario?.Finished == true || needScenario?.Finished == true || foodScenario?.Finished == true
            || socialScenario?.Finished == true || transitionScenario?.Finished == true || buyBuildScenario?.Finished == true) { forceExit = true; Exit(); }
        if (navigationScenario?.Finished == true || persistenceScenario?.Finished == true || characterScenario?.Finished == true || npcScenario?.Finished == true) { forceExit = true; Exit(); }
        if (fameScenario?.Finished == true || vmDiagnosticsScenario?.Finished == true || neighbourhoodSwitchScenario?.Finished == true || petScenario?.Finished == true || residentsScenario?.Finished == true || travelScenario?.Finished == true) { forceExit = true; Exit(); }
        // --residents advances 2 game days (86,400 ticks at 30 ticks per game minute); allow 90 minutes of wall time.
        // --pets: 4 minutes for the default 3,050 ticks; DAYFRAME_PETS_TICKS beyond that adds 50 ms of wall time per extra tick.
        var frontendTimeout = testResidents ? TimeSpan.FromMinutes(90) : testTravel ? TimeSpan.FromMinutes(6) : persistenceScenario != null || testNpc ? TimeSpan.FromMinutes(8)
            : testPets ? TimeSpan.FromMinutes(4) + TimeSpan.FromMilliseconds(50.0 * Math.Max(0, PetScenario.TargetTicks - 3050))
            : testNap ? TimeSpan.FromMinutes(4) + TimeSpan.FromMilliseconds(50.0 * NeedInteractionScenario.MeasureTicks)
            : TimeSpan.FromMinutes(4);
        if ((smoke || testInteraction || testBuyBuild || testNavigation || persistenceScenario != null || testCharacters || testNpc || testSwitchNeighbourhood || testPets || testResidents || testTravel) && elapsed.Elapsed > frontendTimeout) throw new TimeoutException($"Frontend timeout at {report.Stage}.");
        if (IsActive && Keyboard.GetState().IsKeyDown(Keys.Escape)) { forceExit = true; Exit(); }
    }

    protected override void Draw(GameTime gameTime)
    {
        var sample = PerfWindow;
        var drawStart = perf.Begin(sample);
#if DEBUG
        var bridgeDrawStart = Stopwatch.GetTimestamp();
#endif
        base.Draw(gameTime);
        perf.EndDraw(sample, drawStart);
        navigationScenario?.Draw(Capture);
        persistenceScenario?.Draw(Capture);
        characterScenario?.Draw(Capture);
        casUiCheck?.Draw(Capture);
        dfui08Check?.Draw(Capture);
        dfui08F5Check?.Draw(Capture);
        npcScenario?.Draw(Capture);
        petScenario?.Draw(Capture);
        residentsScenario?.Draw(Capture);
        travelScenario?.Draw(Capture);
        interactionScenario?.Draw(Capture);
        needScenario?.Draw(Capture);
        foodScenario?.Draw(Capture);
        socialScenario?.Draw(Capture);
        transitionScenario?.Draw(Capture);
        buyBuildScenario?.Draw(Capture);
        if (pendingCapture != null) { Capture(pendingCapture); pendingCapture = null; }
        UIDebugOverlay.RecordGpuMetrics(
            GraphicsDevice.Metrics.DrawCount,
            GraphicsDevice.Metrics.TargetCount,
            LotViewDebugHooks.StaticSurfaceRebuilds);
#if DEBUG
        debugBridge?.ProcessDraw(GraphicsDevice, (Stopwatch.GetTimestamp() - bridgeDrawStart) * 1000.0 / Stopwatch.Frequency);
#endif
        report.Frames++;
        if (report.Stage == "neighborhood" && neighborhoodFrames >= 70 && !report.NeighborhoodDrawn)
        {
            Capture("neighborhood.png");
            report.NeighborhoodDrawn = true;
        }
        if (report.Stage == "lot" && readyFrames >= 70 && !report.LotDrawn)
        {
            Capture("lot.png");
            report.LotDrawn = true;
        }
        if (smoke && report.Stage == "lot" && readyFrames >= SmokeReadyFrames
            && report.LastTick - report.FirstTick >= SmokeReadyFrames - 1 && !report.FinalLotDrawn)
        {
            Capture("lot-end.png");
            report.FinalLotDrawn = true;
            report.Perf = perf.Summarize();
        }
    }

    private void Capture(string name)
    {
        var pp = GraphicsDevice.PresentationParameters;
        var bytes = new byte[pp.BackBufferWidth * pp.BackBufferHeight * 4];
        GraphicsDevice.GetBackBufferData(bytes);
        using var image = new Texture2D(GraphicsDevice, pp.BackBufferWidth, pp.BackBufferHeight);
        image.SetData(bytes);
        using var file = File.Create(Path.Combine(output, name));
        image.SaveAsPng(file, image.Width, image.Height);
    }

    public Tuple<byte[], int, int> DecodeBitmap(Stream stream)
    {
        var rle = BmpRle.TryDecode(stream);
        if (rle != null)
        {
            report.RleImagesDecoded++;
            return Tuple.Create(rle.Pixels, rle.Width, rle.Height);
        }
        using var image = Texture2D.FromStream(GraphicsDevice, stream);
        var data = new byte[image.Width * image.Height * 4];
        image.GetData(data);
        return Tuple.Create(data, image.Width, image.Height);
    }

    public void EncodePng(byte[] data, int width, int height, Stream outputStream)
    {
        using var image = new Texture2D(GraphicsDevice, width, height);
        image.SetData(data);
        image.SaveAsPng(outputStream, width, height);
    }

    private bool hudMoneyCheckDone;
    public bool HudMoneyCheckOk { get; private set; } = true;
    public bool Dfui08CheckOk { get; private set; } = true;
    public bool I18nCheckOk { get; private set; } = true;
    public bool A13bCheckOk { get; private set; } = true;

    private int a13bFrames;
    private int a13bPass;
    private int a13bFail;
    private UILanguageDialog? a13bDialog;

    private bool StepA13bCheck(TS1GameScreen screen, UIMainPanel mainPanel)
    {
        void R(string tag, bool ok, string detail)
        {
            if (ok) a13bPass++; else a13bFail++;
            Console.WriteLine($"[a13b-check] {(ok ? "PASS" : "FAIL")} {tag}: {detail}");
        }

        a13bFrames++;
        if (a13bFrames == 1)
        {
            mainPanel.SetMode(UIMainPanelMode.OPTIONS);
            if (!mainPanel.PanelActive) mainPanel.Open();
            mainPanel.Switcher.Select(1);
            return false;
        }

        if (a13bFrames == 30)
        {
            var panel = mainPanel.PlayOptionsPanel;
            bool hasBtn = panel != null && panel.Buttons.Count >= 5 && panel.Funcs[^1].IconName == "df_opt_language.png";
            R("play-options-button", hasBtn,
                $"count={panel?.Buttons.Count ?? 0}, lastIcon='{panel?.Funcs[^1].IconName ?? ""}', lastLabel='{panel?.Funcs[^1].Name ?? ""}'");
            if (!hasBtn)
            {
                A13bCheckOk = false;
                Console.WriteLine($"[a13b-check] {a13bPass} PASS, {a13bFail} FAIL");
                return true;
            }
            var clickField = typeof(FSO.Client.UI.Controls.UIButton).GetField("OnButtonClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var handler = (FSO.Client.UI.Controls.ButtonClickDelegate)clickField.GetValue(panel!.Buttons[^1])!;
            handler(panel.Buttons[^1]);
            a13bDialog = mainPanel.LanguageDialog;
            R("dialog-opened", a13bDialog != null, $"dialog={(a13bDialog != null)}");
            return false;
        }

        if (a13bFrames == 52 && a13bDialog != null)
        {
            string sub = a13bDialog.SubtitleText ?? "";
            string foot = a13bDialog.FooterText ?? "";
            bool singleRestart = !string.IsNullOrWhiteSpace(sub) && string.IsNullOrEmpty(foot);
            bool noTech = !sub.Contains("settings.json", StringComparison.OrdinalIgnoreCase)
                && !foot.Contains("settings.json", StringComparison.OrdinalIgnoreCase)
                && !sub.Contains("local-data", StringComparison.OrdinalIgnoreCase);
            R("single-restart-and-clean-copy", singleRestart && noTech,
                $"subtitle='{sub}', footer='{foot}'");
            pendingCapture = "a13b-options-language.png";
            return false;
        }

        if (a13bFrames == 58 && a13bDialog != null)
        {
            var selectTag = Environment.GetEnvironmentVariable("DAYFRAME_A13B_SELECT_LANG");
            if (string.IsNullOrWhiteSpace(selectTag)) selectTag = "es";
            bool selectedOk = a13bDialog.SelectLanguage(selectTag);
            var settingsRoot = Environment.GetEnvironmentVariable("DAYFRAME_SETTINGS_ROOT");
            if (string.IsNullOrWhiteSpace(settingsRoot))
                settingsRoot = Path.Combine(output, "disposable-settings");
            bool readOk = WorkspaceLanguage.TryReadSettings(settingsRoot, out var storedTag, out _);
            string footAfter = a13bDialog.FooterText ?? "";
            bool footerClean = !string.IsNullOrWhiteSpace(footAfter)
                && !footAfter.Contains("settings.json", StringComparison.OrdinalIgnoreCase)
                && !footAfter.Contains("reiniciar", StringComparison.OrdinalIgnoreCase)
                && !footAfter.Contains("restart", StringComparison.OrdinalIgnoreCase);
            R("select-and-persist", selectedOk && readOk && string.Equals(storedTag, selectTag, StringComparison.OrdinalIgnoreCase) && footerClean,
                $"selectedOk={selectedOk}, stored='{storedTag}' (want '{selectTag}'), footer='{footAfter}'");
            return false;
        }

        if (a13bFrames == 66 && a13bDialog != null)
        {
            var expectedOpt = UILanguageDialog.FindOption(a13bDialog.SelectedTag);
            var updatedLabel = mainPanel.PlayOptionsPanel?.Funcs[^1].Name ?? "";
            R("toolbar-label-updated", updatedLabel.Contains(expectedOpt.ShortCode, StringComparison.OrdinalIgnoreCase),
                $"updatedLabel='{updatedLabel}', expectedCode='{expectedOpt.ShortCode}'");
            pendingCapture = "a13b-options-language-saved.png";
            return false;
        }

        if (a13bFrames == 72)
        {
            a13bDialog?.Close();
            A13bCheckOk = a13bFail == 0;
            Console.WriteLine($"[a13b-check] {a13bPass} PASS, {a13bFail} FAIL");
            return true;
        }

        return false;
    }

    private static string FormatHudMoneyExpected(int amount)
    {
        int clamped = Math.Min(amount, 9999999);
        var culture = FSO.Client.GameContent.ContentStrings.Locale.NumberCulture;
        return clamped < 0
            ? "-§" + Math.Abs((long)clamped).ToString("##,#0", culture)
            : "§" + clamped.ToString("##,#0", culture);
    }

    private void RunHudMoneyCheck(TS1GameScreen screen, bool freeLot)
    {
        int pass = 0, fail = 0;
        void R(string tag, bool ok, string msg)
        {
            if (ok) pass++; else fail++;
            Console.WriteLine($"[hud-money] {(ok ? "PASS" : "FAIL")} {tag}: {msg}");
        }

        var vm = screen.vm;
        var ucp = screen.Frontend?.DesktopUCP;
        if (ucp == null)
        {
            R("desktop-ucp", false, "DesktopUCP is null");
            HudMoneyCheckOk = false;
            return;
        }

        var moneyPanel = new UIMoneyPanel(screen);
        var zeroState = new FSO.Common.Rendering.Framework.Model.UpdateState();
        moneyPanel.Update(zeroState);
        static FSO.Client.UI.Controls.UILabel PanelLabel(UIMoneyPanel p) =>
            p.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().First();
        static int OverlayTweenCount(Simitone.Client.UI.Panels.Desktop.UIDesktopUCP u) =>
            u.DynamicOverlay.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().Count();
        static int PanelTweenCount(UIMoneyPanel p) =>
            p.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().Count() - 1;

        var saved32 = vm.GetGlobalValue(32);
        var fam = vm.TS1State.CurrentFamily;
        int savedBudget = fam?.Budget ?? 0;

        try
        {
            if (freeLot)
            {
                int budget = vm.TS1State.GetBudget(vm);
                R("free-lot.g32", saved32 == 1 && budget == 999999, $"Global[32]={saved32}, GetBudget={budget}");
                R("free-lot.ucp-hidden", !ucp.MoneyLabel.Visible && ucp.LiveButton.Disabled && OverlayTweenCount(ucp) == 0,
                    $"MoneyLabel.Visible={ucp.MoneyLabel.Visible}, LiveDisabled={ucp.LiveButton.Disabled}, overlayTweens={OverlayTweenCount(ucp)}, caption='{ucp.MoneyLabel.Caption}'");
                R("free-lot.mobile-hidden", !moneyPanel.Visible && PanelTweenCount(moneyPanel) == 0,
                    $"UIMoneyPanel.Visible={moneyPanel.Visible}, panelTweens={PanelTweenCount(moneyPanel)}, caption='{PanelLabel(moneyPanel).Caption}'");
                pendingCapture = "hud-free-build-hidden.png";
            }
            else
            {
                int initialBudget = vm.TS1State.GetBudget(vm);
                string wantInitial = FormatHudMoneyExpected(initialBudget);
                R("normal.entry", saved32 == 0 && ucp.MoneyLabel.Visible && ucp.MoneyLabel.Caption == wantInitial && OverlayTweenCount(ucp) == 0
                        && moneyPanel.Visible && PanelLabel(moneyPanel).Caption == wantInitial && PanelTweenCount(moneyPanel) == 0,
                    $"g32={saved32}, ucp=({ucp.MoneyLabel.Visible},'{ucp.MoneyLabel.Caption}',tweens={OverlayTweenCount(ucp)}), mobile=({moneyPanel.Visible},'{PanelLabel(moneyPanel).Caption}',tweens={PanelTweenCount(moneyPanel)}), want='{wantInitial}'");

                // Clamp <= 9,999,999
                vm.TS1State.SetBudget(vm, 12345678, "hud-check");
                ucp.Update(zeroState);
                moneyPanel.Update(zeroState);
                string wantClamp = FormatHudMoneyExpected(12345678);
                R("normal.clamp", ucp.MoneyLabel.Caption == wantClamp && PanelLabel(moneyPanel).Caption == wantClamp,
                    $"ucp='{ucp.MoneyLabel.Caption}', mobile='{PanelLabel(moneyPanel).Caption}', want='{wantClamp}'");

                // Negative "-§100"
                vm.TS1State.SetBudget(vm, -100, "hud-check");
                ucp.Update(zeroState);
                moneyPanel.Update(zeroState);
                string wantNeg = FormatHudMoneyExpected(-100);
                R("normal.negative", ucp.MoneyLabel.Caption == wantNeg && PanelLabel(moneyPanel).Caption == wantNeg,
                    $"ucp='{ucp.MoneyLabel.Caption}', mobile='{PanelLabel(moneyPanel).Caption}', want='{wantNeg}'");

                // Global[32] transitions with LastMoney == 0 and 0 spurious DisplayChange tweens
                vm.TS1State.SetBudget(vm, 0, "hud-check");
                ucp.Update(zeroState);
                moneyPanel.Update(zeroState);
                int ucpTweensBefore = OverlayTweenCount(ucp);
                int mobTweensBefore = PanelTweenCount(moneyPanel);

                vm.SetGlobalValue(32, 1);
                ucp.Update(zeroState);
                moneyPanel.Update(zeroState);
                bool offOk = !ucp.MoneyLabel.Visible && ucp.LiveButton.Disabled && !moneyPanel.Visible
                             && OverlayTweenCount(ucp) == ucpTweensBefore && PanelTweenCount(moneyPanel) == mobTweensBefore;
                R("transition.0to1", offOk,
                    $"ucpVis={ucp.MoneyLabel.Visible}, liveDis={ucp.LiveButton.Disabled}, mobVis={moneyPanel.Visible}, ucpTweens={OverlayTweenCount(ucp)}/{ucpTweensBefore}, mobTweens={PanelTweenCount(moneyPanel)}/{mobTweensBefore}");

                vm.SetGlobalValue(32, 0);
                ucp.Update(zeroState);
                moneyPanel.Update(zeroState);
                bool onOk = ucp.MoneyLabel.Visible && !ucp.LiveButton.Disabled && ucp.MoneyLabel.Caption == "§0"
                            && moneyPanel.Visible && PanelLabel(moneyPanel).Caption == "§0"
                            && OverlayTweenCount(ucp) == ucpTweensBefore && PanelTweenCount(moneyPanel) == mobTweensBefore;
                R("transition.1to0", onOk,
                    $"ucp=({ucp.MoneyLabel.Visible},'{ucp.MoneyLabel.Caption}'), liveDis={ucp.LiveButton.Disabled}, mob=({moneyPanel.Visible},'{PanelLabel(moneyPanel).Caption}'), ucpTweens={OverlayTweenCount(ucp)}/{ucpTweensBefore}, mobTweens={PanelTweenCount(moneyPanel)}/{mobTweensBefore}");
            }
        }
        finally
        {
            vm.SetGlobalValue(32, saved32);
            if (fam != null && !freeLot)
            {
                vm.TS1State.SetBudget(vm, savedBudget, "hud-check-restore");
            }
            ucp.Update(zeroState);
            moneyPanel.Update(zeroState);
        }

        Console.WriteLine($"[hud-money] {pass} PASS, {fail} FAIL");
        HudMoneyCheckOk = fail == 0;
    }

    // FS-13: the TS1 loop limit of the lot's VM, logged when the lot is ready and at exit (debug output only).
    private VM? loopLimitVm;
    // Opt-in check (DAYFRAME_FREEWILL_CHECK=1, SPEC-OPT-01): the Options panel's Free Will action (the method its button calls)
    // flips global 30 of the running lot and the stored FreeWill setting, then a second call flips both back. Runs on disposable copies.
    private void FreeWillOptionCheck(TS1GameScreen screen, UIMainPanel mainPanel)
    {
        int pass = 0, fail = 0;
        void R(string tag, bool ok, string msg) { if (ok) pass++; else fail++; Console.WriteLine($"[freewill-option] {(ok ? "PASS" : "FAIL")} {tag}: {msg}"); }
        bool Stored() => new GlobalSettings(GlobalSettings.Default.ActivePath).FreeWill;
        var vm = screen.vm;
        bool option0 = VM.FreeWill, setting0 = GlobalSettings.Default.FreeWill;
        short global0 = vm.GetGlobalValue(30);
        Console.WriteLine($"[freewill-option] button label (UIText STR# 145 index 59): '{FSO.Client.GameFacade.Strings.GetString("145", "59")}'");
        R("initial", global0 == (option0 ? 1 : 0) && setting0 == option0, $"option {option0}, setting {setting0}, global 30 = {global0}");
        foreach (var step in new[] { "toggle", "toggle-back" })
        {
            var alert = mainPanel.ToggleFreeWill();
            var expected = step == "toggle" ? !option0 : option0;
            short global = vm.GetGlobalValue(30);
            R(step, VM.FreeWill == expected && global == (expected ? 1 : 0) && GlobalSettings.Default.FreeWill == expected && Stored() == expected && alert.Parent != null,
                $"option {VM.FreeWill}, global 30 = {global}, setting {GlobalSettings.Default.FreeWill}, config.ini {Stored()}, alert shown {alert.Parent != null}");
            alert.Close(); // UIMobileDialog closes with a 0.3 s tween and removes itself at its end
            var closing = (bool)typeof(Simitone.Client.UI.Controls.UIMobileDialog).GetField("Closing", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(alert)!;
            R(step + ".dismissed", closing, $"alert closing {closing}");
        }
        Console.WriteLine($"[freewill-option] {pass} PASS, {fail} FAIL");
    }

    // Opt-in check (DAYFRAME_PIP_EXP_CHECK=1, ADR-017 + ADR-018): verifies subtle bottom-right PiP
    // driven by VM.OnTS1SpecialEffect and the 9th Buy category ("Experimental") on residential lots.
    private void StepPipExpCheck(TS1GameScreen screen, UIMainPanel mainPanel)
    {
        pipExpFrames++;
        var pip = screen.Frontend?.PipPanel;
        static void R(string name, bool ok, string detail) =>
            Console.WriteLine($"[pip-exp] {(ok ? "PASS" : "FAIL")} {name}: {detail}");

        if (pip == null)
        {
            if (pipExpFrames == 1) R("pip-instance", false, "Frontend.PipPanel is null");
            return;
        }

        if (pipExpFrames == 10)
        {
            var sim = screen.SelectedAvatar ?? screen.vm.Entities.OfType<VMAvatar>().FirstOrDefault();
            pip.HandleSpecialEffect(new FSO.SimAntics.Primitives.VMSpecialEffectEvent
            {
                Caller = sim,
                StackObject = sim,
                PiPShow = true,
                SizePx = 200,
                TimeoutMs = 12000,
                Caption = "Evento especial: Sim selecionado!"
            });
        }
        else if (pipExpFrames == 30)
        {
            bool inBounds = pip.X >= 0 && pip.X + pip.PanelSize.X <= screen.ScreenWidth
                && pip.Y >= 0 && pip.Y + pip.PanelSize.Y <= screen.ScreenHeight;
            R("pip-live", pip.PipActive && pip.Visible && pip.Opacity > 0.8f && inBounds,
                $"active={pip.PipActive} visible={pip.Visible} opacity={pip.Opacity:0.00} pos=({pip.X:0},{pip.Y:0}) size=({pip.PanelSize.X:0}x{pip.PanelSize.Y:0}) screen=({screen.ScreenWidth}x{screen.ScreenHeight})");
            pendingCapture = "pip-open-live.png";
        }
        else if (pipExpFrames == 35)
        {
            var obj = screen.vm.Entities.OfType<VMGameObject>()
                .FirstOrDefault(e => !e.Dead && e.WorldUI != null && e.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD && e.MultitileGroup != null);
            pip.HandleSpecialEffect(new FSO.SimAntics.Primitives.VMSpecialEffectEvent
            {
                Caller = obj,
                StackObject = obj,
                PiPShow = true,
                SizePx = 200,
                TimeoutMs = 12000,
                Caption = "Evento especial: objeto do lote"
            });
        }
        else if (pipExpFrames == 55)
        {
            R("pip-object", pip.PipActive && pip.Visible && pip.TargetEntity is VMGameObject,
                $"target={pip.TargetEntity?.Name ?? "null"} title='{pip.CurrentTitle}' caption='{pip.CurrentCaption}'");
            pendingCapture = "pip-object.png";
        }
        else if (pipExpFrames == 60)
        {
            speedBeforePipExp = screen.vm.SpeedMultiplier;
            if (!mainPanel.PanelActive) mainPanel.Open();
            mainPanel.SetMode(UIMainPanelMode.BUY);
        }
        else if (pipExpFrames == 80)
        {
            bool clearsMain = pip.Y + pip.PanelSize.Y <= mainPanel.Y;
            R("pip-above-panel", pip.Visible && clearsMain,
                $"pipBottom={pip.Y + pip.PanelSize.Y:0} mainPanelY={mainPanel.Y:0}");
            var cats = mainPanel.Switcher.Categories;
            bool has9 = cats != null && cats.Count == 9
                && cats[8].ID == Simitone.Client.UI.Panels.LiveSubpanels.UIBuyBrowsePanel.ExperimentalCategoryID
                && cats[8].IconName == "cat_exp.png";
            R("exp-9cats", has9, $"count={cats?.Count ?? 0} lastId={(cats?.Count > 0 ? cats[^1].ID : -1)} lastIcon={(cats?.Count > 0 ? cats[^1].IconName : "")}");
            mainPanel.Switcher.Open();
        }
        else if (pipExpFrames == 105)
        {
            var btns = mainPanel.Switcher.CatSwitchButtons;
            float minScreenY = btns.Count > 0 ? btns.Min(b => mainPanel.Y + b.Y) : -1f;
            R("exp-switcher-bounds", btns.Count >= 8 && minScreenY >= 0f,
                $"buttons={btns.Count} minScreenY={minScreenY:0.0} screenH={screen.ScreenHeight}");
            pendingCapture = "buy-switcher-9cats.png";
        }
        else if (pipExpFrames == 110)
        {
            mainPanel.Switcher.Select(Simitone.Client.UI.Panels.LiveSubpanels.UIBuyBrowsePanel.ExperimentalCategoryID);
            pip.HandleSpecialEffect(new FSO.SimAntics.Primitives.VMSpecialEffectEvent { PiPHide = true });
        }
        else if (pipExpFrames == 135)
        {
            R("pip-hide", !pip.PipActive && !pip.Visible, $"active={pip.PipActive} visible={pip.Visible} opacity={pip.Opacity:0.00}");
            var browse = mainPanel.SubPanel as Simitone.Client.UI.Panels.LiveSubpanels.UIBuyBrowsePanel;
            R("exp-subcats", browse != null && browse.IsExperimental && browse.SelButtons.Count == 6 && browse.FullCategory.Count > 0,
                $"isExp={browse?.IsExperimental} subBtns={browse?.SelButtons.Count ?? 0} fullCount={browse?.FullCategory.Count ?? 0}");
            pendingCapture = "buy-exp-subcats.png";
        }
        else if (pipExpFrames == 140)
        {
            if (mainPanel.SubPanel is Simitone.Client.UI.Panels.LiveSubpanels.UIBuyBrowsePanel browse && browse.IsExperimental)
            {
                browse.InitSubcategory(new Simitone.Client.UI.Panels.LiveSubpanels.UICatalogSubcat
                {
                    MaskBit = 8,
                    StrTable = 210,
                    StrInd = 2,
                    IconName = "all"
                });
            }
        }
        else if (pipExpFrames == 165)
        {
            var browse = mainPanel.SubPanel as Simitone.Client.UI.Panels.LiveSubpanels.UIBuyBrowsePanel;
            var filtered = browse?.FilterCategory?.ToList() ?? [];
            bool allCommunity = filtered.Count > 0 && filtered.All(e => e.Item.RoomSort == 0);
            R("exp-items", allCommunity, $"filteredCount={filtered.Count} allRoomSortZero={allCommunity}");
            if (browse != null && filtered.Count > 0)
            {
                browse.Selected(0);
                R("exp-select-preview", screen.LotControl.QueryPanel.Active,
                    $"selected='{filtered[0].Item.Name}' guid=0x{filtered[0].Item.GUID:X8} queryActive={screen.LotControl.QueryPanel.Active}");
            }
            pendingCapture = "buy-exp-browse.png";
        }
        else if (pipExpFrames == 175)
        {
            screen.LotControl.ObjectHolder.ClearSelected();
            mainPanel.Close();
            mainPanel.SetMode(UIMainPanelMode.LIVE);
            screen.vm.SpeedMultiplier = speedBeforePipExp;
        }
    }

    // Opt-in check (DAYFRAME_PLAYOPTIONS_CHECK=1, SPEC-OPT-02): focus loss/regain on the live lot (TS1GameScreen.OnWindowFocusChanged,
    // the method the screen's Update calls on a focus transition) and the Play Options subpanel toggles. Saves config.ini: disposable copies.
    private string? pendingCapture;

    private Simitone.Client.UI.Panels.LiveSubpanels.UIButtonSubpanel? noBlinkPanel;

    private void PlayOptionsCheck(TS1GameScreen screen, UIMainPanel mainPanel)
    {
        int pass = 0, fail = 0;
        void R(string tag, bool ok, string msg) { if (ok) pass++; else fail++; Console.WriteLine($"[play-options] {(ok ? "PASS" : "FAIL")} {tag}: {msg}"); }
        var settings = GlobalSettings.Default;
        GlobalSettings Stored() => new GlobalSettings(settings.ActivePath);
        var vm = screen.vm;
        var strings = FSO.Client.GameFacade.Strings;
        Console.WriteLine($"[play-options] labels: button '{strings.GetString("145", "11")}' (145/11), '{strings.GetString("145", "59")}' (145/59), '{strings.GetString("145", "65")}' (145/65), '{strings.GetString("145", "62")}' (145/62), yes/no '{strings.GetString("142", "2")}'/'{strings.GetString("142", "3")}' (142/2,3)");
        var simBkg0 = settings.SimInBackground;

        // Focus cases run on the live lot; the Options panel is open (speed -1), so switch to Live for them and back after.
        settings.SimInBackground = false;
        var actedLost = screen.OnWindowFocusChanged(false);
        var actedBack = screen.OnWindowFocusChanged(true);
        R("options-mode", !actedLost && !actedBack && vm.SpeedMultiplier == -1, $"Options panel open: focus change ignored ({actedLost}, {actedBack}), speed {vm.SpeedMultiplier}");
        mainPanel.SetMode(UIMainPanelMode.LIVE);
        void Focus(string tag, bool simBkg, int startMultiplier, int expectLost, int expectBack)
        {
            settings.SimInBackground = simBkg;
            vm.SpeedMultiplier = startMultiplier;
            screen.OnWindowFocusChanged(false);
            var lost = vm.SpeedMultiplier;
            screen.OnWindowFocusChanged(true);
            var back = vm.SpeedMultiplier;
            R(tag, lost == expectLost && back == expectBack, $"SimInBackground {simBkg}: speed {startMultiplier} -> focus lost {lost} -> focus back {back} (expected {expectLost}, {expectBack})");
        }
        Focus("off.speed1", false, 1, 0, 1);
        Focus("off.paused", false, 0, 0, 0);
        Focus("off.speed3", false, 10, 0, 10);
        Focus("on.speed1", true, 1, 1, 1);
        // The player changes the speed while unfocused: focus back keeps the player's choice.
        settings.SimInBackground = false;
        vm.SpeedMultiplier = 1;
        screen.OnWindowFocusChanged(false);
        var pausedLost = vm.SpeedMultiplier;
        vm.SpeedMultiplier = 3;
        screen.OnWindowFocusChanged(true);
        R("off.player-changed", pausedLost == 0 && vm.SpeedMultiplier == 3, $"speed 1 -> lost {pausedLost} -> player set 3 -> focus back {vm.SpeedMultiplier} (expected 0, 3)");
        vm.SpeedMultiplier = 0;
        mainPanel.SetMode(UIMainPanelMode.OPTIONS);
        settings.SimInBackground = simBkg0;

        // Options strip: category 0 (general) and 1 (Play Options), selected as a strip button click does (Switcher.Select).
        // Then press each Play Options button (its click handler) and check the setting, config.ini, the rebuilt subpanel and its icon.
        var clickField = typeof(FSO.Client.UI.Controls.UIButton).GetField("OnButtonClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        void Click(FSO.Client.UI.Controls.UIButton b) => ((FSO.Client.UI.Controls.ButtonClickDelegate)clickField.GetValue(b)!)(b);
        var switcher = mainPanel.Switcher;
        var cats = string.Join(",", switcher.Categories.Select(c => $"{c.ID}:{c.IconName}"));
        var expectedCats = "0:cat_opt_general.png,1:cat_opt_play.png,2:cat_opt_graphics.png,3:cat_opt_tools.png"; // Graphics available on both desktop and mobile
        R("categories", cats == expectedCats, $"Options strip categories {cats} (desktop {screen.Desktop})");
        switcher.Select(0);
        var options = mainPanel.SubPanel as Simitone.Client.UI.Panels.LiveSubpanels.UIButtonSubpanel;
        var generalIcons = options == null ? "" : string.Join(",", options.Funcs.Select(f => f.IconName));
        R("general", options != null && switcher.ActiveCategory == 0 && mainPanel.PlayOptionsPanel == null && options.Buttons.Count == 5
                && generalIcons == "df_opt_save.png,df_opt_neigh.png,df_opt_help.png,df_opt_about.png,df_opt_quit.png"
                && !options.Funcs.Any(f => f.Name == strings.GetString("145", "11")),
            $"category {switcher.ActiveCategory}, {options?.Buttons.Count} buttons, labels: {string.Join(" | ", options?.Funcs.Select(f => $"{f.Name} [{f.IconName}]") ?? [])}");
        switcher.Select(1);
        var showEdge = mainPanel.PlayOptionsShowEdgeScrolling;
        var panel = mainPanel.PlayOptionsPanel;
        var count = panel?.Buttons.Count ?? 0;
        R("subpanel", panel != null && switcher.ActiveCategory == 1 && mainPanel.SubPanel == panel && panel.Parent == mainPanel && panel != options
                && count == (showEdge ? 6 : 5) && !panel.Funcs.Any(f => f.IconName == "opt_back.png")
                && panel.Funcs[^1].IconName == "df_opt_language.png", // DF-UI-05 + DF-I18N-01b: Follow Sim, Interface, Language
            $"category {switcher.ActiveCategory}, shown {panel != null && mainPanel.SubPanel == panel}, {count} buttons (edge scrolling listed: {showEdge}), labels: {string.Join(" | ", panel?.Funcs.Select(f => $"{f.Name} [{f.IconName}]") ?? [])}");
        if (panel == null) { Console.WriteLine($"[play-options] {pass} PASS, {fail} FAIL"); return; }
        var cases = new List<(string Tag, int Index, string Icon, Func<bool> Value, Func<GlobalSettings, bool> StoredValue, Func<bool> Extra)>
        {
            ("free-will", 0, "opt_freewill", () => VM.FreeWill, s => s.FreeWill, () => vm.GetGlobalValue(30) == (VM.FreeWill ? 1 : 0)),
            ("sim-in-background", 1, "opt_simbkg", () => settings.SimInBackground, s => s.SimInBackground, () => true),
        };
        if (showEdge) cases.Add(("edge-scrolling", 2, "opt_edgescroll", () => settings.EdgeScroll, s => s.EdgeScroll, () => true));
        else Console.WriteLine("[play-options] edge scrolling hidden (touch input): not toggled");
        string IconFor(string icon, bool on) => on ? icon + ".png" : icon + "_off.png";
        foreach (var c in cases)
        {
            var start = c.Value();
            var iconBefore = mainPanel.PlayOptionsPanel!.Funcs[c.Index].IconName;
            R($"{c.Tag}.icon", iconBefore == IconFor(c.Icon, start), $"icon {iconBefore} for value {start}");
            foreach (var step in new[] { "toggle", "toggle-back" })
            {
                var old = mainPanel.PlayOptionsPanel!;
                Click(old.Buttons[c.Index]);
                var expected = step == "toggle" ? !start : start;
                var rebuilt = mainPanel.PlayOptionsPanel;
                var icon = rebuilt?.Funcs[c.Index].IconName;
                if (noBlinkPanel == null) noBlinkPanel = rebuilt; // read again next frame: a fade-in tween would have pulled it below 1
                R($"{c.Tag}.{step}", c.Value() == expected && c.StoredValue(Stored()) == expected && c.Extra() && rebuilt != old
                        && mainPanel.SubPanel == rebuilt && !mainPanel.GetChildren().Contains(old) && rebuilt!.Opacity == 1 && icon == IconFor(c.Icon, expected),
                    $"value {c.Value()}, config.ini {c.StoredValue(Stored())}, extra {c.Extra()}, rebuilt {rebuilt != old}, old removed {!mainPanel.GetChildren().Contains(old)}, opacity {rebuilt?.Opacity}, icon {icon}");
            }
        }
        R("still-category-1", switcher.ActiveCategory == 1 && mainPanel.SubPanel == mainPanel.PlayOptionsPanel,
            $"after the toggles: category {switcher.ActiveCategory}, Play Options subpanel shown {mainPanel.SubPanel == mainPanel.PlayOptionsPanel}");
        Console.WriteLine($"[play-options] {pass} PASS, {fail} FAIL");
    }

    private int lightingBeforeCaptures = 1;

    // Opt-in check (DAYFRAME_PLAYOPTIONS_CHECK=1, DF-UI-03): Options strip category 2 (Graphics, desktop only) selected as a strip
    // click does, then each button pressed twice: setting, config.ini, icon, WorldConfig.Current and the lot view's state.
    private void GraphicsOptionsCheck(TS1GameScreen screen, UIMainPanel mainPanel)
    {
        int pass = 0, fail = 0;
        void R(string tag, bool ok, string msg) { if (ok) pass++; else fail++; Console.WriteLine($"[graphics-options] {(ok ? "PASS" : "FAIL")} {tag}: {msg}"); }
        var settings = GlobalSettings.Default;
        GlobalSettings Stored() => new GlobalSettings(settings.ActivePath);
        var strings = FSO.Client.GameFacade.Strings;
        var world = screen.vm.Context.World;
        Console.WriteLine($"[graphics-options] labels: '{strings.GetString("145", "14")}' (145/14), '{strings.GetString("145", "20")}' (145/20); MSAA support {FSO.Common.FSOEnvironment.MSAASupport}, ForceAdvLight {world.ForceAdvLight}");
        var switcher = mainPanel.Switcher;
        var clickField = typeof(FSO.Client.UI.Controls.UIButton).GetField("OnButtonClick", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        void Click(FSO.Client.UI.Controls.UIButton b) => ((FSO.Client.UI.Controls.ButtonClickDelegate)clickField.GetValue(b)!)(b);
        switcher.Select(2);
        var panel = mainPanel.GraphicsOptionsPanel;
        var showAA = mainPanel.GraphicsOptionsShowAntiAlias;
        var count = panel?.Buttons.Count ?? 0;
        R("subpanel", panel != null && switcher.ActiveCategory == 2 && mainPanel.SubPanel == panel && panel.Parent == mainPanel
                && mainPanel.PlayOptionsPanel == null && count == (showAA ? 3 : 2), // DF-UI-05: + frame rate
            $"category {switcher.ActiveCategory}, shown {panel != null && mainPanel.SubPanel == panel}, {count} buttons (anti-alias listed: {showAA}), labels: {string.Join(" | ", panel?.Funcs.Select(f => $"{f.Name} [{f.IconName}]") ?? [])}");
        if (panel == null) { Console.WriteLine($"[graphics-options] {pass} PASS, {fail} FAIL"); return; }
        var lightingIndex = showAA ? 1 : 0;
        R("labels", panel.Funcs[lightingIndex].Name == strings.GetString("145", "20") && (!showAA || panel.Funcs[0].Name == strings.GetString("145", "14")),
            $"labels {string.Join(" | ", panel.Funcs.Select(f => f.Name))}");
        // The lot view's state: advanced lighting builds a light map (State.Light) and drops the ambient texture, ambient the reverse;
        // ForceAdvLight lots keep advanced lighting. Anti-alias 1 is MSAA 4.
        bool LightingApplied(int mode)
        {
            var effective = world.ForceAdvLight ? Math.Max(mode, 1) : mode;
            return FSO.LotView.WorldConfig.Current.LightingMode == effective
                && (effective > 0 ? world.State.Light != null && world.State.AmbientLight == null : world.State.Light == null && world.State.AmbientLight != null);
        }
        bool AAApplied(int aa) => FSO.LotView.WorldConfig.Current.AA == aa && PPXDepthEngine.MSAA == (aa == 1 ? 4 : 0);
        var cases = new List<(string Tag, int Index, string Icon, Func<int> Value, Func<GlobalSettings, int> StoredValue, Func<int, bool> Applied)>();
        if (showAA) cases.Add(("anti-alias", 0, "opt_antialias", () => settings.AntiAlias, s => s.AntiAlias, AAApplied));
        else Console.WriteLine("[graphics-options] anti-alias hidden (no MSAA support): not toggled");
        cases.Add(("lighting", lightingIndex, "opt_lighting", () => settings.LightingMode, s => s.LightingMode, LightingApplied));
        string IconFor(string icon, bool on) => on ? icon + ".png" : icon + "_off.png";
        foreach (var c in cases)
        {
            var start = c.Value();
            var iconBefore = mainPanel.GraphicsOptionsPanel!.Funcs[c.Index].IconName;
            R($"{c.Tag}.icon", iconBefore == IconFor(c.Icon, start > 0) && c.Applied(start), $"value {start}, icon {iconBefore}, applied {c.Applied(start)}");
            foreach (var step in new[] { "toggle", "toggle-back" })
            {
                var old = mainPanel.GraphicsOptionsPanel!;
                Click(old.Buttons[c.Index]);
                var expected = step == "toggle" ? (start > 0 ? 0 : 1) : start;
                var rebuilt = mainPanel.GraphicsOptionsPanel;
                var icon = rebuilt?.Funcs[c.Index].IconName;
                R($"{c.Tag}.{step}", c.Value() == expected && c.StoredValue(Stored()) == expected && c.Applied(expected) && rebuilt != old
                        && mainPanel.SubPanel == rebuilt && !mainPanel.GetChildren().Contains(old) && rebuilt!.Opacity == 1 && icon == IconFor(c.Icon, expected > 0),
                    $"value {c.Value()}, config.ini {c.StoredValue(Stored())}, world config AA {FSO.LotView.WorldConfig.Current.AA} lighting {FSO.LotView.WorldConfig.Current.LightingMode}, MSAA {PPXDepthEngine.MSAA}, light map {world.State.Light != null}, ambient {world.State.AmbientLight != null}, rebuilt {rebuilt != old}, opacity {rebuilt?.Opacity}, icon {icon}");
            }
        }
        R("still-category-2", switcher.ActiveCategory == 2 && mainPanel.SubPanel == mainPanel.GraphicsOptionsPanel,
            $"after the toggles: category {switcher.ActiveCategory}, Graphics subpanel shown {mainPanel.SubPanel == mainPanel.GraphicsOptionsPanel}");
        Console.WriteLine($"[graphics-options] {pass} PASS, {fail} FAIL");
    }

    private void LogLoopLimit(string when)
    {
        if (loopLimitVm == null) return;
        var total = FSO.Content.Content.Get().Neighborhood?.Neighbors?.NeighbourByID.Count ?? 0;
        Console.WriteLine($"[loop-limit] {when}: slots={loopLimitVm.TS1LoopSlots} neighbours(Characters folder)={loopLimitVm.TS1LoopNeighbours} of {total} limit={loopLimitVm.TS1LoopLimit} entities={loopLimitVm.Entities.Count}");
    }

    protected override void OnExiting(object sender, ExitingEventArgs args)
    {
#if DEBUG
        debugBridge?.Dispose();
        debugBridge = null;
#endif
        LogLoopLimit("exit");
        persistenceScenario?.Cleanup();
        if (forceExit)
        {
            GameThread.SetKilled();
            args.Cancel = false;
            return;
        }
        base.OnExiting(sender, args);
    }

#if DEBUG
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            debugBridge?.Dispose();
            debugBridge = null;
        }
        base.Dispose(disposing);
    }
#endif
}

using FSO.Client.UI.Controls;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Phone travel acceptance (--travel): an adult Sim of the active family uses the phone pie entry DAYFRAME_TRAVEL_ENTRY
// (default "Go Downtown"), the blocking dialogs are answered Yes through the real Yes buttons, the lot selector
// (UINeighborhoodSelectionPanel) is driven through its own SelectHouse + the lot panel's Enter button, and the run
// passes when TS1GameScreen shows a new VM for the target lot with the travelling Sim on it.
// DAYFRAME_LOT (family house, default 5), DAYFRAME_NEIGHBORHOOD (provider id, default 0 = UserData), DAYFRAME_TRAVEL_LOT (default 21),
// DAYFRAME_TRAVEL_SPEED (VM speed on the home lot, default 3), DAYFRAME_TRAVEL_OCCUPY_LOT (optional occupied vacation lot to refuse first),
// DAYFRAME_TRAVEL_REFUSE_LOT (optional lot the first selector must refuse with a notice and keep open, e.g. a residential Magic Town lot, SPEC-TRAVEL-01 M2),
// DAYFRAME_TRAVEL_FIRST_LOT (optional lot selected fully on the first selector that the VM must reject: the selector closes, a new one opens and no lot switch
// is requested for it, SPEC-TRAVEL-01 C2). Never saves; runs on disposable copies.
internal sealed class TravelScenario
{
    private const int StallFrames = 3000;      // frames without any progress before the run fails with a diagnosis
    private const int ArrivedFramesNeeded = 150;
    private const int TravellerWaitFrames = 300;

    private readonly string entryRequested = Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_ENTRY") is { Length: > 0 } e ? e : "Go Downtown";
    private readonly short targetLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_LOT"), out var t) && t > 0 ? t : (short)21;
    private readonly short familyLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_LOT"), out var l) && l > 0 ? l : (short)5;
    private readonly int speed = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_SPEED"), out var s) && s >= 1 ? s : 3;
    // Optional: before choosing the target, click this vacation lot while another family is registered on it (in memory only)
    // and expect the selector to refuse it with a notice and stay open (SPEC-TRAVEL-01 T6).
    private readonly short occupyLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_OCCUPY_LOT"), out var o) && o > 0 ? o : (short)0;
    private readonly short refuseLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_REFUSE_LOT"), out var r) && r > 0 ? r : (short)0;
    private readonly short firstLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_FIRST_LOT"), out var fl) && fl > 0 ? fl : (short)0;
    // Optional: keep drawing the new lot this many extra frames and capture travel-arrived-hold.png (visual check).
    private readonly int holdFrames = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_HOLD"), out var hf) && hf > 0 ? hf : 0;
    // Optional (DF-UI-07): after arriving on a solo away lot, trigger return home (-1) and verify the full family subset is restored.
    private readonly bool returnHome = Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_RETURN_HOME") == "1";
    private uint[] homeFamilyGuids = [];
    private int returnFrames;
    private bool returnSwitchRequested;
    private bool probeNoticeCaptured;
    private bool occupyTried;
    private int occupyFrames;
    private int probeAlertsBefore;
    private UINeighborhoodSelectionPanel? firstSelector;
    private bool firstPickEntered;
    private string phase = "neighborhood";
    private int frames;
    private int phaseFrames;
    private int sinceProgress;
    private int pushAttempts;
    private VM? originVm;
    private VM? arrivedVm;
    private VMAvatar? traveller;
    private string travellerGuid = "";
    private short travellerNeighborId;
    private UINeighborhoodSelectionPanel? selector;
    private int selectorFrames;
    private bool houseClicked;
    private int houseClickedFrames;
    private bool enterPressed;
    private int enterPressedFrames;
    private uint arrivedFirstTick;
    private readonly HashSet<UIMobileAlert> seen = [];
    private readonly Queue<string> captures = new();

    public TravelScenarioReport Report { get; } = new();
    public bool Finished => Report.Finished && captures.Count == 0;

    public void Draw(Action<string> capture)
    {
        while (captures.Count > 0) capture(captures.Dequeue());
    }

    private void Progress() => sinceProgress = 0;

    private void SetPhase(string next)
    {
        phase = next;
        Report.Phase = next;
        phaseFrames = 0;
        Progress();
    }

    public void Update(TS1GameScreen screen)
    {
        if (Report.Finished) return;
        frames++;
        phaseFrames++;
        sinceProgress++;
        try
        {
            switch (phase)
            {
                case "neighborhood" when screen.vm == null && frames >= 80:
                {
                    var provider = Content.Get().Neighborhood;
                    int hood = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_NEIGHBORHOOD"), out var h) && h >= 0 ? h : 0;
                    provider.InitSpecific(hood);
                    screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single().PopMode(4);
                    Report.Neighborhood = hood;
                    Report.FamilyLot = familyLot;
                    Report.TargetLot = targetLot;
                    Report.EntryRequested = entryRequested;
                    var famis = provider.MainResource.List<FAMI>() ?? [];
                    if (!famis.Any(f => f.HouseNumber == familyLot && f.FamilyGUIDs.Length > 0))
                        throw new InvalidDataException($"DAYFRAME_LOT={familyLot}: no family lives on that lot in neighbourhood {hood}.");
                    GameThread.NextUpdate(_ => screen.PlayHouse(familyLot,
                        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault()));
                    SetPhase("loading-lot");
                    break;
                }
                case "loading-lot" when screen.vm?.Ready == true && phaseFrames >= 60:
                {
                    originVm = screen.vm;
                    originVm.OnRequestLotSwitch += id => Report.LotSwitchRequests.Add((short)id);
                    originVm.SpeedMultiplier = speed;
                    // SPEC-TRAVEL-02: record the clock and Temp 1/2 call 17 sees (opt-in, DAYFRAME_TRAVEL_CLOCK=1).
                    if (Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_CLOCK") == "1")
                        FSO.SimAntics.Primitives.VMGenericTS1Call.ChangeLotTrace = (lot, t1, t2, hh, mm, house) =>
                        {
                            Report.DepartureClock = $"{hh}:{mm:00}";
                            Report.Call17Lot = lot; Report.Call17Temp1 = t1; Report.Call17Temp2 = t2; Report.Call17House = house;
                            bool absolute = lot >= 40 && lot < 50 && FSO.SimAntics.Model.TS1Platform.VMTS1LotState.IsResidentialLot(house);
                            int total = absolute ? t1 * 60 + t2 : hh * 60 + mm + t1 * 60 + t2;
                            total = ((total % 1440) + 1440) % 1440;
                            Report.ExpectedArrivalClock = $"{total / 60}:{total % 60:00}";
                            Report.ArrivalRule = absolute ? "absolute (vacation from residential lot)" : "departure clock + Temp1:Temp2";
                            Console.WriteLine($"[travel-clock] call 17 lot {lot} house {house} clock {Report.DepartureClock} Temp1:Temp2 {t1}:{t2:00} -> expected {Report.ExpectedArrivalClock} ({Report.ArrivalRule})");
                        };
                    Report.SpeedHome = speed;
                    homeFamilyGuids = originVm.TS1State.CurrentFamily?.FamilyGUIDs?.ToArray() ?? [];
                    Report.HomeFamilyCountBefore = homeFamilyGuids.Length;
                    captures.Enqueue("travel-before.png");
                    SetPhase("push");
                    break;
                }
                case "push":
                    TryPush(screen.vm!);
                    break;
                case "travel":
                    UpdateTravel(screen);
                    break;
                case "arrived":
                    UpdateArrived(screen);
                    break;
                case "returning-home":
                    UpdateReturningHome(screen);
                    break;
            }
            if (!Report.Finished && sinceProgress >= StallFrames)
                Fail($"No progress for {StallFrames} frames in phase '{phase}'. {Diagnose(screen)}");
        }
        catch (Exception ex)
        {
            Report.Error = ex.ToString();
            Finish(screen, false);
        }
    }

    private void TryPush(VM vm)
    {
        if (phaseFrames % 15 != 1) return;
        pushAttempts++;
        var family = vm.TS1State.CurrentFamily;
        var sims = vm.Entities.OfType<VMAvatar>().Where(a => !a.Dead && a.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD
            && a.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18
            && a.GetPersonData(VMPersonDataVariable.PersonType) != 1
            && (family == null || a.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == (short)family.ChunkID)).ToList();
        var phones = vm.Entities.Where(x => !x.Dead && x.TreeTable != null && x.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD
            && x.TreeTable.Interactions.Any(i => x.TreeTableStrings?.GetString((int)i.TTAIndex) == "Call Plugin")).ToList();
        foreach (var phone in phones)
            foreach (var sim in sims)
            {
                var entries = phone.GetPieMenu(vm, sim, false, true);
                var entry = entries.FirstOrDefault(p => p.Name?.Contains(entryRequested, StringComparison.OrdinalIgnoreCase) == true);
                if (entry == null) continue;
                phone.PushUserInteraction(entry.ID, sim, vm.Context, entry.Global, new short[] { entry.Param0, 0, 0, 0 });
                traveller = sim;
                travellerGuid = sim.Object.OBJ.GUID.ToString("X8");
                travellerNeighborId = sim.GetPersonData(VMPersonDataVariable.NeighborId);
                Report.Traveller = sim.Name;
                Report.TravellerGuid = travellerGuid;
                Report.EntryUsed = entry.Name ?? "";
                Report.Phone = phone.Object.OBJ.ChunkLabel ?? phone.ToString();
                Console.WriteLine($"[travel] {sim.Name} uses '{entry.Name}' on {Report.Phone}; target lot {targetLot}");
                SetPhase("travel");
                return;
            }
        if (phaseFrames > 600)
        {
            var names = phones.Take(1).SelectMany(p => sims.Take(1).SelectMany(sim => p.GetPieMenu(vm, sim, false, true)))
                .Select(p => p.Name ?? "").Where(n => n.Length > 0).Take(24);
            Fail($"No adult family Sim has a phone pie entry containing '{entryRequested}' ({phones.Count} phone(s), {sims.Count} adult(s), {pushAttempts} attempts); entries seen: [{string.Join(" ; ", names)}]");
        }
    }

    private static string AlertText(UIMobileAlert alert)
    {
        var options = typeof(UIMobileAlert).GetField("m_Options", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(alert) as UIAlertOptions;
        var text = $"{options?.Title} | {options?.Message}".Replace('\n', ' ').Replace('\r', ' ');
        return text.Length > 80 ? text[..80] : text;
    }

    private static string AlertType(UIMobileAlert alert)
    {
        var keys = alert.ButtonMap.Keys.ToHashSet();
        if (keys.SetEquals([UIAlertButtonType.OK])) return "OK";
        if (keys.SetEquals([UIAlertButtonType.Yes, UIAlertButtonType.No])) return "YesNo";
        if (keys.SetEquals([UIAlertButtonType.Yes, UIAlertButtonType.No, UIAlertButtonType.Cancel])) return "YesNoCancel";
        return "other:" + string.Join(",", keys);
    }

    private static void Press(UIButton button)
    {
        var dispatch = typeof(UIButton).GetMethod("OnMouseEvent", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new MissingMethodException("UIButton mouse dispatch is unavailable.");
        GameThread.NextUpdate(state =>
        {
            dispatch.Invoke(button, [UIMouseEventType.MouseDown, state]);
            dispatch.Invoke(button, [UIMouseEventType.MouseUp, state]);
        });
    }

    private void UpdateTravel(TS1GameScreen screen)
    {
        // The lot switch replaced the VM: the target lot is loading.
        if (!ReferenceEquals(screen.vm, originVm))
        {
            Report.LotSwitchTarget = Report.LotSwitchRequests.Count > 0 ? Report.LotSwitchRequests[^1] : (short)0;
            arrivedVm = screen.vm;
            SetPhase("arrived");
            return;
        }
        // Dialogs: record each once; answer Yes (response code 0) on the real Yes button; OK-only notices are acknowledged by FrontendGame.
        foreach (var alert in screen.GetChildren().OfType<UIMobileAlert>())
        {
            if (seen.Contains(alert) || alert.InterpolatedAnimation < 1f) continue;
            var type = AlertType(alert);
            seen.Add(alert);
            Progress();
            if (Report.Dialogs.Count < 32) Report.Dialogs.Add(new TravelDialog { Type = type, Text = AlertText(alert), Answer = alert.ButtonMap.ContainsKey(UIAlertButtonType.Yes) ? "Yes" : alert.ButtonMap.ContainsKey(UIAlertButtonType.OK) ? "OK (FrontendGame)" : "none" });
            Console.WriteLine($"[travel] dialog {type}: {AlertText(alert)}");
            if (occupyTried && !probeNoticeCaptured && type == "OK") { probeNoticeCaptured = true; captures.Enqueue("travel-probe-notice.png"); }
            if (alert.ButtonMap.TryGetValue(UIAlertButtonType.Yes, out var yes) && alert.ButtonMap.ContainsKey(UIAlertButtonType.No)
                && !AlertText(alert).StartsWith("Sistema de Ajuda") && !AlertText(alert).StartsWith("Help System")) Press(yes); // the help-system offer is answered No by FrontendGame
        }
        var found = screen.GetChildren().OfType<UINeighborhoodSelectionPanel>().FirstOrDefault();
        if (found == null) { selector = null; return; }
        if (!ReferenceEquals(found, selector))
        {
            // A new selector after the first lot was entered: the VM asked for the map again (rejected the pick) unless it switched lots.
            if (firstLot > 0 && firstPickEntered && !Report.FirstPickChecked)
            {
                Report.FirstPickRejected = !Report.LotSwitchRequests.Contains(firstLot);
                Report.FirstPickChecked = true;
                Console.WriteLine($"[travel] first pick {firstLot}: new selector shown, rejected={Report.FirstPickRejected}");
            }
            selector = found;
            if (firstLot > 0 && firstSelector == null) firstSelector = found;
            selectorFrames = 0;
            houseClicked = enterPressed = false;
            Report.SelectorShown = true;
            Report.SelectorMode = found.CurrentMode;
            Report.ActiveEntityAtSelector = screen.LotControl.ActiveEntity?.ToString() ?? "null";
            Report.LotHiddenWhileSelector = !screen.LotControl.Visible;
            Progress();
        }
        selectorFrames++;
        if (selectorFrames == 25) captures.Enqueue("travel-selector.png");
        if (selectorFrames < 30) return;
        // Refusal probe on the first selector: click a lot the selector must refuse with a notice (occupied vacation lot, or a lot
        // given by DAYFRAME_TRAVEL_REFUSE_LOT) and expect no house panel for it and the selector to stay open.
        bool occupyProbe = occupyLot > 0 && !Report.OccupiedChecked;
        bool refuseProbe = !occupyProbe && refuseLot > 0 && !Report.RefuseChecked;
        if (occupyProbe || refuseProbe)
        {
            var probeLot = occupyProbe ? occupyLot : refuseLot;
            if (!occupyTried)
            {
                if (occupyProbe)
                {
                    var provider = Content.Get().Neighborhood;
                    var other = (provider.MainResource.List<FAMI>() ?? []).FirstOrDefault(f => f.HouseNumber != familyLot && f.FamilyGUIDs.Length > 0)
                        ?? throw new InvalidDataException("No other family to place on the occupied vacation lot.");
                    provider.FamilyForHouse[occupyLot] = other; // in memory only; this run never saves
                    Report.OccupiedLot = occupyLot;
                }
                else
                {
                    if (!selector!.HousePositions.ContainsKey(refuseLot))
                    {
                        Fail($"DAYFRAME_TRAVEL_REFUSE_LOT={refuseLot} has no button in the lot selector of region {Report.SelectorMode} (buttons: {string.Join(",", selector.HousePositions.Keys.Order())}).");
                        return;
                    }
                    Report.RefuseLot = refuseLot;
                }
                probeAlertsBefore = seen.Count;
                selector!.SelectHouse(probeLot);
                occupyTried = true;
                occupyFrames = 0;
                Progress();
                return;
            }
            occupyFrames++;
            // The refusal notice text comes from the game strings (STR# 132 / 261), so any new OK alert after the click counts.
            bool notice = seen.Count > probeAlertsBefore && Report.Dialogs.Any(d => d.Type == "OK");
            if ((notice && occupyFrames >= 60) || occupyFrames >= 300)
            {
                bool probePanel = selector!.LastHS?.HouseID == probeLot;
                bool stayed = ReferenceEquals(screen.GetChildren().OfType<UINeighborhoodSelectionPanel>().FirstOrDefault(), selector);
                if (occupyProbe)
                {
                    Report.OccupiedNoticeShown = notice;
                    Report.OccupiedPanelOpened = probePanel;
                    Report.OccupiedSelectorStayed = stayed;
                    Report.OccupiedChecked = true;
                    Content.Get().Neighborhood.FamilyForHouse.Remove(occupyLot);
                }
                else
                {
                    Report.RefuseNoticeShown = notice;
                    Report.RefusePanelOpened = probePanel;
                    Report.RefuseSelectorStayed = stayed;
                    Report.RefuseChecked = true;
                }
                occupyTried = false;
                Console.WriteLine($"[travel] {(occupyProbe ? "occupied" : "refused")} lot {probeLot}: notice={notice} panel={probePanel} selectorStayed={stayed}");
                Progress();
            }
            return;
        }
        // DAYFRAME_TRAVEL_FIRST_LOT: the first selector picks this lot fully; the VM must reject it and ask for the map again.
        var pickLot = firstLot > 0 && ReferenceEquals(selector, firstSelector) ? firstLot : targetLot;
        if (!houseClicked)
        {
            if (!selector!.HousePositions.ContainsKey(pickLot))
            {
                if (selectorFrames == 30) Console.WriteLine($"[travel] lot {pickLot} is not in the selector of region {Report.SelectorMode}");
                Fail($"Lot {pickLot} has no button in the lot selector of region {Report.SelectorMode} (buttons: {string.Join(",", selector.HousePositions.Keys.Order())}).");
                return;
            }
            selector.SelectHouse(pickLot);
            houseClicked = true;
            houseClickedFrames = 0;
            Report.SelectionMethod = "UINeighborhoodSelectionPanel.SelectHouse + UIHouseSelectPanel Enter button";
            Progress();
            return;
        }
        houseClickedFrames++;
        var panel = selector!.LastHS;
        if (panel != null && houseClickedFrames == 30) captures.Enqueue("travel-house-panel.png");
        if (!enterPressed && panel != null && houseClickedFrames >= 40 && !panel.EnterLot.Disabled)
        {
            Press(panel.EnterLot);
            enterPressed = true;
            enterPressedFrames = 0;
            if (pickLot == firstLot && ReferenceEquals(selector, firstSelector)) firstPickEntered = true;
            Progress();
            return;
        }
        if (enterPressed) enterPressedFrames++;
        // The Enter button was unavailable or did not close the selector: fall back to the private UILotControl.HouseSelected.
        if ((!enterPressed && houseClickedFrames >= 150) || (enterPressed && enterPressedFrames >= 90))
        {
            var method = typeof(Simitone.Client.UI.Panels.UILotControl).GetMethod("HouseSelected",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?? throw new MissingMethodException("UILotControl.HouseSelected is unavailable.");
            Report.SelectionMethod = "UILotControl.HouseSelected (reflection fallback: " + (enterPressed ? "Enter did not close the selector" : "Enter button unavailable") + ")";
            method.Invoke(screen.LotControl, [(int)pickLot]);
            if (pickLot == firstLot && ReferenceEquals(selector, firstSelector)) firstPickEntered = true;
            houseClicked = true;
            enterPressed = true;
            enterPressedFrames = -10000;
            Progress();
        }
    }

    private void UpdateArrived(TS1GameScreen screen)
    {
        var vm = screen.vm;
        if (vm == null || ReferenceEquals(vm, originVm)) return;
        arrivedVm = vm;
        if (!vm.Ready) return;
        if (Report.FramesOnNewLot == 0)
        {
            arrivedFirstTick = vm.Scheduler.CurrentTickID;
            Report.ArrivedGlobal10 = vm.GetGlobalValue(10);
            Report.ArrivedGlobal11 = vm.GetGlobalValue(11);
            Report.ArrivedLot = Report.ArrivedGlobal10; // global 10 = house number (VM global 11 is the job level, 0 on residential/downtown lots)
            Report.SpeedOnArrival = vm.SpeedMultiplier;
        }
        Report.FramesOnNewLot++;
        Progress();
        Report.TicksOnNewLot = (int)(vm.Scheduler.CurrentTickID - arrivedFirstTick);
        if (Report.ExpectedArrivalClock.Length > 0)
        {
            var clockNow = $"{vm.Context.Clock.Hours}:{vm.Context.Clock.Minutes:00}";
            if (Report.FramesOnNewLot == 1) Report.ArrivedClockFirstFrame = clockNow;
            if (Report.TicksOnNewLot >= 3 && Report.ArrivedClock.Length == 0)
            {
                Report.ArrivedClock = clockNow;
                Console.WriteLine($"[travel-clock] arrived VM clock {clockNow} (first frame {Report.ArrivedClockFirstFrame}) after {Report.TicksOnNewLot} ticks");
            }
        }
        Report.DowntownFlag = screen.Downtown;
        Report.LotControlVisible = screen.LotControl.Visible;
        Report.BackgroundVisible = screen.Bg.Visible;
        Report.SpeedFinal = vm.SpeedMultiplier;
        var avatars = vm.Entities.OfType<VMAvatar>().Where(a => !a.Dead).ToList();
        Report.AvatarsOnNewLot = avatars.Count;
        if (Report.FramesOnNewLot % 10 == 1 && Report.FramesOnNewLot < 200 && Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_PDUMP") == "1")
            Console.WriteLine($"[travel-pd] frame {Report.FramesOnNewLot} tick {vm.Scheduler.CurrentTickID}: " + string.Join("; ", avatars.Select(a =>
                $"{a.Name} prio {a.GetPersonData(VMPersonDataVariable.Priority)} af {a.GetPersonData(VMPersonDataVariable.TS1AutoFollow)} nonint {a.GetPersonData(VMPersonDataVariable.NonInterruptable)} queue {a.Thread.Queue.Count} block {a.Thread.ActiveQueueBlock} top {a.Thread.Stack.LastOrDefault()?.Routine?.Rti?.Name}")));
        var match = avatars.FirstOrDefault(a => a.Object.OBJ.GUID.ToString("X8") == travellerGuid
            && a.GetPersonData(VMPersonDataVariable.NeighborId) == travellerNeighborId)
            ?? avatars.FirstOrDefault(a => a.Object.OBJ.GUID.ToString("X8") == travellerGuid);
        Report.TravellerPresent = match != null;
        Report.TravellerInWorld = match != null && match.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD;
        Report.TravellerNeighborIdMatches = match != null && match.GetPersonData(VMPersonDataVariable.NeighborId) == travellerNeighborId;
        if (Environment.GetEnvironmentVariable("DAYFRAME_TRAVEL_CAMDUMP") == "1" && (Report.FramesOnNewLot is 1 or 2 or 5 or 30 or 90 or 149))
        {
            var ae = screen.LotControl.ActiveEntity; var st = vm.Context.World.State;
            Console.WriteLine($"[travel-cam] frame {Report.FramesOnNewLot}: center={st.CenterTile} lot={vm.Context.Architecture.Width}x{vm.Context.Architecture.Height} myUID={vm.MyUID} active={ae?.ToString() ?? "null"} pos={ae?.Position} vis={ae?.VisualPosition} selected65537={(vm.GetAvatarByPersist(65537)?.Position.ToString() ?? "none")}");
        }
        if (Report.FramesOnNewLot == 90) captures.Enqueue("travel-arrived.png");
        if (Report.FramesOnNewLot == ArrivedFramesNeeded - 1) captures.Enqueue("travel-arrived-late.png");
        if (holdFrames > 0 && Report.FramesOnNewLot == ArrivedFramesNeeded + holdFrames - 1) captures.Enqueue("travel-arrived-hold.png");
        if (Report.FramesOnNewLot >= ArrivedFramesNeeded + holdFrames && (Report.TravellerPresent || Report.FramesOnNewLot >= ArrivedFramesNeeded + TravellerWaitFrames))
        {
            if (returnHome && !returnSwitchRequested)
            {
                returnSwitchRequested = true;
                Report.AwayRuntimeSubsetCount = vm.TS1State.CurrentFamily?.RuntimeSubset?.Length ?? 0;
                Console.WriteLine($"[travel] away lot {Report.ArrivedLot}: RuntimeSubset={Report.AwayRuntimeSubsetCount}, signalling return home (-1)");
                vm.SignalLotSwitch(unchecked((uint)-1));
                SetPhase("returning-home");
                return;
            }
            Finish(screen, true);
        }
    }

    private void UpdateReturningHome(TS1GameScreen screen)
    {
        var vm = screen.vm;
        if (vm == null || ReferenceEquals(vm, arrivedVm)) return;
        if (!vm.Ready) return;
        returnFrames++;
        Progress();
        if (returnFrames == 45)
        {
            Report.ReturnedHome = true;
            Report.ReturnedHomeLot = vm.GetGlobalValue(10);
            Report.ReturnedHomeDowntownFlag = screen.Downtown;
            var subset = vm.TS1State.CurrentFamily?.RuntimeSubset ?? [];
            Report.ReturnedRuntimeSubsetCount = subset.Length;
            Report.ReturnedFamilyMembersRestored = homeFamilyGuids.Length > 0 && homeFamilyGuids.All(g => subset.Contains(g));
            var avatarsOnLot = vm.Context.ObjectQueries.Avatars.Select(a => a.Object.OBJ.GUID).ToHashSet();
            var selectableCount = avatarsOnLot.Count(g => subset.Contains(g));
            Report.ReturnedSelectableAvatars = selectableCount;
            Console.WriteLine($"[travel] returned home lot={Report.ReturnedHomeLot} downtown={Report.ReturnedHomeDowntownFlag} subset={subset.Length}/{homeFamilyGuids.Length} selectableAvatars={selectableCount} restored={Report.ReturnedFamilyMembersRestored}");
            // Open the Sim switcher bar so travel-returned-home.png visually proves every household portrait is back.
            screen.Frontend?.MainPanel?.OpenImmediate();
            screen.Frontend?.MainPanel?.ShowSelect();
        }
        if (returnFrames == 80) captures.Enqueue("travel-returned-home.png");
        if (returnFrames >= 90) Finish(screen, true);
    }

    private void Fail(string message)
    {
        Report.Error ??= message;
        captures.Enqueue("travel-failure.png");
        Finish(null, false);
    }

    private string Diagnose(TS1GameScreen screen)
    {
        var vm = screen.vm;
        if (vm == null) return "screen.vm is null.";
        var stack = traveller?.Thread?.Stack;
        var top = stack is { Count: > 0 } ? stack[^1].Routine?.Rti?.Name + " ip" + stack[^1].InstructionPointer + " depth " + stack.Count : "no stack";
        var alerts = string.Join(" | ", screen.GetChildren().OfType<UIMobileAlert>().Select(AlertText));
        return $"vm.Ready={vm.Ready}, speed={vm.SpeedMultiplier}, tick={vm.Scheduler.CurrentTickID}, sameAsOrigin={ReferenceEquals(vm, originVm)}, blockingDialog={vm.GlobalBlockingDialog?.ToString() ?? "none"}, "
            + $"traveller={traveller?.Name} action='{traveller?.Thread?.ActiveAction?.Name}' top={top}, selector={(selector != null)} houseClicked={houseClicked} enterPressed={enterPressed}, "
            + $"lotControlVisible={screen.LotControl?.Visible}, alerts=[{alerts}], switchRequests=[{string.Join(",", Report.LotSwitchRequests)}]";
    }

    private void Finish(TS1GameScreen? screen, bool evaluate)
    {
        if (evaluate)
        {
            var problems = new List<string>();
            if (Report.EntryUsed.Length == 0) problems.Add("no phone entry used");
            if (!Report.SelectorShown) problems.Add("selector not shown");
            if (occupyLot > 0 && !(Report.OccupiedChecked && Report.OccupiedNoticeShown && !Report.OccupiedPanelOpened && Report.OccupiedSelectorStayed))
                problems.Add($"occupied vacation lot {occupyLot} was not refused with a notice");
            if (refuseLot > 0 && !(Report.RefuseChecked && Report.RefuseNoticeShown && !Report.RefusePanelOpened && Report.RefuseSelectorStayed))
                problems.Add($"lot {refuseLot} was not refused with a notice");
            if (firstLot > 0 && !Report.FirstPickRejected)
                problems.Add($"first pick {firstLot} was not rejected by the VM (new selector shown: {Report.FirstPickChecked}, lot switch requests: [{string.Join(",", Report.LotSwitchRequests)}])");
            if (!Report.LotSwitchRequests.Contains(targetLot)) problems.Add($"lot switch target {Report.LotSwitchTarget} != {targetLot}");
            if (Report.ArrivedLot != targetLot) problems.Add($"arrived lot {Report.ArrivedLot} != {targetLot}");
            if (!Report.DowntownFlag) problems.Add("screen.Downtown is false");
            if (Report.FramesOnNewLot < ArrivedFramesNeeded) problems.Add("lot drawn for too few frames");
            if (Report.TicksOnNewLot <= 0 && Report.SpeedFinal > 0) problems.Add("new VM did not tick");
            if (!Report.TravellerPresent) problems.Add("travelling Sim missing on the new lot");
            if (Report.ExpectedArrivalClock.Length > 0 && Report.ArrivedClock != Report.ExpectedArrivalClock)
                problems.Add($"arrival clock {Report.ArrivedClock} != expected {Report.ExpectedArrivalClock} (departure {Report.DepartureClock}, Temp1:Temp2 {Report.Call17Temp1}:{Report.Call17Temp2:00}, {Report.ArrivalRule})");
            if (!Report.LotControlVisible) problems.Add("lot control hidden on the new lot");
            if (Report.BackgroundVisible) problems.Add("neighbourhood background still visible on the new lot");
            if (returnHome)
            {
                if (!Report.ReturnedHome) problems.Add("did not return home");
                if (Report.ReturnedHomeLot != familyLot) problems.Add($"returned home lot {Report.ReturnedHomeLot} != {familyLot}");
                if (Report.ReturnedHomeDowntownFlag) problems.Add("screen.Downtown stayed true after returning home");
                if (!Report.ReturnedFamilyMembersRestored || Report.ReturnedSelectableAvatars < Report.HomeFamilyCountBefore)
                    problems.Add($"family not restored on return home: subset={Report.ReturnedRuntimeSubsetCount}, selectable={Report.ReturnedSelectableAvatars}, expected={Report.HomeFamilyCountBefore}");
            }
            Report.Failures = problems;
            Report.Success = problems.Count == 0 && Report.Error == null;
        }
        Report.Finished = true;
    }
}

public sealed class TravelDialog
{
    public string Type { get; set; } = "";
    public string Text { get; set; } = "";
    public string Answer { get; set; } = "";
}

public sealed class TravelScenarioReport
{
    public bool Success { get; set; }
    public short OccupiedLot { get; set; }
    public bool OccupiedChecked { get; set; }
    public bool OccupiedNoticeShown { get; set; }
    public bool OccupiedPanelOpened { get; set; }
    public bool OccupiedSelectorStayed { get; set; }
    public short RefuseLot { get; set; }
    public bool RefuseChecked { get; set; }
    public bool RefuseNoticeShown { get; set; }
    public bool RefusePanelOpened { get; set; }
    public bool RefuseSelectorStayed { get; set; }
    public bool FirstPickChecked { get; set; }
    public bool FirstPickRejected { get; set; }
    public bool Finished { get; set; }
    public string Phase { get; set; } = "neighborhood";
    public int Neighborhood { get; set; }
    public short FamilyLot { get; set; }
    public short TargetLot { get; set; }
    public string EntryRequested { get; set; } = "";
    public string EntryUsed { get; set; } = "";
    public string Phone { get; set; } = "";
    public string Traveller { get; set; } = "";
    public string TravellerGuid { get; set; } = "";
    public int SpeedHome { get; set; }
    public List<TravelDialog> Dialogs { get; set; } = [];
    public bool SelectorShown { get; set; }
    public int SelectorMode { get; set; }
    public string ActiveEntityAtSelector { get; set; } = "";
    public bool LotHiddenWhileSelector { get; set; }
    public string SelectionMethod { get; set; } = "";
    public List<short> LotSwitchRequests { get; set; } = [];
    public short LotSwitchTarget { get; set; }
    public short ArrivedLot { get; set; }
    public short ArrivedGlobal10 { get; set; }
    public short ArrivedGlobal11 { get; set; }
    public bool DowntownFlag { get; set; }
    public int FramesOnNewLot { get; set; }
    public int TicksOnNewLot { get; set; }
    public int AvatarsOnNewLot { get; set; }
    public bool TravellerPresent { get; set; }
    public bool TravellerInWorld { get; set; }
    public bool TravellerNeighborIdMatches { get; set; }
    public bool LotControlVisible { get; set; }
    public bool BackgroundVisible { get; set; }
    public int SpeedOnArrival { get; set; }
    public int SpeedFinal { get; set; }
    // SPEC-TRAVEL-02 (filled only with DAYFRAME_TRAVEL_CLOCK=1)
    public string DepartureClock { get; set; } = "";
    public short Call17Lot { get; set; }
    public short Call17Temp1 { get; set; }
    public short Call17Temp2 { get; set; }
    public int Call17House { get; set; }
    public string ArrivalRule { get; set; } = "";
    public string ExpectedArrivalClock { get; set; } = "";
    public string ArrivedClockFirstFrame { get; set; } = "";
    public string ArrivedClock { get; set; } = "";
    public int HomeFamilyCountBefore { get; set; }
    public int AwayRuntimeSubsetCount { get; set; }
    public bool ReturnedHome { get; set; }
    public short ReturnedHomeLot { get; set; }
    public bool ReturnedHomeDowntownFlag { get; set; }
    public int ReturnedRuntimeSubsetCount { get; set; }
    public int ReturnedSelectableAvatars { get; set; }
    public bool ReturnedFamilyMembersRestored { get; set; }
    public List<string> Failures { get; set; } = [];
    public string? Error { get; set; }
}

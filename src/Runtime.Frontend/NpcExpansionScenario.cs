using System.Text.Json;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Model;
using FSO.SimAntics.Primitives;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// M10: observe genuine lot controllers and their NPCs on verified disposable saves.
// Travel starts at the existing primitive boundary; no avatar/controller is injected by this test.
internal sealed class NpcExpansionScenario(string output)
{
    private string phase = "home";
    private int frames;
    private uint started;
    private uint actorGuid;
    private uint lastSample;
    private uint lastObservedTick;
    private int stalledFrames;
    private uint? lastRecordedPauseTick;
    private uint? lastDialogAckTick;
    private readonly HashSet<UIMobileAlert> handledAlerts = new();
    private readonly Queue<string> captures = new();
    private readonly Dictionary<uint, LotTilePos> positions = new();
    private readonly Dictionary<uint, string> animations = new();
    public NpcExpansionReport Report { get; } = new();
    public bool Finished => Report.Finished && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        if (Report.Finished) return;
        frames++;
        var provider = Content.Get().Neighborhood;
        switch (phase)
        {
            case "home" when frames >= 30:
                Report.EntryMode = (Environment.GetEnvironmentVariable("DAYFRAME_NPC_ENTRY_MODE") ?? "travel").Trim().ToLowerInvariant();
                Report.TargetLot = short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_NPC_LOT"), out var configuredTarget) ? configuredTarget : (short)21;
                Report.UserPath = provider.UserPath;
                if (Report.EntryMode == "edit")
                {
                    Report.HomeLot = 0;
                    var editSource = provider.GetHouse(Report.TargetLot);
                    Report.LoadPath = editSource.List<FSOV>()?.Count > 0 ? "embedded FSOV" : "legacy OBJM";
                    Report.Zone = provider.ZoningDictionary.TryGetValue(Report.TargetLot, out var editZone) ? editZone : null;
                    Report.TravelResult = "DirectPlayHouseEdit";
                    GameThread.NextUpdate(_ => screen.PlayHouse(Report.TargetLot,
                        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single()));
                    Next("destination-load");
                    break;
                }
                var home = provider.MainResource.List<FAMI>().Where(x => x.HouseNumber > 0 && x.HouseNumber <= 10
                    && x.FamilyGUIDs.Length > 0).OrderBy(x => x.HouseNumber).First();
                Report.HomeLot = (short)home.HouseNumber;
                GameThread.NextUpdate(_ => screen.PlayHouse(Report.HomeLot,
                    screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single()));
                Next("home-load");
                break;
            case "home-load" when screen.vm?.Ready == true && frames >= 30:
                var vm = screen.vm;
                var actor = vm.Entities.OfType<VMAvatar>().First(x => !x.IsPet
                    && vm.TS1State.CurrentFamily.FamilyGUIDs.Contains(x.Object.OBJ.GUID));
                actorGuid = actor.Object.OBJ.GUID;
                Report.HomeControllers = Controllers(vm);
                var source = provider.GetHouse(Report.TargetLot);
                Report.LoadPath = source.List<FSOV>()?.Count > 0 ? "embedded FSOV" : "legacy OBJM";
                Report.Zone = provider.ZoningDictionary.TryGetValue(Report.TargetLot, out var zone) ? zone : null;
                GameThread.NextUpdate(_ =>
                {
                    // Invoke the real travel primitive: it records family, motives/inventory and signals the client.
                    var previous = actor.Thread.TempRegisters[0];
                    actor.Thread.TempRegisters[0] = Report.TargetLot;
                    try
                    {
                        var result = new VMGenericTS1Call().Execute(new VMStackFrame
                        { Thread = actor.Thread, Caller = actor, Callee = actor, StackObject = actor },
                            new VMGenericTS1CallOperand { Call = VMGenericTS1CallMode.ChangeToLotInTemp0 });
                        Report.TravelResult = result.ToString();
                    }
                    finally { actor.Thread.TempRegisters[0] = previous; }
                });
                Next("destination-load");
                break;
            case "destination-load" when screen.vm?.Ready == true
                && (Report.EntryMode == "edit" || screen.vm.GetGlobalValue(10) == Report.TargetLot) && frames >= 30:
                Report.DestinationControllers = Controllers(screen.vm);
                Report.InitialActiveFamily = screen.vm.TS1State.CurrentFamily?.ChunkID;
                Report.ActiveFamily = Report.InitialActiveFamily;
                Report.SimlessGlobal = screen.vm.GetGlobalValue(32);
                Report.InitialSpeedMultiplier = screen.vm.SpeedMultiplier;
                Report.LoadErrors = screen.vm.LoadErrors.Select(x => x.ToString()).ToArray();
                RecordObjectDiagnostics(screen.vm);
                Report.InitialControllerStates = CaptureControllerStates(screen.vm);
                started = screen.vm.Scheduler.CurrentTickID;
                lastObservedTick = started;
                stalledFrames = 0;
                lastRecordedPauseTick = null;
                lastDialogAckTick = null;
                Report.StartClock = $"{screen.vm.Context.Clock.Hours}:{screen.vm.Context.Clock.Minutes:D2}";
                if (Report.EntryMode != "edit")
                {
                    screen.vm.SpeedMultiplier = 1;
                }
                Sample(screen.vm, 0);
                captures.Enqueue("npc-destination-initial.png");
                Next("observe");
                break;
            case "observe":
                var now = screen.vm.Scheduler.CurrentTickID;
                Report.Ticks = now - started;
                Report.ActiveFamily = screen.vm.TS1State.CurrentFamily?.ChunkID ?? Report.ActiveFamily;
                if (now != lastObservedTick)
                {
                    lastObservedTick = now;
                    stalledFrames = 0;
                }
                else
                {
                    stalledFrames++;
                }
                if (now - lastSample >= 30)
                {
                    lastSample = now;
                    Sample(screen.vm, now - started);
                }
                if ((stalledFrames >= 15 || screen.vm.SpeedMultiplier <= 0 || screen.vm.GlobalBlockingDialog != null)
                    && lastRecordedPauseTick != now && stalledFrames >= 15)
                {
                    lastRecordedPauseTick = now;
                    Sample(screen.vm, now - started);
                    RecordPauseObservation(screen, now - started, now);
                    captures.Enqueue($"npc-pause-tick{now - started}.png");
                }
                if (stalledFrames >= 18 && captures.Count == 0 && TryAcknowledgeLegitimateDialog(screen, now - started))
                {
                    stalledFrames = 0;
                    lastDialogAckTick = now - started;
                }
                var required = Report.DestinationControllers.Where(x => x.RequiredForScenario).ToArray();
                var missing = required.Length == 0 || required.Any(x => x.Instances == 0);
                var welcomeDialogDone = Report.TargetLot is not ((>= 40 and <= 49) or (>= 81 and < 90)) || Report.EntryMode == "edit"
                    || (lastDialogAckTick.HasValue && (now - started) - lastDialogAckTick.Value >= 120);
                var functional = Report.Npcs.Any(x => x.Moved && x.AnimationAdvanced && x.ObjectInteractionObserved) && welcomeDialogDone;
                var minTicks = uint.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_NPC_OBSERVE_TICKS"), out var customTicks) ? customTicks : 1200u;
                // RED is bounded: do not spend a full simulated visit waiting for absent controllers or an unhandled blocking pause.
                if ((missing && now - started >= minTicks) || (functional && now - started >= minTicks) || now - started >= 7200 || stalledFrames >= 60)
                {
                    Sample(screen.vm, now - started);
                    Report.Ticks = now - started;
                    Report.ActiveFamily = screen.vm.TS1State.CurrentFamily?.ChunkID ?? Report.ActiveFamily;
                    Report.Success = !missing && functional && Report.LoadErrors.Length == 0 && Report.SimlessGlobal == 0 && stalledFrames < 60;
                    Report.FinalControllers = Controllers(screen.vm);
                    Report.FinalControllerStates = CaptureControllerStates(screen.vm);
                    Report.EndClock = $"{screen.vm.Context.Clock.Hours}:{screen.vm.Context.Clock.Minutes:D2}";
                    Report.Finished = true;
                    screen.vm.SpeedMultiplier = 0;
                    var npc = screen.vm.Entities.OfType<VMAvatar>().FirstOrDefault(x => x.Object.OBJ.GUID != actorGuid
                        && x.Position.Level > 0 && Report.Npcs.Any(n => n.Guid == x.Object.OBJ.GUID));
                    if (npc != null && stalledFrames < 60) screen.vm.Context.World.CenterTo(npc.WorldUI);
                    captures.Enqueue("npc-destination-final.png");
                }
                break;
        }
        Report.Phase = phase;
    }

    private void Sample(VM vm, uint tick)
    {
        foreach (var avatar in vm.Entities.OfType<VMAvatar>())
        {
            if (avatar.Object.OBJ.GUID == actorGuid || vm.TS1State.CurrentFamily?.FamilyGUIDs.Contains(avatar.Object.OBJ.GUID) == true) continue;
            var guid = avatar.Object.OBJ.GUID;
            var row = Report.Npcs.FirstOrDefault(x => x.Guid == guid);
            if (row == null)
            {
                row = new() { Guid = guid, Name = avatar.ToString(), ObjectID = avatar.ObjectID, FirstSeenTick = tick,
                    NeighborID = avatar.GetPersonData(VMPersonDataVariable.NeighborId),
                    FamilyID = avatar.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) };
                Report.Npcs.Add(row);
            }
            row.LastSeenTick = tick;
            row.InWorld |= avatar.Position.Level > 0;
            if (positions.TryGetValue(guid, out var before) && before.Level > 0 && avatar.Position.Level > 0
                && avatar.Position != before) row.Moved = true;
            positions[guid] = avatar.Position;
            var animation = string.Join(";", avatar.Animations.Select(x => x.Anim.Name + ":" + x.CurrentFrame));
            if (animations.TryGetValue(guid, out var old) && old != animation && animation.Length > 0) row.AnimationAdvanced = true;
            animations[guid] = animation;
            row.Position = $"{avatar.Position.TileX},{avatar.Position.TileY},{avatar.Position.Level}";
            foreach (var frame in avatar.Thread?.Stack ?? [])
            {
                var name = frame.Routine?.Chunk?.ChunkLabel ?? "(no routine)";
                if (!row.Routines.Contains(name)) row.Routines.Add(name);
            }
            var action = avatar.Thread?.ActiveAction;
            if (action != null && action.Callee != null && action.Callee is not VMAvatar && action.Callee.Position.Level > 0)
            {
                row.ObjectInteractionObserved = true;
                var detail = action.Name + " @ " + action.Callee;
                if (!row.Interactions.Contains(detail)) row.Interactions.Add(detail);
            }
            var top = avatar.Thread?.Stack.LastOrDefault();
            row.RoutingObserved |= top?.GetType().Name.Contains("Routing", StringComparison.Ordinal) == true;
        }
    }

    private List<NpcControllerInfo> Controllers(VM vm) => Content.Get().WorldObjects.ControllerObjects
        .Select(x => new NpcControllerInfo { Guid = (uint)x.ID, Name = x.Name, Source = x.FileName, Group = x.Group, SubIndex = x.SubIndex,
            RequiredForScenario = RequiredController((uint)x.ID),
            Instances = vm.Entities.Where(e => e.Object.OBJ.GUID == x.ID || e.MasterDefinition?.GUID == x.ID
                || e.MultitileGroup?.GUID == x.ID).Select(e => e.MultitileGroup).Distinct().Count() }).ToList();
    private bool RequiredController(uint guid) => Report.TargetLot switch
    {
        >= 21 and <= 31 => guid == 3593295510u, // NPC Controller - Hot Date
        >= 40 and <= 49 => guid is 1228508082u or 1983531109u, // Vacation staff and tourists
        >= 81 and < 90 => guid is 2455508898u or 2446379213u, // Studio NPC and traffic
        >= 90 and <= 99 => guid is 3066626089u or 2572099052u, // Magic and Spellbound
        _ => guid == 1895207042u
    };
    private void Next(string value) { phase = value; frames = 0; }
    private void RecordPauseObservation(TS1GameScreen screen, uint relativeTick, uint rawTick)
    {
        var vm = screen.vm;
        var blocker = vm.GlobalBlockingDialog;
        var dialogResult = blocker?.Thread?.BlockingState as VMDialogResult;
        var observation = new NpcPauseObservation
        {
            Tick = relativeTick,
            RawTick = rawTick,
            StalledFrames = stalledFrames,
            Clock = $"{vm.Context.Clock.Hours}:{vm.Context.Clock.Minutes:D2}",
            SpeedMultiplier = vm.SpeedMultiplier,
            LastSpeedMultiplier = vm.LastSpeedMultiplier,
            GlobalBlockingEntity = blocker?.ToString(),
            GlobalBlockingObjectID = blocker?.ObjectID,
            GlobalBlockingGuid = blocker?.Object.OBJ.GUID,
            BlockingStateType = blocker?.Thread?.BlockingState?.GetType().Name,
            DialogType = dialogResult?.Type.ToString(),
            DialogHasDisplayed = dialogResult?.HasDisplayed,
            DialogResponded = dialogResult?.Responded,
            DialogWaitTime = dialogResult?.WaitTime,
            DialogTimeout = dialogResult?.Timeout,
            CallerActiveAction = FormatQueueItem(blocker?.Thread?.ActiveAction),
            CallerStack = blocker?.Thread?.Stack.Select(FormatStackFrame).ToList() ?? [],
            UiAlerts = screen.GetChildren().OfType<UIMobileAlert>().Select(alert => new NpcUiAlertSnapshot
            {
                InterpolatedAnimation = alert.InterpolatedAnimation,
                Buttons = alert.ButtonMap.Keys.Select(k => k.ToString()).ToArray(),
                Labels = alert.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>()
                    .Select(label => label.Caption ?? "")
                    .ToArray()
            }).ToList(),
            Avatars = vm.Entities.OfType<VMAvatar>().Select(avatar => new NpcAvatarPauseSnapshot
            {
                Guid = avatar.Object.OBJ.GUID,
                ObjectID = avatar.ObjectID,
                Name = avatar.ToString(),
                Position = $"{avatar.Position.TileX},{avatar.Position.TileY},{avatar.Position.Level}",
                ActiveAction = FormatQueueItem(avatar.Thread?.ActiveAction),
                Stack = avatar.Thread?.Stack.Select(FormatStackFrame).ToList() ?? []
            }).ToList()
        };
        Report.PauseObservations.Add(observation);
    }
    private bool TryAcknowledgeLegitimateDialog(TS1GameScreen screen, uint relativeTick)
    {
        var vm = screen.vm;
        var blocker = vm?.GlobalBlockingDialog;
        var expectedTitle = blocker?.Object.OBJ.GUID switch
        {
            0x9AFBBCB0u => "Vacation Director Kana",
            0x22EAE6B4u => "Lana",
            _ => null
        };
        if (blocker == null || expectedTitle == null) return false;
        var topFrame = blocker.Thread?.Stack.LastOrDefault();
        var dialogResult = blocker.Thread?.BlockingState as VMDialogResult;
        if (topFrame?.Routine?.ID != 8213 || dialogResult == null || dialogResult.Type != VMDialogType.Message || dialogResult.Responded)
            return false;
        var alert = screen.GetChildren().OfType<UIMobileAlert>().FirstOrDefault(x =>
            !handledAlerts.Contains(x)
            && x.InterpolatedAnimation >= 1f
            && x.ButtonMap.Count == 1
            && x.ButtonMap.ContainsKey(FSO.Client.UI.Controls.UIAlertButtonType.OK)
            && x.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().Any(l => l.Caption == expectedTitle));
        if (alert == null) return false;
        var button = alert.ButtonMap[FSO.Client.UI.Controls.UIAlertButtonType.OK];
        var dispatch = typeof(FSO.Client.UI.Controls.UIButton).GetMethod("OnMouseEvent",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            ?? throw new MissingMethodException("UIButton mouse dispatch is unavailable.");
        GameThread.NextUpdate(state =>
        {
            dispatch.Invoke(button, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseDown, state]);
            dispatch.Invoke(button, [FSO.Common.Rendering.Framework.IO.UIMouseEventType.MouseUp, state]);
        });
        handledAlerts.Add(alert);
        var ackRecord = $"tick={relativeTick}: {expectedTitle} (GUID=0x{blocker.Object.OBJ.GUID:X8}, routine=8213 CT - Initial Welcome, button=OK)";
        Report.DialogsAcknowledged.Add(ackRecord);
        var lastObs = Report.PauseObservations.LastOrDefault();
        if (lastObs != null) lastObs.AcknowledgedDialog = ackRecord;
        return true;
    }
    private List<NpcControllerStateSnapshot> CaptureControllerStates(VM vm)
    {
        var controllerGuids = Content.Get().WorldObjects.ControllerObjects.Select(x => (uint)x.ID).ToHashSet();
        return vm.Entities
            .Where(e => controllerGuids.Contains(e.Object.OBJ.GUID)
                || (e.MasterDefinition != null && controllerGuids.Contains(e.MasterDefinition.GUID))
                || (e.MultitileGroup != null && controllerGuids.Contains(e.MultitileGroup.GUID)))
            .Select(e => new NpcControllerStateSnapshot
            {
                ObjectID = e.ObjectID,
                Guid = e.Object.OBJ.GUID,
                Name = e.ToString(),
                RequiredForScenario = RequiredController(e.Object.OBJ.GUID)
                    || (e.MasterDefinition != null && RequiredController(e.MasterDefinition.GUID)),
                Stack = e.Thread?.Stack.Select(FormatStackFrame).ToList() ?? []
            }).ToList();
    }
    private static string? FormatQueueItem(VMQueuedAction? action) =>
        action == null ? null : $"{action.Name} @ {action.Callee} (routine={action.ActionRoutine?.ID}, mode={action.Mode})";
    private static string FormatStackFrame(VMStackFrame frame)
    {
        var instr = frame.GetCurrentInstruction();
        var opcode = instr == null ? "none" : instr.Opcode.ToString();
        var primName = instr != null && instr.Opcode < 256 ? VMContext.Primitives[instr.Opcode]?.Name ?? opcode : opcode;
        var extra = "";
        if (instr?.Operand is FSO.SimAntics.Engine.Primitives.VMExpressionOperand expr)
            extra = $" expr=({expr.LhsOwner}[{expr.LhsData}] {expr.Operator} {expr.RhsOwner}[{expr.RhsData}])";
        else if (instr?.Operand is VMDialogOperand dlg)
            extra = $" dlg=(type={dlg.Type}, title={dlg.TitleStringID}, msg={dlg.MessageStringID}, yes={dlg.YesStringID}, no={dlg.NoStringID}, flags={dlg.Flags})";
        return $"{frame.GetType().Name} routine={frame.Routine?.ID} ({frame.Routine?.Chunk?.ChunkLabel ?? "(no routine)"}) " +
               $"owner={frame.CodeOwner?.OBJ.GUID:X8} ({frame.CodeOwner?.OBJ.ChunkLabel ?? "(no label)"}) " +
               $"node={frame.InstructionPointer} op={primName}{extra} caller={frame.Caller} callee={frame.Callee} stackObj={frame.StackObject}";
    }
    private void RecordObjectDiagnostics(VM vm)
    {
        var cattails = vm.Entities.FirstOrDefault(e => e.Object.OBJ.GUID == 0xB1153E7Du);
        if (cattails != null)
        {
            var objd = cattails.Object.OBJ;
            Report.ObjectDiagnostics.Add($"Cattails GUID={objd.GUID:X8} Version={objd.Version} RawDataLen={objd.RawData?.Length} AllowIntersectBHAV={objd.BHAV_AllowIntersectionID} MainBHAV={objd.BHAV_MainID}");
            foreach (ushort rid in new ushort[] { objd.BHAV_AllowIntersectionID, 4102, 4103, 4104 })
            {
                if (rid == 0) continue;
                var routine = cattails.Object.Resource.GetRoutine(rid) as VMRoutine;
                if (routine == null) continue;
                for (int i = 0; i < routine.Instructions.Length; i++)
                {
                    var ins = routine.Instructions[i];
                    var opDetail = ins.Operand is FSO.SimAntics.Engine.Primitives.VMExpressionOperand ex
                        ? $"expr({ex.LhsOwner}[{ex.LhsData}] {ex.Operator} {ex.RhsOwner}[{ex.RhsData}])"
                        : ins.Operand?.GetType().Name ?? "none";
                    Report.ObjectDiagnostics.Add($"  BHAV {rid} ({routine.Chunk?.ChunkLabel}) [{i}]: op={ins.Opcode} t={ins.TruePointer} f={ins.FalsePointer} {opDetail}");
                }
            }
        }
    }
    public void Draw(Action<string> capture)
    {
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        File.WriteAllText(Path.Combine(output, "npc-expansion.json"), JsonSerializer.Serialize(Report,
            new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class NpcExpansionReport
{
    public bool Success { get; set; }
    public bool Finished { get; set; }
    public string Phase { get; set; } = "home";
    public string EntryMode { get; set; } = "travel";
    public short HomeLot { get; set; }
    public short TargetLot { get; set; }
    public short? Zone { get; set; }
    public ushort? InitialActiveFamily { get; set; }
    public ushort? ActiveFamily { get; set; }
    public short SimlessGlobal { get; set; }
    public int InitialSpeedMultiplier { get; set; }
    public string UserPath { get; set; } = "";
    public string LoadPath { get; set; } = "";
    public string TravelResult { get; set; } = "";
    public string StartClock { get; set; } = "";
    public string EndClock { get; set; } = "";
    public uint Ticks { get; set; }
    public string[] LoadErrors { get; set; } = [];
    public List<string> DialogsAcknowledged { get; set; } = [];
    public List<NpcControllerInfo> HomeControllers { get; set; } = [];
    public List<NpcControllerInfo> DestinationControllers { get; set; } = [];
    public List<NpcControllerInfo> FinalControllers { get; set; } = [];
    public List<NpcControllerStateSnapshot> InitialControllerStates { get; set; } = [];
    public List<NpcControllerStateSnapshot> FinalControllerStates { get; set; } = [];
    public List<NpcObservation> Npcs { get; set; } = [];
    public List<NpcPauseObservation> PauseObservations { get; set; } = [];
    public List<string> ObjectDiagnostics { get; set; } = [];
    public List<string> Captures { get; set; } = [];
}
public sealed class NpcControllerStateSnapshot
{
    public short ObjectID { get; set; }
    public uint Guid { get; set; }
    public string Name { get; set; } = "";
    public bool RequiredForScenario { get; set; }
    public List<string> Stack { get; set; } = [];
}
public sealed class NpcPauseObservation
{
    public uint Tick { get; set; }
    public uint RawTick { get; set; }
    public int StalledFrames { get; set; }
    public string Clock { get; set; } = "";
    public int SpeedMultiplier { get; set; }
    public int LastSpeedMultiplier { get; set; }
    public string? GlobalBlockingEntity { get; set; }
    public short? GlobalBlockingObjectID { get; set; }
    public uint? GlobalBlockingGuid { get; set; }
    public string? BlockingStateType { get; set; }
    public string? DialogType { get; set; }
    public bool? DialogHasDisplayed { get; set; }
    public bool? DialogResponded { get; set; }
    public int? DialogWaitTime { get; set; }
    public int? DialogTimeout { get; set; }
    public string? AcknowledgedDialog { get; set; }
    public string? CallerActiveAction { get; set; }
    public List<string> CallerStack { get; set; } = [];
    public List<NpcUiAlertSnapshot> UiAlerts { get; set; } = [];
    public List<NpcAvatarPauseSnapshot> Avatars { get; set; } = [];
}
public sealed class NpcUiAlertSnapshot
{
    public float InterpolatedAnimation { get; set; }
    public string[] Buttons { get; set; } = [];
    public string[] Labels { get; set; } = [];
}
public sealed class NpcAvatarPauseSnapshot
{
    public uint Guid { get; set; }
    public short ObjectID { get; set; }
    public string Name { get; set; } = "";
    public string Position { get; set; } = "";
    public string? ActiveAction { get; set; }
    public List<string> Stack { get; set; } = [];
}
public sealed class NpcControllerInfo
{
    public uint Guid { get; set; }
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public int Instances { get; set; }
    public short Group { get; set; }
    public short SubIndex { get; set; }
    public bool RequiredForScenario { get; set; }
}
public sealed class NpcObservation
{
    public uint Guid { get; set; }
    public short ObjectID { get; set; }
    public short NeighborID { get; set; }
    public short FamilyID { get; set; }
    public string Name { get; set; } = "";
    public uint FirstSeenTick { get; set; }
    public uint LastSeenTick { get; set; }
    public bool InWorld { get; set; }
    public bool Moved { get; set; }
    public bool AnimationAdvanced { get; set; }
    public bool RoutingObserved { get; set; }
    public bool ObjectInteractionObserved { get; set; }
    public string Position { get; set; } = "";
    public List<string> Routines { get; set; } = [];
    public List<string> Interactions { get; set; } = [];
}

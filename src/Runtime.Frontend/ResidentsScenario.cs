using FSO.Common.Utils;
using FSO.Content;
using FSO.Content.TS1;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// DF-SAVE-04 / TP-03 (SAVE-VM-01 §8): in-game check that the residents of a lot stay residents for 2 game days
// (a saved stack resumed at a stale node made the fork's Newbies become visitors and leave their own lot).
// Loads the lot in DAYFRAME_LOT (must be occupied) from the disposable save copy, records the household Sims at load,
// runs the simulation at the fastest speed (DAYFRAME_RESIDENTS_SPEED, default 3 = top Live speed) until the VM clock has advanced
// DAYFRAME_RESIDENTS_DAYS full days (default 2.0; invariant-culture double, e.g. 1 for a shorter run) and samples every Sim
// every DAYFRAME_RESIDENTS_SAMPLE ticks (default 30 = one game minute). Never saves.
internal sealed class ResidentsScenario
{
    private double targetDays = 2.0;
    private int TargetMinutes => (int)Math.Round(targetDays * 24 * 60);
    private const int MaxEvents = 64;
    private string phase = "neighborhood";
    private int frames;
    private int stalledFrames;
    private uint startTick;
    private uint lastSampledTick;
    private uint lastProgressTick;
    private long lastObservedTick = -1;
    private long startMinutes;
    private int speed = 3;
    private int sampleEvery = 30;
    private readonly Queue<string> captures = new();
    private readonly List<Tracked> tracked = [];
    // DF-TSK-03 RTP-02 in game: opt-in (DAYFRAME_ROUTE_CHECK=1); the run then ends when the check ends.
    private readonly RouteTargetCheck? routeCheck = Environment.GetEnvironmentVariable("DAYFRAME_ROUTE_CHECK") == "1" ? new() : null;
    // FIRE-T (NEXT-02 §1.3): opt-in (DAYFRAME_FIRE_CHECK=1); creates a fire next to a pet; the run ends when the check ends.
    private readonly FireCheck? fireCheck = Environment.GetEnvironmentVariable("DAYFRAME_FIRE_CHECK") == "1" ? new() : null;

    private sealed class Tracked
    {
        public required VMAvatar Avatar;
        public required ResidentRecord Record;
        public bool Present = true;
        public bool Visitor;
        public bool FamilyChanged;
        public string LastAction = "";
    }

    public ResidentsScenarioReport Report { get; } = new();
    public bool Finished => Report.Finished && captures.Count == 0;

    // Diagnostic for the intermittent "simulation did not advance" stop: records the VM/driver timing state, then runs one
    // vm.Update() by hand and reports whether the tick advanced or what it threw.
    private static string ProbeStall(TS1GameScreen screen, VM vm)
    {
        static string Field(object? o, string name)
        {
            if (o == null) return "null";
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var f = t.GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                if (f != null) return f.GetValue(o)?.ToString() ?? "null";
            }
            return "?";
        }
        var driver = typeof(VM).GetField("Driver", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(vm);
        var sb = new System.Text.StringBuilder();
        sb.Append($"tick={vm.Scheduler.CurrentTickID}; gameTickNum={Field(vm, "GameTickNum")}; gameTickRate={Field(vm, "GameTickRate")}; lastFrameSpeed={Field(vm, "LastFrameSpeed")}; ");
        sb.Append($"driver={driver?.GetType().Name}; driverTickID={Field(driver, "TickID")}; aborting={vm.Aborting}; bhavDirty={vm.BHAVDirty}; ");
        sb.Append($"screenVisible={screen.Visible}; screenVm==vm={ReferenceEquals(screen.vm, vm)}; switchLot={Field(screen, "SwitchLot")}; fixedStep={FSO.Client.GameFacade.Game.IsFixedTimeStep}; ");
        var before = vm.Scheduler.CurrentTickID;
        try
        {
            vm.Update();
            sb.Append($"manualUpdate: tick {before} -> {vm.Scheduler.CurrentTickID}, driverTickID={Field(driver, "TickID")}, gameTickNum={Field(vm, "GameTickNum")}");
        }
        catch (Exception e)
        {
            sb.Append("manualUpdate threw: ").Append(e);
        }
        return sb.ToString();
    }

    public void Update(TS1GameScreen screen)
    {
        if (Report.Finished) return;
        frames++;
        try
        {
            switch (phase)
            {
                case "neighborhood" when screen.vm == null && frames >= 80:
                {
                    var provider = Content.Get().Neighborhood;
                    // DAYFRAME_NEIGHBORHOOD is the provider id of InitSpecific: 0 = UserData (the Newbies' lot 7), 1 = UserData2 (default, as
                    // PersistenceScenario selects it). Selected explicitly because the default neighbourhood of a disposable copy may differ.
                    int hood = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_NEIGHBORHOOD"), out var h) && h >= 0 ? h : 1;
                    provider.InitSpecific(hood);
                    screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single().PopMode(4);
                    Report.Neighborhood = hood;
                    short targetLot = ChooseLot(provider);
                    Report.LotId = targetLot;
                    if (int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_RESIDENTS_SPEED"), out var s) && s >= 1) speed = s;
                    if (double.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_RESIDENTS_DAYS"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var days) && days > 0) targetDays = days;
                    if (int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_RESIDENTS_SAMPLE"), out var n) && n >= 1) sampleEvery = n;
                    Report.SpeedMultiplier = speed;
                    Report.SampleEveryTicks = sampleEvery;
                    GameThread.NextUpdate(_ => screen.PlayHouse(targetLot,
                        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault()));
                    phase = "loading-lot";
                    frames = 0;
                    break;
                }
                case "loading-lot" when screen.vm?.Ready == true && frames >= 30:
                {
                    var vm = screen.vm;
                    startTick = lastSampledTick = lastProgressTick = vm.Scheduler.CurrentTickID;
                    startMinutes = AbsoluteMinutes(vm);
                    Report.StartClock = Describe(vm);
                    Report.TicksPerMinute = vm.Context.Clock.TicksPerMinute;
                    var family = vm.TS1State.CurrentFamily ?? throw new InvalidDataException("The lot has no current family.");
                    Report.FamilyChunkId = (short)family.ChunkID;
                    Report.FamilyNumber = family.FamilyNumber;
                    Report.FamilyGuids = family.FamilyGUIDs.Select(g => g.ToString("X8")).ToList();
                    foreach (var avatar in vm.Entities.OfType<VMAvatar>().OrderBy(a => a.ObjectID))
                    {
                        if (avatar.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) != (short)family.ChunkID) continue;
                        var record = new ResidentRecord
                        {
                            Name = avatar.Name,
                            ObjectId = avatar.ObjectID,
                            Guid = avatar.Object.OBJ.GUID.ToString("X8"),
                            NeighborId = avatar.GetPersonData(VMPersonDataVariable.NeighborId),
                            PersonTypeAtLoad = avatar.GetPersonData(VMPersonDataVariable.PersonType),
                            FamilyAtLoad = avatar.GetPersonData(VMPersonDataVariable.TS1FamilyNumber),
                            IsVisitorAtLoad = avatar.GetPersonData(VMPersonDataVariable.PersonType) == 1,
                        };
                        record.PersonTypeNow = record.PersonTypeAtLoad;
                        record.FamilyNow = record.FamilyAtLoad;
                        record.PresentNow = true;
                        Report.Residents.Add(record);
                        tracked.Add(new Tracked { Avatar = avatar, Record = record });
                    }
                    if (tracked.Count == 0) throw new InvalidDataException("No household Sim was found on the lot at load.");
                    vm.SpeedMultiplier = speed;
                    captures.Enqueue("residents-lot-initial.png");
                    phase = "observe";
                    break;
                }
                case "observe" when screen.vm?.Ready == true:
                {
                    var vm = screen.vm;
                    if (vm.SpeedMultiplier != speed) vm.SpeedMultiplier = speed;
                    uint now = vm.Scheduler.CurrentTickID;
                    if (lastObservedTick == now) stalledFrames++; else { stalledFrames = 0; lastObservedTick = now; }
                    if (stalledFrames == 300) Report.StallProbe = ProbeStall(screen, vm);
                    if (stalledFrames == 600) captures.Enqueue("residents-stalled.png");
                    if (stalledFrames >= 900)
                        throw new InvalidOperationException($"The simulation did not advance for {stalledFrames} frames at tick {now} ({Describe(vm)}); blocking dialog: {vm.GlobalBlockingDialog?.ToString() ?? "none"}; alerts=[{string.Join(" | ", screen.GetChildren().OfType<UIMobileAlert>().Select(a => string.Join(" / ", a.GetChildren().OfType<FSO.Client.UI.Controls.UILabel>().Select(l => l.Caption))))}]; lastSpeed={vm.LastSpeedMultiplier}; blockingStates=[{string.Join("; ", vm.Entities.Where(e => e.Thread?.BlockingState != null).Take(8).Select(e => e + ": " + e.Thread.BlockingState.GetType().Name))}]; speed={vm.SpeedMultiplier}; asyncLoading={vm.FSOVAsyncLoading}; ready={vm.Ready}; sims=[{string.Join("; ", tracked.Select(t => t.Record.Name + ": " + (t.Avatar.Thread?.Stack.Count > 0 ? t.Avatar.Thread.Stack[^1].Routine?.Chunk?.ChunkLabel + " n" + t.Avatar.Thread.Stack[^1].InstructionPointer + " depth " + t.Avatar.Thread.Stack.Count : "no stack") + ", dead=" + t.Avatar.Dead))}].");
                    if (now - lastSampledTick >= (uint)sampleEvery)
                    {
                        lastSampledTick = now;
                        Report.TicksObserved = (int)(now - startTick);
                        Sample(vm, now);
                        Report.MinutesAdvanced = AbsoluteMinutes(vm) - startMinutes;
                        Report.DaysAdvanced = Report.MinutesAdvanced / (24.0 * 60);
                        if (now - lastProgressTick >= 3000)
                        {
                            lastProgressTick = now;
                            Console.WriteLine($"[residents] tick +{Report.TicksObserved} {Describe(vm)} advanced={Report.DaysAdvanced:F3} days; present={tracked.Count(t => t.Present)}/{tracked.Count}; events={Report.Events.Count}");
                        }
                    }
                    if (routeCheck != null)
                    {
                        routeCheck.Update(vm);
                        Report.RouteCheck = routeCheck.Report;
                        if (routeCheck.Done)
                        {
                            Sample(vm, now);
                            Report.TicksObserved = (int)(now - startTick);
                            Report.EndClock = Describe(vm);
                            FinalizeReport();
                            break;
                        }
                    }
                    if (fireCheck != null)
                    {
                        fireCheck.Update(vm);
                        Report.FireCheck = fireCheck.Report;
                        if (fireCheck.Done)
                        {
                            Sample(vm, now);
                            Report.TicksObserved = (int)(now - startTick);
                            Report.MinutesAdvanced = AbsoluteMinutes(vm) - startMinutes;
                            Report.DaysAdvanced = Report.MinutesAdvanced / (24.0 * 60);
                            Report.EndClock = Describe(vm);
                            captures.Enqueue("residents-fire-check-final.png");
                            FinalizeReport();
                            break;
                        }
                    }
                    if (AbsoluteMinutes(vm) - startMinutes >= TargetMinutes)
                    {
                        Sample(vm, now);
                        Report.TicksObserved = (int)(now - startTick);
                        Report.MinutesAdvanced = AbsoluteMinutes(vm) - startMinutes;
                        Report.DaysAdvanced = Report.MinutesAdvanced / (24.0 * 60);
                        Report.EndClock = Describe(vm);
                        captures.Enqueue("residents-lot-final.png");
                        FinalizeReport();
                    }
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Report.Error = e.ToString();
            FinalizeReport();
        }
    }

    public void Draw(Action<string> capture)
    {
        while (captures.Count > 0)
            capture(captures.Dequeue());
    }

    private static short ChooseLot(TS1NeighborhoodProvider provider)
    {
        var famis = provider.MainResource.List<FAMI>() ?? [];
        if (!short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_LOT"), out var requested))
            throw new InvalidDataException("--residents needs DAYFRAME_LOT=<house number>.");
        if (!famis.Any(f => f.HouseNumber == requested && f.FamilyGUIDs.Length > 0))
            throw new InvalidDataException($"DAYFRAME_LOT={requested}: no family lives on that lot.");
        return requested;
    }

    private static long AbsoluteMinutes(VM vm)
    {
        var c = vm.Context.Clock;
        return ((((long)c.Year * 12 + (c.Month - 1)) * 30 + (c.DayOfMonth - 1)) * 24 + c.Hours) * 60 + c.Minutes;
    }

    private static string Describe(VM vm)
    {
        var c = vm.Context.Clock;
        return $"{c.Year}-{c.Month:00}-{c.DayOfMonth:00} {c.Hours:00}:{c.Minutes:00}";
    }

    private void Sample(VM vm, uint tick)
    {
        var avatars = vm.Entities.OfType<VMAvatar>().ToList();
        foreach (var t in tracked)
        {
            var current = avatars.FirstOrDefault(a => ReferenceEquals(a, t.Avatar) && !a.Dead)
                ?? avatars.FirstOrDefault(a => !a.Dead && a.GetPersonData(VMPersonDataVariable.NeighborId) == t.Record.NeighborId
                    && a.Object.OBJ.GUID.ToString("X8") == t.Record.Guid);
            if (current == null)
            {
                if (t.Present)
                {
                    t.Present = false;
                    t.Record.PresentNow = false;
                    AddEvent(vm, tick, t, "left the lot (entity gone)", t.LastAction);
                }
                continue;
            }
            if (!t.Present)
            {
                t.Present = true;
                t.Record.PresentNow = true;
                AddEvent(vm, tick, t, "returned to the lot", t.LastAction);
            }
            t.Avatar = current;
            var type = current.GetPersonData(VMPersonDataVariable.PersonType);
            var family = current.GetPersonData(VMPersonDataVariable.TS1FamilyNumber);
            t.Record.PersonTypeNow = type;
            t.Record.FamilyNow = family;
            t.Record.ObjectIdNow = current.ObjectID;
            var action = current.Thread?.ActiveAction?.Name ?? "";
            if (type == 1 && !t.Visitor)
            {
                t.Visitor = true;
                AddEvent(vm, tick, t, "became a visitor (PersonType=1)", action);
            }
            if (family != t.Record.FamilyAtLoad && !t.FamilyChanged)
            {
                t.FamilyChanged = true;
                AddEvent(vm, tick, t, $"family changed {t.Record.FamilyAtLoad} -> {family}", action);
            }
            t.LastAction = action;
        }
        ObserveObjectTypes(vm, tick);
    }

    // IMPL-07: read-only observer. Records each object type (GUID) that first appears after the first sample
    // (fire, ash, tombstone, service NPCs...) and how many "Fire" objects exist, so a run shows whether a fire happened.
    private HashSet<uint>? knownGuids;
    private void ObserveObjectTypes(VM vm, uint tick)
    {
        var objects = vm.Entities.Where(e => !e.Dead && e.Object?.OBJ != null).ToList();
        if (knownGuids == null)
        {
            knownGuids = objects.Select(e => e.Object.OBJ.GUID).ToHashSet();
            return;
        }
        foreach (var e in objects)
        {
            if (!knownGuids.Add(e.Object.OBJ.GUID)) continue;
            var name = e.Object.OBJ.ChunkLabel ?? e.ToString();
            if (Report.NewObjectTypes.Count < MaxEvents)
                Report.NewObjectTypes.Add(new ResidentEvent { Tick = (int)(tick - startTick), Clock = Describe(vm), GameMinutesSinceStart = AbsoluteMinutes(vm) - startMinutes, Sim = $"{e.Object.OBJ.GUID:X8}", Event = $"new object type: {name} (id {e.ObjectID})" });
            Console.WriteLine($"[residents] OBJECT tick +{(int)(tick - startTick)} {Describe(vm)}: new type {e.Object.OBJ.GUID:X8} {name}");
        }
        var fires = objects.Count(e => (e.Object.OBJ.ChunkLabel ?? "").Equals("Fire", StringComparison.OrdinalIgnoreCase) || e.Object.OBJ.GUID == 0x24C95F99);
        if (fires > 0)
        {
            Report.FireSamples++;
            Report.MaxFireObjects = Math.Max(Report.MaxFireObjects, fires);
            Report.FirstFireClock ??= $"tick +{(int)(tick - startTick)} {Describe(vm)}";
            Report.LastFireClock = $"tick +{(int)(tick - startTick)} {Describe(vm)}";
            // Which Sims (pets included) are running the Fire's own code at this sample, and in which tree.
            foreach (var a in vm.Entities.OfType<VMAvatar>())
            {
                var stack = a.Thread?.Stack;
                if (stack == null) continue;
                var frame = stack.LastOrDefault(f => f?.CodeOwner?.OBJ?.GUID == 0x24C95F99);
                if (frame == null) continue;
                var key = $"{a.Name} in {frame.Routine?.Rti?.Name ?? "?"} (0x{frame.Routine?.ID ?? 0:X4})";
                Report.FireCodeSamples[key] = Report.FireCodeSamples.TryGetValue(key, out var n) ? n + 1 : 1;
            }
        }
    }

    private void AddEvent(VM vm, uint tick, Tracked t, string what, string lastAction)
    {
        var e = new ResidentEvent
        {
            Tick = (int)(tick - startTick),
            Clock = Describe(vm),
            GameMinutesSinceStart = AbsoluteMinutes(vm) - startMinutes,
            Sim = t.Record.Name,
            Event = what,
            ActionBefore = lastAction,
        };
        Console.WriteLine($"[residents] EVENT tick +{e.Tick} {e.Clock}: {e.Sim} {e.Event} (last action: {lastAction})");
        if (Report.Events.Count < MaxEvents) Report.Events.Add(e);
        if (Report.FirstEvent == null) Report.FirstEvent = e;
        if (what.StartsWith("became a visitor", StringComparison.Ordinal) && Report.FirstVisitorEvent == null) Report.FirstVisitorEvent = e;
        if (what.StartsWith("left the lot", StringComparison.Ordinal) && Report.FirstLeaveEvent == null) Report.FirstLeaveEvent = e;
    }

    private void FinalizeReport()
    {
        foreach (var t in tracked)
        {
            t.Record.StillResident = t.Record.PresentNow && t.Record.PersonTypeNow != 1
                && t.Record.PersonTypeNow == t.Record.PersonTypeAtLoad && t.Record.FamilyNow == t.Record.FamilyAtLoad;
        }
        Report.Success = routeCheck != null
            ? Report.Error == null && Report.RouteCheck?.Success == true
            : fireCheck != null
            ? Report.Error == null && Report.FireCheck?.Success == true
            : Report.Error == null
            && Report.Residents.Count > 0
            && Report.DaysAdvanced >= targetDays
            && Report.Residents.All(r => r.StillResident);
        Report.Finished = true;
    }
}

public sealed class ResidentsScenarioReport
{
    public bool Success { get; set; }
    public bool Finished { get; set; }
    public short LotId { get; set; }
    public int Neighborhood { get; set; }
    public short FamilyChunkId { get; set; }
    public int FamilyNumber { get; set; }
    public List<string> FamilyGuids { get; set; } = [];
    public int SpeedMultiplier { get; set; }
    public int SampleEveryTicks { get; set; }
    public int TicksPerMinute { get; set; }
    public int TicksObserved { get; set; }
    public long MinutesAdvanced { get; set; }
    public double DaysAdvanced { get; set; }
    public string StartClock { get; set; } = "";
    public string EndClock { get; set; } = "";
    public List<ResidentRecord> Residents { get; set; } = [];
    public ResidentEvent? FirstEvent { get; set; }
    public ResidentEvent? FirstVisitorEvent { get; set; }
    public ResidentEvent? FirstLeaveEvent { get; set; }
    public List<ResidentEvent> Events { get; set; } = [];
    public string? Error { get; set; }
    public string? StallProbe { get; set; }
    public RouteTargetCheckReport? RouteCheck { get; set; }
    public FireCheckReport? FireCheck { get; set; }
    public List<ResidentEvent> NewObjectTypes { get; set; } = [];
    public int FireSamples { get; set; }
    public int MaxFireObjects { get; set; }
    public string? FirstFireClock { get; set; }
    public string? LastFireClock { get; set; }
    public Dictionary<string, int> FireCodeSamples { get; set; } = [];
}

public sealed class ResidentRecord
{
    public string Name { get; set; } = "";
    public short ObjectId { get; set; }
    public short ObjectIdNow { get; set; }
    public string Guid { get; set; } = "";
    public short NeighborId { get; set; }
    public short PersonTypeAtLoad { get; set; }
    public bool IsVisitorAtLoad { get; set; }
    public short FamilyAtLoad { get; set; }
    public bool PresentNow { get; set; }
    public short PersonTypeNow { get; set; }
    public short FamilyNow { get; set; }
    public bool StillResident { get; set; }
}

public sealed class ResidentEvent
{
    public int Tick { get; set; }
    public string Clock { get; set; } = "";
    public long GameMinutesSinceStart { get; set; }
    public string Sim { get; set; } = "";
    public string Event { get; set; } = "";
    public string ActionBefore { get; set; } = "";
}

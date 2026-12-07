using System.Text.Json;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.Marshals;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Primitives;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Dedicated follow-on scenario: the accepted Sit fixture is kept unchanged.
internal sealed class NeedInteractionScenario(string output)
{
    public NeedInteractionReport Report { get; } = new();
    private VMAvatar? actor;
    private VMEntity? target;
    private VMPieMenuInteraction? interaction;
    private UILabel? label;
    private uint startTick;
    private uint lastTick;
    private bool sent;
    private readonly HashSet<ushort> previousUids = [];
    private readonly Dictionary<string, float> frames = [];
    private readonly Queue<string> captures = new();
    private readonly HashSet<string> tracedRoutines = [];
    private string? lastStack;
    // SPEC-MOTIVE-01 D1 measurement, opt-in: DAYFRAME_NAP_MEASURE=<ticks> keeps the run going after the pass until the Sim has
    // been asleep on the sofa for that many ticks (or wakes up / leaves), at speed 3, and records Energy every 1800 ticks of sleep.
    public static readonly int MeasureTicks = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_NAP_MEASURE"), out var m) && m > 0 ? m : 0;
    private bool measureDone;
    private uint measuredHours;
    public bool Finished => Report.Success && (MeasureTicks == 0 || measureDone) && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var tick = vm.Scheduler.CurrentTickID;
        if (Report.Success && (MeasureTicks == 0 || measureDone)) return;
        if (Report.Success) { Measure(vm, tick); return; }
        if (actor == null)
        {
            actor = vm.Entities.OfType<VMAvatar>()
                .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == vm.TS1State.CurrentFamily.ChunkID
                    && x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
                .OrderBy(x => x.GetPersonData(VMPersonDataVariable.JobType)).ThenBy(x => x.ObjectID).First();
            Report.ActorId = actor.ObjectID;
            Report.ActorName = actor.Name;
            Report.OriginalValue = actor.GetMotiveData(VMMotive.Energy);
            if (Report.OriginalValue > -60)
            {
                actor.SetMotiveData(VMMotive.Energy, -60);
                Report.NeedSeeded = true;
            }
            Report.BeforeValue = Report.CurrentValue = actor.GetMotiveData(VMMotive.Energy);
            Report.Phase = "selecting";
            startTick = tick;
            var style = TextStyle.DefaultLabel.Clone();
            style.Size = 18;
            style.Color = Color.Yellow;
            label = new UILabel { Position = new Vector2(150, 20), Size = new Vector2(1100, 60), CaptionStyle = style };
            screen.Add(label);
            screen.LotControl.WallsMode = 0;
            vm.SendCommand(new VMNetChangeControlCmd { TargetID = actor.ObjectID });
            Save();
            return;
        }
        if (tick == lastTick) return;
        lastTick = tick;
        if (!sent && vm.GetAvatarByPersist(vm.MyUID)?.ObjectID == actor.ObjectID)
        {
            foreach (var candidate in vm.Entities.Where(x => x is not VMAvatar && x.MultitileGroup.BaseObject == x
                && x.ToString().Contains("sofa", StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.ObjectID))
            {
                var menu = candidate.GetPieMenu(vm, actor, false, false);
                Report.Menus.Add($"{candidate.ObjectID}: {candidate}: {string.Join(" | ", menu.Select(x => $"{x.ID}:{x.Name}"))}");
                // Menu names come from the game's STR# tables in the UI language (Portuguese since 2026-11-01: "Cochilar").
                var nap = menu.FirstOrDefault(x => x.Name.Split(';')[0].Split('/').Last().Trim() is "Nap" or "Cochilar");
                if (nap == null) continue;
                target = candidate;
                interaction = nap;
                break;
            }
            if (target == null || interaction == null) Fail("No valid Nap entry on a sofa; see recorded menus.");
            Report.TargetId = target!.ObjectID;
            Report.TargetName = target.ToString();
            Report.InteractionId = interaction!.ID;
            Report.InteractionName = interaction.Name;
            // Compare definitions only. Sit is never queued or revalidated by this diagnostic.
            foreach (var entry in target.GetPieMenu(vm, actor, false, false))
            {
                if (entry.Name is not ("Sit" or "Nap" or "Sentar" or "Cochilar")) continue;
                var definition = target.GetAction(entry.ID, actor, vm.Context, entry.Global);
                if (definition?.ActionRoutine == null) continue;
                Report.Definitions.Add(new { entry.Name, entry.ID, entry.Param0, entry.Global,
                    RoutineId = definition.ActionRoutine.ID, definition.ActionRoutine.Arguments, definition.ActionRoutine.Locals,
                    entry.Entry.ActionFunction, entry.Entry.TestFunction, entry.Entry.Flags, entry.Entry.Flags2,
                    entry.Entry.AttenuationCode, entry.Entry.AttenuationValue, entry.Entry.AutonomyThreshold, entry.Entry.JoiningIndex,
                    Motives = entry.Entry.MotiveEntries.Select(x => new { x.MotiveIndex, x.EffectRangeMinimum, x.EffectRangeDelta, x.PersonalityModifier }).ToArray() });
                TraceRoutine(new VMStackFrame { Thread = actor.Thread, CodeOwner = definition.CodeOwner,
                    Caller = actor, Callee = target, Routine = definition.ActionRoutine }, definition.ActionRoutine, 0);
            }
            foreach (var part in vm.Entities.Where(x => x.MultitileGroup == target.MultitileGroup))
            {
                Report.Definitions.Add(new { Part = part.ObjectID, Guid = part.Object.OBJ.GUID,
                    MasterGuid = part.MasterDefinition?.GUID, Names = part.TreeByName?.Keys.ToArray() });
                Report.Definitions.Add(new { TuningPart = part.ObjectID, Resource = part.Object.Resource.Name, Tables = Enumerable.Range(4096, 4).Select(id => new
                    { Id = id, Raw = part.Object.Resource.Get<BCON>((ushort)id)?.Constants.Select(x => (short)x).ToArray(),
                        Labels = part.Object.Resource.Get<TRCN>((ushort)id)?.Entries.Select(x => new { x.Label, x.Comment }).ToArray(),
                        Cached = part.Object.Resource.TuningCache.Where(x => (x.Key >> 16) == id)
                            .Select(x => new { Index = x.Key & 65535, x.Value }).ToArray() }).ToArray() });
                if (part.TreeByName == null) continue;
                foreach (var named in part.TreeByName.Where(x => x.Key.Contains("nap", StringComparison.OrdinalIgnoreCase)
                    || x.Key.Contains("motive", StringComparison.OrdinalIgnoreCase) || x.Key == "CT - sit comfort"))
                {
                    var routine = (VMRoutine)named.Value.bhav;
                    TraceRoutine(new VMStackFrame { Thread = actor.Thread, CodeOwner = part.Object,
                        Caller = actor, Callee = part, Routine = routine }, routine, 0);
                }
            }
            previousUids.UnionWith(actor.Thread.Queue.Select(x => x.UID));
            captures.Enqueue("nap-before.png");
            vm.SendCommand(new VMNetInteractionCmd { CalleeID = target.ObjectID, Interaction = interaction.ID,
                Param0 = interaction.Param0, Global = interaction.Global, CallerID = actor.ObjectID });
            sent = true;
            Report.Phase = "queued";
            Save();
        }
        if (sent)
        {
            var action = actor.Thread.Queue.FirstOrDefault(x => !previousUids.Contains(x.UID)
                && x.Callee == target && x.InteractionNumber == interaction!.ID);
            if (action != null) Report.ActionUid ??= action.UID;
            var active = actor.Thread.ActiveAction;
            var matching = Report.ActionUid.HasValue && active?.UID == Report.ActionUid && active.Callee == target;
            Report.ActionObserved |= matching;
            if (matching) TraceInteraction(tick);
            Report.CurrentValue = actor.GetMotiveData(VMMotive.Energy);
            var sleep = actor.GetMotiveData(VMMotive.SleepState);
            var inTarget = actor.Container != null && actor.Container.MultitileGroup == target!.MultitileGroup;
            var sleepingHere = Report.ActionObserved && sleep != 0 && inTarget;
            var animations = actor.Animations.Select(x => new AnimationSample(x.Anim.Name, x.CurrentFrame)).ToArray();
            if (matching || sleepingHere)
            {
                foreach (var animation in animations)
                {
                    if (!Report.AnimationNames.Contains(animation.Name)) Report.AnimationNames.Add(animation.Name);
                    if (IsNapAnimation(animation.Name) && frames.TryGetValue(animation.Name, out var prior) && prior != animation.Frame)
                        Report.AnimationAdvanced = true;
                    frames[animation.Name] = animation.Frame;
                }
            }
            if (sleepingHere)
            {
                if (!Report.BenefitStateObserved)
                {
                    Report.StateStartValue = Report.CurrentValue;
                    Report.StateStartTick = tick;
                    Report.BenefitStateObserved = true;
                    vm.Context.World.CenterTo(actor.WorldUI);
                    captures.Enqueue("nap-sleeping.png");
                }
                Report.Phase = "sleeping";
                if (Report.AnimationAdvanced && Report.CurrentValue >= Report.StateStartValue + Report.MinimumGain
                    && Report.CurrentValue > Report.BeforeValue && tick - Report.StateStartTick >= 30)
                {
                    Report.Success = true;
                    Report.Phase = "passed";
                    captures.Enqueue("nap-after.png");
                }
            }
            // The causal window is continuous sleep on this sofa, not the lifetime of its queue entry.
            else if (Report.BenefitStateObserved) Fail("Sim woke up or left the selected sofa before the required energy gain.");
            Report.LastTick = tick;
            if (tick % 10 == 0 || Report.Success)
            {
                // Read the public marshal fields as scalar diagnostics; do not retain its shared motive objects.
                var energyChange = ((VMAvatarMarshal)actor.Save()).MotiveChanges[(int)VMMotive.Energy];
                Report.Samples.Add(new NeedSample(tick, Report.CurrentValue, sleep,
                    actor.GetPersonData(VMPersonDataVariable.Posture), actor.Container?.ObjectID, inTarget,
                    matching, active?.UID, active?.Name, animations, energyChange.PerHourChange, energyChange.MaxValue));
                Save();
            }
        }
        if (label != null) label.Caption = $"M3 | {Report.ActorName} | Cochilar | {Report.Phase} | Energia: {Report.BeforeValue} -> {Report.CurrentValue}";
        if (tick - startTick > 3600) Fail("Nap did not meet its energy and animation assertions within 3600 simulation ticks.");
    }

    private void Measure(VM vm, uint tick)
    {
        if (tick == lastTick) return;
        lastTick = tick;
        if (vm.SpeedMultiplier != 3) vm.SpeedMultiplier = 3;
        var energy = actor!.GetMotiveData(VMMotive.Energy);
        var sleep = actor.GetMotiveData(VMMotive.SleepState);
        var inTarget = actor.Container != null && actor.Container.MultitileGroup == target!.MultitileGroup;
        var asleepFor = tick - Report.StateStartTick;
        // Several ticks can pass per frame at speed 3: sample on the first frame at or past each 1800-tick mark.
        if (asleepFor / 1800 > measuredHours || sleep == 0 || !inTarget || asleepFor >= MeasureTicks)
        {
            measuredHours = asleepFor / 1800;
            var energyChange = ((VMAvatarMarshal)actor.Save()).MotiveChanges[(int)VMMotive.Energy];
            Report.Measurements.Add(new NapMeasurement(tick, asleepFor, $"{vm.Context.Clock.Hours:D2}:{vm.Context.Clock.Minutes:D2}",
                energy, energy - Report.StateStartValue, sleep, inTarget, energyChange.PerHourChange, energyChange.MaxValue));
            if (sleep == 0 || !inTarget || asleepFor >= MeasureTicks)
            {
                measureDone = true;
                Report.MeasureEnd = sleep == 0 ? "woke" : !inTarget ? "left sofa" : "measured";
            }
            Save();
        }
        if (label != null) label.Caption = $"M3 | {Report.ActorName} | Cochilar (medida) | {asleepFor}/{MeasureTicks} | Energia: {Report.StateStartValue} -> {energy}";
    }

    private static bool IsNapAnimation(string name) => name.Contains("nap", StringComparison.OrdinalIgnoreCase)
        || name.Contains("sleep", StringComparison.OrdinalIgnoreCase) || name.Contains("lie", StringComparison.OrdinalIgnoreCase);

    // Read-only evidence of the imported behavior. No primitive is executed by this trace.
    private void TraceInteraction(uint tick)
    {
        var active = actor!.Thread.ActiveAction;
        if (active?.ActionRoutine != null)
        {
            var actionFrame = new VMStackFrame { Thread = actor.Thread, CodeOwner = active.CodeOwner,
                Caller = actor, Callee = active.Callee, Routine = active.ActionRoutine };
            TraceRoutine(actionFrame, active.ActionRoutine, 0);
        }
        var stack = actor!.Thread.Stack;
        var signature = string.Join("/", stack.Select(x => $"{x.CodeOwner?.GUID}:{x.Routine?.ID}:{x.InstructionPointer}"));
        if (signature != lastStack && Report.StackTransitions.Count < 600)
        {
            lastStack = signature;
            Report.StackTransitions.Add(new
            {
                Tick = tick,
                Temps = actor.Thread.TempRegisters.ToArray(),
                Frames = stack.Select(x => new
                {
                    Owner = x.CodeOwner?.GUID, Routine = x.Routine?.ID, Name = x.Routine?.Rti?.Name,
                    IP = x.InstructionPointer, Callee = x.Callee?.ObjectID, StackObject = x.StackObjectID,
                    Args = x.Args?.ToArray(), Locals = x.Locals?.ToArray()
                }).ToArray()
            });
        }
        foreach (var frame in stack)
            if (frame.Routine != null) TraceRoutine(frame, frame.Routine, 0);
    }

    private void TraceRoutine(VMStackFrame frame, VMRoutine routine, int depth)
    {
        var key = $"{frame.CodeOwner?.GUID}:{routine.ID}";
        if (tracedRoutines.Count >= 160 || !tracedRoutines.Add(key)) return;
        Report.Routines.Add(new
        {
            Key = key, Name = routine.Rti?.Name, routine.Arguments, routine.Locals,
            Instructions = routine.Instructions.Select(x => new
            {
                x.Index, x.Opcode, x.TruePointer, x.FalsePointer,
                Operand = DescribeOperand(x.Operand), NamedCall = DescribeNamedCall(frame, routine, x.Operand)
            }).ToArray()
        });
        if (depth >= 2) return;
        foreach (var instruction in routine.Instructions.Where(x => x.Opcode >= 256))
        {
            try
            {
                var opcode = instruction.Opcode;
                var called = (VMRoutine?)(opcode >= 8192 ? frame.ScopeResource.SemiGlobal?.GetRoutine(opcode)
                    : opcode >= 4096 ? frame.ScopeResource.GetRoutine(opcode) : frame.Global.Resource.GetRoutine(opcode));
                if (called != null) TraceRoutine(frame, called, depth + 1);
            }
            catch (Exception error)
            {
                Report.TraceErrors.Add($"{key} call {instruction.Opcode}: {error.Message}");
            }
        }
    }

    private static object DescribeOperand(VMPrimitiveOperand operand) => operand switch
    {
        VMTestObjectTypeOperand x => new { Type = "ObjectType", x.GUID, IdOwner = x.IdOwner.ToString(), x.IdData },
        VMRunTreeByNameOperand x => new { Type = "NamedCall", x.StringTable, x.StringScope, x.StringID, x.Destination },
        VMSetMotiveChangeOperand x => new { Type = "MotiveChange", Motive = x.Motive.ToString(), x.ClearAll, x.Once,
            DeltaOwner = x.DeltaOwner.ToString(), x.DeltaData, MaxOwner = x.MaxOwner.ToString(), x.MaxData },
        VMExpressionOperand x => new { Type = "Expression", Operator = x.Operator.ToString(),
            LhsOwner = x.LhsOwner.ToString(), x.LhsData, RhsOwner = x.RhsOwner.ToString(), x.RhsData },
        VMSubRoutineOperand x => new { Type = "Call", x.Arguments, x.UseTemp0 },
        _ => new { Type = operand?.GetType().Name }
    };

    private static object? DescribeNamedCall(VMStackFrame frame, VMRoutine routine, VMPrimitiveOperand operand)
    {
        if (operand is not VMRunTreeByNameOperand call) return null;
        var strings = call.StringScope == 1 ? frame.Global.Resource.Get<STR>(call.StringTable)
            : (routine.ID >= 8192 ? frame.ScopeResource.SemiGlobal?.Get<STR>(call.StringTable) : null)
                ?? frame.ScopeResource.Get<STR>(call.StringTable);
        return new { Name = strings?.GetString(call.StringID - 1), Table = call.StringTable,
            Scope = call.StringScope, StringId = call.StringID, Destination = call.Destination };
    }

    public void Draw(Action<string> capture)
    {
        if (captures.Count == 0) return;
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        Save();
    }

    private void Fail(string error)
    {
        Report.Error = error;
        Report.Phase = "failed";
        Save();
        throw new InvalidOperationException("M3 Nap: " + error);
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "need-interaction.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class NeedInteractionReport
{
    public string Scenario { get; set; } = "Nap";
    public string Need { get; set; } = "Energy";
    public bool Success { get; set; }
    public string Phase { get; set; } = "waiting";
    public string? Error { get; set; }
    public short ActorId { get; set; }
    public string? ActorName { get; set; }
    public short TargetId { get; set; }
    public string? TargetName { get; set; }
    public byte InteractionId { get; set; }
    public string? InteractionName { get; set; }
    public ushort? ActionUid { get; set; }
    public bool ActionObserved { get; set; }
    public bool AnimationAdvanced { get; set; }
    public bool BenefitStateObserved { get; set; }
    public bool NeedSeeded { get; set; }
    public short OriginalValue { get; set; }
    public short BeforeValue { get; set; }
    public short StateStartValue { get; set; }
    public short CurrentValue { get; set; }
    public int MinimumGain { get; } = 5;
    public uint StateStartTick { get; set; }
    public uint LastTick { get; set; }
    public List<string> Menus { get; } = [];
    public List<string> AnimationNames { get; } = [];
    public List<NeedSample> Samples { get; } = [];
    public List<string> Captures { get; } = [];
    public List<object> Routines { get; } = [];
    public List<object> StackTransitions { get; } = [];
    public List<string> TraceErrors { get; } = [];
    public List<object> Definitions { get; } = [];
    public List<NapMeasurement> Measurements { get; } = [];
    public string? MeasureEnd { get; set; }
}

public sealed record NapMeasurement(uint Tick, uint AsleepTicks, string Clock, short Energy, int Gain, short SleepState, bool InTarget,
    short EnergyRate, short EnergyMax);

public sealed record AnimationSample(string Name, float Frame);
public sealed record NeedSample(uint Tick, short Value, short SleepState, short Posture, short? Container,
    bool InTarget, bool MatchingAction, ushort? ActionUid, string? ActionName, AnimationSample[] Animations,
    short EnergyRate, short EnergyMax);

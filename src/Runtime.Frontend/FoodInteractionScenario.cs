using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Separate real-gameplay fixture; it never changes or reruns the accepted Sit/Nap scenarios.
internal sealed class FoodInteractionScenario(string output)
{
    public FoodInteractionReport Report { get; } = new();
    private VMAvatar? actor;
    private VMEntity? target;
    private VMPieMenuInteraction? interaction;
    private UILabel? label;
    private uint startTick;
    private uint lastTick;
    private bool sent;
    private bool eatingCaptureQueued;
    private bool fridgeCaptureQueued;
    private readonly HashSet<ushort> previousUids = [];
    private readonly Dictionary<string, float> frames = [];
    private readonly Queue<string> captures = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var tick = vm.Scheduler.CurrentTickID;
        if (Report.Success) return;
        if (actor == null)
        {
            actor = vm.Entities.OfType<VMAvatar>()
                .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == vm.TS1State.CurrentFamily.ChunkID
                    && x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
                .OrderBy(x => x.GetMotiveData(VMMotive.Hunger)).ThenBy(x => x.ObjectID).First();
            Report.ActorId = actor.ObjectID;
            Report.ActorName = actor.Name;
            Report.OriginalValue = actor.GetMotiveData(VMMotive.Hunger);
            if (Report.OriginalValue > -60)
            {
                actor.SetMotiveData(VMMotive.Hunger, -60);
                Report.NeedSeeded = true;
            }
            Report.BeforeValue = Report.CurrentValue = actor.GetMotiveData(VMMotive.Hunger);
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
                && (x.ToString().Contains("fridge", StringComparison.OrdinalIgnoreCase)
                    || x.ToString().Contains("refriger", StringComparison.OrdinalIgnoreCase))).OrderBy(x => x.ObjectID))
            {
                var menu = candidate.GetPieMenu(vm, actor, false, false);
                Report.Menus.Add($"{candidate.ObjectID}: {candidate}: {string.Join(" | ", menu.Select(x => $"{x.ID}:{x.Name}:fn{x.Entry.ActionFunction}"))}");
                // Pick an actual advertised meal choice. Entry.ActionFunction is a BHAV id,
                // not the OBJf slot number, so do not compare it to the Prepare Food index.
                // Since 0083 object menus use the UI language (Portuguese, Program.cs), so the Portuguese labels match too.
                var prepare = menu.FirstOrDefault(x => MenuLabel(x.Name) is "Have A Snack" or "Lanche")
                    ?? menu.FirstOrDefault(x => MenuLabel(x.Name) is "Have Quick Breakfast" or "Café Da Manhã Rápido")
                    ?? menu.FirstOrDefault(x => MenuLabel(x.Name) is "Have Breakfast" or "Café Da Manhã");
                if (prepare == null) continue;
                target = candidate;
                interaction = prepare;
                break;
            }
            if (target == null || interaction == null)
                Fail("The loaded lot exposes no valid refrigerator menu entry mapped to Prepare Food; see recorded menus.");
            Report.TargetId = target!.ObjectID;
            Report.TargetName = target.ToString();
            Report.InteractionId = interaction!.ID;
            Report.InteractionName = interaction.Name;
            var definition = target.GetAction(interaction.ID, actor, vm.Context, interaction.Global);
            Report.ActionRoutineId = definition?.ActionRoutine?.ID;
            Report.ActionFunction = interaction.Entry.ActionFunction;
            previousUids.UnionWith(actor.Thread.Queue.Select(x => x.UID));
            captures.Enqueue("food-before.png");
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
            Report.CurrentValue = actor.GetMotiveData(VMMotive.Hunger);
            var animations = actor.Animations.Select(x => new AnimationSample(x.Anim.Name, x.CurrentFrame)).ToArray();
            if (Report.ActionObserved)
            {
                if (!Report.BenefitStateObserved)
                {
                    Report.StateStartValue = Report.CurrentValue;
                    Report.StateStartTick = tick;
                    Report.BenefitStateObserved = true;
                    vm.Context.World.CenterTo(actor.WorldUI);
                    captures.Enqueue("food-action.png");
                }
                foreach (var animation in animations)
                {
                    if (!Report.AnimationNames.Contains(animation.Name)) Report.AnimationNames.Add(animation.Name);
                    if (IsFoodAnimation(animation.Name) && frames.TryGetValue(animation.Name, out var prior) && prior != animation.Frame)
                        Report.AnimationAdvanced = true;
                    if (animation.Name.Contains("fridge-open", StringComparison.OrdinalIgnoreCase)
                        && frames.TryGetValue(animation.Name, out prior) && prior != animation.Frame && !fridgeCaptureQueued)
                    {
                        Report.Phase = "using-refrigerator";
                        vm.Context.World.CenterTo(actor.WorldUI);
                        captures.Enqueue("food-fridge.png");
                        fridgeCaptureQueued = true;
                    }
                    if (animation.Name.Contains("eatloop", StringComparison.OrdinalIgnoreCase)
                        && frames.TryGetValue(animation.Name, out prior) && prior != animation.Frame && !eatingCaptureQueued)
                    {
                        Report.Phase = "eating";
                        vm.Context.World.CenterTo(actor.WorldUI);
                        captures.Enqueue("food-eating.png");
                        eatingCaptureQueued = true;
                    }
                    frames[animation.Name] = animation.Frame;
                }
                if (Report.AnimationAdvanced && Report.CurrentValue >= Report.StateStartValue + Report.MinimumGain
                    && Report.CurrentValue > Report.BeforeValue && tick - Report.StateStartTick >= 30)
                {
                    Report.Success = true;
                    Report.Phase = "passed";
                    captures.Enqueue("food-after.png");
                }
            }
            Report.LastTick = tick;
            if (tick % 10 == 0 || Report.Success)
            {
                Report.Samples.Add(new FoodNeedSample(tick, Report.CurrentValue, actor.Container?.ObjectID,
                    active?.UID == Report.ActionUid, active?.UID, active?.Name, animations));
                Save();
            }
        }
        if (label != null) label.Caption = $"M3 | {Report.ActorName} | {Report.InteractionName ?? "Geladeira"} | {Report.Phase} | Fome: {Report.BeforeValue} -> {Report.CurrentValue}";
        if (tick - startTick > 3600) Fail("The refrigerator interaction did not show animation and real Hunger recovery within 3600 simulation ticks.");
    }

    private static bool IsFoodAnimation(string name) =>
        name.Contains("eat", StringComparison.OrdinalIgnoreCase)
        || name.Contains("food", StringComparison.OrdinalIgnoreCase)
        || name.Contains("cook", StringComparison.OrdinalIgnoreCase)
        || name.Contains("fridge", StringComparison.OrdinalIgnoreCase)
        || name.Contains("serve", StringComparison.OrdinalIgnoreCase)
        || name.Contains("meal", StringComparison.OrdinalIgnoreCase);

    private static string MenuLabel(string name) => name.Split(';')[0].Split('/').Last().Trim();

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
        throw new InvalidOperationException("M3 Food: " + error);
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "food-interaction.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class FoodInteractionReport
{
    public string Scenario { get; set; } = "Fridge / Hunger";
    public string Need { get; set; } = "Hunger";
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
    public int? ActionRoutineId { get; set; }
    public int ActionFunction { get; set; }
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
    public List<FoodNeedSample> Samples { get; } = [];
    public List<string> Captures { get; } = [];
}

public sealed record FoodNeedSample(uint Tick, short Value, short? Container, bool MatchingAction,
    ushort? ActionUid, string? ActionName, AnimationSample[] Animations);

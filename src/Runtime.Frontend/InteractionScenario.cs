using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

internal sealed class InteractionScenario(string output)
{
    public InteractionReport Report { get; } = new();
    private VMAvatar? actor;
    private VMEntity? target;
    private VMPieMenuInteraction? interaction;
    private UILabel? label;
    private uint startTick;
    private uint lastTick;
    private bool sent;
    private bool transitionCaptured;
    private readonly HashSet<ushort> previousActionUids = [];
    private readonly Dictionary<string, float> animationFrames = [];
    private readonly Queue<string> captures = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var tick = vm.Scheduler.CurrentTickID;
        if (actor == null)
        {
            actor = vm.Entities.OfType<VMAvatar>()
                .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == vm.TS1State.CurrentFamily.ChunkID)
                .Where(x => x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
                .OrderBy(x => x.GetPersonData(VMPersonDataVariable.JobType))
                .ThenBy(x => x.GetMotiveData(VMMotive.Comfort)).First();
            Report.ActorId = actor.ObjectID;
            Report.ActorName = actor.Name;
            Report.OriginalComfort = actor.GetMotiveData(VMMotive.Comfort);
            // Explicit, in-memory test precondition only; subsequent motive changes belong to SimAntics.
            if (Report.OriginalComfort > 70)
            {
                actor.SetMotiveData(VMMotive.Comfort, 0);
                Report.ComfortSeeded = true;
            }
            Report.BeforeComfort = actor.GetMotiveData(VMMotive.Comfort);
            Report.Phase = "selecting";
            startTick = tick;
            var style = TextStyle.DefaultLabel.Clone();
            style.Size = 18;
            style.Color = Color.Yellow;
            label = new UILabel { Position = new Vector2(150, 20), Size = new Vector2(1100, 60), CaptionStyle = style };
            screen.Add(label);
            // Same display setting as the native Walls Down button, only in this evidence scenario.
            screen.LotControl.WallsMode = 0;
            vm.SendCommand(new VMNetChangeControlCmd { TargetID = actor.ObjectID });
            Write();
            return;
        }
        if (tick == lastTick) return;
        lastTick = tick;
        if (!sent && vm.GetAvatarByPersist(vm.MyUID)?.ObjectID == actor.ObjectID)
        {
            var candidates = vm.Entities.Where(x => x is not VMAvatar && x.MultitileGroup.BaseObject == x
                && (x.ToString().Contains("chair", StringComparison.OrdinalIgnoreCase)
                    || x.ToString().Contains("bench", StringComparison.OrdinalIgnoreCase)
                    || x.ToString().Contains("sofa", StringComparison.OrdinalIgnoreCase)))
                .OrderBy(x => Math.Abs(x.Position.x - actor.Position.x) + Math.Abs(x.Position.y - actor.Position.y));
            // The lot's porch bench and loveseat have identical imported advertisements and zero catalog ratings.
            // Prefer the indoor sofa explicitly for the sustained comfort scenario.
            candidates = candidates.OrderByDescending(x => x.ToString().Contains("sofa", StringComparison.OrdinalIgnoreCase))
                .ThenBy(x => Math.Abs(x.Position.x - actor.Position.x) + Math.Abs(x.Position.y - actor.Position.y));
            var bestComfort = int.MinValue;
            var bestCatalogComfort = int.MinValue;
            foreach (var candidate in candidates)
            {
                var menu = candidate.GetPieMenu(vm, actor, false, false);
                Report.Menus.Add($"{candidate.ObjectID}: {candidate}: {string.Join(" | ", menu.Select(x => $"{x.ID}:{x.Name}"))}");
                var sit = menu.FirstOrDefault(x => x.Name.Split(';')[0].Split('/').Last().Trim() is "Sit" or "Sentar" or "Sentar-se");
                if (sit == null) continue;
                var motive = sit.Entry.MotiveEntries.ElementAtOrDefault((int)VMMotive.Comfort);
                var minimum = motive.EffectRangeMinimum;
                var delta = motive.EffectRangeDelta;
                if (sit.MotiveAdChanges != null)
                {
                    if (sit.MotiveAdChanges.TryGetValue((int)VMMotive.Comfort, out var changedMin)) minimum = changedMin;
                    if (sit.MotiveAdChanges.TryGetValue((1 << 16) | (int)VMMotive.Comfort, out var changedDelta)) delta = changedDelta;
                }
                var comfort = minimum + delta;
                var catalogComfort = candidate.Object.OBJ.RatingComfort;
                Report.Menus.Add($"{candidate.ObjectID}: advertised comfort {comfort}, catalog {catalogComfort}");
                if (comfort < bestComfort || (comfort == bestComfort && catalogComfort <= bestCatalogComfort)) continue;
                bestComfort = comfort;
                bestCatalogComfort = catalogComfort;
                target = candidate;
                interaction = sit;
            }
            if (target == null || interaction == null)
            {
                Write();
                throw new InvalidDataException("M3: no valid Sit menu entry on a seat. See interaction.json menus.");
            }
            Report.TargetId = target.ObjectID;
            Report.TargetName = target.ToString();
            Report.InteractionId = interaction.ID;
            Report.InteractionName = interaction.Name;
            captures.Enqueue("interaction-before.png");
            previousActionUids.UnionWith(actor.Thread.Queue.Select(x => x.UID));
            vm.SendCommand(new VMNetInteractionCmd { Interaction = interaction.ID, CalleeID = target.ObjectID,
                Param0 = interaction.Param0, Global = interaction.Global, CallerID = actor.ObjectID });
            sent = true;
            Report.Phase = "queued";
            Write();
        }
        if (sent && target != null && interaction != null)
        {
            var action = actor.Thread.Queue.FirstOrDefault(x => !previousActionUids.Contains(x.UID)
                && x.Callee == target && x.InteractionNumber == interaction.ID);
            if (action != null) Report.ActionUid ??= action.UID;
            var active = actor.Thread.ActiveAction;
            var matching = Report.ActionUid.HasValue && active?.UID == Report.ActionUid && active.Callee == target;
            var seated = actor.GetPersonData(VMPersonDataVariable.Posture) == 1
                && actor.Container?.MultitileGroup == target.MultitileGroup;
            Report.AfterComfort = actor.GetMotiveData(VMMotive.Comfort);
            if (matching)
            {
                Report.ActionObserved = true;
                foreach (var anim in actor.Animations)
                {
                    var name = anim.Anim.Name;
                    if (!Report.AnimationNames.Contains(name)) Report.AnimationNames.Add(name);
                    if (name.Contains("sit", StringComparison.OrdinalIgnoreCase)
                        && animationFrames.TryGetValue(name, out var frame) && frame != anim.CurrentFrame)
                        Report.AnimationAdvanced = true;
                    if (!transitionCaptured && name.Contains("sit", StringComparison.OrdinalIgnoreCase) && anim.CurrentFrame >= 65)
                    {
                        captures.Enqueue("interaction-sitting-animation.png");
                        transitionCaptured = true;
                    }
                    animationFrames[name] = anim.CurrentFrame;
                }
            }
            // Sit finishes its queue action after the transition. Resting on the seat continues afterwards.
            if (Report.ActionObserved)
            {
                if (seated)
                {
                    if (!Report.SeatedObserved)
                    {
                        Report.SeatedComfort = Report.AfterComfort;
                        Report.SeatedTick = tick;
                        vm.Context.World.CenterTo(actor.WorldUI);
                        captures.Enqueue("interaction-seated.png");
                    }
                    Report.SeatedObserved = true;
                    Report.ComfortRateObserved |= actor.HasMotiveChange(VMMotive.Comfort);
                    Report.Phase = "seated";
                    if (Report.AnimationAdvanced
                        && Report.AfterComfort >= Report.SeatedComfort + 5 && Report.AfterComfort > Report.BeforeComfort)
                    {
                        Report.Success = true;
                        Report.Phase = "passed";
                        if (!Report.Captures.Contains("interaction-after.png") && !captures.Contains("interaction-after.png"))
                            captures.Enqueue("interaction-after.png");
                    }
                }
                else if (Report.SeatedObserved)
                {
                    Write();
                    throw new InvalidOperationException("M3: Sim left the selected seat before the required comfort gain.");
                }
            }
            if (tick % 15 == 0 || Report.Success)
            {
                Report.Samples.Add(new { Tick = tick, Comfort = Report.AfterComfort, Seated = seated, MatchingAction = matching,
                    Container = actor.Container?.ObjectID, Action = active?.Name,
                    Animations = actor.Animations.Select(x => new { Name = x.Anim.Name, Frame = x.CurrentFrame }).ToArray() });
                Write();
            }
        }
        if (label != null) label.Caption = $"M3 | {Report.ActorName} | Sentar | {Report.Phase} | Conforto ao sentar: {Report.SeatedComfort} -> {Report.AfterComfort}";
        if (tick - startTick > 3600) { Write(); throw new TimeoutException("M3 interaction did not meet its assertions within 3600 simulation ticks."); }
    }

    public void Draw(Action<string> capture)
    {
        if (captures.Count == 0) return;
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        Write();
    }

    private void Write() => File.WriteAllText(Path.Combine(output, "interaction.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class InteractionReport
{
    public bool Success { get; set; }
    public string Phase { get; set; } = "waiting";
    public short ActorId { get; set; }
    public string? ActorName { get; set; }
    public short TargetId { get; set; }
    public string? TargetName { get; set; }
    public byte InteractionId { get; set; }
    public string? InteractionName { get; set; }
    public ushort? ActionUid { get; set; }
    public bool ActionObserved { get; set; }
    public bool AnimationAdvanced { get; set; }
    public bool SeatedObserved { get; set; }
    public bool ComfortRateObserved { get; set; }
    public bool ComfortSeeded { get; set; }
    public short OriginalComfort { get; set; }
    public short BeforeComfort { get; set; }
    public short SeatedComfort { get; set; }
    public short AfterComfort { get; set; }
    public uint SeatedTick { get; set; }
    public List<string> AnimationNames { get; } = [];
    public List<string> Menus { get; } = [];
    public List<object> Samples { get; } = [];
    public List<string> Captures { get; } = [];
}

using System.Globalization;
using System.Text;
using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Additive gameplay coverage: this scenario never reruns the accepted Sit, Nap, or Food tests.
internal sealed class SocialInteractionScenario(string output)
{
    public SocialInteractionReport Report { get; } = new();
    private VMAvatar? actor;
    private VMAvatar? target;
    private VMPieMenuInteraction? interaction;
    private UILabel? label;
    private uint startTick;
    private uint lastTick;
    private bool sent;
    private bool actionCaptureQueued;
    private uint lastConversationActiveTick;
    private readonly HashSet<ushort> previousUids = [];
    private readonly Dictionary<string, float> actorFrames = [];
    private readonly Queue<string> captures = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var tick = vm.Scheduler.CurrentTickID;
        if (Report.Success) return;
        if (actor == null)
        {
            var familyId = vm.TS1State.CurrentFamily.ChunkID;
            actor = vm.Entities.OfType<VMAvatar>()
                .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == familyId
                    && x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
                .OrderBy(x => x.GetMotiveData(VMMotive.Social)).ThenBy(x => x.ObjectID).First();
            Report.ActorId = actor.ObjectID;
            Report.ActorName = actor.Name;
            Report.OriginalSocial = actor.GetMotiveData(VMMotive.Social);
            Report.ActorPriorityAtStart = actor.GetPersonData(VMPersonDataVariable.Priority);
            if (Report.OriginalSocial > -60)
            {
                actor.SetMotiveData(VMMotive.Social, -60);
                Report.SocialSeeded = true;
            }
            Report.BeforeSocial = Report.CurrentSocial = actor.GetMotiveData(VMMotive.Social);
            Report.StateStartSocial = Report.BeforeSocial;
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
            var familyId = vm.TS1State.CurrentFamily.ChunkID;
            var candidates = vm.Entities.OfType<VMAvatar>()
                .Where(x => x.ObjectID != actor.ObjectID
                    && x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == familyId
                    && x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
                .OrderBy(x => Math.Abs(x.Position.x - actor.Position.x) + Math.Abs(x.Position.y - actor.Position.y))
                .ThenBy(x => x.ObjectID);

            foreach (var candidate in candidates)
            {
                var menu = candidate.GetPieMenu(vm, actor, false, false);
                Report.Menus.Add($"{candidate.ObjectID}: {candidate.Name}: {string.Join(" | ", menu.Select(x => $"{x.ID}:{x.Name}:fn{x.Entry.ActionFunction}"))}");
                var talk = menu
                    .Where(x => IsTalkAction(x.Name))
                    .OrderBy(x => TalkActionPriority(x.Name))
                    .ThenBy(x => x.ID)
                    .FirstOrDefault();
                if (talk == null) continue;
                target = candidate;
                interaction = talk;
                break;
            }

            if (target == null || interaction == null)
                Fail("No loaded adult household Sim exposed a Talk/Chat interaction; see recorded menus.");

            Report.TargetId = target!.ObjectID;
            Report.TargetName = target.Name;
            Report.InteractionId = interaction!.ID;
            Report.InteractionName = interaction.Name;
            Report.ActionRoutineId = target.GetAction(interaction.ID, actor, vm.Context, interaction.Global)?.ActionRoutine?.ID;
            Report.ActionFunction = interaction.Entry.ActionFunction;
            Report.ActorRelationshipBefore = Relationship(actor, target);
            Report.TargetRelationshipBefore = Relationship(target, actor);
            previousUids.UnionWith(actor.Thread.Queue.Select(x => x.UID));
            captures.Enqueue("social-before.png");
            vm.SendCommand(new VMNetInteractionCmd
            {
                CalleeID = target.ObjectID,
                Interaction = interaction.ID,
                Param0 = interaction.Param0,
                Global = interaction.Global,
                CallerID = actor.ObjectID
            });
            sent = true;
            Report.Phase = "queued";
            Save();
        }

        if (sent && target != null && interaction != null)
        {
            var directAction = actor.Thread.Queue.FirstOrDefault(x => !previousUids.Contains(x.UID)
                && x.Callee == target && x.InteractionNumber == interaction.ID);
            var mediatedAction = actor.Thread.Queue.FirstOrDefault(x => !previousUids.Contains(x.UID)
                && x.Callee != null && IsConversationAction(x.Name)
                && target.Thread.Queue.Any(y => y.Callee == x.Callee && IsTargetConversationResponse(y.Name)));
            var action = directAction ?? mediatedAction;
            if (action != null) Report.ActionUid ??= action.UID;
            var active = actor.Thread.ActiveAction;
            var directActionActive = Report.ActionUid.HasValue && active?.UID == Report.ActionUid
                && active.Callee == target && active.InteractionNumber == interaction.ID;
            Report.CurrentSocial = actor.GetMotiveData(VMMotive.Social);
            var conversationStackTargetsSim = active?.Callee != null && actor.Thread.Stack.Any(frame =>
                frame.Caller == actor && (frame.StackObject == target || frame.Callee == active.Callee));
            var targetRespondingToSameTalk = active?.Callee != null && target.Thread.ActiveAction is { } targetAction
                && targetAction.Callee == active.Callee
                && IsTargetConversationResponse(targetAction.Name);
            var mediatedTalkActive = active != null
                && (!Report.ActionUid.HasValue || active.UID == Report.ActionUid)
                && IsConversationAction(active.Name)
                && conversationStackTargetsSim && targetRespondingToSameTalk;
            var matching = directActionActive || mediatedTalkActive;
            if (matching) lastConversationActiveTick = tick;
            if (matching && !Report.RequestedActionActivated)
            {
                Report.ActionUid ??= active?.UID;
                Report.RequestedActionActivated = true;
                Report.RequestedActionActivatedTick = tick;
                Report.StateStartSocial = Report.CurrentSocial;
                Report.StateStartTick = tick;
                Report.PeakSocialDuringInteraction = Report.CurrentSocial;
            }
            var animations = actor.Animations.Select(x => new SocialAnimationSample(x.Anim.Name, x.CurrentFrame)).ToArray();

            if (matching)
            {
                if (!Report.ActionObserved)
                {
                    Report.ActionObserved = true;
                }
                if (mediatedTalkActive) Report.MediatedInteractionObserved = true;
                foreach (var animation in animations)
                {
                    if (!Report.AnimationNames.Contains(animation.Name)) Report.AnimationNames.Add(animation.Name);
                    if (actorFrames.TryGetValue(animation.Name, out var prior) && prior != animation.Frame)
                    {
                        Report.AnimationAdvanced = true;
                        if (mediatedTalkActive && IsConversationAnimation(animation.Name))
                            Report.ConversationAnimationAdvanced = true;
                    }
                    actorFrames[animation.Name] = animation.Frame;
                }
                Report.Phase = mediatedTalkActive ? "talking" : "starting-social-action";
                if (mediatedTalkActive && Report.ConversationAnimationAdvanced && !actionCaptureQueued)
                {
                    vm.Context.World.CenterTo(actor.WorldUI);
                    captures.Enqueue("social-action.png");
                    actionCaptureQueued = true;
                }
            }

            if (Report.RequestedActionActivated
                && (mediatedTalkActive || tick - lastConversationActiveTick <= 2)
                && Report.CurrentSocial > Report.PeakSocialDuringInteraction)
            {
                Report.PeakSocialDuringInteraction = Report.CurrentSocial;
            }

            Report.ActorRelationshipAfter = Relationship(actor, target);
            Report.TargetRelationshipAfter = Relationship(target, actor);
            if (Report.RequestedActionActivated && Report.MediatedInteractionObserved
                && Report.ConversationAnimationAdvanced
                && Report.PeakSocialDuringInteraction >= Report.StateStartSocial + Report.MinimumGain
                && tick - Report.StateStartTick >= 30)
            {
                Report.Success = true;
                Report.Phase = "passed";
                captures.Enqueue("social-after.png");
            }
            if (tick % 30 == 0 || Report.Success)
            {
                Report.Samples.Add(new SocialNeedSample(tick, Report.CurrentSocial, matching,
                    active?.UID, active?.Name, actor.Container?.ObjectID, animations,
                    Report.ActorRelationshipAfter, Report.TargetRelationshipAfter,
                    actor.GetPersonData(VMPersonDataVariable.Priority), ThreadSnapshot(actor.Thread),
                    target.GetPersonData(VMPersonDataVariable.Priority), ThreadSnapshot(target.Thread)));
                Save();
            }
        }
        if (label != null)
            label.Caption = $"Teste social | {Report.ActorName} com {Report.TargetName ?? "outro Sim"} | {Report.Phase} | Social: {Report.BeforeSocial} -> {Report.CurrentSocial}";
        if (tick - startTick > 3600) Fail("The social interaction did not show an advancing animation and real Social recovery within 3600 simulation ticks.");
    }

    private static short[] Relationship(VMAvatar from, VMAvatar to)
    {
        if (from.MeToObject.TryGetValue((ushort)to.ObjectID, out var values) && values.Count > 0)
            return values.ToArray();
        var neighborhood = FSO.Content.Content.Get()?.Neighborhood;
        var neighbor = neighborhood?.GetNeighborByID(from.GetPersonData(VMPersonDataVariable.NeighborId));
        return neighbor?.Relationships != null
            && neighbor.Relationships.TryGetValue(to.GetPersonData(VMPersonDataVariable.NeighborId), out var rel)
            ? rel.ToArray()
            : [];
    }

    private static string[] ThreadSnapshot(FSO.SimAntics.Engine.VMThread thread) =>
        [
            $"break={thread.ThreadBreak}; block={thread.ActiveQueueBlock}; queueDirty={thread.QueueDirty}; idle={thread.ScheduleIdleStart}-{thread.ScheduleIdleEnd}; blocking={thread.BlockingState?.GetType().Name}",
            .. thread.Queue.Select((item, index) => $"q{index}:uid={item.UID},callee={item.Callee?.ObjectID},int={item.InteractionNumber},name={item.Name},priority={item.Priority},mode={item.Mode},flags={(int)item.Flags},check={item.CheckRoutine?.ID},result={item.InteractionResult}"),
            .. thread.Stack.Select((frame, index) => $"s{index}:type={frame.GetType().Name},routine={frame.Routine?.ID},ip={frame.InstructionPointer},actionTree={frame.ActionTree},caller={frame.Caller?.ObjectID},callee={frame.Callee?.ObjectID},stack={frame.StackObject?.ObjectID}")
        ];

    private static bool IsTalkAction(string label)
    {
        var normalized = string.Concat(label.Normalize(NormalizationForm.FormD)
            .Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark))
            .ToLowerInvariant();
        return normalized.Contains("talk", StringComparison.Ordinal)
            || normalized.Contains("chat", StringComparison.Ordinal)
            || normalized.Contains("convers", StringComparison.Ordinal)
            || normalized.Contains("falar", StringComparison.Ordinal)
            || normalized.Contains("papo", StringComparison.Ordinal);
    }

    private static bool IsConversationAction(string name) =>
        name.Contains("Talk", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Gossip", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Chat", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Conversation", StringComparison.OrdinalIgnoreCase);

    private static bool IsTargetConversationResponse(string name) =>
        name.Contains("Be Talked To", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Hear ", StringComparison.OrdinalIgnoreCase);

    private static bool IsConversationAnimation(string name) =>
        name.Contains("talk", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("a2a-", StringComparison.OrdinalIgnoreCase);

    private static int TalkActionPriority(string label)
    {
        var normalized = label.ToLowerInvariant();
        return normalized.Contains("talk", StringComparison.Ordinal) || normalized.Contains("convers", StringComparison.Ordinal)
            ? 0 : 1;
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
        throw new InvalidOperationException("Extra social test: " + error);
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "social-interaction.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class SocialInteractionReport
{
    public string Scenario { get; set; } = "Sim-to-Sim Talk / Social";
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
    public bool RequestedActionActivated { get; set; }
    public uint RequestedActionActivatedTick { get; set; }
    public bool MediatedInteractionObserved { get; set; }
    public bool ConversationAnimationAdvanced { get; set; }
    public bool SocialSeeded { get; set; }
    public short OriginalSocial { get; set; }
    public short ActorPriorityAtStart { get; set; }
    public short BeforeSocial { get; set; }
    public short StateStartSocial { get; set; }
    public short CurrentSocial { get; set; }
    public short PeakSocialDuringInteraction { get; set; } = short.MinValue;
    public int MinimumGain { get; } = 5;
    public uint StateStartTick { get; set; }
    public short[] ActorRelationshipBefore { get; set; } = [];
    public short[] ActorRelationshipAfter { get; set; } = [];
    public short[] TargetRelationshipBefore { get; set; } = [];
    public short[] TargetRelationshipAfter { get; set; } = [];
    public List<string> Menus { get; } = [];
    public List<string> AnimationNames { get; } = [];
    public List<SocialNeedSample> Samples { get; } = [];
    public List<string> Captures { get; } = [];
}

public sealed record SocialAnimationSample(string Name, float Frame);
public sealed record SocialNeedSample(uint Tick, short Social, bool MatchingAction, ushort? ActionUid,
    string? ActionName, short? Container, SocialAnimationSample[] Animations,
    short[] ActorRelationship, short[] TargetRelationship, short ActorPriority, string[] ActorThread,
    short TargetPriority, string[] TargetThread);

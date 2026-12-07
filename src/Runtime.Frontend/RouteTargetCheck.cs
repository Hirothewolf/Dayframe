using System.Reflection;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Model;

namespace RuntimeLab.Frontend;

// DF-TSK-03 RTP-02 (in game, ROUTE-01 §8): opt-in part of --residents (DAYFRAME_ROUTE_CHECK=1). While the lot runs, waits
// for a Sim whose top frame is a slot route toward an object that is not the interaction's callee, deletes that object
// between two frames (as Buy mode or a tree would), then watches the Sim for 600 ticks. Any Sim is taken: on lot 7 no
// household Sim had such a route in 20,000 ticks (their slot routes target the interaction's callee), while the
// newspaper NPC's route to the mailbox comes within the first morning. Expected with RF-01 (ROUTE-01 §8
// RTP-02): one RouteTargetLost warning for that Sim within 1 tick of the deletion, the route fails with "no valid goals"
// (7), and no SimAntics error for that Sim in the 600 ticks. A household Sim must also still exist; a visitor or NPC
// may leave the lot (it deletes itself), which is reported in SimDead.
internal sealed class RouteTargetCheck
{
    private const int WatchTicks = 600;
    private const int SearchTicks = 40000;
    private static readonly FieldInfo SlotField = typeof(VMRoutingFrame).GetField("Slot", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private static readonly FieldInfo TargetField = typeof(VMRoutingFrame).GetField("Target", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private readonly List<VMFailureReport> reports = [];
    private uint startTick, deleteTick;
    private VMAvatar? sim;
    private VMRoutingFrame? frame;
    private bool sawFirstTick;

    public RouteTargetCheckReport Report { get; } = new();
    public bool Done => Report.Finished;

    public RouteTargetCheck()
    {
        VMThread.SimulationFailure += r => { lock (reports) reports.Add(r); };
    }

    public void Update(VM vm)
    {
        if (Report.Finished) return;
        var now = vm.Scheduler.CurrentTickID;
        if (startTick == 0) startTick = now;
        if (sim == null)
        {
            if (now - startTick > SearchTicks) { Report.Detail = $"no slot route toward a non-callee object in {SearchTicks} ticks"; Report.Finished = true; return; }
            var family = vm.TS1State?.CurrentFamily;
            foreach (var avatar in vm.Entities.OfType<VMAvatar>())
            {
                if (avatar.Dead || avatar.Thread == null || avatar.Thread.Stack.Count == 0) continue;
                var resident = family != null && avatar.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == (short)family.ChunkID;
                if (avatar.Thread.Stack[^1] is not VMRoutingFrame f || f.State == VMRoutingFrameState.FAILED) continue;
                if (SlotField.GetValue(f) == null || TargetField.GetValue(f) is not VMGameObject target) continue;
                if (target.Dead || target.Portal || target.Container != null || ReferenceEquals(target, f.Callee)) continue;
                if (avatar.Thread.Queue.Count > 0 && ReferenceEquals(avatar.Thread.Queue[0].Callee, target)) continue;
                sim = avatar; frame = f;
                Report.Sim = avatar.Name;
                Report.SimIsResident = resident;
                Report.SimPersonType = avatar.GetPersonData(VMPersonDataVariable.PersonType);
                Report.Target = $"{target} [{target.Object.OBJ.GUID:X8}] id {target.ObjectID}";
                Report.Callee = f.Callee?.ToString() ?? "none";
                Report.Interaction = avatar.Thread.ActiveAction?.Name ?? "";
                Report.QueueBefore = avatar.Thread.Queue.Count;
                Report.FrameStateBefore = f.State.ToString();
                lock (reports) reports.Clear();
                deleteTick = now;
                Report.DeleteTick = (int)(now - startTick);
                target.Delete(true, vm.Context);
                Report.TargetDead = target.Dead;
                return;
            }
            return;
        }

        if (!sawFirstTick && now > deleteTick)
        {
            sawFirstTick = true;
            Report.TicksToFirstObservation = (int)(now - deleteTick);
            Report.RouteResultAfterFirstTick = sim.GetPersonData(VMPersonDataVariable.RouteResult);
            Report.FrameStateAfterFirstTick = sim.Thread.Stack.Contains(frame!) ? frame!.State.ToString() : "frame popped";
        }
        if (now - deleteTick >= WatchTicks)
        {
            List<VMFailureReport> mine;
            lock (reports) mine = reports.Where(r => r.Entity?.ObjectID == sim.ObjectID).ToList();
            var lost = mine.Where(r => r.Kind == VMFailureKind.RouteTargetLost).ToList();
            Report.RouteTargetLost = lost.Count;
            Report.RouteTargetLostTickAfterDelete = lost.Count > 0 ? (int)(lost[0].Tick - deleteTick) : -1;
            Report.RouteTargetLostMessage = lost.FirstOrDefault()?.Message;
            Report.SimErrors = mine.Count(r => r.Severity == VMFailureSeverity.Error);
            Report.SimErrorKinds = mine.Where(r => r.Severity == VMFailureSeverity.Error).Select(r => r.Kind + ": " + r.Message).Distinct().Take(8).ToList();
            Report.QueueAfter = sim.Thread.Queue.Count;
            Report.SimDead = sim.Dead;
            Report.Success = Report.TargetDead && Report.RouteTargetLost >= 1 && Report.RouteTargetLostTickAfterDelete <= 1
                && Report.RouteResultAfterFirstTick == 7 && Report.SimErrors == 0 && (!Report.SimIsResident || !sim.Dead);
            Report.Finished = true;
        }
    }
}

public sealed class RouteTargetCheckReport
{
    public bool Success { get; set; }
    public bool Finished { get; set; }
    public string? Detail { get; set; }
    public string Sim { get; set; } = "";
    public bool SimIsResident { get; set; }
    public short SimPersonType { get; set; }
    public string Target { get; set; } = "";
    public string Callee { get; set; } = "";
    public string Interaction { get; set; } = "";
    public string FrameStateBefore { get; set; } = "";
    public int DeleteTick { get; set; }
    public bool TargetDead { get; set; }
    public int TicksToFirstObservation { get; set; }
    public short RouteResultAfterFirstTick { get; set; }
    public string FrameStateAfterFirstTick { get; set; } = "";
    public int RouteTargetLost { get; set; }
    public int RouteTargetLostTickAfterDelete { get; set; }
    public string? RouteTargetLostMessage { get; set; }
    public int SimErrors { get; set; }
    public List<string> SimErrorKinds { get; set; } = [];
    public int QueueBefore { get; set; }
    public int QueueAfter { get; set; }
    public bool SimDead { get; set; }
}

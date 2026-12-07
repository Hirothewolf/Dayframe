using System.Text;
using FSO.SimAntics;
using FSO.SimAntics.Marshals;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Measurement aid for SPEC-MOTIVE-01 / patch 0063, opt-in: DAYFRAME_MOTIVE_TRACE=<ticks> (default off).
// Every N VM ticks it appends one line per Sim on the lot to motive-trace.tsv in OUT: clock, every motive value,
// SleepState, the Active personality (read by the comfort decay), the active motive deltas (per-hour rate and cap)
// and the active interaction. A change of SleepState is also written as an event line (kind "sleep") on the frame it is seen.
// Called on the main thread after each FrontendGame.Update, so it reads the VM without races. Reads only; writes nothing to the VM.
internal sealed class MotiveTrace
{
    private static readonly VMMotive[] Motives =
    [
        VMMotive.Energy, VMMotive.Comfort, VMMotive.Hunger, VMMotive.Hygiene, VMMotive.Bladder,
        VMMotive.Room, VMMotive.Social, VMMotive.Fun, VMMotive.Mood
    ];

    private readonly string file;
    private readonly int every;
    private long lastBucket = -1;
    private readonly Dictionary<short, short> sleepStates = [];
    private VM? vm;

    private MotiveTrace(string output, int every)
    {
        file = Path.Combine(output, "motive-trace.tsv");
        this.every = every;
        File.WriteAllText(file, "kind\ttick\tday\tclock\tid\tname\tfamily\tage\t"
            + string.Join("\t", Motives) + "\tSleepState\tActive\tdeltas\taction\n");
    }

    public static MotiveTrace? StartIfRequested(string output)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_MOTIVE_TRACE"), out var every) || every <= 0) return null;
        Console.WriteLine($"[motive-trace] on: every {every} ticks to {Path.Combine(output, "motive-trace.tsv")}.");
        return new MotiveTrace(output, every);
    }

    public void Update(TS1GameScreen screen)
    {
        var current = screen.vm;
        if (current == null || !current.Ready) return;
        if (!ReferenceEquals(current, vm)) { vm = current; lastBucket = -1; sleepStates.Clear(); }
        var tick = current.Scheduler.CurrentTickID;
        var text = new StringBuilder();
        var avatars = current.Entities.OfType<VMAvatar>().OrderBy(x => x.ObjectID).ToArray();
        foreach (var avatar in avatars)
        {
            var sleep = avatar.GetMotiveData(VMMotive.SleepState);
            if (sleepStates.TryGetValue(avatar.ObjectID, out var prior) && prior != sleep) Line(text, "sleep", current, avatar, tick);
            sleepStates[avatar.ObjectID] = sleep;
        }
        var bucket = tick / every;
        if (bucket != lastBucket)
        {
            lastBucket = bucket;
            foreach (var avatar in avatars) Line(text, "sample", current, avatar, tick);
        }
        if (text.Length > 0) File.AppendAllText(file, text.ToString());
    }

    private static void Line(StringBuilder text, string kind, VM vm, VMAvatar avatar, uint tick)
    {
        var clock = vm.Context.Clock;
        text.Append(kind).Append('\t').Append(tick).Append('\t').Append(clock.DayOfMonth).Append('\t')
            .Append($"{clock.Hours:D2}:{clock.Minutes:D2}").Append('\t').Append(avatar.ObjectID).Append('\t')
            .Append(avatar.Name).Append('\t').Append(avatar.GetPersonData(VMPersonDataVariable.TS1FamilyNumber)).Append('\t')
            .Append(avatar.GetPersonData(VMPersonDataVariable.PersonsAge)).Append('\t');
        foreach (var motive in Motives) text.Append(avatar.GetMotiveData(motive)).Append('\t');
        text.Append(avatar.GetMotiveData(VMMotive.SleepState)).Append('\t')
            .Append(avatar.GetPersonData(VMPersonDataVariable.ActivePersonality)).Append('\t');
        // The motive-change records are private to VMAvatar; the public marshal fields expose them read-only.
        var changes = ((VMAvatarMarshal)avatar.Save()).MotiveChanges;
        text.Append(string.Join(",", changes.Where(x => x != null && x.PerHourChange != 0)
            .Select(x => $"{x.Motive}:{x.PerHourChange}/{x.MaxValue}"))).Append('\t');
        var action = avatar.Thread?.ActiveAction;
        text.Append(action == null ? "" : $"{action.Name}@{action.Callee?.ObjectID}").Append('\n');
    }
}

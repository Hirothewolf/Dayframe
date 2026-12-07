using System.Diagnostics;
using System.Text;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Entities;

namespace RuntimeLab.Frontend;

// Diagnosis aid (IMPL-13 section 5), opt-in: DAYFRAME_HANG_WATCHDOG=<seconds> (default off).
// The main loop calls Mark(vm) after each FrontendGame.Update; a background thread polls the VM tick and the frame count.
// With no progress for N seconds it writes three snapshots 5 s apart (hang-snapshot.txt in OUT and stderr) and exits with code 4.
// It reads the VM from another thread without locks: values can be torn or change while read, which is accepted for diagnosis.
internal sealed class HangWatchdog
{
    public const int ExitCode = 4;
    private readonly string snapshotFile;
    private readonly int seconds;
    private volatile VM? vm;
    private long frames;
    private long markedAtTicks = Stopwatch.GetTimestamp();

    private HangWatchdog(string output, int seconds)
    {
        snapshotFile = Path.Combine(output, "hang-snapshot.txt");
        this.seconds = seconds;
    }

    public static HangWatchdog? StartIfRequested(string output)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_HANG_WATCHDOG"), out var seconds) || seconds <= 0) return null;
        var watchdog = new HangWatchdog(output, seconds);
        new Thread(watchdog.Run) { IsBackground = true, Name = "HangWatchdog" }.Start();
        Console.Error.WriteLine($"[hang-watchdog] on: {seconds} s without progress writes {watchdog.snapshotFile} and exits with code {ExitCode}.");
        return watchdog;
    }

    // Progress marker, called on the main thread after each Update.
    public void Mark(VM? current)
    {
        vm = current;
        Interlocked.Increment(ref frames);
        Volatile.Write(ref markedAtTicks, Stopwatch.GetTimestamp());
    }

    // Armed by the first Mark, so engine start-up (before the first Update) cannot trip it.
    private double SecondsSinceMark => Volatile.Read(ref frames) == 0 ? 0 : (Stopwatch.GetTimestamp() - Volatile.Read(ref markedAtTicks)) / (double)Stopwatch.Frequency;

    private void Run()
    {
        while (true)
        {
            Thread.Sleep(1000);
            if (SecondsSinceMark < seconds) continue;
            var text = new StringBuilder();
            for (var shot = 1; shot <= 3; shot++)
            {
                var snapshot = Snapshot(shot);
                text.Append(snapshot);
                Console.Error.Write(snapshot);
                try { File.WriteAllText(snapshotFile, text.ToString()); } catch (Exception e) { Console.Error.WriteLine("[hang-watchdog] file write failed: " + e.Message); }
                if (shot < 3) Thread.Sleep(5000);
            }
            Console.Error.WriteLine($"[hang-watchdog] exiting with code {ExitCode}.");
            Console.Error.Flush();
            // Environment.Exit can block on a stuck main thread; kill the process if it has not ended after 10 s.
            new Thread(() => { Thread.Sleep(10000); Process.GetCurrentProcess().Kill(); }) { IsBackground = true }.Start();
            Environment.Exit(ExitCode);
        }
    }

    private string Snapshot(int shot)
    {
        var text = new StringBuilder();
        text.AppendLine($"=== hang snapshot {shot}/3 at {DateTime.Now:HH:mm:ss}; no Update progress for {SecondsSinceMark:F1} s; frames={Volatile.Read(ref frames)} ===");
        var current = vm;
        if (current == null) { text.AppendLine("VM not created yet."); return text.ToString(); }
        try
        {
            var scheduler = current.Scheduler;
            text.AppendLine($"VM tick={scheduler.CurrentTickID} ready={current.Ready} speed={current.SpeedMultiplier} "
                + $"clock={current.Context.Clock.Hours:D2}:{current.Context.Clock.Minutes:D2} day {current.Context.Clock.DayOfMonth} clockTicks={current.Context.Clock.Ticks}");
            text.AppendLine($"Scheduler.RunningNow={scheduler.RunningNow} CurrentObjectID(entity being ticked)={scheduler.CurrentObjectID}");
        }
        catch (Exception e) { text.AppendLine("header failed: " + e.Message); }

        VMEntity[] entities = [];
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try { entities = current.Entities.ToArray(); break; }
            catch (Exception) { Thread.Sleep(20); }
        }
        short ticking = short.MinValue;
        try { ticking = current.Scheduler.CurrentObjectID; } catch (Exception) { }
        foreach (var entity in entities)
        {
            try
            {
                if (entity?.Thread == null) continue;
                text.Append(Describe(entity, entity.ObjectID == ticking));
            }
            catch (Exception e) { text.AppendLine($"[entity read failed: {e.GetType().Name} {e.Message}]"); }
        }
        return text.ToString();
    }

    internal static string Describe(VMEntity entity, bool beingTicked)
    {
        var thread = entity.Thread;
        var text = new StringBuilder();
        string name;
        try { name = entity.ToString(); } catch (Exception) { name = "?"; }
        var guid = entity.Object?.OBJ?.GUID ?? 0;
        var stack = thread.Stack.ToArray();
        var queue = thread.Queue.ToArray();
        var head = queue.Length > 0 ? queue[0] : null;
        text.AppendLine($"{(beingTicked ? ">>> TICKING " : "")}{entity.GetType().Name} \"{name}\" id={entity.ObjectID} guid={guid:X8} pos=({entity.Position.x},{entity.Position.y},L{entity.Position.Level}) "
            + $"dead={entity.Dead} depth={stack.Length} ticksThisFrame={thread.TicksThisFrame} lastExit={thread.LastStackExitCode} queue={queue.Length}"
            + $" head={(head == null ? "none" : $"\"{head.Name}\" callee={head.Callee?.ObjectID} prio={head.Priority} mode={head.Mode} flags={head.Flags}")}");
        for (var i = 0; i < stack.Length; i++)
        {
            var frame = stack[i];
            string line;
            try
            {
                if (frame is VMRoutingFrame routing) line = $"RoutingFrame state={routing.State}";
                else
                {
                    var instruction = frame.Routine.Instructions[frame.InstructionPointer];
                    var opcode = instruction.Opcode;
                    var op = opcode >= 256 ? $"call tree {opcode}" : VMContext.Primitives[opcode]?.Name ?? $"opcode {opcode}";
                    line = $"{frame.Routine.Rti?.Name?.TrimEnd('\0')} (bhav {frame.Routine.ID}) ip={frame.InstructionPointer} op={op}({opcode}) action={frame.ActionTree}";
                }
                line += $" callee={frame.Callee?.ObjectID} stackObj={frame.StackObjectID}";
            }
            catch (Exception e) { line = $"[frame read failed: {e.GetType().Name}]"; }
            text.AppendLine($"    [{i}] {line}");
        }
        return text.ToString();
    }
}

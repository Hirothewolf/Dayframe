using System.Diagnostics;
using System.Reflection;
using System.Text;
using FSO.Client.UI.Controls;
using FSO.SimAntics;
using FSO.SimAntics.Entities;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Diagnosis aid, opt-in: DAYFRAME_VM_STALL_PROBE=<seconds> (default off).
// HangWatchdog covers a stuck main thread; this covers a live host whose VM tick stops advancing ("Frontend timeout at lot"
// with frames still counting). Called on the main thread after each FrontendGame.Update, so it reads the VM without races.
// Keeps a trace of every change in the speed/dialog state (also printed as [vm-trace]); after N seconds on the same tick it
// writes vm-stall.txt in OUT once: that trace, the speed, the blocking dialog on both sides (VM and UI), the alerts on screen,
// the queued VM commands and each entity's stack.
internal sealed class VmStallProbe
{
    private readonly string file;
    private readonly double seconds;
    private readonly List<string> trace = [];
    private string lastState = "";
    private uint lastTick = uint.MaxValue;
    private readonly Stopwatch sinceTick = Stopwatch.StartNew();
    private bool dumped;

    private VmStallProbe(string output, int seconds)
    {
        file = Path.Combine(output, "vm-stall.txt");
        this.seconds = seconds;
    }

    public string? DumpFile => dumped ? file : null;

    public static VmStallProbe? StartIfRequested(string output)
    {
        if (!int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_VM_STALL_PROBE"), out var seconds) || seconds <= 0) return null;
        Console.WriteLine($"[vm-stall] on: {seconds} s on the same VM tick writes {Path.Combine(output, "vm-stall.txt")}.");
        return new VmStallProbe(output, seconds);
    }

    public void Update(TS1GameScreen screen, int readyFrame, bool windowActive, string fixtureState)
    {
        var vm = screen.vm;
        if (vm == null || !vm.Ready) return;
        var tick = vm.Scheduler.CurrentTickID;
        var state = State(screen, windowActive);
        if (state != lastState)
        {
            var line = $"frame {readyFrame} tick {tick}: {state} | {fixtureState}";
            if (trace.Count < 2000) trace.Add(line);
            Console.WriteLine("[vm-trace] " + line);
            lastState = state;
        }
        if (tick != lastTick) { lastTick = tick; sinceTick.Restart(); return; }
        if (dumped || sinceTick.Elapsed.TotalSeconds < seconds) return;
        dumped = true;
        var text = new StringBuilder();
        text.AppendLine($"=== VM stall: tick {tick} unchanged for {sinceTick.Elapsed.TotalSeconds:F1} s at ready frame {readyFrame} ({DateTime.Now:HH:mm:ss}) ===");
        text.AppendLine("state: " + state);
        text.AppendLine("fixture: " + fixtureState);
        try
        {
            text.AppendLine($"clock {vm.Context.Clock.Hours:D2}:{vm.Context.Clock.Minutes:D2} day {vm.Context.Clock.DayOfMonth}; scheduler running={vm.Scheduler.RunningNow} object={vm.Scheduler.CurrentObjectID}");
            var gbd = vm.GlobalBlockingDialog;
            if (gbd != null)
                text.AppendLine($"GlobalBlockingDialog owner: {gbd} id={gbd.ObjectID} dead={gbd.Dead} blockingState={gbd.Thread?.BlockingState?.GetType().Name ?? "null"}");
        }
        catch (Exception e) { text.AppendLine("header failed: " + e.Message); }
        text.AppendLine("--- alerts on screen ---");
        foreach (var alert in screen.GetChildren().OfType<UIMobileAlert>())
            text.AppendLine(DescribeAlert(alert));
        text.AppendLine("--- queued VM commands ---");
        text.AppendLine(QueuedCommands(vm));
        text.AppendLine("--- speed/dialog trace (on change) ---");
        foreach (var line in trace) text.AppendLine(line);
        text.AppendLine("--- entities ---");
        foreach (var entity in vm.Entities.ToArray())
        {
            try { if (entity?.Thread != null) text.Append(HangWatchdog.Describe(entity, false)); }
            catch (Exception e) { text.AppendLine($"[entity read failed: {e.GetType().Name} {e.Message}]"); }
        }
        try { File.WriteAllText(file, text.ToString()); } catch (Exception e) { Console.Error.WriteLine("[vm-stall] write failed: " + e.Message); }
        Console.WriteLine($"[vm-stall] tick {tick} unchanged for {seconds} s: {state}; dump {file}");
    }

    private static string State(TS1GameScreen screen, bool windowActive)
    {
        var vm = screen.vm;
        var gbd = vm.GlobalBlockingDialog;
        var uiBlocking = Field(screen.LotControl, "BlockingDialog");
        var selector = Field(screen.LotControl, "TS1NeighSelector");
        var alerts = screen.GetChildren().OfType<UIMobileAlert>().Count();
        return $"speed={vm.SpeedMultiplier} last={vm.LastSpeedMultiplier} vmBlocking={(gbd == null ? "none" : gbd.ObjectID.ToString())} "
            + $"uiBlocking={(uiBlocking == null ? "none" : uiBlocking.GetType().Name)} neighSelector={selector != null} alerts={alerts} "
            + $"mode={screen.Frontend?.MainPanel?.Mode.ToString() ?? "?"} focus={windowActive} queued={QueuedCount(vm)} input={Input(windowActive)}";
    }

    // Player input reaching the window (a P/1/2/3 key or a click on the clock changes the speed): keys held and mouse buttons.
    private static string Input(bool windowActive)
    {
        if (!windowActive) return "none";
        var keys = Microsoft.Xna.Framework.Input.Keyboard.GetState().GetPressedKeys();
        var mouse = Microsoft.Xna.Framework.Input.Mouse.GetState();
        var buttons = (mouse.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed ? "L" : "")
            + (mouse.RightButton == Microsoft.Xna.Framework.Input.ButtonState.Pressed ? "R" : "");
        if (keys.Length == 0 && buttons.Length == 0) return "none";
        return $"keys[{string.Join("+", keys)}] mouse[{buttons}]@{mouse.X},{mouse.Y}";
    }

    private static object? Field(object? owner, string name)
    {
        if (owner == null) return null;
        try { return owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(owner); }
        catch (Exception) { return null; }
    }

    private static IList<FSO.SimAntics.NetPlay.Model.VMNetCommand>? Queue(VM vm)
        => Field(Field(vm, "Driver"), "QueuedCmds") as IList<FSO.SimAntics.NetPlay.Model.VMNetCommand>;

    private static string QueuedCount(VM vm) => Queue(vm)?.Count.ToString() ?? "?";

    private static string QueuedCommands(VM vm)
    {
        var queue = Queue(vm);
        if (queue == null) return "(driver queue not readable)";
        lock (queue) return queue.Count == 0 ? "(empty)" : string.Join(Environment.NewLine, queue.Select(c => "  " + c.Command?.GetType().Name));
    }

    private static string DescribeAlert(UIMobileAlert alert)
    {
        var labels = string.Join(" | ", alert.GetChildren().OfType<UILabel>().Select(l => l.Caption ?? "").Where(c => c.Length > 0)).Replace('\n', ' ');
        return $"  alert anim={alert.InterpolatedAnimation:F2} buttons=[{string.Join(",", alert.ButtonMap.Keys)}] text: {labels}";
    }
}

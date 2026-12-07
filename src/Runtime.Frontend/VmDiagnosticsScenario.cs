using FSO.Common.Utils;
using FSO.Content;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Engine.Primitives;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Primitives;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// DF-VM-DIAG-01, in game. Runs seven tiny synthetic routines on one idle object of the loaded lot. Six fail
// in one way the VM must report through VMThread.SimulationFailure (FreeSO patches 0020 and 0022): two endless
// loops (one without and one with progress), the self-pointing breakpoint of the Unleashed rabbit (in TS1 it
// stops the object at once, as in the original game: DF-VM-02), a missing routine, a node with only "error"
// exits and an unimplemented opcode. The seventh is a breakpoint whose condition is zero: it must go on.
// FS-02 (TP-02): a second idle object fails twice within 10 ticks, the first time with no dialog cooldown. In TS1 it
// must be reset without a dialog and never deleted, and both failures reported; with the debug_objects option the
// dialog shows (it is counted here, not drawn).
// FS-02 rest and FS-11 (TP-02, P-05): in TS1 a SimAntics error carries the original's 16-bit code and resets only the
// failing thread's own object. Four more cases, each repeated on consecutive frames: (a) a main routine calling a
// semi-global routine from a code owner without a semi-global file (1102), (b) a call to a routine with no nodes (1000),
// (c) a false exit to node 253 (1100), (d) an error in a called routine whose callee and stack object is another
// object: that object is not reset. Then the lot is saved on the disposable copy of the saves and loaded again: the
// objects must still be there.
// The objects are reset at the end of the first part; the game keeps running.
internal sealed class VmDiagnosticsScenario
{
    private const string Prefix = "dayframe diagnostics: ";
    private const int StartFrame = 150;
    private const int RecoveryFrames = 60;
    private const ushort MissingRoutineOpcode = 0x1FFE;
    private const ushort UnimplementedOpcode = 33;
    private const short NotTakenMarker = 4242;
    // A variable scope no primitive knows: reading it raises an ordinary SimAntics error at once.
    private const VMVariableScope UnknownScope = (VMVariableScope)200;
    private const int CheckCount = 20;
    // TP-02 (P-05): ids resolved by FreeSO's own lookup (8192 and above semi-global, 4096 and above private).
    private const ushort MissingSemiGlobalOpcode = 0x2FF0;
    private const ushort EmptyRoutineOpcode = 0x1FFD;
    private const ushort FailingCalleeOpcode = 0x1FFC;
    private const int Occurrences = 10;
    private const int CalleeOccurrences = 3;
    private const int SettleFrames = 30;

    public VmDiagnosticsReport Report { get; } = new();
    public bool Finished { get; private set; }

    private readonly List<VMFailureReport> received = [];
    private VMGameObject? target;
    private int startedAt = -1;
    private int frames;
    private string phase = "first";
    private int phaseStart;
    private int occurrence;
    private int newCaseDialogs;
    private VM.VMDialogHandler? newCaseDialogCounter;
    private VMGameObject? calleeObject;
    private readonly List<string> calleeObservations = [];
    private int calleeTouched;
    private int callerStillRunningCase;
    private (short Id, uint Guid)[] tracked = [];
    private VM? savedVm;
    private string saveNote = "not reached";
    private bool saved;
    private string reloadNote = "not reached";
    private bool reloadedPresent;
    private int reloadFrames;
    private GameObject? noGlobOwner;
    private VMRoutine? missingSemiGlobalMain, emptyCallMain, falseExitMain, calleeErrorMain;
    private int speedBefore;
    private int treeBreakPrimitives = -1;
    private short notTakenTemp;
    private int treeBreakDialogs = -1;
    private int treeBreakCooldown = -1;
    private bool treeBreakDead;
    private VMGameObject? repeatTarget;
    private int repeatDialogs = -1;
    private bool repeatDeadAfterFailures;
    private int repeatDebugDialogs = -1;
    private bool repeatDeadWithDebug;
    private string repeatNote = "";

    public void Update(TS1GameScreen screen, int readyFrames)
    {
        if (Finished || screen.vm?.Ready != true) return;
        var vm = screen.vm;
        if (startedAt < 0)
        {
            if (readyFrames < StartFrame) return;
            startedAt = readyFrames;
            frames = 0;
            GameThread.NextUpdate(_ => Guard(() => RunCases(vm)));
            return;
        }
        frames++;
        if (Report.Error != null && phase != "done") phase = "fail";
        switch (phase)
        {
            case "first" when frames >= RecoveryFrames:
                Guard(() => Verify(vm));
                Enter("cases");
                break;
            case "cases":
                Guard(() => RunErrorCaseOccurrence(vm));
                break;
            case "settle" when frames - phaseStart >= SettleFrames:
                Guard(() => SaveLot(screen));
                Enter("reload");
                // The reload replaces the VM; it runs on the next update, as the smoke test loads its lot.
                if (saved) GameThread.NextUpdate(_ => Guard(() => screen.PlayHouse(savedVm!.GetGlobalValue(10), null)));
                break;
            case "reload":
                if (saved && (ReferenceEquals(vm, savedVm) || ++reloadFrames < SettleFrames)) break;
                Guard(() => VerifyReload(vm));
                Finish();
                break;
            case "fail":
                Finish();
                break;
        }
    }

    private void Enter(string next)
    {
        phase = next;
        phaseStart = frames;
    }

    private void Finish()
    {
        if (Finished) return;
        Finished = true;
        phase = "done";
        Report.ExpectedErrors = received.Count(r => r.Severity == VMFailureSeverity.Error);
        Guard(VerifyErrorCases);
        Report.Success = Report.Error == null && Report.Checks.Count == CheckCount && Report.Checks.All(c => c.Passed);
    }

    private void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Report.Error ??= e.ToString(); }
    }

    private static IEnumerable<VMGameObject> IdleObjects(VM vm) => vm.Entities.OfType<VMGameObject>()
        .Where(o => !o.Dead && o.Thread != null && o.Object?.OBJ?.Price > 0 && o.MultitileGroup?.Objects.Count == 1
            && o.Container == null && o.Contained.Length == 0 && !InUse(vm, o))
        .OrderBy(o => o.ObjectID);

    private void RunCases(VM vm)
    {
        target = IdleObjects(vm).FirstOrDefault();
        if (target == null)
        {
            Report.Error = "No idle single-tile object on the lot.";
            return;
        }
        Report.Target = $"{target} #{target.ObjectID} [{target.Object.OBJ.GUID:X8}]";
        // The VM must tick afterwards to show that the object recovers.
        speedBefore = vm.SpeedMultiplier;
        if (vm.SpeedMultiplier <= 0) vm.SpeedMultiplier = 1;

        VMThread.SimulationFailure += Collect;
        try
        {
            Run(target, Routine("self loop", Node(2, Expression(VMVariableScope.Local, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 0), 0, 254)));
            Run(target, Routine("counter loop", Node(2, Expression(VMVariableScope.Local, 0, VMExpressionOperator.PlusEquals, VMVariableScope.Literal, 1), 0, 0)));
            // The rabbit's pattern: condition Literal 1, true -> the same node, false -> error. With no dialog
            // cooldown, so that a dialog would show: the original game resets the object without one.
            var dialogs = 0;
            VM.VMDialogHandler countDialog = _ => dialogs++;
            vm.OnDialog += countDialog;
            try
            {
                treeBreakPrimitives = Run(target, Routine("breakpoint", Node(15, new VMBreakPointOperand { Data = 1, Scope = VMVariableScope.Literal }, 0, 253)), dialogCooldown: 0);
            }
            finally
            {
                vm.OnDialog -= countDialog;
            }
            treeBreakDialogs = dialogs;
            treeBreakCooldown = target.Thread.DialogCooldown;
            treeBreakDead = target.Dead;
            Run(target, Routine("breakpoint not taken",
                Node(15, new VMBreakPointOperand { Data = 0, Scope = VMVariableScope.Literal }, 1, 253),
                Node(2, Expression(VMVariableScope.Temps, 0, VMExpressionOperator.Assign, VMVariableScope.Literal, NotTakenMarker), 254, 253)));
            notTakenTemp = target.Thread.TempRegisters[0];
            Run(target, Routine("missing routine", Node(MissingRoutineOpcode, new VMSubRoutineOperand(new short[] { 0, 0, 0, 0 }), 254, 255)));
            Run(target, Routine("no exit", Node(2, Expression(VMVariableScope.Local, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 1), 253, 253)));
            Run(target, Routine("unimplemented", Node(UnimplementedOpcode, null, 254, 255)));
            repeatTarget = IdleObjects(vm).FirstOrDefault(o => o != target);
            if (repeatTarget != null) RunRepeatedFailure(vm, repeatTarget);
            else repeatNote = "no second idle object on the lot";
        }
        finally
        {
            VMThread.SimulationFailure -= Collect;
        }
        target.Reset(vm.Context);
        if (repeatTarget != null && !repeatTarget.Dead) repeatTarget.Reset(vm.Context);
    }

    /// <summary>
    /// FS-02 (TP-02): two failures in consecutive ticks, the first with no dialog cooldown. FreeSO shows its exception
    /// dialog for the first and deletes a game object that fails again within 10 ticks of it.
    /// </summary>
    private void RunRepeatedFailure(VM vm, VMGameObject entity)
    {
        var dialogs = 0;
        VM.VMDialogHandler countDialog = _ => dialogs++;
        vm.OnDialog += countDialog;
        try
        {
            var failing = Routine("repeated failure", Node(2, Expression(UnknownScope, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 0), 254, 255));
            Run(entity, failing, dialogCooldown: 0);
            Run(entity, failing, dialogCooldown: null); // the cooldown the first failure set is kept: this is within 10 ticks
            repeatDialogs = dialogs;
            repeatDeadAfterFailures = entity.Dead;
            if (entity.Dead) return;

            // The original game's debug_objects option (VMThread.DebugObjects): the first failure shows the dialog.
            // UILotControl's own filter (the nosimantics-exc option) keeps it from being drawn during the test.
            var option = typeof(VMThread).GetField("DebugObjects", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
            if (option == null)
            {
                repeatNote = "VMThread.DebugObjects does not exist in this build";
                return;
            }
            var optionBefore = option.GetValue(null);
            var drawBefore = Simitone.Client.UI.Panels.UILotControl.ShowSimanticsExceptions;
            dialogs = 0;
            try
            {
                option.SetValue(null, true);
                Simitone.Client.UI.Panels.UILotControl.ShowSimanticsExceptions = false;
                var debugFailing = Routine("repeated failure, debug_objects", Node(2, Expression(UnknownScope, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 0), 254, 255));
                Run(entity, debugFailing, dialogCooldown: 0);
                Run(entity, debugFailing, dialogCooldown: null);
            }
            finally
            {
                option.SetValue(null, optionBefore);
                Simitone.Client.UI.Panels.UILotControl.ShowSimanticsExceptions = drawBefore;
            }
            repeatDebugDialogs = dialogs;
            repeatDeadWithDebug = entity.Dead;
        }
        finally
        {
            vm.OnDialog -= countDialog;
        }
    }

    /// <summary>
    /// TP-02 (P-05): one failure per frame, so the VM ticks in between and the object goes back to its own code. The
    /// first occurrence of each case starts with no dialog cooldown, so a dialog would show if one were allowed.
    /// </summary>
    private void RunErrorCaseOccurrence(VM vm)
    {
        if (target == null) throw new InvalidOperationException("No target object for the error cases.");
        if (occurrence == 0) PrepareErrorCases(vm);
        var index = occurrence++;
        if (index < Occurrences)
            Run(target, missingSemiGlobalMain!, index == 0 ? 0 : null, noGlobOwner);
        else if (index < 2 * Occurrences)
            Run(target, emptyCallMain!, index == Occurrences ? 0 : null, noGlobOwner);
        else if (index < 3 * Occurrences)
            Run(target, falseExitMain!, index == 2 * Occurrences ? 0 : null);
        else if (index < 3 * Occurrences + CalleeOccurrences)
            RunCalleeCase(index == 3 * Occurrences ? 0 : null);
        else
        {
            if (newCaseDialogCounter != null) vm.OnDialog -= newCaseDialogCounter;
            newCaseDialogCounter = null;
            VMThread.SimulationFailure -= Collect;
            tracked = new[] { target, calleeObject }.Where(o => o != null)
                .Select(o => (o!.ObjectID, o.Object.OBJ.GUID)).ToArray();
            Enter("settle");
        }
    }

    private void PrepareErrorCases(VM vm)
    {
        newCaseDialogCounter = _ => newCaseDialogs++;
        vm.OnDialog += newCaseDialogCounter;
        VMThread.SimulationFailure += Collect;
        calleeObject = IdleObjects(vm).FirstOrDefault(o => o != target && o != repeatTarget) ?? repeatTarget;
        var empty = new VMRoutine { ID = EmptyRoutineOpcode, Locals = 0, Arguments = 0, Instructions = [], Rti = new VMFunctionRTI { Name = Prefix + "empty routine" } };
        var failingCallee = Routine("callee error routine", Node(2, Expression(UnknownScope, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 0), 254, 255));
        failingCallee.ID = FailingCalleeOpcode;
        noGlobOwner = OwnerWithoutSemiGlobal(target!.Object, empty, failingCallee);
        missingSemiGlobalMain = Routine("missing semi-global", Node(MissingSemiGlobalOpcode, new VMSubRoutineOperand(new short[] { 0, 0, 0, 0 }), 254, 255));
        emptyCallMain = Routine("empty routine call", Node(EmptyRoutineOpcode, new VMSubRoutineOperand(new short[] { 0, 0, 0, 0 }), 254, 255));
        falseExitMain = Routine("false exit 253", Node(2, Expression(VMVariableScope.Local, 0, VMExpressionOperator.Equals, VMVariableScope.Literal, 1), 254, 253));
        calleeErrorMain = Routine("callee error caller", Node(FailingCalleeOpcode, new VMSubRoutineOperand(new short[] { 0, 0, 0, 0 }), 254, 255));
    }

    /// <summary>
    /// A copy of the object's code with no semi-global file (as for an object without a GLOB chunk) and two extra
    /// private routines; the copy is used only as the code owner of the synthetic frames.
    /// </summary>
    private static GameObject OwnerWithoutSemiGlobal(GameObject real, params VMRoutine[] extra)
    {
        var clone = (GameObjectResource)typeof(object).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(real.Resource, null)!;
        clone.SemiGlobal = null;
        clone.RoutineCache = real.Resource.RoutineCache == null ? new Dictionary<ushort, object>() : new Dictionary<ushort, object>(real.Resource.RoutineCache);
        foreach (var routine in extra) clone.RoutineCache[routine.ID] = routine;
        return new GameObject { GUID = real.GUID, OBJ = real.OBJ, Resource = clone };
    }

    /// <summary>(d): the failing thread belongs to the target; its frames name another object as callee and stack object.</summary>
    private void RunCalleeCase(int? dialogCooldown)
    {
        if (calleeObject == null)
        {
            calleeObservations.Add("no second idle object on the lot");
            calleeTouched++;
            return;
        }
        var before = calleeObject.Thread.Stack.ToArray();
        var queueBefore = calleeObject.Thread.Queue.Count;
        Run(target!, calleeErrorMain!, dialogCooldown, noGlobOwner, calleeObject);
        var untouched = !calleeObject.Dead && calleeObject.Thread.Stack.SequenceEqual(before) && calleeObject.Thread.Queue.Count == queueBefore;
        if (!untouched) calleeTouched++;
        var callerReset = !target!.Thread.Stack.Any(f => VMInstructionDescriber.RoutineName(f.Routine).StartsWith(Prefix));
        if (callerReset) callerStillRunningCase++;
        calleeObservations.Add($"callee frames {before.Length}->{calleeObject.Thread.Stack.Count} same={untouched}, caller left the case={callerReset}");
    }

    private void SaveLot(TS1GameScreen screen)
    {
        var vm = screen.vm!;
        var userDir = FSO.Common.FSOEnvironment.UserDir ?? "";
        // Only the frontend's disposable copy of the saves may be written (Program.cs prepares it for --vm-diagnostics).
        if (!userDir.Replace('\\', '/').TrimEnd('/').EndsWith("/users", StringComparison.OrdinalIgnoreCase)
            || userDir.Contains("local-data", StringComparison.OrdinalIgnoreCase))
        {
            saveNote = "refused: the user folder is not a disposable copy (" + userDir + ")";
            return;
        }
        var house = vm.GetGlobalValue(10);
        var path = FSO.Content.Content.Get().Neighborhood.GetHousePath(house);
        var hashBefore = File.Exists(path) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) : "missing";
        savedVm = vm;
        if (!TS1GameScreen.TryPersistence(screen.Save, e => saveNote = "save failed: " + e.Message)) return;
        var hashAfter = File.Exists(path) ? Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))) : "missing";
        saved = hashAfter != "missing" && hashAfter != hashBefore;
        saveNote = $"house {house} at {Path.GetFileName(path)}: written={saved}";
    }

    private void VerifyReload(VM vm)
    {
        if (!saved) { reloadNote = "no reload: " + saveNote; return; }
        var missing = tracked.Where(t => !vm.Entities.OfType<VMGameObject>().Any(e => e.ObjectID == t.Id && e.Object.OBJ.GUID == t.Guid && !e.Dead)).ToList();
        reloadedPresent = tracked.Length > 0 && missing.Count == 0;
        reloadNote = $"new VM={!ReferenceEquals(vm, savedVm)}, tracked {tracked.Length}, missing {missing.Count}"
            + (missing.Count > 0 ? ": " + string.Join(", ", missing.Select(m => $"#{m.Id} [{m.Guid:X8}]")) : "");
    }

    /// <summary>The reports of one case: the failing frames include the case's main routine.</summary>
    private List<VMFailureReport> CaseReports(string routine) => received.Where(r => r.Frames.Any(f => f.Routine == Prefix + routine)).ToList();

    private static bool HasCode(VMFailureReport r, int code)
        => r.Severity == VMFailureSeverity.Error && r.Kind.ToString() == "SimAnticsError" && r.Message?.StartsWith($"SimAntics error {code}") == true;

    private void CodeCheck(string name, string routine, int code, int expected)
    {
        var reports = CaseReports(routine);
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = name,
            Expected = $"{expected} error reports, one per occurrence, each with SimAntics error {code} and the object reset (not deleted)",
            Observed = $"{reports.Count} report(s): " + string.Join(" | ", reports.Take(3).Select(r => $"{r.Severity} {r.Kind}: {r.Message} -> {r.Outcome}")),
            Passed = reports.Count == expected && reports.All(r => HasCode(r, code) && !r.Outcome.Contains("deleted")),
        });
    }

    private void VerifyErrorCases()
    {
        CodeCheck("TP-02 (a) missing semi-global", "missing semi-global", 1102, Occurrences);
        CodeCheck("TP-02 (b) empty routine", "empty routine call", 1000, Occurrences);
        CodeCheck("TP-02 (c) false exit to 253", "false exit 253", 1100, Occurrences);
        var calleeReports = CaseReports("callee error caller");
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "TP-02 (d) callee not reset",
            Expected = $"{CalleeOccurrences} error reports; the failing object is reset and the other object (callee and stack object) keeps its own stack",
            Observed = $"callee {calleeObject?.ToString() ?? "none"} #{calleeObject?.ObjectID}; reports {calleeReports.Count}; " + string.Join("; ", calleeObservations),
            Passed = calleeObject != null && calleeReports.Count == CalleeOccurrences && calleeReports.All(r => r.Severity == VMFailureSeverity.Error)
                && calleeTouched == 0 && callerStillRunningCase == CalleeOccurrences,
        });
        var allNew = new[] { "missing semi-global", "empty routine call", "false exit 253", "callee error caller" }.SelectMany(CaseReports).ToList();
        var loops = allNew.Count(r => r.Kind == VMFailureKind.InfiniteLoop);
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "TP-02 no dialog, no loop, not deleted",
            Expected = "no dialog, no InfiniteLoop report and neither object deleted during the error cases",
            Observed = $"dialogs={newCaseDialogs}, InfiniteLoop={loops}, target dead={target?.Dead}, callee dead={calleeObject?.Dead}",
            Passed = newCaseDialogs == 0 && loops == 0 && target != null && !target.Dead && calleeObject?.Dead == false,
        });
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "TP-02 save and reload",
            Expected = "the lot is saved on the disposable copy and, after it is loaded again, both objects are present",
            Observed = saveNote + "; " + reloadNote,
            Passed = saved && reloadedPresent,
        });
    }

    private void Collect(VMFailureReport failure)
    {
        if (failure.Frames?.Any(f => f.Routine?.StartsWith(Prefix) == true) == true) received.Add(failure);
    }

    /// <returns>Primitives counted in the tick; 0 when the loop limit was reached (the limit resets the count).</returns>
    /// <param name="dialogCooldown">null keeps the thread's current cooldown.</param>
    private static int Run(VMEntity entity, VMRoutine routine, int? dialogCooldown = 300, GameObject? codeOwner = null, VMEntity? callee = null)
    {
        var thread = entity.Thread;
        thread.Stack.Clear();
        thread.Push(new VMStackFrame { Routine = routine, Caller = entity, Callee = callee ?? entity, CodeOwner = codeOwner ?? entity.Object, StackObject = callee ?? entity, Args = new short[4] });
        // Between 1 and 590 (the default): no exception dialog, and outside TS1 an object that fails is reset rather than
        // deleted (VMThread.Tick). In TS1 no object is deleted and the dialog needs the debug_objects option (FS-02).
        if (dialogCooldown.HasValue) thread.DialogCooldown = dialogCooldown.Value;
        thread.TicksThisFrame = 0;
        thread.Tick();
        return thread.TicksThisFrame;
    }

    private void Verify(VM vm)
    {
        if (target == null) return;
        vm.SpeedMultiplier = speedBefore;
        Report.ExpectedErrors = received.Count(r => r.Severity == VMFailureSeverity.Error);

        var selfLoop = First("self loop", VMFailureKind.InfiniteLoop);
        Check("self loop", "error, one-step cycle taking 'true (same node)', no progress, object reset",
            selfLoop, r => r.Severity == VMFailureSeverity.Error && r.Loop?.Period == 1 && !r.Loop.Progress
                && r.Loop.Cycle[0].Exit == "true (same node)" && r.Outcome.Contains("reset") && r.Entity?.ObjectID == target.ObjectID
                && r.Hint?.Contains("Nothing changes") == true);
        Check("counter loop", "one-step cycle with Local[0] reported as changing",
            First("counter loop", VMFailureKind.InfiniteLoop), r => r.Loop?.Period == 1 && r.Loop.Progress && r.Loop.Changes.Any(c => c.Contains("Local[0]")));
        Check("breakpoint", "tree break (DF-VM-02): an error at the first primitive, no loop, object reset and not deleted",
            First("breakpoint", VMFailureKind.Breakpoint), r => r.Severity == VMFailureSeverity.Error && r.Loop == null
                && r.Message.StartsWith("Tree break") && r.Hint?.StartsWith("Tree break") == true
                && r.Outcome == Ts1ResetOutcome && treeBreakPrimitives is >= 1 and < 10
                && First("breakpoint", VMFailureKind.InfiniteLoop) == null);
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "tree break without dialog",
            Expected = "no exception dialog, the cooldown still set (600) for temporary threads, and the object not deleted",
            Observed = $"dialogs={treeBreakDialogs}, cooldown={treeBreakCooldown}, dead={treeBreakDead}",
            Passed = treeBreakDialogs == 0 && treeBreakCooldown == 30 * 20 && !treeBreakDead,
        });
        var notTakenReports = received.Count(r => r.Frames.Any(f => f.Routine == Prefix + "breakpoint not taken"));
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "breakpoint not taken",
            Expected = $"a zero condition goes on true (Temps[0] = {NotTakenMarker}) with no report",
            Observed = $"Temps[0]={notTakenTemp}, reports={notTakenReports}",
            Passed = notTakenTemp == NotTakenMarker && notTakenReports == 0,
        });
        // FS-11 (P-05): in TS1 these are object errors with the original's codes, no longer warnings.
        Check("missing routine", $"SimAntics error 1102 naming routine 0x{MissingRoutineOpcode:X4}, object reset",
            CodeReport("missing routine"), r => HasCode(r, 1102) && r.Message.Contains($"0x{MissingRoutineOpcode:X4}") && r.Outcome == Ts1ResetOutcome);
        Check("no exit", "SimAntics error 1100 (undefined transition) for a node whose exits both lead to 'error'",
            CodeReport("no exit"), r => HasCode(r, 1100) && r.Frames.Last().Branches == "true->error false->error");
        Check("unimplemented", $"warning for opcode {UnimplementedOpcode}",
            First("unimplemented", VMFailureKind.UnimplementedPrimitive), r => r.Message.Contains($"opcode {UnimplementedOpcode}") && r.Outcome.Contains("true branch"));
        Check("readable text", "the self-loop report as text names the routine, the cycle and the hint",
            selfLoop, r => r.ToText() is var text && text.Contains(Prefix + "self loop") && text.Contains("Loop: 1 primitive(s) repeated") && text.Contains("Hint:"));
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "recovery",
            Expected = $"the object is alive and running its own code again after {RecoveryFrames} frames",
            Observed = $"dead={target.Dead}, stack={target.Thread.Stack.Count}, top={VMInstructionDescriber.RoutineName(target.Thread.Stack.LastOrDefault()?.Routine)}",
            Passed = !target.Dead && target.Thread.Stack.Count > 0 && target.Thread.Stack.All(f => !VMInstructionDescriber.RoutineName(f.Routine).StartsWith(Prefix)),
        });

        // FS-02 (TP-02).
        var repeatReports = received.Where(r => r.Frames.Any(f => f.Routine == Prefix + "repeated failure")).ToList();
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "repeated failure: object not deleted",
            Expected = "an object that fails twice within 10 ticks (first failure with cooldown 0) is reset, not deleted, and runs its own code again",
            Observed = repeatTarget == null ? repeatNote
                : $"{repeatTarget} #{repeatTarget.ObjectID}: dead after the failures={repeatDeadAfterFailures}, dead now={repeatTarget.Dead}, stack={repeatTarget.Thread.Stack.Count}",
            Passed = repeatTarget != null && !repeatDeadAfterFailures && !repeatTarget.Dead && repeatTarget.Thread.Stack.Count > 0
                && repeatTarget.Thread.Stack.All(f => !VMInstructionDescriber.RoutineName(f.Routine).StartsWith(Prefix)),
        });
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "repeated failure: no dialog",
            Expected = "no SimAntics exception dialog without the debug_objects option",
            Observed = $"dialogs={repeatDialogs}",
            Passed = repeatTarget != null && repeatDialogs == 0,
        });
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "repeated failure: two reports",
            Expected = "two error reports, neither saying the object was deleted",
            Observed = string.Join(" | ", repeatReports.Select(r => $"{r.Severity} {r.Kind}: {r.Outcome}")),
            Passed = repeatReports.Count == 2 && repeatReports.All(r => r.Severity == VMFailureSeverity.Error && !r.Outcome.Contains("deleted")),
        });
        Report.Checks.Add(new VmDiagnosticsCheck
        {
            Name = "repeated failure with debug_objects",
            Expected = "with the debug_objects option the first failure shows the dialog (one), and the object is still not deleted",
            Observed = repeatNote != "" ? repeatNote : $"dialogs={repeatDebugDialogs}, dead={repeatDeadWithDebug}",
            Passed = repeatTarget != null && repeatDebugDialogs == 1 && !repeatDeadWithDebug,
        });
        Report.SelfLoopReport = selfLoop?.ToText();
    }

    private VMFailureReport? First(string routine, VMFailureKind kind)
        => received.FirstOrDefault(r => r.Kind == kind && r.Frames.Any(f => f.Routine == Prefix + routine));

    /// <summary>The first report of a routine that carries a SimAntics error code (kind compared by name, so this compiles before FS-11).</summary>
    private VMFailureReport? CodeReport(string routine)
        => received.FirstOrDefault(r => r.Kind.ToString() == "SimAnticsError" && r.Frames.Any(f => f.Routine == Prefix + routine))
            ?? received.FirstOrDefault(r => r.Frames.Any(f => f.Routine == Prefix + routine));

    /// <summary>VMThread's outcome text in TS1 after FS-02: only the failing thread's own object is reset.</summary>
    private const string Ts1ResetOutcome = "object reset; the objects it was working with were not";

    private void Check(string name, string expected, VMFailureReport? failure, Func<VMFailureReport, bool> passes)
    {
        bool passed;
        try { passed = failure != null && passes(failure); }
        catch (Exception) { passed = false; }
        Report.Checks.Add(new VmDiagnosticsCheck { Name = name, Expected = expected, Observed = failure?.Summary() ?? "no report", Passed = passed });
    }

    private static bool InUse(VM vm, VMEntity entity) => vm.Context.ObjectQueries.Avatars.Any(a =>
        a.Thread.Queue.Any(q => q.Callee == entity) || a.Thread.Stack.Any(f => f.Callee == entity || f.StackObject == entity));

    private static ushort nextRoutineId = 0x1FF0;

    // Distinct IDs, as in real objects: failure reports are grouped by object, routine ID and node.
    private static VMRoutine Routine(string name, params VMInstruction[] nodes)
    {
        var routine = new VMRoutine { ID = nextRoutineId++, Locals = 1, Arguments = 0, Instructions = nodes, Rti = new VMFunctionRTI { Name = Prefix + name } };
        for (byte i = 0; i < nodes.Length; i++)
        {
            nodes[i].Index = i;
            nodes[i].Function = routine;
        }
        return routine;
    }

    private static VMInstruction Node(ushort opcode, VMPrimitiveOperand? operand, byte onTrue, byte onFalse)
        => new() { Opcode = opcode, Operand = operand, TruePointer = onTrue, FalsePointer = onFalse };

    private static VMExpressionOperand Expression(VMVariableScope lhs, short lhsData, VMExpressionOperator op, VMVariableScope rhs, short rhsData)
        => new() { LhsOwner = lhs, LhsData = lhsData, Operator = op, RhsOwner = rhs, RhsData = rhsData };
}

public sealed class VmDiagnosticsReport
{
    public bool Success { get; set; }
    public string? Target { get; set; }
    /// <summary>Errors the scenario caused on purpose; the session must have no others.</summary>
    public int ExpectedErrors { get; set; }
    public List<VmDiagnosticsCheck> Checks { get; } = [];
    public string? SelfLoopReport { get; set; }
    public string? Error { get; set; }
}

public sealed class VmDiagnosticsCheck
{
    public string Name { get; set; } = "";
    public string Expected { get; set; } = "";
    public string? Observed { get; set; }
    public bool Passed { get; set; }
}

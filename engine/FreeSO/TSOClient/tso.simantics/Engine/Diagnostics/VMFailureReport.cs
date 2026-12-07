using System;
using System.Linq;
using System.Text;

namespace FSO.SimAntics.Engine.Diagnostics
{
    public enum VMFailureKind
    {
        /// <summary>More than VMThread.MAX_LOOP_COUNT primitives without yielding.</summary>
        InfiniteLoop,
        /// <summary>A primitive threw an exception.</summary>
        Exception,
        /// <summary>A primitive returned Error: the thread's whole stack unwinds.</summary>
        PrimitiveError,
        /// <summary>A call to a routine that does not exist: the stack unwinds.</summary>
        MissingRoutine,
        /// <summary>A call to a routine with no nodes.</summary>
        EmptyRoutine,
        /// <summary>A branch to the "error" exit with no other exit available: the stack unwinds.</summary>
        NoExit,
        /// <summary>An opcode FreeSO does not implement: execution continues on the true branch.</summary>
        UnimplementedPrimitive,
        /// <summary>
        /// A breakpoint primitive whose condition holds: the game data marks this as "should not happen". In TS1 the
        /// object is stopped and reset, as in the original game (DF-VM-02); elsewhere execution continues on true.
        /// </summary>
        Breakpoint,
        /// <summary>
        /// A saved stack failed validation when a lot loaded (DF-SAVE-04): the object was given an empty stack and reset.
        /// </summary>
        SavedStack,
        /// <summary>
        /// TS1 only (FS-11): a SimAntics error with the original game's 16-bit code, for example 1102 for a missing
        /// routine, 1000 for a routine that cannot be entered or 1100 for an undefined transition. The object is reset.
        /// </summary>
        SimAnticsError,
        /// <summary>
        /// DF-TSK-03 (ROUTE-01 RF-01/RF-02): an object a routing frame refers to (its target, the seat it chose or a
        /// portal it planned through) was deleted, replaced or left the world mid-route. The route fails or re-plans
        /// through the normal route failure path; the Sim is not reset.
        /// </summary>
        RouteTargetLost,
        /// <summary>
        /// Dayframe safeguard, not an original error code: too many tree runs nested inside one another in C# (run tree
        /// by name destination 0 or 1, check trees, entry points run immediately). The whole nested run is abandoned at
        /// the outermost level and recovered there as any error: the object is reset, or the outermost check fails.
        /// It replaces a process crash (stack overflow); reported once per site.
        /// </summary>
        NestingLimit,
    }

    public enum VMFailureSeverity
    {
        /// <summary>The object was reset, or its call was aborted.</summary>
        Error,
        /// <summary>Execution went on, but not the way the game data intended.</summary>
        Warning,
    }

    /// <summary>Thrown at the loop limit so the handler can attach the loop trace.</summary>
    public sealed class VMInfiniteLoopException : Exception
    {
        public VMInfiniteLoopException(int limit) : base("Thread entered infinite loop! ( >" + limit + " primitives)") { }
    }

    /// <summary>
    /// Dayframe safeguard (not an original error code): thrown when a tree run would nest deeper than
    /// VMThread.MAX_NESTING_DEPTH synchronous runs. Every nested level lets it pass, so it unwinds to the outermost run,
    /// whose normal error handling recovers (VMFailureKind.NestingLimit).
    /// </summary>
    public sealed class VMNestingLimitException : Exception
    {
        public VMNestingLimitException(int limit, string refused)
            : base("Dayframe nesting limit: more than " + limit + " tree runs nested inside one another (run tree by name in a stack, check trees, entry points run immediately); refused: " + refused + ". The nested run was abandoned to avoid a stack overflow.") { }
    }

    /// <summary>
    /// Thrown by the breakpoint primitive in TS1 when its condition holds. The original game raises its "tree break"
    /// object error at that point and resets the object instead of going on (DF-VM-02).
    /// </summary>
    public sealed class VMTreeBreakException : Exception
    {
        public VMTreeBreakException(string condition) : base("Tree break: breakpoint condition " + condition + " holds") { }
    }

    /// <summary>
    /// TS1 only (FS-11): an object error with a 16-bit code, raised by the interpreter where the original game raises
    /// one. VMThread.Tick handles it like any other error in TS1: the failing thread's own object is reset, never deleted.
    /// </summary>
    public sealed class VMSimAnticsError : Exception
    {
        /// <summary>Unknown primitive opcode.</summary>
        public const short UnknownPrimitive = 5;
        /// <summary>Alter Budget (prim 25): a Parameters or Local amount index outside the frame's declared counts (C-BUDGET 2).</summary>
        public const short VariableIndexOutOfRange = 8;
        /// <summary>Invalid variable scope (e.g. > 38 or deprecated target-object scope 2/5).</summary>
        public const short BadVariableScope = 9;
        /// <summary>Generic TS1 Call (prim 1): null StackObject where required (calls 12, 13).</summary>
        public const short NullStackObject = 10;
        /// <summary>Look Towards (prim 22): Modes 2 or 3 called with null StackObject (C-LOOK 4).</summary>
        public const short LookTowardsNullTarget = 21;
        /// <summary>Special Effect (prim 35): called with null StackObject (C-FX 3).</summary>
        public const short SpecialEffectNullTarget = 23;
        /// <summary>Generic TS1 Call (prim 1): non-person caller where person required (call 15).</summary>
        public const short CallerNotPerson = 28;
        /// <summary>A routine exists but cannot be entered (no nodes, or an invalid start node).</summary>
        public const short CannotPush = 1000;
        /// <summary>Undefined transition: a branch to node 253, or a stored target 251 or 252.</summary>
        public const short UndefinedTransition = 1100;
        /// <summary>Missing node or routine: a call to a routine that does not resolve, or a node past the end.</summary>
        public const short MissingNode = 1102;
        /// <summary>
        /// FS-10: a check tree, or a tree run in a stack, yielded (a primitive asked to continue on a later tick). It
        /// cannot finish within the call, so it fails.
        /// </summary>
        public const short CheckTreeIncomplete = 1103;
        /// <summary>FS-10: run tree by name with a destination other than 0, 1 or 2.</summary>
        public const short BadCallByNameParameter = 44;
        /// <summary>M1 (SPEC-OP10 R3): the tutorial primitive (10) got an action other than 0 (begin) or 1 (end).</summary>
        public const short InvalidTutorialAction = 53;
        /// <summary>Alter Budget (prim 25): an expense category above 8 (C-BUDGET 3).</summary>
        public const short BadExpenseCategory = 56;

        public short Code { get; }

        public VMSimAnticsError(short code, string detail) : base($"SimAntics error {code} ({Describe(code)}): {detail}")
        {
            Code = code;
        }

        public static string Describe(short code)
        {
            switch (code)
            {
                case UnknownPrimitive: return "unknown primitive";
                case VariableIndexOutOfRange: return "variable index out of range";
                case BadVariableScope: return "bad variable scope";
                case NullStackObject: return "null stack object";
                case LookTowardsNullTarget: return "null look target";
                case SpecialEffectNullTarget: return "null special effect target";
                case CallerNotPerson: return "caller is not a person";
                case CannotPush: return "routine cannot be entered";
                case UndefinedTransition: return "undefined transition";
                case MissingNode: return "missing node or routine";
                case CheckTreeIncomplete: return "check tree did not finish";
                case BadCallByNameParameter: return "bad run tree by name parameter";
                case InvalidTutorialAction: return "invalid action in tutorial primitive";
                case BadExpenseCategory: return "bad expense category";
                default: return "object error";
            }
        }
    }

    /// <summary>Everything known about one SimAntics failure, built when it happens.</summary>
    public sealed class VMFailureReport
    {
        public VMFailureKind Kind { get; set; }
        /// <summary>The 16-bit SimAntics error code (TS1, FS-11), or null when the failure has none.</summary>
        public short? ErrorCode { get; set; }
        public VMFailureSeverity Severity { get; set; }
        /// <summary>What the VM did about it.</summary>
        public string Outcome { get; set; }
        public string Message { get; set; }
        /// <summary>Plain-language reading of the failure, when one applies.</summary>
        public string Hint { get; set; }
        public string ExceptionType { get; set; }
        /// <summary>First source line of the exception's stack trace.</summary>
        public string ExceptionSite { get; set; }
        /// <summary>Equal for the same kind of failure in the same code of the same object.</summary>
        public string Key { get; set; }
        public uint Tick { get; set; }
        public string SimTime { get; set; }
        public bool CheckTree { get; set; }
        public VMFailureEntity Entity { get; set; }
        public string Interaction { get; set; }
        public string[] Queue { get; set; }
        /// <summary>Bottom frame (main or the interaction) first.</summary>
        public VMFailureFrame[] Frames { get; set; }
        public short[] Temps { get; set; }
        public int[] TempXL { get; set; }
        public VMFailureLoop Loop { get; set; }

        /// <summary>One line: kind, object, and the routine and node where it happened.</summary>
        public string Summary()
        {
            var top = Frames?.LastOrDefault();
            var where = top == null ? "no stack" : $"{top.Routine} (0x{top.RoutineId:X4}) node {top.Node}";
            return $"SimAntics {Kind} ({Severity}) in {Entity?.Name ?? "?"} [{Entity?.Guid}]: {where}. {Message}";
        }

        public string ToText()
        {
            var text = new StringBuilder();
            text.AppendLine(Summary());
            text.AppendLine($"  Outcome: {Outcome}. Tick {Tick}, {SimTime}{(CheckTree ? ", inside a check tree" : "")}.");
            if (!string.IsNullOrEmpty(Hint)) text.AppendLine($"  Hint: {Hint}");
            if (Entity != null)
                text.AppendLine($"  Object: {Entity.Name} [{Entity.Guid}] id {Entity.ObjectID}{(Entity.Avatar ? " (Sim)" : "")}, tile {Entity.Position}, {Entity.Slots} slots{(Entity.Dead ? ", dead" : "")}");
            text.AppendLine($"  Interaction: {Interaction ?? "none"}{(Queue?.Length > 0 ? "; queue: " + string.Join(" | ", Queue) : "")}");
            if (ExceptionType != null && Kind == VMFailureKind.Exception) text.AppendLine($"  Exception: {ExceptionType} at {ExceptionSite}");
            text.AppendLine("  Stack, bottom first:");
            foreach (var frame in Frames ?? Array.Empty<VMFailureFrame>())
            {
                text.AppendLine($"    {frame.Depth}  {frame.Routine} (0x{frame.RoutineId:X4}) of {frame.Owner}, node {frame.Node}: {frame.Instruction}  [{frame.Branches}]");
                text.AppendLine($"       caller {frame.Caller}, callee {frame.Callee}, stack object {frame.StackObject}; args [{Join(frame.Args)}]; locals [{Join(frame.Locals)}]");
            }
            text.AppendLine($"  Temps [{Join(Temps)}]; TempXL [{Join(TempXL)}]");
            if (Loop != null)
            {
                if (Loop.Period == 0)
                    text.AppendLine($"  Loop: no sequence repeats {VMLoopTrace.MinRepetitions} times in the last {Loop.TracedSteps} primitives.");
                else
                {
                    text.AppendLine($"  Loop: {Loop.Period} primitive(s) repeated {Loop.Repetitions} times in the last {Loop.TracedSteps}:");
                    foreach (var step in Loop.Cycle)
                        text.AppendLine($"    {step.Routine} node {step.Node}: {step.Instruction} -> {step.Exit}");
                }
                text.AppendLine(Loop.Progress
                    ? "  Changed during the trace: " + string.Join("; ", Loop.Changes)
                    : "  No local, argument, stack object or temp changed during the trace: the loop makes no progress.");
            }
            return text.ToString();
        }

        private static string Join<T>(T[] values) => values == null ? "" : string.Join(",", values);
    }

    public sealed class VMFailureEntity
    {
        public string Name { get; set; }
        public short ObjectID { get; set; }
        public string Guid { get; set; }
        public bool Avatar { get; set; }
        public int Slots { get; set; }
        public string Position { get; set; }
        public bool Dead { get; set; }
    }

    public sealed class VMFailureFrame
    {
        public int Depth { get; set; }
        public string Routine { get; set; }
        public ushort RoutineId { get; set; }
        public string Owner { get; set; }
        public int Node { get; set; }
        public string Instruction { get; set; }
        public string Branches { get; set; }
        public string Caller { get; set; }
        public string Callee { get; set; }
        public string StackObject { get; set; }
        public short[] Args { get; set; }
        public short[] Locals { get; set; }
    }

    public sealed class VMFailureLoop
    {
        public int TracedSteps { get; set; }
        /// <summary>0 when no repeating sequence was found.</summary>
        public int Period { get; set; }
        public int Repetitions { get; set; }
        public VMFailureLoopStep[] Cycle { get; set; }
        public string[] Changes { get; set; }
        public bool Progress { get; set; }
    }

    public sealed class VMFailureLoopStep
    {
        public string Routine { get; set; }
        public int Node { get; set; }
        public string Instruction { get; set; }
        /// <summary>How execution left this step: true, false, call, return, or "same node".</summary>
        public string Exit { get; set; }
    }
}

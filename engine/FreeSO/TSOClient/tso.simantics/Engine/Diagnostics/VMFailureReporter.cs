using System;
using System.Collections.Generic;
using System.Linq;

namespace FSO.SimAntics.Engine.Diagnostics
{
    /// <summary>Where a failure happened, compared without allocating: warnings repeat at the same site.</summary>
    public readonly struct VMFailureSite : IEquatable<VMFailureSite>
    {
        public readonly VMFailureKind Kind;
        public readonly uint ObjectGuid;
        public readonly VMRoutine Routine;
        public readonly byte Node;

        public VMFailureSite(VMFailureKind kind, uint objectGuid, VMRoutine routine, byte node)
        {
            Kind = kind;
            ObjectGuid = objectGuid;
            Routine = routine;
            Node = node;
        }

        public bool Equals(VMFailureSite other)
            => Kind == other.Kind && ObjectGuid == other.ObjectGuid && ReferenceEquals(Routine, other.Routine) && Node == other.Node;
        public override bool Equals(object obj) => obj is VMFailureSite other && Equals(other);
        public override int GetHashCode() => (((int)Kind * 397) ^ (int)ObjectGuid) * 397 ^ ((Routine?.GetHashCode() ?? 0) + Node);
    }

    /// <summary>Builds a <see cref="VMFailureReport"/> from a thread. It only reads the thread.</summary>
    public static class VMFailureReporter
    {
        public static VMFailureSite SiteOf(VMFailureKind kind, VMEntity entity, IReadOnlyList<VMStackFrame> stack)
        {
            var top = stack != null && stack.Count > 0 ? stack[stack.Count - 1] : null;
            return new VMFailureSite(kind, entity?.Object?.OBJ?.GUID ?? 0, top?.Routine, top?.InstructionPointer ?? 0);
        }

        public static VMFailureReport Build(VMFailureKind kind, VMEntity entity, VMThread thread, string outcome,
            Exception error = null, VMLoopTrace trace = null, string message = null)
        {
            var stack = (IReadOnlyList<VMStackFrame>)thread.Stack ?? Array.Empty<VMStackFrame>();
            var report = new VMFailureReport
            {
                Kind = kind,
                // A caught exception always means the object was stopped; the warning path passes none.
                Severity = error != null || kind == VMFailureKind.InfiniteLoop || kind == VMFailureKind.Exception ? VMFailureSeverity.Error : VMFailureSeverity.Warning,
                Outcome = outcome,
                Message = message ?? error?.Message,
                ExceptionType = error?.GetType().FullName,
                ErrorCode = (error as VMSimAnticsError)?.Code,
                ExceptionSite = error == null ? null : SourceLine(error),
                Tick = Safe(() => thread.Context.VM.Scheduler.CurrentTickID),
                SimTime = Safe(() => $"{thread.Context.Clock.Hours:00}:{thread.Context.Clock.Minutes:00} day {thread.Context.Clock.DayOfMonth}"),
                CheckTree = thread.IsCheck,
                Entity = Describe(entity),
                Interaction = Safe(() => ActionLabel(thread.ActiveAction)),
                Queue = Safe(() => thread.Queue.Select(ActionLabel).ToArray()) ?? Array.Empty<string>(),
                Frames = stack.Select(Describe).ToArray(),
                Temps = (short[])thread.TempRegisters?.Clone(),
                TempXL = (int[])thread.TempXL?.Clone(),
            };

            VMLoopCycle cycle = null;
            if (trace != null)
            {
                var steps = trace.Steps();
                cycle = VMLoopTrace.FindCycle(steps);
                var changes = trace.Start?.Changes(stack, thread.TempRegisters, thread.TempXL) ?? new List<string>();
                report.Loop = new VMFailureLoop
                {
                    TracedSteps = steps.Length,
                    Period = cycle?.Steps.Length ?? 0,
                    Repetitions = cycle?.Repetitions ?? 0,
                    Cycle = cycle?.Steps.Select((step, i) => Describe(step, cycle.Steps[(i + 1) % cycle.Steps.Length])).ToArray()
                        ?? Array.Empty<VMFailureLoopStep>(),
                    Changes = changes.ToArray(),
                    Progress = changes.Count > 0,
                };
            }
            report.Key = KeyOf(kind, entity, stack, cycle);
            report.Hint = HintFor(report, cycle);
            return report;
        }

        private static string KeyOf(VMFailureKind kind, VMEntity entity, IReadOnlyList<VMStackFrame> stack, VMLoopCycle cycle)
        {
            var guid = entity?.Object?.OBJ?.GUID.ToString("X8") ?? "?";
            if (cycle != null && cycle.Steps.Length > 0)
            {
                // The limit can stop a loop at any of its steps; its lowest step names it the same way every time.
                var first = cycle.Steps.Select(s => (s.Routine?.ID ?? 0) * 256 + s.Node).Min();
                return $"{kind}|{guid}|loop {first >> 8:X4}:{first & 255}";
            }
            var top = stack.Count > 0 ? stack[stack.Count - 1] : null;
            return $"{kind}|{guid}|{top?.Routine?.ID ?? 0:X4}:{top?.InstructionPointer ?? 0}";
        }

        private static string HintFor(VMFailureReport report, VMLoopCycle cycle)
        {
            switch (report.Kind)
            {
                case VMFailureKind.InfiniteLoop:
                    if (cycle == null)
                        return "No short cycle repeats at the end of the trace: the loop may be long or nested. The stack shows where it was stopped.";
                    if (cycle.Steps.Length == 1)
                    {
                        var step = cycle.Steps[0];
                        var instruction = VMInstructionDescriber.InstructionAt(step.Routine, step.Node);
                        if (instruction?.Opcode == BreakpointOpcode)
                            return "A breakpoint node that points to itself whose condition did not stop the object, so the node repeats until the limit. In TS1 a breakpoint whose condition holds stops the object at once (tree break).";
                        if (instruction != null && instruction.Opcode >= 256 && IsEmpty(VMInstructionDescriber.ResolveCall(step.Frame, instruction.Opcode)))
                            return "A call to a routine with no nodes. VMThread does not enter it and does not move past the call, so the call repeats.";
                    }
                    return report.Loop?.Progress == true
                        ? "Values change on each pass (see the changes): this may be a long loop rather than an endless one."
                        : "Nothing changes between passes and the loop never yields: it waits for something that cannot change within one tick.";
                case VMFailureKind.Breakpoint:
                    return report.Severity == VMFailureSeverity.Error
                        ? "Tree break: the object's code reached a breakpoint whose condition holds, a point its authors marked as 'should not happen', usually after an earlier step of the routine failed. The original game stops the object here and resets it, and so does this VM in TS1 mode. The nodes before the breakpoint show what failed."
                        : "The game data marks this point as 'should not happen': an earlier step of this routine failed.";
                case VMFailureKind.UnimplementedPrimitive:
                    return "FreeSO has no implementation for this opcode and takes the true branch, which may differ from the game.";
                case VMFailureKind.MissingRoutine:
                    return "The routine is not in the object's code, its semi-global file or the global code: an expansion file may be missing, or the lookup differs from the game's.";
                case VMFailureKind.EmptyRoutine:
                    return "The routine has no nodes, so it is not entered. When the call runs from a routine node, the call repeats.";
                case VMFailureKind.NoExit:
                    return "Both exits of this node lead to 'error'.";
                case VMFailureKind.SimAnticsError:
                    return "An object error with the original game's code (TS1): 5 unknown primitive, 1000 a routine that cannot be entered, 1100 an undefined transition (node 253, 251 or 252), 1102 a missing routine or a node past the end. Only the failing object is reset.";
                case VMFailureKind.RouteTargetLost:
                    return "An object the route depends on (its target, the chosen seat or a planned door, stairs or ladder) no longer exists, was replaced by another object with the same id, or left the lot. The route fails or is planned again instead of using it; this is not a blocked path.";
                case VMFailureKind.PrimitiveError:
                    return "The primitive reported an error, usually an invalid object or argument. The whole stack unwinds and the object restarts its main routine.";
                default:
                    return null;
            }
        }

        private const ushort BreakpointOpcode = 15;

        private static bool IsEmpty(VMRoutine routine) => routine != null && (routine.Instructions == null || routine.Instructions.Length == 0);

        private static VMFailureEntity Describe(VMEntity entity)
        {
            if (entity == null) return null;
            return new VMFailureEntity
            {
                Name = Safe(entity.ToString),
                ObjectID = entity.ObjectID,
                Guid = entity.Object?.OBJ?.GUID.ToString("X8"),
                Avatar = entity is VMAvatar,
                Slots = entity.Contained?.Length ?? 0,
                Position = Safe(() => $"{entity.Position.TileX},{entity.Position.TileY},{entity.Position.Level}"),
                Dead = entity.Dead,
            };
        }

        private static VMFailureFrame Describe(VMStackFrame frame, int depth)
        {
            var node = frame.InstructionPointer;
            return new VMFailureFrame
            {
                Depth = depth,
                Routine = VMInstructionDescriber.RoutineName(frame.Routine),
                RoutineId = frame.Routine?.ID ?? 0,
                Owner = VMInstructionDescriber.ObjectLabel(frame.CodeOwner),
                Node = node,
                Instruction = Safe(() => VMInstructionDescriber.DescribeInstruction(frame, node)),
                Branches = VMInstructionDescriber.Branches(frame.Routine, node),
                Caller = EntityLabel(frame.Caller),
                Callee = EntityLabel(frame.Callee),
                StackObject = frame._StackObjectID == 0 ? "none" : $"{Safe(() => frame.StackObject?.ToString()) ?? "?"} #{frame._StackObjectID}",
                Args = (short[])frame.Args?.Clone(),
                Locals = (short[])frame.Locals?.Clone(),
            };
        }

        private static VMFailureLoopStep Describe(VMLoopStep step, VMLoopStep next) => new VMFailureLoopStep
        {
            Routine = VMInstructionDescriber.RoutineLabel(step.Routine),
            Node = step.Node,
            Instruction = Safe(() => VMInstructionDescriber.DescribeInstruction(step.Frame, step.Node)),
            Exit = ExitTaken(step, next),
        };

        /// <summary>How execution went from this step to the next one in the cycle.</summary>
        private static string ExitTaken(VMLoopStep step, VMLoopStep next)
        {
            var instruction = VMInstructionDescriber.InstructionAt(step.Routine, step.Node);
            if (instruction == null) return "?";
            var call = instruction.Opcode >= 256;
            if (step.Equals(next))
            {
                if (call) return "same node (the call was not entered)";
                if (instruction.TruePointer == step.Node) return "true (same node)";
                return instruction.FalsePointer == step.Node ? "false (same node)" : "same node";
            }
            if (!ReferenceEquals(step.Routine, next.Routine)) return call ? "call" : "return";
            var viaTrue = instruction.TruePointer == next.Node;
            var viaFalse = instruction.FalsePointer == next.Node;
            if (viaTrue && viaFalse) return "true/false";
            if (viaTrue) return "true";
            if (viaFalse) return "false";
            return call ? "after the call" : "?";
        }

        private static string ActionLabel(VMQueuedAction action)
            => action == null ? null : $"{action.Name ?? "(unnamed)"} on {EntityLabel(action.Callee)}";

        private static string EntityLabel(VMEntity entity)
            => entity == null ? "none" : $"{Safe(entity.ToString) ?? "?"} #{entity.ObjectID}";

        /// <summary>"Method (File.cs:line N)" from the first stack frame that has a source line.</summary>
        private static string SourceLine(Exception error)
        {
            var line = error.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(".cs"))?.Trim();
            if (line == null) return error.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
            var inIndex = line.IndexOf(" in ", StringComparison.Ordinal);
            if (inIndex < 0) return line;
            var method = line.Substring(0, inIndex);
            if (method.StartsWith("at ")) method = method.Substring(3);
            var path = line.Substring(inIndex + 4);
            var fileStart = Math.Max(path.LastIndexOf('\\'), path.LastIndexOf('/')) + 1;
            return $"{method} ({path.Substring(fileStart)})";
        }

        private static T Safe<T>(Func<T> read)
        {
            try
            {
                return read();
            }
            catch (Exception)
            {
                return default;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace FSO.SimAntics.Engine.Diagnostics
{
    /// <summary>
    /// One primitive about to run. Two steps are the same step when routine and node match:
    /// each iteration that calls a subroutine gets a new frame for the same code.
    /// </summary>
    public readonly struct VMLoopStep : IEquatable<VMLoopStep>
    {
        public readonly VMStackFrame Frame;
        public readonly VMRoutine Routine;
        public readonly byte Node;

        public VMLoopStep(VMStackFrame frame, VMRoutine routine, byte node)
        {
            Frame = frame;
            Routine = routine;
            Node = node;
        }

        public bool Equals(VMLoopStep other) => ReferenceEquals(Routine, other.Routine) && Node == other.Node;
        public override bool Equals(object obj) => obj is VMLoopStep other && Equals(other);
        public override int GetHashCode() => ((Routine?.GetHashCode() ?? 0) * 397) ^ Node;
    }

    /// <summary>The repeating part of a trace: one period, ending with the step that was about to run.</summary>
    public sealed class VMLoopCycle
    {
        public VMLoopStep[] Steps;
        /// <summary>Whole periods found at the end of the trace.</summary>
        public int Repetitions;
    }

    /// <summary>
    /// The last primitives a thread ran before the infinite-loop limit. Recording starts
    /// <see cref="Capacity"/> primitives before the limit, so normal execution pays one comparison.
    /// </summary>
    public sealed class VMLoopTrace
    {
        public const int Capacity = 512;
        /// <summary>A sequence must repeat this many times at the end of the trace to count as the loop.</summary>
        public const int MinRepetitions = 3;

        private readonly VMLoopStep[] Ring = new VMLoopStep[Capacity];
        private int Count;
        private int Next;

        /// <summary>Thread state when recording started.</summary>
        public VMLoopSnapshot Start { get; private set; }

        public void Begin(VMLoopSnapshot start)
        {
            Count = 0;
            Next = 0;
            Start = start;
        }

        public void Record(VMStackFrame frame)
        {
            Ring[Next] = new VMLoopStep(frame, frame.Routine, frame.InstructionPointer);
            Next = (Next + 1) % Capacity;
            if (Count < Capacity) Count++;
        }

        /// <summary>Recorded steps, oldest first.</summary>
        public VMLoopStep[] Steps()
        {
            var result = new VMLoopStep[Count];
            var first = (Next - Count + Capacity) % Capacity;
            for (int i = 0; i < Count; i++) result[i] = Ring[(first + i) % Capacity];
            return result;
        }

        /// <summary>
        /// The shortest period that repeats at least <see cref="MinRepetitions"/> times at the end of
        /// <paramref name="steps"/>, or null when the trace ends without such a cycle.
        /// </summary>
        public static VMLoopCycle FindCycle(IReadOnlyList<VMLoopStep> steps)
        {
            var count = steps.Count;
            for (int period = 1; period * MinRepetitions <= count; period++)
            {
                var start = count - (MinRepetitions - 1) * period;
                if (!IsPeriodicFrom(steps, period, start)) continue;
                while (start - 1 - period >= 0 && steps[start - 1].Equals(steps[start - 1 - period])) start--;
                var periodicLength = count - (start - period);
                var cycle = new VMLoopStep[period];
                for (int i = 0; i < period; i++) cycle[i] = steps[count - period + i];
                return new VMLoopCycle { Steps = cycle, Repetitions = periodicLength / period };
            }
            return null;
        }

        private static bool IsPeriodicFrom(IReadOnlyList<VMLoopStep> steps, int period, int from)
        {
            for (int i = from; i < steps.Count; i++)
                if (!steps[i].Equals(steps[i - period])) return false;
            return true;
        }
    }

    /// <summary>
    /// Locals, arguments, stack objects and temps when a trace starts. Compared at the limit, it
    /// separates a loop that changes nothing from one that is only long.
    /// </summary>
    public sealed class VMLoopSnapshot
    {
        private const int MaxChanges = 24;

        private readonly VMStackFrame[] Frames;
        private readonly short[][] Locals;
        private readonly short[][] Args;
        private readonly short[] StackObjects;
        private readonly short[] Temps;
        private readonly int[] TempXL;

        private VMLoopSnapshot(VMStackFrame[] frames, short[] temps, int[] tempXL)
        {
            Frames = frames;
            Locals = frames.Select(f => (short[])f.Locals?.Clone()).ToArray();
            Args = frames.Select(f => (short[])f.Args?.Clone()).ToArray();
            StackObjects = frames.Select(f => f._StackObjectID).ToArray();
            Temps = (short[])temps?.Clone();
            TempXL = (int[])tempXL?.Clone();
        }

        public static VMLoopSnapshot Capture(IReadOnlyList<VMStackFrame> stack, short[] temps, int[] tempXL)
            => new VMLoopSnapshot(stack.ToArray(), temps, tempXL);

        /// <summary>Values that differ now, as "where[index]: before -> after". Frames that returned are skipped.</summary>
        public List<string> Changes(IReadOnlyList<VMStackFrame> stack, short[] temps, int[] tempXL)
        {
            var changes = new List<string>();
            for (int i = 0; i < Frames.Length; i++)
            {
                var depth = IndexOf(stack, Frames[i]);
                if (depth < 0) continue;
                var where = $"frame {depth} ({VMInstructionDescriber.RoutineName(Frames[i].Routine)})";
                Compare(changes, where + " Local", Locals[i], Frames[i].Locals);
                Compare(changes, where + " Arg", Args[i], Frames[i].Args);
                if (StackObjects[i] != Frames[i]._StackObjectID && changes.Count < MaxChanges)
                    changes.Add($"{where} StackObject: {StackObjects[i]} -> {Frames[i]._StackObjectID}");
            }
            Compare(changes, "Temp", Temps, temps);
            Compare(changes, "TempXL", TempXL, tempXL);
            return changes;
        }

        private static int IndexOf(IReadOnlyList<VMStackFrame> stack, VMStackFrame frame)
        {
            for (int i = 0; i < stack.Count; i++)
                if (ReferenceEquals(stack[i], frame)) return i;
            return -1;
        }

        private static void Compare<T>(List<string> changes, string where, T[] before, T[] after) where T : IEquatable<T>
        {
            if (before == null || after == null) return;
            for (int i = 0; i < Math.Min(before.Length, after.Length) && changes.Count < MaxChanges; i++)
                if (!before[i].Equals(after[i])) changes.Add($"{where}[{i}]: {before[i]} -> {after[i]}");
        }
    }
}

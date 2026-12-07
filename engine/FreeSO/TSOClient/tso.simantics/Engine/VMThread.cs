//#define THROW_SIMANTICS
#if !Server
    #define IDE_COMPAT
#endif

using System;
using System.Collections.Generic;
using System.Linq;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.Model;
using FSO.SimAntics.Marshals.Threads;
using FSO.SimAntics.Model.TSOPlatform;
using FSO.SimAntics.NetPlay.EODs.Model;
using FSO.SimAntics.Engine.Diagnostics;
using System.Threading;

namespace FSO.SimAntics.Engine
{
    /// <summary>
    /// Handles instruction execution
    /// </summary>
    /// <summary>Measurement record of the TS1 queue (VMThread.TS1PushTrace). Kinds: push, start, popfail, slot4, runimm, notify.</summary>
    public sealed class VMPushTraceEvent
    {
        public string Kind;
        public string Detail;
        public VMThread Thread;
        public VMEntity Owner;
        public VMQueuedAction Action;
        public VMEntity Caller;
        public bool ActionTree;
        public bool Inherited;
        public byte OperandFlags;
        public short[] QueuedBefore;
        public VMQueuedAction[] QueuedBeforeEntries;
        public bool[] QueuedBeforeLive;
        public short ExpectedPriority;
        public int QueuedDead;
        public int Slot4Delta;
    }

    public class VMThread
    {
        public static int MAX_USER_ACTIONS = 20;
        /// <summary>Measurement hook for the TS1 queue (null in normal runs; LotSweep DAYFRAME_PUSH_CHECK).</summary>
        public static Action<VMPushTraceEvent> TS1PushTrace;
        /// <summary>Counts every queue-skipped (entry point 4) call made by the TS1 queue code.</summary>
        public static int TS1Slot4Calls;
        private void TracePush(string kind, VMQueuedAction action, string detail = null)
        {
            var trace = TS1PushTrace;
            if (trace == null || !Context.VM.TS1) return;
            trace(new VMPushTraceEvent { Kind = kind, Detail = detail, Thread = this, Owner = Entity, Action = action });
        }
        // Expose recovered interpreter failures to diagnostics without suppressing the original dialog/reset.
        public static event Action<VMEntity, Exception> SimulationException;
        /// <summary>
        /// Every failure the interpreter detects, with the stack, the loop cycle and a hint (Engine/Diagnostics).
        /// Warnings are reported once per site per process; errors every time.
        /// </summary>
        public static event Action<VMFailureReport> SimulationFailure;

        public VMContext Context;
        private VMEntity Entity;

        public VMThreadBreakMode ThreadBreak = VMThreadBreakMode.Active;
        public string ThreadBreakString;
        public int BreakFrame; //frame the last breakpoint was performed on
        public bool RoutineDirty;

        //check tree only vars
        public bool IsCheck;
        public List<VMPieMenuInteraction> ActionStrings;
        public Dictionary<int, short> MotiveAdChanges;

        public List<VMStackFrame> Stack;
        private bool ContinueExecution;

        public List<VMQueuedAction> Queue;
        public VMQueuedAction ActiveAction
        {
            get
            {
                return (ActiveQueueBlock>-1)?Queue[ActiveQueueBlock]:null;
            }
        }
        /// <summary>
        /// Set when a change to the queue or an item's priority is changed. Internal functions set this, but since you can modify the queue 
        /// from other classes MAKE SURE you set this when such a change is made. (eg. priority set from VMAvatar)
        /// </summary>
        public bool QueueDirty;

        public sbyte ActiveQueueBlock = -1; //cannot reorder items in the queue with index <= this.
        public short[] TempRegisters = new short[20];
        public int[] TempXL = new int[2];
        public VMPrimitiveExitCode LastStackExitCode = VMPrimitiveExitCode.GOTO_FALSE;

        public VMAsyncState BlockingState;
        public VMEODPluginThreadState EODConnection;
        public bool Interrupt;

        private ushort ActionUID;

        // Exception handling variables
        // Don't need to be serialized.
        public int DialogCooldown = 0;
        /// <summary>
        /// FS-02: the original game's debug_objects startup option. In TS1 the "SimAntics Exception!" dialog is shown only
        /// when it is set; without it a failing object is reset silently, as the original does. Outside TS1 the dialog is
        /// shown as before. The host sets it (Simitone: the debug_objects startup argument).
        /// </summary>
        public static bool DebugObjects = false;
        // the number of ticks that have executed so far this frame. If this exceeds the allowed max,
        // the thread resets, and a SimAntics Error pops up.
        public int TicksThisFrame = 0;
        // the maximum number of primitives a thread can execute in one frame. Tweak appropriately.

        // variables for internal scheduler
        public uint ScheduleIdleStart; // keep track of tick when we started idling for an object. must be synced!
        public uint ScheduleIdleEnd;

        /// <summary>The loop limit outside TS1. TS1 uses the per-VM limit of VM.TS1LoopLimit (FS-13).</summary>
        public static readonly int MAX_LOOP_COUNT = 500000;
        private static readonly HashSet<VMFailureSite> ReportedWarnings = new HashSet<VMFailureSite>();
        private const int MaxReportedWarnings = 4096;
        private VMLoopTrace LoopTrace;
        private VMFailureSite LastWarningSite;
        /// <summary>FS-10: in TS1 a yield in this check thread is error 1103. False for entry points run immediately.</summary>
        private bool CheckYieldFails = true;

        /// <summary>
        /// Dayframe safeguard (not an original error code), all modes: the most tree runs that may nest inside one another
        /// in C#. Each EvaluateCheck (check trees, entry points run immediately) and each RunInMyStack (run tree by name
        /// destination 0 or 1) is one level. A tree that runs itself by name, or two that call each other, used to recurse
        /// until the process died of a stack overflow, which no handler can catch. Shipped data nests at most 2 levels (about
        /// 3 with an outer check). The costliest path, create object instance -> init, overflowed a 1 MB thread at about 220
        /// levels and a 1.5 MB main thread at about 340 (IMPL-09 §6.4, §7). Settable only for probes.
        /// </summary>
        public static int MAX_NESTING_DEPTH = 16;
        /// <summary>Current nesting on this OS thread: the C# stack is per thread, and a VM's runs stay on one thread.</summary>
        [ThreadStatic] private static int NestingDepth;

        /// <summary>Counts one nested run, or throws VMNestingLimitException at the limit (the caller then runs nothing).</summary>
        private static void EnterNested(VMRoutine routine)
        {
            if (NestingDepth >= MAX_NESTING_DEPTH)
                throw new VMNestingLimitException(MAX_NESTING_DEPTH, routine == null ? "a check tree" : VMInstructionDescriber.RoutineLabel(routine));
            NestingDepth++;
        }

        public static VMPrimitiveExitCode EvaluateCheck(VMContext context, VMEntity entity, VMStackFrame initFrame)
        {
            return EvaluateCheck(context, entity, initFrame, null, null);
        }

        public static VMPrimitiveExitCode EvaluateCheck(VMContext context, VMEntity entity, VMStackFrame initFrame, VMQueuedAction action)
        {
            return EvaluateCheck(context, entity, initFrame, action, null);
        }

        public static VMPrimitiveExitCode EvaluateCheck(VMContext context, VMEntity entity, VMStackFrame initFrame, VMQueuedAction action, List<VMPieMenuInteraction> actionStrings)
        {
            return EvaluateCheck(context, entity, initFrame, action, actionStrings, true);
        }

        /// <summary>
        /// Runs an entry point immediately (init, load, placement...) on a temporary check thread, as EvaluateCheck does.
        /// FS-10: these are not check trees, so a yield here is not the TS1 error 1103; it keeps the old behaviour (a
        /// countdown such as sleep runs out inside the call). Shipped init and load trees can reach sleep.
        /// </summary>
        public static VMPrimitiveExitCode EvaluateImmediateEntryPoint(VMContext context, VMEntity entity, VMStackFrame initFrame)
        {
            return EvaluateCheck(context, entity, initFrame, null, null, false);
        }

        private static VMPrimitiveExitCode EvaluateCheck(VMContext context, VMEntity entity, VMStackFrame initFrame, VMQueuedAction action, List<VMPieMenuInteraction> actionStrings, bool yieldFails)
        {
            // Dayframe nesting safeguard: one level per check (see MAX_NESTING_DEPTH).
            EnterNested(initFrame?.Routine);
            try
            {
                return EvaluateCheckBody(context, entity, initFrame, action, actionStrings, yieldFails);
            }
            finally
            {
                NestingDepth--;
            }
        }

        private static VMPrimitiveExitCode EvaluateCheckBody(VMContext context, VMEntity entity, VMStackFrame initFrame, VMQueuedAction action, List<VMPieMenuInteraction> actionStrings, bool yieldFails)
        {
            var temp = new VMThread(context, entity, 5);
            temp.CheckYieldFails = yieldFails;
            var forceClone = !context.VM.Scheduler.RunningNow;
            //temps should only persist on check trees running within the vm tick to avoid desyncs.
            if (entity.Thread != null)
            {
                temp.TempRegisters = forceClone?(short[])entity.Thread.TempRegisters.Clone() : entity.Thread.TempRegisters;
                temp.TempXL = forceClone ? (int[])entity.Thread.TempXL.Clone() : entity.Thread.TempXL;
            }
            temp.IsCheck = true;
            temp.ActionStrings = actionStrings; //generate and place action strings in here
            temp.Push(initFrame);
            if (action != null)
            {
                temp.Queue.Add(action); //this check runs an action. We may need its interaction number, etc.
                temp.ActiveQueueBlock = 0;
            }
            while (temp.Stack.Count > 0 && temp.DialogCooldown == 0 && !temp.Entity.Dead) //keep going till we're done! idling is for losers!
            {
                temp.Tick();
                temp.ThreadBreak = VMThreadBreakMode.Active; //cannot breakpoint in check trees
            }
            if (actionStrings != null && actionStrings.Count == 0)
            {
                //add an action string containing any modified ads
                actionStrings.Add(new VMPieMenuInteraction()
                {
                    MotiveAdChanges = temp.MotiveAdChanges
                });
            }
            if (context.VM.Aborting) return VMPrimitiveExitCode.ERROR;
            return (temp.DialogCooldown > 0) ? VMPrimitiveExitCode.RETURN_FALSE : temp.LastStackExitCode;
        }

        /// <summary>
        /// Runs a routine to completion on this thread's stack, as a check. In TS1 the run has a fresh step budget
        /// against the TS1 loop limit and the thread's own counter is restored unchanged afterwards (FS-13).
        /// </summary>
        public bool RunInMyStack(VMRoutine routine, GameObject CodeOwner, short[] passVars, VMEntity stackObj)
        {
            // FS-10 (DF-VM-07): a routine that cannot be pushed fails before any state is swapped, so the caller's
            // stack, queue and check flag are never left in the temporary state (an empty tree used to leave IsCheck set
            // on a real thread, which froze the object until the lot reloaded). Not gated: it only prevents that freeze
            // and the exceptions of an empty or missing tree.
            if (routine == null)
            {
                ReportWarning(VMFailureKind.MissingRoutine, "the routine run in this stack is skipped; its caller continues",
                    "run tree by name: the routine was not found");
                return false;
            }
            if (routine.Instructions == null || routine.Instructions.Length == 0)
            {
                ReportWarning(VMFailureKind.EmptyRoutine, "the routine run in this stack is skipped; its caller continues",
                    $"{VMInstructionDescriber.RoutineLabel(routine)} has no nodes");
                return false;
            }

            // FS-10: every behaviour change below is TS1 only. In TSO mode the body keeps the old behaviour (empty
            // queue with the caller's block index, unconditional sentinel removal, the shared counter zeroed at its limit,
            // the last exit code as the result); only the state restore in the finally block applies there too.
            var ts1 = Context.VM.TS1;
            var OldStack = Stack;
            var OldQueue = Queue;
            var OldCheck = IsCheck;
            var OldQueueBlock = ActiveQueueBlock;
            var OldTicks = TicksThisFrame;
            var OldContinue = ContinueExecution;
            var OldYieldFails = CheckYieldFails;
            // Dayframe return chain (see Pop): the inner run keeps its own chain, so a return made inside it is never
            // handed to a chain of the caller's stack. No step of a chain runs a tree today; this keeps it that way.
            var OldPopChain = (PopChainActive, PopPending, PopPendingResult, PopChainFromMove);
            var failed = false;
            var result = VMPrimitiveExitCode.GOTO_FALSE;

            // Dayframe nesting safeguard (all modes): one level per run in a stack. At the limit nothing is swapped and
            // the exception unwinds to the outermost run (see MAX_NESTING_DEPTH).
            EnterNested(routine);
            try
            {
                // The caller's top frame, when there is one, is a sentinel below the new tree: it supplies the caller and
                // stack object and is removed again before the tree runs.
                var sentinel = OldStack.Count > 0;
                var prevFrame = sentinel ? OldStack[OldStack.Count - 1] : new VMStackFrame() { Caller = Entity, Callee = Entity };
                Stack = sentinel ? new List<VMStackFrame>() { prevFrame } : new List<VMStackFrame>();

                if (ts1 && OldQueueBlock >= 0 && OldQueueBlock < OldQueue.Count)
                {
                    // TS1, Dayframe choice: the inner tree sees the caller's active interaction (and nothing behind it),
                    // so a primitive reading the active action does not index an empty queue.
                    Queue = new List<VMQueuedAction>() { OldQueue[OldQueueBlock] };
                    ActiveQueueBlock = 0;
                }
                else
                {
                    Queue = new List<VMQueuedAction>();
                    if (ts1) ActiveQueueBlock = -1;
                }
                IsCheck = true;
                PopChainActive = false; PopPending = false; PopChainFromMove = false;
                // A tree run in a stack is a check even inside an entry point run immediately: a yield is 1103 (TS1).
                CheckYieldFails = true;
                // TS1: fresh budget for the inner run; the caller's counter is restored in the finally block (FS-13).
                if (ts1) TicksThisFrame = 0;

                if (!ts1)
                {
                    // TSO: as before, except that an exception here now leaves the thread restored (finally block). The
                    // Count check only avoids an ArgumentOutOfRangeException on an empty list.
                    ExecuteSubRoutine(prevFrame, routine, CodeOwner, new VMSubRoutineOperand(passVars));
                    if (Stack.Count > 0) Stack.RemoveAt(0);
                    if (Stack.Count == 0) return false; //bhav was invalid/empty
                }

                try
                {
                    if (ts1)
                    {
                        ExecuteSubRoutine(prevFrame, routine, CodeOwner, new VMSubRoutineOperand(passVars));
                        if (sentinel && Stack.Count > 0 && Stack[0] == prevFrame) Stack.RemoveAt(0);
                    }
                    if (Stack.Count == 0)
                    {
                        failed = true; //bhav was invalid/empty
                    }
                    else
                    {
                        var frame = Stack[Stack.Count - 1];
                        frame.Callee = stackObj;
                        frame.StackObject = stackObj;

                        while (Stack.Count > 0)
                        {
                            // Same limit as Tick: without it an endless routine here froze the whole game. In TS1 the run
                            // has its own counter against the TS1 limit (FS-13); the caller's counter is restored unchanged.
                            var loopLimit = LoopLimit;
                            if (TicksThisFrame++ > loopLimit)
                            {
                                if (!ts1) TicksThisFrame = 0;
                                throw new VMInfiniteLoopException(loopLimit);
                            }
                            if (TicksThisFrame > loopLimit - VMLoopTrace.Capacity) TraceLoopStep(loopLimit - VMLoopTrace.Capacity);
                            NextInstruction();
                        }
                        result = LastStackExitCode;
                    }
                }
                // Dayframe nesting safeguard: a nested level never catches the nesting limit (a filter, not a rethrow: a
                // rethrow from each level's handler would stack one exception dispatch per level on the deep stack). The
                // finally blocks still restore this thread while it unwinds.
                catch (Exception e) when (!(e is VMNestingLimitException))
                {
                    if (e is ThreadAbortException) throw e;
                    //we need to catch these so that the parent can be restored.
                    failed = true;
                    ReportCaught(e, RunInStackOutcome(e, ts1));
                }
            }
            finally
            {
                NestingDepth--;
                //copy child stack things to parent stack
                Stack = OldStack;
                Queue = OldQueue;
                IsCheck = OldCheck;
                ActiveQueueBlock = OldQueueBlock;
                ContinueExecution = OldContinue;
                CheckYieldFails = OldYieldFails;
                (PopChainActive, PopPending, PopPendingResult, PopChainFromMove) = OldPopChain;
                // TS1 (FS-13): as the original, the caller's counter is restored unchanged; the inner steps are not
                // charged to it (the FS-10 divergence is removed now that the loop limit is the original's).
                if (ts1) TicksThisFrame = OldTicks;
            }

            if (!ts1) return LastStackExitCode == VMPrimitiveExitCode.RETURN_TRUE;
            return !failed && result == VMPrimitiveExitCode.RETURN_TRUE;
        }

        /// <summary>The outcome text of an error caught in RunInMyStack.</summary>
        private static string RunInStackOutcome(Exception e, bool ts1)
        {
            return "the routine run in this stack was abandoned; its caller continues";
        }

        /// <summary>
        /// Reports an exception caught in a check tree or a run-in-stack. In TS1 a check tree that yields (1103) is a
        /// warning, reported once per site: pie menus and autonomy evaluate the same checks over and over.
        /// </summary>
        /// <returns>False when the failure must not raise SimulationException: a 1103 warning, or a nesting-limit error
        /// already reported at this site.</returns>
        private bool ReportCaught(Exception e, string outcome)
        {
            if (IsCheck && Context.VM.TS1 && e is VMSimAnticsError simError && simError.Code == VMSimAnticsError.CheckTreeIncomplete)
            {
                var listeners = SimulationFailure;
                if (listeners == null || !FirstWarningAtSite(VMFailureKind.SimAnticsError)) return false;
                Publish(listeners, VMFailureKind.SimAnticsError, outcome, e, null, null, VMFailureSeverity.Warning);
                return false;
            }
            if (e is VMNestingLimitException)
            {
                // Dayframe safeguard: an error, but reported once per site; the recovery itself runs every time.
                if (!FirstWarningAtSite(VMFailureKind.NestingLimit)) return false;
                var listeners = SimulationFailure;
                if (listeners != null) Publish(listeners, VMFailureKind.NestingLimit, outcome, e, null, null, VMFailureSeverity.Error);
                return true;
            }
            ReportFailure(KindOf(e), e, outcome);
            return true;
        }

        private static bool IsYield(VMPrimitiveExitCode result)
        {
            return result == VMPrimitiveExitCode.CONTINUE_NEXT_TICK || result == VMPrimitiveExitCode.CONTINUE_FUTURE_TICK
                || result == VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK || result == VMPrimitiveExitCode.GOTO_FALSE_NEXT_TICK;
        }

        public VMThread(VMContext context, VMEntity entity, int stackSize)
        {
            this.Context = context;
            this.Entity = entity;

            this.Stack = new List<VMStackFrame>(stackSize);
            this.Queue = new List<VMQueuedAction>();
        }

        /// <summary>
        /// Checks to see if it can push an interaction, and pushes it.
        /// Returns true on success, false on failure.
        /// </summary>
        public bool AttemptPush()
        {
            int priorityCompare = ((VMAvatar)Entity).GetPersonData(VMPersonDataVariable.Priority);
            if (priorityCompare <= 2) priorityCompare -= 1; //autonomous interactions fall through to other ones
            QueueDirty = true;
            while (Queue.Count > ActiveQueueBlock+1)
            {
                var item = Queue[ActiveQueueBlock+1];
                // TS1 (PUSH-F5, SPEC-PUSH-01 4.2/4.3): an idle Sim pops its head entry whatever the priority (negative and zero included); a Sim
                // running an interaction pops only a head-pushed entry or one whose priority is above the running one (equal does not interrupt).
                if (Context.VM.TS1) { if (!TS1MayPop(item)) return false; }
                else if (item.Priority <= priorityCompare) return false;
                if (item.NotifyIdle) Entity.SetFlag(VMEntityFlags.InteractionCanceled, item.NotifyIdle);
                if (IsCheck || ((item.Mode != VMQueueMode.ParentIdle || !Entity.GetFlag(VMEntityFlags.InteractionCanceled)) && CheckAction(item) != null))
                {
                    Entity.SetFlag(VMEntityFlags.InteractionCanceled, false);
                    if (!ExecuteAction(item))
                    {
                        if (!Context.VM.TS1) return false;
                        // TS1 (PUSH-F8, SPEC-PUSH-01 3.3): the start failed (virtual call [vtbl+0x34]): same as a failed check: priority back to the
                        // interaction we stay in, entry discarded, entry point 4 of the target.
                        ((VMAvatar)Entity).SetPersonData(VMPersonDataVariable.Priority, (ActiveQueueBlock > -1) ? Queue[ActiveQueueBlock].Priority : (short)0);
                        TracePush("popfail", item, "start");
                        Queue.Remove(item);
                        TS1PopSlot4(item);
                        continue;
                    }
                    if (!IsCheck) TracePush("start", item);
                    ActiveQueueBlock++;
                    return true;
                }
                else
                {
                    TracePush("popfail", item);
                    Queue.RemoveAt(ActiveQueueBlock + 1); //keep going.
                    TS1PopSlot4(item);
                }
            }
            return false;
        }

        /// <summary>TS1 pop test of the head entry (PUSH-F5): see AttemptPush. The autonomous level counts one lower, as in EvaluateQueuePriorities.</summary>
        private bool TS1MayPop(VMQueuedAction item)
        {
            if (ActiveQueueBlock < 0 || (item.Flags & TTABFlags.FSOPushHead) != 0) return true;
            int current = ((VMAvatar)Entity).GetPersonData(VMPersonDataVariable.Priority);
            if (current == (int)VMQueuePriority.Autonomous) current -= 1;
            return item.Priority > current;
        }

        /// <summary>
        /// TS1 (PUSH-D2, SPEC-PUSH-01 3.3, batch2 A-PUSH-5 3): an entry that fails the gates, the check tree or the start when it is popped is
        /// discarded after its target runs entry point 4 (queue skipped) with this Sim as stack object. Run-immediate entries (3.2: no slot 4),
        /// the FreeSO-only queue modes and dead targets do not take part. The entry is out of the queue before the call.
        /// </summary>
        private void TS1PopSlot4(VMQueuedAction item)
        {
            if (Context.VM.TS1 && item.Mode == VMQueueMode.Normal && (item.Flags & TTABFlags.RunImmediately) == 0 && item.Callee != null && !item.Callee.Dead)
            {
                TS1Slot4Calls++;
                TracePush("slot4", item, "pop");
                item.Callee.ExecuteEntryPoint(4, Context, true, Entity);
            }
        }

        /// <summary>TS1 (SPEC-PUSH-01 2.2, batch2 A-PUSH-3 row 2, 0x45d3e5..0x45d467): saved PersonData[Priority] across active Run-Immediate frames.</summary>
        private readonly Stack<short> TS1RunImmediateSavedPriorities = new Stack<short>();

        public void TryRunImmediately()
        {
            //check if we have a run immediately interaction, and inject it if we do.#
            while (true)
            {
                var ind = Queue.FindIndex(x => (x.Flags & TTABFlags.RunImmediately) > 0);
                if ((ind > ActiveQueueBlock || (!(Stack.Count > 0 && Stack.LastOrDefault().ActionTree) && ind > -1)))
                {
                    //not already running (if no action we are still not running if we're queue[0], so go for it)
                    //swap current item with ind.
                    var temp = Queue[ind];
                    Queue.RemoveAt(ind);
                    var runImmediateOk = CheckAction(temp) != null;
                    TracePush("runimm", temp, runImmediateOk ? "ok" : "fail");
                    if (runImmediateOk)
                    {
                        Queue.Insert(ActiveQueueBlock+1, temp);
                        var frame = temp.ToStackFrame(Entity);
                        frame.SpecialResult = VMSpecialResult.Interaction;
                        Push(frame);
                        ActiveQueueBlock++; //both the run immediately interaction and the active interaction must be protected.
                        if (Context.VM.TS1 && Entity is VMAvatar runImmAvatar)
                        {
                            TS1RunImmediateSavedPriorities.Push(runImmAvatar.GetPersonData(VMPersonDataVariable.Priority));
                            runImmAvatar.SetPersonData(VMPersonDataVariable.Priority, temp.Priority);
                        }
                        break;
                    }
                } else
                {
                    break;
                }
            }
        }

        private void EndCurrentInteraction()
        {
            QueueDirty = true;
            var interaction = Queue[ActiveQueueBlock];
            bool ts1RunImm = Context.VM.TS1 && (interaction.Flags & TTABFlags.RunImmediately) != 0;
            //clear "interaction cancelled" since we are leaving the interaction (keep it on the underlying active action when popping a TS1 Run-Immediate frame)
            if (interaction.Mode != VMQueueMode.ParentIdle && !(ts1RunImm && ActiveQueueBlock > 0))
                Entity.SetFlag(VMEntityFlags.InteractionCanceled, false);
            if (interaction.Callback != null) interaction.Callback.Run(Entity);
            if (Queue.Count > 0) Queue.RemoveAt(ActiveQueueBlock);
            if (Entity is VMAvatar && !IsCheck && ActiveQueueBlock == 0)
            {
                //some things are reset when an interaction ends
                //motive deltas reset between interactions
                if (!ts1RunImm)
                {
                    ((VMAvatar)Entity).SetPersonData(VMPersonDataVariable.NonInterruptable, 0); //verified in ts1
                    ((VMAvatar)Entity).ClearMotiveChanges();
                }
            }
            ContinueExecution = true; //continue where the Allow Push idle left off
            ActiveQueueBlock--;
            //update priority with the priority of the interaction we are going back to (or 0)
            short restoredPrio;
            if (ts1RunImm && TS1RunImmediateSavedPriorities.Count > 0)
            {
                short saved = TS1RunImmediateSavedPriorities.Pop();
                restoredPrio = (ActiveQueueBlock > -1 && (Queue[ActiveQueueBlock].Flags & TTABFlags.FSOCanceledTS1) != 0) ? (short)0 : saved;
            }
            else
            {
                restoredPrio = (ActiveQueueBlock > -1)
                    ? ((Context.VM.TS1 && (Queue[ActiveQueueBlock].Flags & TTABFlags.FSOCanceledTS1) != 0) ? (short)0 : Queue[ActiveQueueBlock].Priority)
                    : (short)0;
            }
            ((VMAvatar)Entity).SetPersonData(VMPersonDataVariable.Priority, restoredPrio);
            EvaluateQueuePriorities();
        }

        /// <summary>Dayframe measurement aid (TS1 only, set by probes): called with the thread, its owner and the top frame before each step.</summary>
        public static Action<VMThread, VMEntity, VMStackFrame> TS1ExecTrace;

        /// <summary>Dayframe measurement aid (TS1 only, set by probes): called by every TS1UnwindForDeletedObject that passes the re-entrancy guard, with the thread, the target (null = full reset) and whether the full unwind runs.</summary>
        public static Action<VMThread, VMEntity, bool> TS1UnwindTrace;

        /// <summary>Re-entrancy guard of TS1UnwindForDeletedObject (bit 0x800 of the flags of the Sim at 0x45e910..0x45e92e, cleared at 0x45ee45).</summary>
        private bool TS1UnwindActive;

        /// <summary>The record of the callee vector a frame stands for: the object a cross-object tree was pushed on by name (Run Tree By Name, destination 2), else its Callee.</summary>
        private static VMEntity TS1RecordOf(VMStackFrame f)
        {
            return f.TS1RecordCallee ?? f.Callee;
        }

        /// <summary>The interaction frames of the stack (index) paired with the queue entry each one runs (Queue[0..ActiveQueueBlock], in order; null when out of step).</summary>
        private List<KeyValuePair<int, VMQueuedAction>> TS1InteractionFrames()
        {
            var list = new List<KeyValuePair<int, VMQueuedAction>>();
            int n = 0;
            for (int i = 0; i < Stack.Count; i++)
            {
                if (Stack[i].SpecialResult != VMSpecialResult.Interaction) continue;
                list.Add(new KeyValuePair<int, VMQueuedAction>(i, (n <= ActiveQueueBlock && n < Queue.Count) ? Queue[n] : null));
                n++;
            }
            return list;
        }

        /// <summary>TS1 (batch6 SOCIAL-01 B1.3, 0x4750ba): top stack frame, or the frame right below the first active run-immediate interaction frame (null if stack is empty or run-immediate is at the bottom).</summary>
        public VMStackFrame TS1NotifyTarget()
        {
            if (Stack.Count == 0) return null;
            foreach (var p in TS1InteractionFrames())
            {
                if (p.Value != null && (p.Value.Flags & TTABFlags.RunImmediately) != 0)
                    return (p.Key > 0) ? Stack[p.Key - 1] : null;
            }
            return Stack[Stack.Count - 1];
        }

        /// <summary>
        /// TS1 callee vector (docs batch4 FIRE-and-callee 2.1, the records {callee, depth} at [person+0xb00]) as this port models it: the
        /// indexes of the stack frames that were pushed on this Sim through 0x45e707 (interaction pushes, Run Functional Tree, Run Tree By
        /// Name destination 2). A frame is such a record when its record object is not the Sim itself and it is an interaction frame
        /// (SpecialResult Interaction), a frame marked by Run Tree By Name (TS1RecordCallee), or its Callee differs from the frame below (a
        /// subroutine, a routing frame and a direct-control frame inherit the Callee of the frame that made them, so they are never records).
        /// Run-immediate interactions are not records (2.3: they run on sentinel frames that bypass 0x45e707 and finish inside one tick; the
        /// port parks them across ticks, see TS1CompleteRunImmediate); check, cleanup and cancel trees run on a thread of their own
        /// (EvaluateImmediateEntryPoint) and never reach this stack. The frame index is the record's depth: popping down to it is the
        /// original's pop to stack_depth - 1.
        /// </summary>
        private List<int> TS1CalleeRecords()
        {
            var records = new List<int>();
            var runImmediate = new HashSet<int>();
            foreach (var p in TS1InteractionFrames())
                if (p.Value != null && (p.Value.Flags & TTABFlags.RunImmediately) != 0) runImmediate.Add(p.Key);
            for (int i = 0; i < Stack.Count; i++)
            {
                var f = Stack[i];
                var record = TS1RecordOf(f);
                if (record == null || record == Entity || runImmediate.Contains(i)) continue;
                if (f.SpecialResult == VMSpecialResult.Interaction || f.TS1RecordCallee != null || i == 0 || Stack[i - 1].Callee != f.Callee) records.Add(i);
            }
            return records;
        }

        /// <summary>
        /// TS1 per-person cleanup that the teardown of a deleted object runs on every Sim and pet (0x444346 -> cXPerson 0x45e8fd; docs batch4
        /// VERIFY-remove-unwind V1-V3 and FIRE-and-callee 2.6-2.8; patch 0069 replaces the stack-object predicate of 0067, which the
        /// verification proved wrong). A null target is the full reset of the Sim (0x440f2b calls it on a deleted Sim, and the cascade below
        /// on a popped Sim callee).
        /// Full unwind iff target is null, or target is the Callee of a record of the callee vector (TS1CalleeRecords), or target is the
        /// active interaction's icon/secondary object (the active queue entry's IconOwner, which defaults to its Callee). The Stack Object
        /// of the frames is never read: a Sim whose only reference is a Stack Object is not unwound.
        /// The full unwind drains the vector from the last record (pops the frames down to its depth, drops the interactions they ran, then,
        /// unless the target was deleted with CleanupAll, unwinds the other Sims that hold the popped callee and fully resets a popped Sim
        /// callee), resets the animator, drops what is left (frames and active interactions), detaches and re-places a contained Sim, and
        /// returns it to its Main tree after Cleanup (OBJf 3), with the person data the original zeroes and the priority, NonInterruptable
        /// flag and motive changes of a blank interaction. It does not go through EndCurrentInteraction (no callbacks, no queue
        /// re-evaluation, no ContinueExecution: the original has no such steps). For a target other than null the queue is then filtered in
        /// FIFO order: only the entries whose Callee or IconOwner is the target go, each running entry point 4 (Cancel) of its callee; a null
        /// target cancels every entry. While the unwinding runs, a Remove Object Instance made by a Cleanup or Cancel tree is queued for the
        /// post-tick drain (VMScheduler.TS1DeferRemoveDepth, 0x442db0), so the guard never drops the unwinding of another object. Not ported
        /// (no counterpart or no extracted rule): the slot reservations, the route list entries naming a Sim target, the archived
        /// interaction, the re-placement of a Sim that is off the lot but not contained, and the NULL cleanup of a popped non-person callee.
        /// </summary>
        public void TS1UnwindForDeletedObject(VMEntity target)
        {
            var avatar = Entity as VMAvatar;
            if (avatar == null || Entity == target || TS1UnwindActive) return;
            var scheduler = Context.VM.Scheduler;
            TS1UnwindActive = true;
            scheduler.TS1DeferRemoveDepth++;
            try
            {
                var records = TS1CalleeRecords();
                bool full = target == null || records.Exists(i => TS1RecordOf(Stack[i]) == target) || (ActiveAction != null && ActiveAction.IconOwner == target);
                TS1UnwindTrace?.Invoke(this, target, full);
                if (full) TS1FullUnwind(avatar, records, !(target ?? Entity).TS1CleanupAll);
                else TS1CompleteRunImmediate(target);
                var removed = new List<VMQueuedAction>();
                for (int i = ActiveQueueBlock + 1; i < Queue.Count; i++)
                {
                    var q = Queue[i];
                    if (target == null || q.Callee == target || q.IconOwner == target)
                    {
                        Queue.RemoveAt(i--);
                        removed.Add(q);
                    }
                }
                if (removed.Count > 0) QueueDirty = true;
                foreach (var q in removed) TS1CancelRemoved(q);
            }
            finally
            {
                TS1UnwindActive = false;
                scheduler.TS1DeferRemoveDepth--;
            }
        }

        /// <summary>Pops the frames from index to the top (0x475463 + 0x45e769) and drops the active interactions they ran (their queue entries, top first), without callbacks or re-evaluation.</summary>
        private void TS1PopFrames(int index)
        {
            int ended = 0;
            for (int i = index; i < Stack.Count; i++) if (Stack[i].SpecialResult == VMSpecialResult.Interaction) ended++;
            Stack.RemoveRange(index, Stack.Count - index);
            for (; ended > 0 && ActiveQueueBlock >= 0; ended--)
            {
                if (ActiveQueueBlock < Queue.Count) Queue.RemoveAt(ActiveQueueBlock);
                ActiveQueueBlock--;
            }
        }

        /// <summary>
        /// A run-immediate interaction whose Callee is the deleted object. The original runs these on sentinel frames to completion inside one
        /// tick (2.3) and a Remove Object Instance is deferred until after that tick (2.4), so a deletion never finds one on the stack; the
        /// port parks them across ticks (TryRunImmediately), so the nearest equal state is the one the original reaches by finishing the
        /// interaction first: its frames (and everything above them) are popped and its queue entry dropped, the Sim keeps what runs below.
        /// No record is involved (no cascade, no reset), exactly as the run would have ended.
        /// </summary>
        private void TS1CompleteRunImmediate(VMEntity target)
        {
            foreach (var p in TS1InteractionFrames())
            {
                var q = p.Value;
                if (q == null || (q.Flags & TTABFlags.RunImmediately) == 0 || q.Callee != target) continue;
                TS1PopFrames(p.Key);
                QueueDirty = true;
                ((VMAvatar)Entity).SetPersonData(VMPersonDataVariable.Priority, (ActiveQueueBlock > -1 && ActiveQueueBlock < Queue.Count) ? Queue[ActiveQueueBlock].Priority : (short)0);
                break;
            }
        }

        private void TS1FullUnwind(VMAvatar avatar, List<int> records, bool cascade)
        {
            QueueDirty = true;
            // drain the callee vector from its last record (0x45e980..0x45e9dd)
            for (int r = records.Count - 1; r >= 0; r--)
            {
                int index = records[r];
                if (index >= Stack.Count) continue;
                var callee = TS1RecordOf(Stack[index]);
                TS1PopFrames(index);
                if (cascade && callee != null)
                {
                    foreach (var other in new List<VMEntity>(Context.ObjectQueries.Avatars))
                        if (other != callee && !other.Dead && other.Thread != null) other.Thread.TS1UnwindForDeletedObject(callee);
                    if (callee is VMAvatar && !callee.Dead && callee.Thread != null && callee != Entity) callee.Thread.TS1UnwindForDeletedObject(null);
                }
            }
            // animator reset (0x45e9df.., batch6 SOCIAL-01 A1.3/A3.iii)
            if (avatar.Animations != null) avatar.Animations.Clear();
            avatar.TS1AnimEngaged = false;
            if (avatar.ManualCarryActive) avatar.CarryAnimationState = null;
            avatar.ManualCarryActive = false;
            avatar.SuppressCarryActive = false;
            avatar.PostureAnimationState = null;
            avatar.ManualPostureActive = false;
            avatar.LastPostureIdle = -1;
            avatar.RestoreAutomaticCarryTS1();
            // what is left of the stack and of the active interactions goes (0x474979 empties the stack, 0x45e839(blank) drops the interaction)
            TS1PopFrames(0);
            BlockingState = null;
            while (ActiveQueueBlock >= 0)
            {
                if (ActiveQueueBlock < Queue.Count) Queue.RemoveAt(ActiveQueueBlock);
                ActiveQueueBlock--;
            }
            ActiveQueueBlock = -1;
            avatar.SetFlag(VMEntityFlags.InteractionCanceled, false);
            // containment detach and re-placement (0x45ea39..0x45ebbc); a Sim that is being deleted is not re-placed
            if (avatar.Container != null)
            {
                var container = avatar.Container;
                var where = container.Position;
                var level = where == FSO.LotView.Model.LotTilePos.OUT_OF_WORLD ? (sbyte)1 : where.Level;
                avatar.PrePositionChange(Context);
                if (avatar.Container != null) avatar.Container = null;
                if (!avatar.TS1BeingDeleted)
                {
                    avatar.SetPosition(FSO.LotView.Model.LotTilePos.OUT_OF_WORLD, avatar.Direction, Context);
                    bool placed = where != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD && VMFindLocationFor.FindLocationFor(avatar, container, Context, VMPlaceRequestFlags.Default);
                    if (!placed) TS1PlaceNearLotCenter(avatar, level);
                }
            }
            // Main tree, then Cleanup (OBJf 3) on top of it, then the fields the original zeroes (0x45ebbe..0x45ec2f); unconditional, a Sim that is
            // being deleted runs them too (the object is not marked dead until its teardown has run, see VMEntity.Delete)
            if (!avatar.GhostImage) avatar.ExecuteEntryPoint(1, Context, false);
            avatar.ExecuteEntryPoint(3, Context, true);
            avatar.SetPersonData(VMPersonDataVariable.Posture, 0);
            avatar.SetPersonData(VMPersonDataVariable.WalkingUpStairs, 0);
            avatar.SetPersonData(VMPersonDataVariable.InteractionStatus, 0);
            avatar.SetValue(VMStackObjectVariable.Hidden, 0);
            avatar.SetValue(VMStackObjectVariable.RoutePrefference, 0);
            // blank interaction (0x45e839): priority 0, not NonInterruptable, no motive changes
            TS1RunImmediateSavedPriorities.Clear();
            avatar.SetPersonData(VMPersonDataVariable.Priority, 0);
            avatar.SetPersonData(VMPersonDataVariable.NonInterruptable, 0);
            avatar.SetPersonData(VMPersonDataVariable.RouteFootprintMask, 0);
            avatar.SetPersonData(VMPersonDataVariable.FootprintExtension, 0);
            avatar.ClearMotiveChanges();
        }

        /// <summary>The fallback of the re-placement of a detached Sim (0x45eae3..0x45ebb9): the nearest tile that takes it, searched outwards from the lot center.</summary>
        private bool TS1PlaceNearLotCenter(VMAvatar avatar, sbyte level)
        {
            var arch = Context.Architecture;
            int cx = arch.Width / 2, cy = arch.Height / 2, max = Math.Max(arch.Width, arch.Height);
            for (int r = 0; r <= max; r++)
                for (int x = -r; x <= r; x++)
                    for (int y = -r; y <= r; y++)
                    {
                        if (Math.Max(Math.Abs(x), Math.Abs(y)) != r) continue;
                        var pos = FSO.LotView.Model.LotTilePos.FromBigTile((short)(cx + x), (short)(cy + y), level);
                        if (avatar.SetPosition(pos, avatar.Direction, Context, VMPlaceRequestFlags.Default).Status == VMPlacementError.Success) return true;
                    }
            return false;
        }

        /// <summary>
        /// A queue entry dropped by the unwinding runs entry point 4 (Cancel) of its callee with this Sim as stack object (0x45ee5d); run-immediate
        /// entries and the FreeSO-only queue modes do not. The callee may be the object being deleted: it is not marked dead until its teardown has
        /// run (VMEntity.Delete), so the tree executes (EvaluateCheckBody stops on a dead entity).
        /// </summary>
        private void TS1CancelRemoved(VMQueuedAction item)
        {
            if (item.Mode != VMQueueMode.Normal || (item.Flags & TTABFlags.RunImmediately) != 0 || item.Callee == null || item.Callee.Dead) return;
            TS1Slot4Calls++;
            TracePush("slot4", item, "unwind");
            item.Callee.ExecuteEntryPoint(4, Context, true, Entity);
        }

        public void AbortCurrentInteraction()
        {
            //go all the way back to the stack frame that Allow Push'd us.
            var returnTo = Stack.FindLast(x => x.SpecialResult == VMSpecialResult.Interaction);
            if (returnTo != null)
            {
                var ind = Stack.IndexOf(returnTo);
                while (Stack.Count > ind)
                {
                    Stack.RemoveAt(Stack.Count-1);
                }
                EndCurrentInteraction();
            }
        }

        public void Tick(){
#if IDE_COMPAT
            if (ThreadBreak == VMThreadBreakMode.Pause) return;
            else if (ThreadBreak == VMThreadBreakMode.Reset)
            {
                Entity.Reset(Context);
                ThreadBreak = VMThreadBreakMode.Active;
            }
            else if (ThreadBreak == VMThreadBreakMode.Immediate)
            {
                Breakpoint(Stack.LastOrDefault(), "Paused."); return;
            }
#endif

            if (BlockingState != null) BlockingState.WaitTime++;
            if (DialogCooldown > 0) DialogCooldown--;
            // Dayframe nesting safeguard: the nesting at which this tick runs, 0 for the scheduler and 1 for the outermost
            // check. Read by the catch filter, which runs before any finally block has lowered the counter.
            var tickDepth = NestingDepth;
#if !THROW_SIMANTICS
            try
            {
#endif
                if (!Entity.Dead)
                {
                    if (QueueDirty)
                    {
                        EvaluateQueuePriorities();
                        TryRunImmediately();
                        QueueDirty = false;
                    }
                    if (Stack.Count == 0)
                    {
                        if (IsCheck) return; //running out of execution means check trees have ended.
                        Entity.ExecuteEntryPoint(1, Context, false);
                        if (Stack.Count == 0) return;
                    }
                    if ((!Stack.LastOrDefault().ActionTree) || (!Queue[0].Callee.Dead)) //main or our target is not dead
                    {
#if IDE_COMPAT
                        if (ThreadBreak == VMThreadBreakMode.ReturnTrue)
                        {
                            var bf = Stack[BreakFrame];
                            HandleResult(bf, bf.GetCurrentInstruction(), VMPrimitiveExitCode.RETURN_TRUE);
                            Breakpoint(Stack.LastOrDefault(), "Returned True.");
                            return;
                        }
                        if (ThreadBreak == VMThreadBreakMode.ReturnFalse)
                        {
                            var bf = Stack[BreakFrame];
                            HandleResult(bf, bf.GetCurrentInstruction(), VMPrimitiveExitCode.RETURN_TRUE);
                            Breakpoint(Stack.LastOrDefault(), "Returned False.");
                            return;
                        }
#endif
                        ContinueExecution = true;
                        while (ContinueExecution)
                        {
                            var loopLimit = LoopLimit;
                            if (TicksThisFrame++ > loopLimit)
                            {
                                TicksThisFrame = 0;
                                throw new VMInfiniteLoopException(loopLimit);
                            }
                            if (TicksThisFrame > loopLimit - VMLoopTrace.Capacity) TraceLoopStep(loopLimit - VMLoopTrace.Capacity);
                            ContinueExecution = false;
                            NextInstruction();
                        }
                    }
                    else //interaction owner is dead, rip
                    {
                        Entity.Reset(Context);
                    }
                }

#if !THROW_SIMANTICS
            }
            // Dayframe nesting safeguard: only the outermost run handles the nesting limit; a check nested inside another
            // run lets it pass (a filter, so it unwinds in one dispatch).
            catch (Exception e) when (!(e is VMNestingLimitException) || tickDepth <= 1)
            {
#if IDE_COMPAT
                if (!IsCheck && VM.SignalBreaks)
                {
                    Breakpoint(Stack.LastOrDefault(), "!"+e.Message+" "+StackTraceSimplify(e.StackTrace.Split('\n').FirstOrDefault(x => x.Contains(".cs")) ?? ""));
                    ContinueExecution = false;
                    return;
                }
#endif

                if (e is ThreadAbortException) throw e;
                // DF-VM-02: a tree break is the game data's own stop in TS1, not a fault of this VM. The original game
                // resets the object without a dialog and never deletes it for this, so neither does this handler.
                var treeBreak = e is VMTreeBreakException;
                // FS-02 (DF-VM-05): for any object error the original TS1 resets the object silently and never deletes
                // it; its dialog needs the debug_objects option. Outside TS1 nothing changes.
                var ts1 = Context.VM.TS1;
                var mayDelete = !treeBreak && !ts1;
                var showDialog = !treeBreak && (!ts1 || DebugObjects);
                // FS-10: a yielding check tree (1103) is a warning, not an object failure. A nesting-limit error raises
                // it once per site, as it is reported.
                if (ReportCaught(e, RecoveryOutcome(mayDelete)))
                    SimulationException?.Invoke(Entity, e);
                if (Stack.Count == 0) return;
                var context = Stack[Stack.Count - 1];
                bool Delete = mayDelete && ((Entity is VMGameObject) && (DialogCooldown > 30 * 20 - 10));
                if (DialogCooldown == 0)
                {
                    if (showDialog)
                    {
                        var simExcept = new VMSimanticsException(e.Message + StackTraceSimplify(e.StackTrace.Split('\n').FirstOrDefault(x => x.Contains(".cs")) ?? ""), context);
                        string exceptionStr = "A SimAntics Exception has occurred, and has been suppressed: \r\n\r\n" + simExcept.ToString() + "\r\n\r\nThe object will be reset. Please report this!";
                        VMDialogInfo info = new VMDialogInfo
                        {
                            Caller = null,
                            Icon = context.Callee,
                            Operand = new VMDialogOperand { },
                            Message = exceptionStr,
                            Title = "SimAntics Exception!"
                        };
                        Context.VM.SignalDialog(info);
                    }
                    // Set without a dialog too (a tree break, or TS1 without debug_objects): a temporary thread reads a
                    // non-zero cooldown as "failed".
                    DialogCooldown = 30 * 20;
                }

                if (!IsCheck)
                {
                    if (ts1)
                    {
                        // FS-02 (QE-3): the original resets only the object whose stack failed. The callee and the
                        // stack object (for example the object a Sim was using) keep running their own code.
                        Entity.Reset(Context);
                    }
                    else
                    {
                        context.Callee.Reset(context.VM.Context);
                        context.Caller.Reset(context.VM.Context);
                        if (Delete) Entity.Delete(true, context.VM.Context);
                    }
                } else
                {
                    Stack.Clear();
                }
            }
#endif
        }

        /// <summary>
        /// FS-13: the most primitives one run may execute before error 1101 (VMInfiniteLoopException). TS1 uses the
        /// limit of its VM (10,000 + 15 x object slots + 15 x neighbours^2, recomputed when an object is added);
        /// other modes keep MAX_LOOP_COUNT.
        /// </summary>
        private int LoopLimit
        {
            get
            {
                var vm = Context.VM;
                return vm.TS1 ? vm.TS1LoopLimit : MAX_LOOP_COUNT;
            }
        }

        /// <summary>Records the primitive about to run; called only in the last VMLoopTrace.Capacity primitives before the limit.</summary>
        private void TraceLoopStep(int loopTraceStart)
        {
            if (Stack.Count == 0) return;
            if (LoopTrace == null || TicksThisFrame == loopTraceStart + 1)
            {
                LoopTrace = LoopTrace ?? new VMLoopTrace();
                LoopTrace.Begin(VMLoopSnapshot.Capture(Stack, TempRegisters, TempXL));
            }
            LoopTrace.Record(Stack[Stack.Count - 1]);
        }

        private string RecoveryOutcome(bool mayDelete)
        {
            if (IsCheck) return "check tree stopped; the interaction counts as unavailable";
            if (Stack.Count == 0) return "nothing to recover: the stack was already empty";
            if (mayDelete && Entity is VMGameObject && DialogCooldown > 30 * 20 - 10) return "object reset and deleted: it failed again right after a previous failure";
            if (Context.VM.TS1) return "object reset; the objects it was working with were not";
            return "object and its caller reset";
        }

        private static VMFailureKind KindOf(Exception e)
        {
            if (e is VMInfiniteLoopException) return VMFailureKind.InfiniteLoop;
            if (e is VMTreeBreakException) return VMFailureKind.Breakpoint;
            if (e is VMSimAnticsError) return VMFailureKind.SimAnticsError;
            return VMFailureKind.Exception;
        }

        private void ReportFailure(VMFailureKind kind, Exception error, string outcome)
        {
            var trace = kind == VMFailureKind.InfiniteLoop ? LoopTrace : null;
            if (kind == VMFailureKind.InfiniteLoop) LoopTrace = null;
            var listeners = SimulationFailure;
            if (listeners == null) return;
            Publish(listeners, kind, outcome, error, trace, null);
        }

        /// <summary>
        /// Reports a failure the interpreter recovers from silently, once per site. The site check does not
        /// allocate, because the same failure can repeat on every primitive of a loop.
        /// </summary>
        public void ReportWarning(VMFailureKind kind, string outcome, string message)
        {
            var listeners = SimulationFailure;
            if (listeners == null) return;
            if (!FirstWarningAtSite(kind)) return;
            Publish(listeners, kind, outcome, null, null, message);
        }

        /// <summary>True the first time a warning of this kind is seen at the current site (see ReportWarning).</summary>
        private bool FirstWarningAtSite(VMFailureKind kind)
        {
            var site = VMFailureReporter.SiteOf(kind, Entity, Stack);
            if (site.Equals(LastWarningSite)) return false;
            LastWarningSite = site;
            lock (ReportedWarnings)
            {
                if (ReportedWarnings.Count >= MaxReportedWarnings || !ReportedWarnings.Add(site)) return false;
            }
            return true;
        }

        /// <summary>
        /// Reports that a saved stack was rejected when a lot loaded and the object was reset (DF-SAVE-04).
        /// One report per object: unlike ReportWarning it is not de-duplicated by site, because the stack is empty here
        /// and every object of the same kind would share one site.
        /// </summary>
        public void ReportSavedStackReset(string message)
        {
            var listeners = SimulationFailure;
            if (listeners == null) return;
            Publish(listeners, VMFailureKind.SavedStack, "Saved stack discarded; the object was reset.", null, null, message);
        }

        private void Publish(Action<VMFailureReport> listeners, VMFailureKind kind, string outcome, Exception error, VMLoopTrace trace, string message,
            VMFailureSeverity? severity = null)
        {
            VMFailureReport report;
            try
            {
                report = VMFailureReporter.Build(kind, Entity, this, outcome, error, trace, message);
                if (severity != null) report.Severity = severity.Value;
            }
            catch (Exception diagnosticError)
            {
                // A failing report must not stop the VM from recovering: send what is known.
                report = new VMFailureReport
                {
                    Kind = kind,
                    Severity = error == null ? VMFailureSeverity.Warning : VMFailureSeverity.Error,
                    Outcome = outcome,
                    Message = (message ?? error?.Message) + " (report incomplete: " + diagnosticError.Message + ")",
                };
            }
            try
            {
                listeners(report);
            }
            catch (Exception)
            {
                // Listeners are diagnostics; the VM must recover even if one of them fails.
            }
        }

        private string StackTraceSimplify(string st)
        {
            var lastSlash = st.LastIndexOf('\\');
            if (lastSlash == -1) lastSlash = st.LastIndexOf('/');
            return (lastSlash == -1) ? st : st.Substring(lastSlash+1);
        }

        private void EvaluateQueuePriorities()
        {
            EnsureDirectControlAction();
            if (ActiveQueueBlock == -1 || ActiveQueueBlock >= Queue.Count) return;
            var active = Queue[ActiveQueueBlock];
            int CurrentPriority = (int)((VMAvatar)Entity).GetPersonData(VMPersonDataVariable.Priority); 
            if (CurrentPriority == (int)VMQueuePriority.Autonomous) CurrentPriority -= 1; // allow other auto actions to interrupt us

            // HACK: TS1 pushes a "Cancel Interaction" action onto the tree to interrupt itself, as well as setting current interaction to prio 0.
            // We're simulating that by notifiying idle if priority hits 0. (implied cancel interaction queued)
            // Make sure this interaction is not *meant* to be priority 0, like tso's idle.
            // TS1 (PUSH-F1): a cancelled interaction of priority 0 (a push from an idle Sim) keeps its notification (FSOCanceledTS1).
            bool ts1 = Context.VM.TS1;
            bool nonInt = ts1 && ((VMAvatar)Entity).GetPersonData(VMPersonDataVariable.NonInterruptable) != 0;
            active.NotifyIdle = (active.Priority != 0 && CurrentPriority == 0) || (ts1 && (active.Flags & TTABFlags.FSOCanceledTS1) != 0);
            for (int i = ActiveQueueBlock + 1; i < Queue.Count; i++)
            {
                if (Queue[i].Callee == null || Queue[i].Callee.Dead)
                {
                    Queue.RemoveAt(i--); //remove interactions to dead objects (not within active queue block)
                    continue;
                }
                // SPEC-PUSH-01 4.2 / A-PUSH-4 (D5): head-pushed queue head interrupts active interaction regardless of priority when NonInterruptable == 0.
                bool headPush = ts1 && i == ActiveQueueBlock + 1 && (Queue[i].Flags & TTABFlags.FSOPushHead) != 0 && !nonInt;
                if ((int)Queue[i].Priority > CurrentPriority || headPush)// && mode != VMQueueMode.ParentIdle)
                {
                    TracePush("notify", Queue[i], ((VMAvatar)Entity).GetPersonData(VMPersonDataVariable.NonInterruptable).ToString());
                    active.NotifyIdle = true;
                    // SPEC-PUSH-01 4.2 (D6): skip InteractionCanceled while NonInterruptable (pd71) != 0.
                    if (!nonInt) Entity.SetFlag(VMEntityFlags.InteractionCanceled, true);
                }
            }
        }

        private void NextInstruction()
        {
            /** Next instruction **/
            var currentFrame = Stack.LastOrDefault();
            if (currentFrame == null) return;
            TS1ExecTrace?.Invoke(this, Entity, currentFrame);

            if (currentFrame is VMRoutingFrame) HandleResult(currentFrame, null, ((VMRoutingFrame)currentFrame).Tick());
            else if (currentFrame is VMDirectControlFrame) HandleResult(currentFrame, null, ((VMDirectControlFrame)currentFrame).Tick());
            else
            {
                // FS-11 (SCOPE-01 §3.3): in TS1 a stored target of 251 or 252 fails on the next step with 1100, and a
                // target past the end of the routine with 1102.
                if (Context.VM.TS1) CheckStoredTarget(currentFrame);
                VMInstruction instruction;
                VMPrimitiveExitCode result = currentFrame.Routine.Execute(currentFrame, out instruction);
                if (result == VMPrimitiveExitCode.ERROR)
                    ReportWarning(VMFailureKind.PrimitiveError, "the whole stack unwinds; the object restarts its main routine",
                        $"{VMInstructionDescriber.PrimitiveName(instruction.Opcode)} returned Error");
                HandleResult(currentFrame, instruction, result);
            }
        }

        public VMRoutingFrame PushNewRoutingFrame(VMStackFrame frame, bool failureTrees)
        {
            var childFrame = new VMRoutingFrame
            {
                Routine = frame.Routine,
                Caller = frame.Caller,
                Callee = frame.Callee,
                CodeOwner = frame.CodeOwner,
                StackObject = frame.StackObject,
                Thread = this,
                CallFailureTrees = failureTrees,
                ActionTree = frame.ActionTree
            };

            Stack.Add(childFrame);
            return childFrame;
        }

        public VMDirectControlFrame PushNewDirectControlFrame(VMStackFrame frame)
        {
            var childFrame = new VMDirectControlFrame
            {
                Routine = frame.Routine,
                Caller = frame.Caller,
                Callee = frame.Callee,
                CodeOwner = frame.CodeOwner,
                StackObject = frame.StackObject,
                Thread = this,
                ActionTree = frame.ActionTree
            };

            Stack.Add(childFrame);
            return childFrame;
        }

        public void ExecuteSubRoutine(VMStackFrame frame, VMRoutine routine, GameObject codeOwner, VMSubRoutineOperand args)
        {
            if (routine == null)
            {
                var opcode = frame.GetCurrentInstruction()?.Opcode ?? 0;
                ReportWarning(VMFailureKind.MissingRoutine, "the whole stack unwinds", $"routine 0x{opcode:X4} was not found");
                Pop(VMPrimitiveExitCode.ERROR);
                return;
            }

            var childFrame = new VMStackFrame
            {
                Routine = routine,
                Caller = frame.Caller,
                Callee = frame.Callee,
                CodeOwner = codeOwner,
                StackObject = frame.StackObject,
                _StackObjectID = frame.StackObjectID, //pass this without doing a lookup
                ActionTree = frame.ActionTree
            };
            childFrame.Args = new short[(routine.Arguments > 4) ? routine.Arguments : 4];
            for (var i = 0; i < childFrame.Args.Length; i++)
            {
                short argValue = (i > 3) ? (short)-1 : args.Arguments[i];
                if (argValue == -1 && args.UseTemp0)
                {
                    argValue = TempRegisters[i];
                }
                childFrame.Args[i] = argValue;
            }
            if (!Push(childFrame))
                ReportWarning(VMFailureKind.EmptyRoutine, "the routine is not entered",
                    $"{VMInstructionDescriber.RoutineLabel(routine)} has no nodes");
        }

        public VMPrimitiveExitCode ExecuteSubRoutine(VMStackFrame frame, ushort opcode, VMSubRoutineOperand operand)
        {
            VMRoutine bhav = null;

            GameObject CodeOwner;
            if (Context.VM.TS1)
            {
                // FS-11 (QE-2): a call node whose routine does not resolve raises 1102, including when the code owner has
                // no semi-global file; a routine that exists but cannot be entered raises 1000. FreeSO's own id ranges
                // decide which file is searched. Both errors reset the object (VMThread.Tick).
                var scope = opcode >= 8192 ? frame.ScopeResource?.SemiGlobal
                    : opcode >= 4096 ? frame.ScopeResource
                    : (GameIffResource)frame.Global?.Resource;
                bhav = scope?.GetRoutine(opcode) as VMRoutine;
                if (bhav == null)
                    throw new VMSimAnticsError(VMSimAnticsError.MissingNode, $"routine 0x{opcode:X4} does not resolve"
                        + (opcode >= 8192 && frame.ScopeResource?.SemiGlobal == null ? " (the code owner has no semi-global file)" : ""));
                if (bhav.Instructions == null || bhav.Instructions.Length == 0)
                    throw new VMSimAnticsError(VMSimAnticsError.CannotPush, $"{VMInstructionDescriber.RoutineLabel(bhav)} has no nodes");
            }
            else if (opcode >= 8192)
            {
                // Semi-Global sub-routine call
                bhav = (VMRoutine)frame.ScopeResource.SemiGlobal.GetRoutine(opcode);
            }
            else if (opcode >= 4096)
            {
                // Private sub-routine call
                bhav = (VMRoutine)frame.ScopeResource.GetRoutine(opcode);
            }
            else
            {
                // Global sub-routine call
                //CodeOwner = frame.Global.Resource;
                bhav = (VMRoutine)frame.Global.Resource.GetRoutine(opcode);
            }

            CodeOwner = frame.CodeOwner;
            
            ExecuteSubRoutine(frame, bhav, CodeOwner, operand);
            if (Stack.Count == 0)
            {
                // A missing routine unwinds the whole stack (Pop with Error); there is no frame to continue
                // or step into. Reading the top frame here threw a NullReferenceException every time.
                ContinueExecution = false;
                return VMPrimitiveExitCode.CONTINUE;
            }
#if IDE_COMPAT
            if (Stack.LastOrDefault().GetCurrentInstruction().Breakpoint || ThreadBreak == VMThreadBreakMode.StepIn)
            {
                Breakpoint(frame, "Stepped in.");
                ContinueExecution = false;
            }
            else
#endif
            {
                ContinueExecution = true;
            }

            return VMPrimitiveExitCode.CONTINUE;
        }

        private void ExecuteInstruction(VMStackFrame frame)
        {
            var instruction = frame.GetCurrentInstruction();
            var opcode = instruction.Opcode;

            if (opcode >= 256)
            {
                ExecuteSubRoutine(frame, opcode, (VMSubRoutineOperand)instruction.Operand);
                return;
            }


            var primitive = VMContext.Primitives[opcode];
            if (primitive == null)
            {
                HandleResult(frame, instruction, VMPrimitiveExitCode.GOTO_TRUE);
                return;
            }

            VMPrimitiveHandler handler = primitive.GetHandler();
            var result = handler.Execute(frame, instruction.Operand);
            HandleResult(frame, instruction, result);
        }

        private void HandleResult(VMStackFrame frame, VMInstruction instruction, VMPrimitiveExitCode result)
        {
            // FS-10 (DF-VM-07): in TS1 a check tree (or a tree run in a stack) cannot wait for a later tick. A yield fails
            // it with error 1103 before anything is scheduled for the real entity. Entry points run immediately are not
            // check trees (CheckYieldFails is false there) and keep the old behaviour.
            if (IsCheck && CheckYieldFails && Context.VM.TS1 && IsYield(result))
                throw new VMSimAnticsError(VMSimAnticsError.CheckTreeIncomplete,
                    $"{result} in {VMInstructionDescriber.RoutineLabel(frame?.Routine)}");
            switch (result)
            {
                // Don't advance the instruction pointer, this primitive isnt finished yet
                case VMPrimitiveExitCode.CONTINUE_NEXT_TICK:
                    ScheduleIdleStart = Context.VM.Scheduler.CurrentTickID;
                    Context.VM.Scheduler.ScheduleTickIn(Entity, 1);
                    ContinueExecution = false;
                    break;
                case VMPrimitiveExitCode.CONTINUE_FUTURE_TICK:
                    ContinueExecution = false;
                    break;
                case VMPrimitiveExitCode.ERROR:
                    ContinueExecution = false;
                    Pop(result);
                    break;
                case VMPrimitiveExitCode.RETURN_TRUE:
                case VMPrimitiveExitCode.RETURN_FALSE:
                    /** pop stack and return false **/
                    Pop(result);
                    break;
                case VMPrimitiveExitCode.GOTO_TRUE:
                    MoveToInstruction(frame, instruction.TruePointer, true);
                    break;
                case VMPrimitiveExitCode.GOTO_FALSE:
                    MoveToInstruction(frame, instruction.FalsePointer, true);
                    break;
                case VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK:
                    MoveToInstruction(frame, instruction.TruePointer, true);
                    if (ContinueExecution)
                    {
                        ScheduleIdleStart = Context.VM.Scheduler.CurrentTickID;
                        Context.VM.Scheduler.ScheduleTickIn(Entity, 1);
                        ContinueExecution = false;
                    }
                    break;
                case VMPrimitiveExitCode.GOTO_FALSE_NEXT_TICK:
                    MoveToInstruction(frame, instruction.FalsePointer, true);
                    if (ContinueExecution)
                    {
                        ScheduleIdleStart = Context.VM.Scheduler.CurrentTickID;
                        Context.VM.Scheduler.ScheduleTickIn(Entity, 1);
                        ContinueExecution = false;
                    }
                    break;
                case VMPrimitiveExitCode.CONTINUE:
                    ContinueExecution = true;
                    break;
                case VMPrimitiveExitCode.INTERRUPT:
                    Stack.Clear();
                    QueueDirty = true;
                    if (Queue.Count > 0) Queue.RemoveAt(0);
                    LastStackExitCode = result;
                    break;
            }
        }

        private void MoveToInstruction(VMStackFrame frame, byte instruction, bool continueExecution)
        {
            if (frame is VMRoutingFrame)
            {
                //TODO: Handle returning false into the pathfinder (indicates failure)
                return;
            }

            ContinueExecution = continueExecution;
            switch (instruction)
            {
                case 255:
                    Pop(VMPrimitiveExitCode.RETURN_FALSE, true);
                    break;
                case 254:
                    Pop(VMPrimitiveExitCode.RETURN_TRUE, true); break;
                case 253:
                    // FS-11 (SCOPE-01 §3.3): in TS1 a branch to 253 is an undefined transition, checked before it is stored.
                    if (Context.VM.TS1)
                        throw new VMSimAnticsError(VMSimAnticsError.UndefinedTransition, $"node {frame.InstructionPointer} branches to 253 ('error')");
                    //attempt to continue along only path available.
                    if (frame.GetCurrentInstruction().TruePointer != 253)
                    {
                        MoveToInstruction(frame, frame.GetCurrentInstruction().TruePointer, continueExecution); return;
                    }
                    else if (frame.GetCurrentInstruction().FalsePointer != 253)
                    {
                        MoveToInstruction(frame, frame.GetCurrentInstruction().FalsePointer, continueExecution); return;
                    }
                    ReportWarning(VMFailureKind.NoExit, "the whole stack unwinds", $"node {frame.InstructionPointer} has only 'error' exits");
                    Pop(VMPrimitiveExitCode.ERROR, true); break;
                default:
                    frame.InstructionPointer = instruction;
                    // FS-11: in TS1, 251, 252 and targets past the end are stored and fail on the next step (CheckStoredTarget).
                    if (Context.VM.TS1 && !IsRunnableNode(frame, instruction)) break;
                    if (frame.GetCurrentInstruction().Breakpoint ||
                        (ThreadBreak != VMThreadBreakMode.Active && (
                            ThreadBreak == VMThreadBreakMode.StepIn ||
                            (ThreadBreak == VMThreadBreakMode.StepOver && Stack.Count - 1 <= BreakFrame) ||
                            (ThreadBreak == VMThreadBreakMode.StepOut && Stack.Count <= BreakFrame)
                        )))
                    {
                        string result = "Unknown Break";
                        switch (ThreadBreak) {
                            case VMThreadBreakMode.StepIn:
                                result = "Stepped In."; break;
                            case VMThreadBreakMode.StepOut:
                                result = "Stepped Out."; break;
                            case VMThreadBreakMode.StepOver:
                                result = "Stepped Over."; break;
                        }
                        Breakpoint(frame, result);
                    }
                    break;
            }

            ContinueExecution = (ThreadBreak != VMThreadBreakMode.Pause) && ContinueExecution;
        }

        private static bool IsRunnableNode(VMStackFrame frame, int node)
        {
            return node != 251 && node != 252 && frame.Routine?.Instructions != null && node < frame.Routine.Instructions.Length;
        }

        /// <summary>FS-11, TS1 only: a frame about to step on a stored target the original rejects at this point.</summary>
        private static void CheckStoredTarget(VMStackFrame frame)
        {
            var node = frame.InstructionPointer;
            if (node == 251 || node == 252 || node == 253)
                throw new VMSimAnticsError(VMSimAnticsError.UndefinedTransition, $"stored target {node} is not a node");
            if (frame.Routine?.Instructions == null || node >= frame.Routine.Instructions.Length)
                throw new VMSimAnticsError(VMSimAnticsError.MissingNode,
                    $"node {node} is past the end of {VMInstructionDescriber.RoutineLabel(frame.Routine)} ({frame.Routine?.Instructions?.Length ?? 0} nodes)");
        }

        public void Breakpoint(VMStackFrame frame, string description)
        {
            if (IsCheck) return; //can't breakpoint in check trees.
            ThreadBreak = VMThreadBreakMode.Pause;
            ThreadBreakString = description;
            BreakFrame = Stack.IndexOf(frame);
            Context.VM.BreakpointHit(Entity);
        }

        /// <summary>
        /// Dayframe (all modes): a return makes the caller's frame step, and a step to 254/255 (or an Error) returns again,
        /// so a deep stack returning at once used to recurse Pop -> HandleResult -> MoveToInstruction -> Pop in C# once per
        /// SimAntics frame. A bounded self-recursion a few thousand frames deep then killed the process with a stack
        /// overflow. The outermost Pop on this thread now runs the chain in a loop: a Pop made while that loop is active
        /// is recorded and run by the loop when the step that made it returns. Each step does the same work in the same
        /// order; the only code that ran after a nested Pop returned is MoveToInstruction's breakpoint check of
        /// ContinueExecution, which is applied once more when the chain ends (it reads ThreadBreak, which no later step
        /// changes back). See IMPL-09 §7.
        /// </summary>
        private bool PopChainActive;
        private bool PopPending;
        private VMPrimitiveExitCode PopPendingResult;
        private bool PopChainFromMove;

        public void Pop(VMPrimitiveExitCode result)
        {
            Pop(result, false);
        }

        private void Pop(VMPrimitiveExitCode result, bool fromMove)
        {
            if (PopChainActive)
            {
                // A step of the chain asked for the next return: at most one per step (HandleResult and
                // MoveToInstruction each make one Pop at most, as the last thing they do apart from the check below).
                if (PopPending) throw new InvalidOperationException("Dayframe return chain: two returns requested by one step");
                PopPending = true;
                PopPendingResult = result;
                if (fromMove) PopChainFromMove = true;
                return;
            }
            PopChainActive = true;
            try
            {
                PopOne(result);
                while (PopPending)
                {
                    PopPending = false;
                    PopOne(PopPendingResult);
                }
                // What each MoveToInstruction that asked for a return did after its Pop came back.
                if (PopChainFromMove) ContinueExecution = (ThreadBreak != VMThreadBreakMode.Pause) && ContinueExecution;
            }
            finally
            {
                PopChainActive = false;
                PopPending = false;
                PopChainFromMove = false;
            }
        }

        private void PopOne(VMPrimitiveExitCode result)
        {
            var discardResult = Stack[Stack.Count - 1].SpecialResult;
            var contextSwitch = (Stack.Count > 1) && Stack.LastOrDefault().ActionTree != Stack[Stack.Count - 2].ActionTree;
            Stack.RemoveAt(Stack.Count - 1);
            LastStackExitCode = result;

            if (discardResult == VMSpecialResult.Interaction) //interaction switching back to main (it cannot be the other way...)
            {
                var interaction = Queue[ActiveQueueBlock];
                EndCurrentInteraction();
                result = (!interaction.Flags.HasFlag(TTABFlags.RunImmediately)) ? VMPrimitiveExitCode.CONTINUE_NEXT_TICK : VMPrimitiveExitCode.CONTINUE;
            }
            else if (discardResult == VMSpecialResult.Retry)
            {
                result = VMPrimitiveExitCode.CONTINUE;
            }

            if (Stack.Count > 0)
            {
                if (result == VMPrimitiveExitCode.RETURN_TRUE)
                    result = VMPrimitiveExitCode.GOTO_TRUE;
                else if (result == VMPrimitiveExitCode.RETURN_FALSE)
                    result = VMPrimitiveExitCode.GOTO_FALSE;
                var currentFrame = Stack.Last();
                HandleResult(currentFrame, currentFrame.GetCurrentInstruction(), result);
            }
            else // :(
            {
                ContinueExecution = false;
            }
        }

        public bool Push(VMStackFrame frame)
        {
            if (frame.Routine.Instructions.Length == 0) return false; //some bhavs are empty... do not execute these.
            Stack.Add(frame);

            /** Initialize the locals **/
            var numLocals = Math.Max(frame.Routine.Locals, frame.Routine.Arguments);
            frame.Locals = new short[numLocals];
            frame.Thread = this;

            frame.InstructionPointer = 0;
            return true;
        }

        /// <summary>
        /// Add an item to the action queue
        /// </summary>
        /// <param name="invocation"></param>
        public void EnqueueAction(VMQueuedAction invocation)
        {
            invocation.UID = ActionUID++;
            QueueDirty = true;
            if (!IsCheck && (invocation.Flags & TTABFlags.RunImmediately) > 0)
            {
                // shove this action in the queue to try run it next tick.
                // interaction can be run normally if we actually hit it using allow push. (unlikely)
                // otherwise next tick will detect the "run immediately" interaction's presence. 
                // and it will be pushed to the stack immediately.
                // TODO: check if any interactions of this kind clobber the temps.
                // this doesnt ""run immediately"", but is good enough.

                invocation.Mode = VMQueueMode.Idle; //hide
                //invocation.Priority = short.MinValue;
                this.Queue.Add(invocation);
                return;
            }
            var leapfrog = Context.VM.TS1 ? (TTABFlags)0: TTABFlags.Leapfrog;

            if (Queue.Count == 0) //if empty, just queue right at the front 
                this.Queue.Add(invocation);
            else if ((invocation.Flags & TTABFlags.FSOPushHead) > 0)
                //place right after active interaction, ignoring all priorities.
                this.Queue.Insert(ActiveQueueBlock + 1, invocation);
            else if ((invocation.Flags & (TTABFlags.FSOPushTail | leapfrog)) > 0 && invocation.Mode != VMQueueMode.ParentExit)
            {
                //this one's weird. start at the left til there's a lower priority. (eg. parent exit or idle)
                bool hitParentEnd = (invocation.Mode != VMQueueMode.ParentIdle);
                for (int i = ActiveQueueBlock+1; i < Queue.Count; i++)
                {
                    if (Queue[i].Priority < invocation.Priority) //we have higher priority than this item
                    {
                        this.Queue.Insert(i, invocation); //insert before this. will come before parent exit and pals.
                        EvaluateQueuePriorities();
                        return;
                    }
                }
                this.Queue.Add(invocation); //right at the end! (somehow)
            }
            else //we've got an even harder job! find a place for this interaction based on its priority
            {
                bool hitParentEnd = (invocation.Mode != VMQueueMode.ParentIdle);
                for (int i = Queue.Count - 1; i > ActiveQueueBlock; i--)
                {
                    // TS1 (PUSH-F7, SPEC-PUSH-01 2.2): a run-immediate entry is never a queue entry; this port parks it hidden until the next tick.
                    if (Context.VM.TS1 && Queue[i].Mode == VMQueueMode.Idle && (Queue[i].Flags & TTABFlags.RunImmediately) != 0) continue;
                    if (hitParentEnd && (invocation.Priority <= Queue[i].Priority || Queue[i].Mode == VMQueueMode.ParentExit)) //skip until we find a parent exit or something with the same or higher priority.
                    {
                        this.Queue.Insert(i + 1, invocation);
                        // queue skip all items with a lower priority (after this interaction)
                        // i've verified this happens in ts1, but I don't know if it does in TSO so i've locked it for now.
                        if (Context.VM.TS1 && invocation.Priority <= Queue[i].Priority) QueueSkipAfter(i + 2);
                        EvaluateQueuePriorities();
                        return;
                    }
                    if (Queue[i].Mode == VMQueueMode.ParentExit) hitParentEnd = true;
                }
                this.Queue.Insert(ActiveQueueBlock + 1, invocation); //this is more important than all other queued items that are not running, so stick this to run next.
                // TS1 (PUSH-D3, SPEC-PUSH-01 2.4): when every queued entry has a lower priority, all of them are dropped (slot 4 each).
                if (Context.VM.TS1 && invocation.Mode == VMQueueMode.Normal) QueueSkipAfter(ActiveQueueBlock + 2);
            }
            EvaluateQueuePriorities();
        }

        /// <summary>
        /// TS1 queue skip of every entry from queue index 'start' on: each later item once (snapshot of the UIDs: removing an item shifts
        /// indices, and CancelAction on a parent idle can remove further items). Items that cannot be skipped stay.
        /// </summary>
        private void QueueSkipAfter(int start)
        {
            var skipUIDs = new List<ushort>();
            for (int j = start; j < this.Queue.Count; j++) skipUIDs.Add(this.Queue[j].UID);
            foreach (var skipUID in skipUIDs)
            {
                var skipItem = this.Queue.FirstOrDefault(x => x.UID == skipUID);
                if (skipItem != null && CanQueueSkip(skipItem)) CancelAction(skipUID);
            }
        }

        /// <summary>
        /// True if CancelAction removes this queued interaction (queue skip) rather than flagging the running interaction as cancelled.
        /// </summary>
        private bool CanQueueSkip(VMQueuedAction interaction)
        {
            var index = Queue.IndexOf(interaction);
            // TS1 (PUSH-D4, batch2 A-PUSH-1 5): no queue flag protects an entry from the skip. MustRun (1<<10) is TS1AllowDogs there.
            var mustRun = Context.VM.TS1 ? (TTABFlags)0 : TTABFlags.MustRun;
            if (index < 0 || (interaction.Flags & mustRun) != 0) return false;
            return (index > ActiveQueueBlock || Stack.LastOrDefault()?.ActionTree == false) && (interaction.Mode == Engine.VMQueueMode.Normal || interaction.Flags.HasFlag(TTABFlags.FSODirectControl));
        }

        public void CancelAction(ushort actionUID)
        {
            var interaction = Queue.FirstOrDefault(x => x.UID == actionUID);
            if (interaction != null)
            {
                if (Entity is VMAvatar && interaction == Queue[0] && Context.VM.EODHost != null) Context.VM.EODHost.ForceDisconnect((VMAvatar)Entity);
                QueueDirty = true;
                interaction.NotifyIdle = true;
                //cancel any idle parents after this interaction
                var index = Queue.IndexOf(interaction);

                if (interaction.Mode == Engine.VMQueueMode.ParentIdle)
                {
                    for (int i = index + 1; i < Queue.Count; i++)
                    {
                        if (Queue[i].Mode == Engine.VMQueueMode.ParentIdle)
                        {
                            if (interaction.Mode == Engine.VMQueueMode.ParentIdle) Queue.RemoveAt(i--);
                            else
                            {
                                Queue[i].NotifyIdle = true;
                                Queue[i].Priority = 0;
                            }
                        }
                        else if (Queue[i].Mode == Engine.VMQueueMode.ParentExit)
                        {
                            Queue[i].NotifyIdle = true;
                            Queue[i].Priority = 0;
                        }
                        //parent exit needs to "appear" like it is cancelled.
                    }
                }

                if (CanQueueSkip(interaction))
                {
                    Queue.Remove(interaction);
                    // TS1 (PUSH-F2, SPEC-PUSH-01 3.4(a)): a null or dead target gets no entry point 4 and is not counted.
                    if (Context.VM.TS1 && interaction.Callee != null && !interaction.Callee.Dead)
                    {
                        TS1Slot4Calls++;
                        TracePush("slot4", interaction, "cancel");
                        interaction.Callee.ExecuteEntryPoint(4, Context, true, Entity); //queue skipped
                    }
                }
                else
                {
                    Entity.SetFlag(VMEntityFlags.InteractionCanceled, true);
                    ((VMAvatar)Entity).SetPersonData(VMPersonDataVariable.Priority, 0);
                    if (Context.VM.TS1) interaction.Flags |= TTABFlags.FSOCanceledTS1;
                }
            }
        }

        private bool ExecuteAction(VMQueuedAction action)
        {
            //set the new interaction's priority
            var av = (VMAvatar)Entity;
            av.SetPersonData(VMPersonDataVariable.Priority, action.Priority);
            if (Context.VM.TS1 && !IsCheck)
            {
                // TS1 (batch6 SOCIAL-01 C1.4/C1.5/C1.7/C2.1/C2.2, 0x45e839): activation clears NonInterruptable (PD71) and motive deltas.
                av.SetPersonData(VMPersonDataVariable.NonInterruptable, 0);
                av.ClearMotiveChanges();
            }
            var frame = action.ToStackFrame(Entity);
            frame.SpecialResult = VMSpecialResult.Interaction;
            return Push(frame);
        }

        public List<VMPieMenuInteraction> CheckTS1Action(VMQueuedAction action, bool auto)
        {
            var result = new List<VMPieMenuInteraction>();

            // SPEC-PUSH-01 3.4(a): no target is a failure (a dead or missing object is discarded at pop time, not started).
            if (action.Callee == null || action.Callee.Dead) return null;

            if (Entity is VMAvatar && !action.Flags.HasFlag(TTABFlags.FSOSkipPermissions)) //just let everyone use the CSR interactions
            {
                var avatar = (VMAvatar)Entity;

                var isVisitor = avatar.GetPersonData(VMPersonDataVariable.PersonType) == 1 && avatar.GetPersonData(VMPersonDataVariable.GreetStatus) < 2;
                //avatar.ObjectID != Context.VM.GetGlobalValue(3);
                var debugTrees = false;

                TTABFlags ts1State = (isVisitor) ? TTABFlags.AllowVisitors : 0;

                // PUSH-D1 (SPEC-PUSH-01 3.3/3.4(e), batch2 A-PUSH-5 3): a pushed entry goes through the age/species gate when it is popped.
                // The visitor term (3.4(d)) does not match this port's rule and the debug flag is not a gate in the original: both stay off for pushes.
                var pushedTS1 = (action.Flags & TTABFlags.FSOPushedTS1) != 0;

                //DEBUG: enable debug interction for all CSRs.
                if (!pushedTS1 && (action.Flags & TTABFlags.Debug) > 0)
                {
                    if (!isVisitor && debugTrees)
                        return result; //do not bother running check
                    else
                        return null; //disable debug for everyone else.
                }

                // Age and species gate (PUSH-F3, SPEC-PUSH-01 3.4(e), batch2 A-PUSH-5 1/2: the same evaluator for menu, autonomy and pushed entries):
                // an exclusive chain. Age 1..17 is a child (age 0 is not); else a dog needs 0x400, else a cat needs 0x200, else 0x40 (adult) blocks.
                var ts1Compare = action.Flags;
                var ageNow = avatar.GetPersonData(VMPersonDataVariable.PersonsAge);
                if (ageNow > 0 && ageNow < 18) { if ((ts1Compare & TTABFlags.TS1NoChild) != 0) return null; }
                else if (avatar.IsDog) { if ((ts1Compare & TTABFlags.TS1AllowDogs) == 0) return null; }
                else if (avatar.IsCat) { if ((ts1Compare & TTABFlags.TS1AllowCats) == 0) return null; }
                else if ((ts1Compare & TTABFlags.TS1NoAdult) != 0) return null;

                if (auto)
                {
                    // SPEC-AUTO-01 2.11 / A-AUTO-3 (D5): autonomous visitor filter uses PersonType != 0 (ignoring GreetStatus).
                    // Allow iff bit 0 (AllowVisitors) OR (!lotType1 && bit 5 (TS1NoDemoChild, 0x20)).
                    if (!pushedTS1 && avatar.GetPersonData(VMPersonDataVariable.PersonType) != 0)
                    {
                        var house = Context.VM.GetGlobalValue(10);
                        var lotType1 = house == 0 || FSO.SimAntics.Model.TS1Platform.VMTS1LotState.IsResidentialLot(house);
                        bool allowed = (ts1Compare & TTABFlags.AllowVisitors) != 0
                            || (!lotType1 && (ts1Compare & TTABFlags.TS1NoDemoChild) != 0);
                        if (!allowed) return null;
                    }
                }
                else
                {
                    var negMask = (TTABFlags.AllowVisitors);

                    var negatedFlags = (~ts1Compare) & negMask;
                    if (!pushedTS1 && (negatedFlags & ts1State) > 0) return null; //we are disallowed
                }
            }
            if (action.CheckRoutine != null)
            {
                var args = new short[4];
                if (auto) args[0] = 1;
                if (EvaluateCheck(Context, Entity, new VMStackFrame()
                {
                    Caller = Entity,
                    Callee = action.Callee,
                    CodeOwner = action.CodeOwner,
                    StackObject = action.StackObject,
                    Routine = action.CheckRoutine,
                    Args = args
                }, null, result) != VMPrimitiveExitCode.RETURN_TRUE)
                {
                    return null;
                }
            }
            return result;
        }

        public List<VMPieMenuInteraction> CheckAction(VMQueuedAction action, bool auto = false)
        {
            // 1. check action flags for permissions (if we are avatar)
            // 2. run check tree

            // rules:
            // Dogs/Cats means people CANNOT use these interactions. (DogsFlag|CatsFlag & IsDog|IsCat)

            // When Allow Object Owner is OFF it disallows the object owner, otherwise no effect
            // Visitors, Roommates, Ghosts have this same negative effect.
            // Friends apprars to override Owner, Visitors, Roommates

            // Allow CSRs:positive effect.

            if (action == null) return null;
            if (Context.VM.TS1) return CheckTS1Action(action, auto);
            var result = new List<VMPieMenuInteraction>();
            
            if (!action.Flags.HasFlag(TTABFlags.FSOSkipPermissions) && Entity is VMAvatar) //just let everyone use the CSR interactions
            {
                var avatar = (VMAvatar)Entity;

                if (avatar.GetSlot(0) != null && (action.Flags & TTABFlags.TSOAvailableCarrying) == 0) return null;

                if ((action.Flags & (TTABFlags.AllowCats | TTABFlags.AllowDogs)) > 0)
                {
                    //interaction can only be performed by cats or dogs
                    if (!avatar.IsPet) return null;
                    //check we're the correct type
                    if (avatar.IsCat && (action.Flags & TTABFlags.AllowCats) == 0) return null;
                    if (avatar.IsDog && (action.Flags & TTABFlags.AllowDogs) == 0) return null;
                }
                else if (avatar.IsPet && (avatar.AvatarState.Permissions < VMTSOAvatarPermissions.Admin || auto)) return null; //not allowed

                bool isActionGlobal = action.ActionRoutine.ID < 4096; // Ignore global actions for disabling interactions due to repair.
                bool isRepair = (action.Flags & TTABFlags.TSOIsRepair) > 0;

                if ((!isActionGlobal || isRepair) && 
                    (isRepair != ((action.Callee.MultitileGroup.BaseObject?.TSOState as VMTSOObjectState)?.Broken ?? false))) return null;

                uint ownerID = 0;
                if (action.Callee is VMGameObject) {
                    var state = ((VMTSOObjectState)action.Callee.TSOState);
                    ownerID = state?.OwnerID ?? 0;
                    if (ownerID != 0 && state.ObjectFlags.HasFlag(VMTSOObjectFlags.FSODonated))
                    {
                        ownerID = Context.VM.TSOState.OwnerID; //owner rewrite to mayor
                    }
                }

                TSOFlags tsoState =
                    ((!(action.Callee is VMGameObject) || avatar.PersistID == ownerID)
                    ? TSOFlags.AllowObjectOwner : 0)
                    | ((avatar.AvatarState.Permissions == VMTSOAvatarPermissions.Visitor) ? TSOFlags.AllowVisitors : 0)
                    | ((avatar.AvatarState.Permissions >= VMTSOAvatarPermissions.Roommate) ? TSOFlags.AllowRoommates : 0)
                    | ((avatar.AvatarState.Permissions == VMTSOAvatarPermissions.Admin) ? TSOFlags.AllowCSRs : 0)
                    | ((avatar.GetPersonData(VMPersonDataVariable.IsGhost) > 0) ? TSOFlags.AllowGhost : 0)
                    | TSOFlags.AllowFriends;
                TSOFlags tsoCompare = action.Flags2;
                //if flags are empty apart from "Non-Empty", force everything but visitor. (a kind of default state)
                if (tsoCompare == TSOFlags.NonEmpty) tsoCompare |= TSOFlags.AllowFriends | TSOFlags.AllowRoommates | TSOFlags.AllowObjectOwner;

                //DEBUG: enable debug interction for all CSRs.
                if ((action.Flags & TTABFlags.Debug) > 0)
                {
                    if ((tsoState & TSOFlags.AllowCSRs) > 0)
                        return result; //do not bother running check
                    else
                        return null; //disable debug for everyone else.
                }

                if ((action.Flags & TTABFlags.TSOAvailableWhenDead) > 0) tsoCompare |= TSOFlags.AllowGhost;
                if ((action.Flags & TTABFlags.AllowVisitors) > 0) tsoCompare |= TSOFlags.AllowVisitors; //wrong???????

                var posMask = (TSOFlags.AllowObjectOwner);
                if (((tsoState & posMask) & (tsoCompare & posMask)) == 0)
                {
                    //NEGATIVE EFFECTS:
                    var negMask = (TSOFlags.AllowVisitors | TSOFlags.AllowRoommates | TSOFlags.AllowGhost);

                    var negatedFlags = (~tsoCompare) & negMask;
                    if ((negatedFlags & tsoState) > 0) return null; //we are disallowed
                    if ((tsoCompare & TSOFlags.AllowCSRs) > 0 && (tsoState & TSOFlags.AllowCSRs) == 0) return null; // only admins can run csr.
                }
            }
            if ((!action.Flags.HasFlag(TTABFlags.FSOSkipPermissions) || ((action.Flags & TTABFlags.TSORunCheckAlways) > 0))
                && action.CheckRoutine != null)
            {
                var args = new short[4];
                if (auto) args[0] = 1;
                if (EvaluateCheck(Context, Entity, new VMStackFrame()
                {
                    Caller = Entity,
                    Callee = action.Callee,
                    CodeOwner = action.CodeOwner,
                    StackObject = action.StackObject,
                    Routine = action.CheckRoutine,
                    Args = args
                }, null, result) != VMPrimitiveExitCode.RETURN_TRUE)
                {
                    return null;
                }
            }
            return result;
        }

        public void EnsureDirectControlAction()
        {
            if (!(Entity is VMAvatar ava) ||
                VM.GlobTS1 ||
                ava.GetPersonData(VMPersonDataVariable.UnusedAndDoNotUse2) != 32767 ||
                ava.GetPersonData(VMPersonDataVariable.Posture) != 0 ||
                Queue.Any(entry => entry.Flags.HasFlag(TTABFlags.FSODirectControl)))
            {
                return;
            }

            var routine = Entity.GetRoutineWithOwner(9001, Context);
            if (routine == null || routine.routine == null) return;

            EnqueueAction(
                new VMQueuedAction
                {
                    Callee = Entity,
                    CodeOwner = routine.owner,
                    ActionRoutine = routine.routine,
                    Name = "Direct Control",
                    StackObject = Entity,
                    Args = new short[4],
                    Priority = (short)VMQueuePriority.Idle + 1,
                    Flags = TTABFlags.FSOSkipPermissions | TTABFlags.FSODirectControl,
                    Mode = VMQueueMode.Idle
                }
            );
        }

        #region VM Marshalling Functions
        public virtual VMThreadMarshal Save()
        {
            var stack = new VMStackFrameMarshal[Stack.Count];
            int i = 0;
            foreach (var item in Stack) stack[i++] = item.Save();

            var queue = new VMQueuedActionMarshal[Queue.Count];
            i = 0;
            foreach (var item in Queue) queue[i++] = item.Save();

            return new VMThreadMarshal
            {
                Stack = stack,
                Queue = queue,
                ActiveQueueBlock = ActiveQueueBlock,
                TempRegisters = (short[])TempRegisters.Clone(),
                TempXL = (int[])TempXL.Clone(),
                LastStackExitCode = LastStackExitCode,

                BlockingState = BlockingState,
                EODConnection = EODConnection,

                Interrupt = Interrupt,

                ActionUID = ActionUID,
                DialogCooldown = DialogCooldown,
                ScheduleIdleStart = ScheduleIdleStart
            };
        }

        public virtual void Load(VMThreadMarshal input, VMContext context)
        {
            Stack = new List<VMStackFrame>();
            foreach (var item in input.Stack)
            {
                if (item is VMRoutingFrameMarshal)
                {
                    Stack.Add(new VMRoutingFrame(item, context, this));
                }
                else if (item is VMDirectControlFrameMarshal)
                {
                    Stack.Add(new VMDirectControlFrame(item, context, this));
                }
                else
                {
                    Stack.Add(new VMStackFrame(item, context, this));
                }
            }
            Queue = new List<VMQueuedAction>();
            QueueDirty = true;
            foreach (var item in input.Queue) Queue.Add(new VMQueuedAction(item, context));
            ActiveQueueBlock = input.ActiveQueueBlock;
            TempRegisters = input.TempRegisters;
            TempXL = input.TempXL;
            LastStackExitCode = input.LastStackExitCode;

            BlockingState = input.BlockingState;
            EODConnection = input.EODConnection;
            Interrupt = input.Interrupt;
            ActionUID = input.ActionUID;
            DialogCooldown = input.DialogCooldown;
            ScheduleIdleStart = input.ScheduleIdleStart;
        }

        public VMThread(VMThreadMarshal input, VMContext context, VMEntity entity)
        {
            Context = context;
            Entity = entity;
            Load(input, context);
        }
        #endregion
    }

    public enum VMThreadBreakMode
    {
        Active = 0,
        Pause = 1,
        StepIn = 2,
        StepOut = 3,
        StepOver = 4,
        ReturnTrue = 5,
        ReturnFalse = 6,
        Immediate = 7,
        Reset = 8
    }
}

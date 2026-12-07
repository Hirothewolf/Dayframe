using FSO.Files.Formats.IFF.Chunks;
using FSO.Files.Utils;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Engine.Utils;
using FSO.Vitaboy;
using FSO.SimAntics.Model;
using FSO.SimAntics.Model.TS1Platform;
using System;
using System.IO;
using FSO.Content;

namespace FSO.SimAntics.Engine.Primitives
{
    /// <summary>Measurement record of Animate Sim on TS1 (VMAnimateSim.TS1AnimTrace). Kinds: enter, exit.</summary>
    public sealed class VMAnimTraceEvent
    {
        public string Kind;
        public VMAvatar Avatar;
        public VMStackFrame Context;
        public VMAnimateSimOperand Operand;
        public VMPrimitiveExitCode Result;
        public Animation Resolved;
    }

    public class VMAnimateSim : VMPrimitiveHandler
    {
        /// <summary>Measurement hook (null in normal runs; LotSweep DAYFRAME_ANIM_CHECK).</summary>
        public static Action<VMAnimTraceEvent> TS1AnimTrace;
        /// <summary>Measurement hook for D3/D4/D5 (null in normal runs; LotSweep DAYFRAME_ANIM_POSTURE_CHECK).</summary>
        public static Action<string, VMAvatar, VMStackFrame, VMAnimateSimOperand, VMAnimationState, bool> TS1AnimPostureTrace;
        [ThreadStatic] private static Animation lastResolved;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var trace = TS1AnimTrace;
            if (trace == null || !context.VM.TS1 || !(context.Caller is VMAvatar traced)) return ExecuteInner(context, args);
            lastResolved = null;
            trace(new VMAnimTraceEvent { Kind = "enter", Avatar = traced, Context = context, Operand = (VMAnimateSimOperand)args });
            var result = ExecuteInner(context, args);
            trace(new VMAnimTraceEvent { Kind = "exit", Avatar = traced, Context = context, Operand = (VMAnimateSimOperand)args, Result = result, Resolved = lastResolved });
            return result;
        }

        private VMPrimitiveExitCode ExecuteInner(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMAnimateSimOperand)args;
            var avatar = (VMAvatar)context.Caller;

            Animation animation;
            var id = (operand.IDFromParam) ? (ushort)(context.Args[operand.AnimationID]) : operand.AnimationID;

            var newMode = true; // (context.VM.Tuning?.GetTuning("feature", 0, 0) ?? 0) != 0; //might need to disable this suddenly - too many things to test

            var ts1 = context.VM.TS1;
            var pet = ts1 && TS1AnimationActor.IsPet(avatar);

            if (id == 0)
            { //reset
                if (ts1 && operand.Mode == 1)
                {
                    //ANIM-timing-posture D3.3: Mode 1 id==0 stops only the background/posture layer (+0x14), leaving primary and carry untouched.
                    avatar.PostureAnimationState = null;
                    avatar.ManualPostureActive = false;
                    TS1AnimPostureTrace?.Invoke("mode1_zero", avatar, context, operand, null, false);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }

                if (ts1 && operand.Mode == 2)
                {
                    //SPEC C-ANIM 8: only the carry track stops and the manual carry ends; the automatic carry (C-ANIM 9) takes over when an object is held.
                    avatar.ManualCarryActive = false;
                    avatar.CarryAnimationState = null;
                    avatar.RestoreAutomaticCarryTS1();
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }

                if (!ts1 && operand.Mode == 3)
                {
                    avatar.CarryAnimationState = null;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }

                //SPEC C-ANIM 10: the primary track (modes 0 and 3) also ends the carry suppression of mode 3.
                if (ts1 && (operand.Mode == 0 || operand.Mode == 3)) avatar.SuppressCarryActive = false;

                if (avatar.GetPersonData(VMPersonDataVariable.HeadSeekState) == 1)
                    avatar.SetPersonData(VMPersonDataVariable.HeadSeekState, 4);

                // batch6 SOCIAL-01 A3.iv: id == 0 stops the primary track without clearing TS1AnimEngaged ([+0xa0]).
                avatar.Animations.Clear();
                if (ts1)
                {
                    //TS1 (SPEC C-ANIM 9, ANIM-timing-posture D3.5/D3.8): restore automatic carry and ensure posture idle on +0x14
                    //without forcibly restarting an already-running posture loop for the same posture.
                    avatar.RestoreAutomaticCarryTS1();
                    avatar.UpdatePostureIdleTS1(forceRestart: false);
                    avatar.Avatar.LeftHandGesture = SimHandGesture.Idle;
                    avatar.Avatar.RightHandGesture = SimHandGesture.Idle;
                    TS1AnimPostureTrace?.Invoke("mode03_zero", avatar, context, operand, avatar.PostureAnimationState, false);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }

                var posture = avatar.GetPersonData(VMPersonDataVariable.Posture);

                if (posture != 1 && posture != 2) posture = 3; //sit and kneel are 1 and 2, 0 is stand but in walk animations it's 3.
                //todo: swimming??

                if (avatar.GetSlot(0) != null) //if we're carrying something, set carry animation to default carry.
                {
                    if (avatar.CarryAnimationState == null)
                    {
                        var carryAnim = avatar.DefaultCarryAnimation();
                        if (carryAnim != null)
                            avatar.CarryAnimationState = new VMAnimationState(carryAnim, false);
                    }
                }
                else
                {
                    avatar.CarryAnimationState = null;
                }

                var walkAnimName = avatar.WalkAnimations[posture];
                animation = string.IsNullOrEmpty(walkAnimName)
                    ? null
                    : FSO.Content.Content.Get().AvatarAnimations.Get(walkAnimName + ".anim");

                if (animation == null)
                    return VMPrimitiveExitCode.GOTO_TRUE;

                var state = new VMAnimationState(animation, operand.PlayBackwards);

                if (newMode)
                    state.Speed = 30 / 25f;

                state.Loop = true;
                avatar.Animations.Add(state);
                avatar.Avatar.LeftHandGesture = SimHandGesture.Idle;
                avatar.Avatar.RightHandGesture = SimHandGesture.Idle;

                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            // TS1 (batch6 SOCIAL-01 A2.1-A2.4, Q2.1): when Mode 0/3 flag [SAnimator+0xa0] is set, skip lookup/fallback and wait on the current track without comparing animations.
            if (ts1 && (operand.Mode == 0 || operand.Mode == 3) && avatar.TS1AnimEngaged)
            {
                return TS1WaitOnCurrent(context, operand, avatar);
            }

            var source = operand.Source;
            if (operand.IDFromParam && source == VMAnimationScope.Object) source = VMAnimationScope.StackObject; //fixes MM rollercoaster
            if (!operand.IDFromParam && !(context.VM.TS1 && TS1AnimationActor.IsPet(avatar)))
            {
                var owner = (source == VMAnimationScope.Object) ?
                    context.CodeOwner :
                    ((source == VMAnimationScope.StackObject) ? context.StackObject.Object : operand.AnimationSource);

                bool child = ((VMAvatar)context.Caller).GetPersonData(VMPersonDataVariable.PersonsAge) < 18 && context.VM.TS1;

                if (child)
                {
                    if (operand.ChildAnimationCache == null || owner != operand.ChildAnimationSource)
                    {
                        operand.ChildAnimationSource = owner;
                        operand.ChildAnimationCache = VMMemory.GetAnimation(context, source, id);
                    }
                    animation = operand.ChildAnimationCache;
                }
                else
                {
                    if (operand.AnimationCache == null || owner != operand.AnimationSource)
                    {
                        operand.AnimationSource = owner;
                        operand.AnimationCache = VMMemory.GetAnimation(context, source, id);
                    }
                    animation = operand.AnimationCache;
                }
            }
            else
            {
                animation = VMMemory.GetAnimation(context, source, id);
            }

            if (context.VM.TS1 && !TS1AnimationActor.IsCompatible(avatar, animation))
                animation = null;

            var usedFallback37 = false;
            if (animation == null && ts1 && (operand.Mode == 0 || operand.Mode == 3))
            {
                //missing main-track animation: play walk table entry 37 and wait for it like a normal animation (SPEC C-ANIM 10; pets since patch 0031).
                var fallbackName = (avatar.WalkAnimations != null && avatar.WalkAnimations.Length > 37) ? avatar.WalkAnimations[37] : null;
                if (!string.IsNullOrEmpty(fallbackName) && TS1AnimationActor.IsCompatible(avatar, fallbackName))
                {
                    animation = FSO.Content.Content.Get().AvatarAnimations.Get(fallbackName + ".anim");
                    usedFallback37 = animation != null;
                }
            }

            lastResolved = animation;
            if (animation == null)
            {
                if (ts1 && !pet)
                {
                    //SPEC C-ANIM 7, 8, 12: modes 1 and 2 end at once; modes 0 and 3 return the synthetic events of the expected count, then end.
                    if (operand.Mode == 1 || operand.Mode == 2) return VMPrimitiveExitCode.GOTO_TRUE;
                    return MissingAnimationExit(context, operand, avatar);
                }
                //never end in the same tick: a looping tree would otherwise never yield (pets included).
                return VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK;
            }

            switch (operand.Mode)
            {
                case 1:
                    if (ts1)
                    {
                        //ANIM-timing-posture D3.3 & D5.5: Mode 1 edits only the posture layer (+0x14), looping at prio -10, never applying Hurryable x2.
                        avatar.Bit80SlowClock = operand.Bit80SlowClock;
                        var pState = new VMAnimationState(animation, operand.PlayBackwards);
                        pState.Speed = avatar.TS1AnimSpeed;
                        pState.Loop = true;
                        avatar.PostureAnimationState = pState;
                        avatar.ManualPostureActive = true;
                        TS1AnimPostureTrace?.Invoke("mode1_start", avatar, context, operand, pState, false);
                        return VMPrimitiveExitCode.GOTO_TRUE;
                    }
                    avatar.Animations.Clear();
                    var state = new VMAnimationState(animation, operand.PlayBackwards);
                    if (newMode)
                        state.Speed = 30 / 25f;
                    if (avatar.GetValue(VMStackObjectVariable.WalkStyle) == 1 && operand.Hurryable) state.Speed *= 2;
                    state.Loop = true;
                    avatar.Animations.Add(state);

                    avatar.Avatar.LeftHandGesture = SimHandGesture.Idle;
                    avatar.Avatar.RightHandGesture = SimHandGesture.Idle;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case 3:
                    if (!ts1) avatar.CarryAnimationState = null; //TS1: the carry track stops once, when the animation starts (C-ANIM 10)
                    goto case 0;
                case 0:
                    /** Are we starting the animation or progressing it? **/
                    // TS1 (batch6 SOCIAL-01 A1.1/A2.1): engaged Mode 0/3 already entered TS1WaitOnCurrent before lookup; reaching here in TS1 always starts a new clip.
                    if (ts1 || avatar.CurrentAnimationState == null || avatar.CurrentAnimationState.Anim != animation)
                    {
                        /** Start it **/
                        avatar.Animations.Clear();
                        if (ts1)
                        {
                            context.MissingAnimEventsRun = 0;
                            avatar.Bit80SlowClock = operand.Bit80SlowClock;
                            if (operand.Mode == 3)
                            {
                                //SPEC C-ANIM 10: mode 3 stops the carry track and suppresses the automatic carry (the manual-carry flag is left as it is)
                                avatar.CarryAnimationState = null;
                                avatar.SuppressCarryActive = true;
                            }
                        }
                        //the walk entry 37 fallback plays forward, whatever the reverse bit says (SCOPE-02 P1, batch6 SOCIAL-01 Q3.1); the reverse bit still orders the synthetic events
                        var astate = new VMAnimationState(animation, operand.PlayBackwards && !usedFallback37);
                        if (ts1)
                        {
                            astate.Speed = avatar.TS1AnimSpeed;
                            astate.Interruptible = operand.Interruptible;
                            // batch6 SOCIAL-01 A1.1/Q2.1/Q3.1: set per-Sim engaged flag [+0xa0]=1, reset event count [+0xa4]=0, mark track as Mode 0/3.
                            astate.TS1Mode03 = true;
                            avatar.TS1AnimEngaged = true;
                            avatar.TS1AnimEventsRun = 0;
                        }
                        else if (newMode)
                        {
                            astate.Speed = 30 / 25f;
                        }
                        if (avatar.GetValue(VMStackObjectVariable.WalkStyle) == 1 && operand.Hurryable) astate.Speed *= 2;
                        avatar.Animations.Add(astate);
                    
                        avatar.Avatar.LeftHandGesture = SimHandGesture.Idle;
                        avatar.Avatar.RightHandGesture = SimHandGesture.Idle;
                        if (ts1) TS1AnimPostureTrace?.Invoke("mode03_start", avatar, context, operand, astate, false);
                        return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                    }
                    else
                    {
                        var cAnim = avatar.CurrentAnimationState;

                        // D4.3 (1): favor pending xevt events over EndReached or interruption.
                        if (cAnim.EventQueue.Count > 0)
                        {
                            var code = cAnim.EventQueue[0];
                            cAnim.EventQueue.RemoveAt(0);
                            if (operand.StoreFrameInLocal)
                                VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, code);
                            else
                                VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, code);
                            return VMPrimitiveExitCode.GOTO_FALSE;
                        }

                        // D4.3 (2)-(3): when EventQueue is empty and track not done, check Interruptible && ShouldInterruptTS1.
                        bool interrupted = false;
                        if (!cAnim.EndReached && ts1 && cAnim.Interruptible && ShouldInterruptTS1(avatar, context))
                        {
                            interrupted = true;
                            cAnim.EndReached = true; // stop advancing and skip later timeline TimeProps (D4.8)
                            TS1AnimPostureTrace?.Invoke("interrupt", avatar, context, operand, cAnim, true);
                        }

                        //SPECIAL CASE: if we are ending the animation, and the number of events run < expected events
                        //forcefully run those events, with id as their event number. (required for bath drain)
                        if (cAnim.EndReached)
                        {
                            if (cAnim.EventsRun < operand.ExpectedEventCount)
                            {
                                if (ts1)
                                {
                                    //SPEC C-ANIM 12 & D4.8: emit one synthetic event per tick (reversed with bit 0x02).
                                    var code = operand.PlayBackwards ? (short)(operand.ExpectedEventCount - 1 - cAnim.EventsRun) : (short)cAnim.EventsRun;
                                    cAnim.EventsRun++;
                                    if (operand.StoreFrameInLocal)
                                        VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, code);
                                    else
                                        VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, code);
                                    return VMPrimitiveExitCode.GOTO_FALSE;
                                }
                                else
                                {
                                    while (cAnim.EventsRun < operand.ExpectedEventCount)
                                    {
                                        cAnim.EventQueue.Add((short)cAnim.EventsRun);
                                        cAnim.EventsRun++;
                                    }
                                    var code = cAnim.EventQueue[0];
                                    cAnim.EventQueue.RemoveAt(0);
                                    if (operand.StoreFrameInLocal)
                                        VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, code);
                                    else
                                        VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, code);
                                    return VMPrimitiveExitCode.GOTO_FALSE;
                                }
                            }

                            if (ts1)
                            {
                                //D3.7 & D3.9: sitting (TS1FreezeIdle==0) and kneeling clear primary; standing and frozen-sit hold end frame.
                                cAnim.TS1Completed = true;
                                var posture = avatar.GetPersonData(VMPersonDataVariable.Posture);
                                bool clearPrimary = (posture == 1 && avatar.GetPersonData(VMPersonDataVariable.TS1FreezeIdle) == 0) || posture == 2;
                                if (clearPrimary) avatar.Animations.Clear();
                                //SPEC C-ANIM 12: the end of mode 0 or 3 clears the suppression; the automatic carry comes back for a held object
                                avatar.SuppressCarryActive = false;
                                avatar.RestoreAutomaticCarryTS1();
                                avatar.UpdatePostureIdleTS1(forceRestart: clearPrimary);
                                TS1AnimPostureTrace?.Invoke("complete", avatar, context, operand, cAnim, interrupted);
                                return VMPrimitiveExitCode.GOTO_TRUE;
                            }

                            avatar.Animations.Clear();
                            return VMPrimitiveExitCode.GOTO_TRUE;
                        }
                        else
                        {
                            return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                        }
                    }
                case 2:
                    if (ts1)
                    {
                        //SPEC C-ANIM 8 & D5.5: a looping carry track (reverse bit & bit 0x80 honoured) that the automatic carry does not replace
                        avatar.Bit80SlowClock = operand.Bit80SlowClock;
                        var carryState = new VMAnimationState(animation, operand.PlayBackwards);
                        carryState.Speed = avatar.TS1AnimSpeed;
                        carryState.Loop = true;
                        avatar.CarryAnimationState = carryState;
                        avatar.ManualCarryActive = true;
                        TS1AnimPostureTrace?.Invoke("mode2_start", avatar, context, operand, carryState, false);
                        return VMPrimitiveExitCode.GOTO_TRUE;
                    }
                    avatar.CarryAnimationState = new VMAnimationState(animation, false);
                    return VMPrimitiveExitCode.GOTO_TRUE;
            }
            return VMPrimitiveExitCode.GOTO_TRUE;
        }

        /// <summary>
        /// TS1 (batch6 SOCIAL-01 A1.2, A2.1-A2.4, Q2.1): wait loop when [SAnimator+0xa0] (TS1AnimEngaged) is set.
        /// Ignores the requested animation; drains pending xevt, checks Interruptible/ShouldInterruptTS1, emits synthetic events
        /// up to ExpectedEventCount using per-Sim TS1AnimEventsRun ([+0xa4]), then clears TS1AnimEngaged and returns GOTO_TRUE.
        /// </summary>
        private static VMPrimitiveExitCode TS1WaitOnCurrent(VMStackFrame context, VMAnimateSimOperand operand, VMAvatar avatar)
        {
            var c = avatar.CurrentAnimationState;
            // batch6 SOCIAL-01 Q2.1: after routing with movement/turn, original [+0xc] is NULL (standing idle lives in [+0x14]).
            // Treat any non-Mode 0/3 primary track left in slot 0 as null so the wait loop finishes via A2.4 instead of hanging on a loop.
            if (c != null && !c.TS1Mode03) c = null;

            if (TS1AnimPostureTrace != null && c != null)
                TS1AnimPostureTrace("a21_wait", avatar, context, operand, c, false);

            // D4.3 (1) / batch6 SOCIAL-01 A2.2: favor pending xevt events over EndReached or interruption.
            if (c != null && c.EventQueue.Count > 0)
            {
                var code = c.EventQueue[0];
                c.EventQueue.RemoveAt(0);
                if (operand.StoreFrameInLocal)
                    VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, code);
                else
                    VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, code);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            // D4.3 (2)-(3) / batch6 SOCIAL-01 A2.2/A2.4: track done when null or EndReached, or interrupted via Interruptible && ShouldInterruptTS1.
            bool done = c == null || c.EndReached;
            bool interrupted = false;
            if (!done && c.Interruptible && ShouldInterruptTS1(avatar, context))
            {
                interrupted = true;
                c.EndReached = true; // stop advancing and skip later timeline TimeProps (D4.8)
                done = true;
                TS1AnimPostureTrace?.Invoke("interrupt", avatar, context, operand, c, true);
            }

            if (!done) return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;

            // SPEC C-ANIM 12 & D4.8 / batch6 SOCIAL-01 A1.2/A2.2/A2.4: emit one synthetic event per tick until TS1AnimEventsRun >= ExpectedEventCount.
            if (avatar.TS1AnimEventsRun < operand.ExpectedEventCount)
            {
                var code = operand.PlayBackwards ? (short)(operand.ExpectedEventCount - 1 - avatar.TS1AnimEventsRun) : (short)avatar.TS1AnimEventsRun;
                avatar.TS1AnimEventsRun++;
                if (c != null && c.EventsRun < byte.MaxValue) c.EventsRun++;
                if (operand.StoreFrameInLocal)
                    VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, code);
                else
                    VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, code);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            // batch6 SOCIAL-01 A1.2: only point in the primitive that clears [SAnimator+0xa0].
            avatar.TS1AnimEngaged = false;
            if (c != null) c.TS1Completed = true;
            else TS1AnimPostureTrace?.Invoke("a24_complete", avatar, context, operand, null, false);

            // D3.7 & D3.9: sitting (TS1FreezeIdle==0) and kneeling clear primary; standing and frozen-sit hold end frame.
            var posture = avatar.GetPersonData(VMPersonDataVariable.Posture);
            bool clearPrimary = (posture == 1 && avatar.GetPersonData(VMPersonDataVariable.TS1FreezeIdle) == 0) || posture == 2;
            if (clearPrimary) avatar.Animations.Clear();
            // SPEC C-ANIM 12 & batch6 SOCIAL-01 A1.2/D3.7: restore automatic carry and posture idle even when c == null (A2.4).
            avatar.SuppressCarryActive = false;
            avatar.RestoreAutomaticCarryTS1();
            avatar.UpdatePostureIdleTS1(forceRestart: clearPrimary);
            TS1AnimPostureTrace?.Invoke("complete", avatar, context, operand, c, interrupted);
            return VMPrimitiveExitCode.GOTO_TRUE;
        }

        /// <summary>
        /// TS1 (SPEC C-ANIM 10, 12): modes 0 and 3 with no animation to play (not even entry 37) stop the primary track (mode 3 also the carry track)
        /// on entry, return the synthetic events of the expected count (reverse order with the reverse bit), one per call, then end like a finished
        /// animation. The count lives on the stack frame, keyed by the node, so only this call sees it.
        /// </summary>
        private static VMPrimitiveExitCode MissingAnimationExit(VMStackFrame context, VMAnimateSimOperand operand, VMAvatar avatar)
        {
            var node = context.InstructionPointer;
            if (context.MissingAnimNode != node || context.MissingAnimEventsRun == 0)
            {
                //first entry (SPEC C-ANIM 10): the primary track stops; mode 3 also stops the carry track and suppresses the automatic carry
                context.MissingAnimNode = node;
                context.MissingAnimEventsRun = 0;
                avatar.Animations.Clear();
                if (operand.Mode == 3)
                {
                    avatar.CarryAnimationState = null;
                    avatar.SuppressCarryActive = true;
                }
            }
            if (context.MissingAnimEventsRun < operand.ExpectedEventCount)
            {
                var run = context.MissingAnimEventsRun++;
                var code = operand.PlayBackwards ? operand.ExpectedEventCount - 1 - run : run;
                if (operand.StoreFrameInLocal)
                    VMMemory.SetVariable(context, VMVariableScope.Local, operand.LocalEventNumber, (short)code);
                else
                    VMMemory.SetVariable(context, VMVariableScope.Parameters, 0, (short)code);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }
            context.MissingAnimEventsRun = 0;
            //completion (SPEC C-ANIM 12, D3.7) clears the suppression; automatic carry and posture idle are restored
            avatar.SuppressCarryActive = false;
            avatar.RestoreAutomaticCarryTS1();
            avatar.UpdatePostureIdleTS1(forceRestart: false);
            return VMPrimitiveExitCode.GOTO_TRUE;
        }

        /// <summary>
        /// TS1 (ANIM-timing-posture D4.4, 0x45d92c): returns false if PersonData[71] (NonInterruptable) != 0;
        /// otherwise true if active action cancelled / higher-priority or head-pushed entry queued, or on a
        /// residential lot with PersonType &lt; 2 and Hunger &lt; -99, Bladder &lt; -99, or (Energy &lt; -99 &amp;&amp; Gender &lt;= 1).
        /// </summary>
        public static bool ShouldInterruptTS1(VMAvatar avatar, VMStackFrame context)
        {
            if (avatar.GetPersonData(VMPersonDataVariable.NonInterruptable) != 0) return false;

            var thread = avatar.Thread;
            if (thread != null)
            {
                var active = thread.ActiveAction;
                short curPrio = avatar.GetPersonData(VMPersonDataVariable.Priority);
                if (active != null && ((active.Flags & TTABFlags.FSOCanceledTS1) != 0 || active.NotifyIdle || (active.Priority != 0 && curPrio == 0)))
                    return true;

                for (int i = thread.ActiveQueueBlock + 1; i < thread.Queue.Count; i++)
                {
                    var head = thread.Queue[i];
                    if (head.Callee == null || head.Callee.Dead) continue;
                    if ((int)head.Priority > curPrio || (head.Flags & TTABFlags.FSOPushHead) != 0)
                        return true;
                    break;
                }
            }

            var house = context.VM.GetGlobalValue(10);
            bool lotType1 = house == 0 || VMTS1LotState.IsResidentialLot(house);
            if (lotType1 && avatar.GetPersonData(VMPersonDataVariable.PersonType) < 2)
            {
                if (avatar.GetMotiveData(VMMotive.Hunger) < -99) return true;
                if (avatar.GetMotiveData(VMMotive.Bladder) < -99) return true;
                if (avatar.GetMotiveData(VMMotive.Energy) < -99 && avatar.GetPersonData(VMPersonDataVariable.Gender) <= 1) return true;
            }
            return false;
        }
    }

    public class VMAnimateSimOperand : VMPrimitiveOperand {
        private ushort _AnimationID;
        public ushort AnimationID
        {
            get
            {
                return _AnimationID;
            }
            set
            {
                _AnimationID = value;
                AnimationCache = null;
                ChildAnimationCache = null;
            }
        }
        public byte LocalEventNumber { get; set; }
        public byte _pad;
        public VMAnimationScope Source { get; set; }
        public byte Flags;
        public byte ExpectedEventCount { get; set; }

        public Animation AnimationCache;
        public GameObject AnimationSource;

        public Animation ChildAnimationCache;
        public GameObject ChildAnimationSource;

        #region VMPrimitiveOperand Members

        public void Read(byte[] bytes){
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN)){
                AnimationID = io.ReadUInt16();
                LocalEventNumber = io.ReadByte();
                _pad = io.ReadByte();
                Source = (VMAnimationScope)io.ReadByte();
                Flags = io.ReadByte();
                ExpectedEventCount = io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(AnimationID);
                io.Write(LocalEventNumber);
                io.Write((byte)0);
                io.Write((byte)Source);
                io.Write(Flags);
                io.Write(ExpectedEventCount);
            }
        }

        #endregion

        public bool Bit80SlowClock
        {
            get
            {
                return (Flags & 0x80) != 0;
            }
            set
            {
                if (value) Flags |= 0x80;
                else Flags &= unchecked((byte)~0x80);
            }
        }

        public bool Interruptible
        {
            get
            {
                return (Flags & 0x08) != 0;
            }
            set
            {
                if (value) Flags |= 0x08;
                else Flags &= unchecked((byte)~0x08);
            }
        }

        public bool Hurryable
        {
            get
            {
                return (Flags & 64) == 64;
            }
            set
            {
                if (value) Flags |= 64;
                else Flags &= unchecked((byte)~64);
            }
        }

        public bool StoreFrameInLocal
        {
            get
            {
                return (Flags & 32) == 32;
            }
            set
            {
                if (value) Flags |= 32;
                else Flags &= unchecked((byte)~32);
            }
        }

        public bool PlayBackwards
        {
            get
            {
                return (Flags & 2) == 2;
            }
            set
            {
                if (value) Flags |= 2;
                else Flags &= unchecked((byte)~2);
            }
        }

        public bool IDFromParam
        {
            get
            {
                return (Flags & 4) == 4;
            }
            set
            {
                if (value) Flags |= 4;
                else Flags &= unchecked((byte)~4);
            }
        }

        public byte Mode
        {
            //Mode 0: Play and Wait
            //Mode 1: ??
            //Mode 2: Stop standard carry, play and wait
            //Mode 3: ??

            get
            {
                return (byte)((Flags&1) | ((Flags >> 3) & 2));
            }

            set
            {
                Flags &= unchecked((byte)~(1 | (2 << 3)));
                Flags |= (byte)((value & 1) | ((value & 2) << 3));
            }
        }

        public override string ToString(){
            return "Animate Sim (id " + AnimationID + " from " + Source.ToString() + ")";
        }
    }
}

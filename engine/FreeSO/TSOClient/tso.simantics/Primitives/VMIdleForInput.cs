using FSO.SimAntics.Engine;
using FSO.Files.Utils;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    public class VMIdleForInput : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args) //TODO: Behaviour for being notified out of idle and interaction canceling
        {
            var operand = (VMIdleForInputOperand)args;
            var idleStart = context.Thread.ScheduleIdleStart;
            context.Thread.ScheduleIdleStart = 0;

            context.Args[operand.StackVarToDec] -= (short)((idleStart != 0 && idleStart < context.VM.Scheduler.CurrentTickID) ? (context.VM.Scheduler.CurrentTickID - idleStart) : 1);
            
            //if we're main, attempt to run a queued interaction. We just idle if this fails.
            if (operand.AllowPush == 1 && (context.VM.TS1 || !context.ActionTree) && context.Thread.AttemptPush())
            {
                return VMPrimitiveExitCode.CONTINUE; //control handover 
                //TODO: does this forcefully end the rest of the idle? (force a true return, must loop back to run again)
            }

            //Dayframe: TS1 frame that is not an action tree, AllowPush set, and AttemptPush failed: a queued item never returns true at once.
            //The countdown below applies (decrement and yield, or true with Notified cleared at 0). SPEC-IDLE-01 I3/I4/I8.
            bool ts1PushFailed = context.VM.TS1 && !context.ActionTree && operand.AllowPush == 1;
            // SPEC-PUSH-01 4.2 (D6): suppress NotifyIdle wake while NonInterruptable (PersonData[71]) != 0; NotifyIdle stays latched.
            bool ts1NonInt = context.VM.TS1 && context.Caller is VMAvatar av && av.GetPersonData(Model.VMPersonDataVariable.NonInterruptable) != 0;

            if ((context.ActionTree && !ts1NonInt && context.Thread.ActiveAction?.NotifyIdle == true) || (!context.ActionTree && !ts1PushFailed && context.Thread.Queue.Count > 0))
            {
                context.Caller.SetFlag(VMEntityFlags.NotifiedByIdleForInput, true);
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            // TS1 (batch6 SOCIAL-01 B4): no separate Thread.Interrupt flag; opcode 49 zeroes Args[0] so the normal countdown path below handles it.
            if (!context.VM.TS1 && context.Thread.Interrupt)
            {
                context.Thread.Interrupt = false;
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            if (context.Args[operand.StackVarToDec] < 0)
            {
                // TS1 (batch6 SOCIAL-01 B2.1/B5, variant X, 0x45dd00): normal countdown expiry clears NotifiedByIdleForInput on every tree (Main and ActionTree alike).
                if (context.VM.TS1 || (ts1PushFailed && context.Thread.Queue.Count > 0))
                    context.Caller.SetFlag(VMEntityFlags.NotifiedByIdleForInput, false);
                return VMPrimitiveExitCode.GOTO_TRUE;
            }
            else
            {
                if (operand.AllowPush == 1) return VMPrimitiveExitCode.CONTINUE_NEXT_TICK; //interactions must be checked every tick
                else
                {
                    context.Thread.ScheduleIdleStart = context.VM.Scheduler.CurrentTickID;
                    context.VM.Scheduler.ScheduleTickIn(context.Caller, (uint)context.Args[operand.StackVarToDec] + 1);
                    return VMPrimitiveExitCode.CONTINUE_FUTURE_TICK;
                }
            }
        }
    }

    public class VMIdleForInputOperand : VMPrimitiveOperand
    {
        public short StackVarToDec { get; set; }
        public ushort AllowPush { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                StackVarToDec = io.ReadInt16();
                AllowPush = io.ReadUInt16();
            }
        }

        public void Write(byte[] bytes)
        {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(StackVarToDec);
                io.Write(AllowPush);
            }
        }
        #endregion
    }
}

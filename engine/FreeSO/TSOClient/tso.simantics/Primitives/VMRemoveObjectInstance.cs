using FSO.Files.Utils;
using System;
using System.IO;

namespace FSO.SimAntics.Engine.Primitives
{
    public class VMRemoveObjectInstance : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMRemoveObjectInstanceOperand)args;
            if (context.VM.TS1) return ExecuteTS1(context, operand);
            VMEntity obj;
            if (operand.Target == 0) obj = context.Caller;
            else obj = context.StackObject;

            //TODO: what do CleanupAll and ReturnImmediately do?
            //cleanup all likely resets all avatars using the object, though that should really happen regardless?
            //return immediately is an actual mystery
            obj?.Delete(true, context.VM.Context);

            //if (obj == context.StackObject) context.StackObject = null;

            // yield if we are going to delete
            return (obj == context.Caller) ? VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK : VMPrimitiveExitCode.GOTO_TRUE;
        }

        /// <summary>Dayframe measurement aid (TS1 only): every Remove Object Instance, handed to this when set (caller, target, flags, result).</summary>
        public static Action<VMRemoveTrace> TS1Trace;

        /// <summary>
        /// TS1 (C-REMOVE 1, 2, 4): the target is the caller (0), the stack object (1) or nothing (2, other values keep the stack object); a null
        /// or already deleted target returns False. CleanupAll (0x02) is remembered on the target and its multi-tile parts for the teardown
        /// (VMEntity.TS1CleanupAll, cleared when the bit is clear). The result is Yield (stay on the node until the end-of-tick teardown) only
        /// when the caller deletes itself outside a check tree and ReturnImmediately (0x01) is clear; in every other case True, so the True
        /// branch runs in this tick.
        /// </summary>
        private static VMPrimitiveExitCode ExecuteTS1(VMStackFrame context, VMRemoveObjectInstanceOperand operand)
        {
            VMEntity obj;
            if (operand.Target == 0) obj = context.Caller;
            else if (operand.Target == 2) obj = null;
            else obj = context.StackObject;

            VMPrimitiveExitCode result;
            bool missing = obj == null || obj.Dead;
            if (missing) result = VMPrimitiveExitCode.GOTO_FALSE;
            else
            {
                if (obj.MultitileGroup != null) foreach (var part in obj.MultitileGroup.Objects) part.TS1CleanupAll = operand.CleanupAll;
                obj.TS1CleanupAll = operand.CleanupAll;
                // 0x442db0 always queues the deletion for the post-tick drain; the port runs it at once except while teardowns run (see VMScheduler.TS1DeferRemoveDepth)
                if (context.VM.Scheduler.TS1DeferRemoveDepth > 0) obj.TS1DeferDelete(true, context.VM.Context);
                else obj.Delete(true, context.VM.Context);
                result = (obj == context.Caller && !context.Thread.IsCheck && !operand.ReturnImmediately)
                    ? VMPrimitiveExitCode.CONTINUE_NEXT_TICK : VMPrimitiveExitCode.GOTO_TRUE;
            }
            TS1Trace?.Invoke(new VMRemoveTrace { Frame = context, Operand = operand, Target = obj, TargetMissing = missing, Result = result });
            return result;
        }
    }

    /// <summary>Dayframe measurement aid: one TS1 Remove Object Instance, handed to VMRemoveObjectInstance.TS1Trace when set.</summary>
    public class VMRemoveTrace
    {
        public VMStackFrame Frame;
        public VMRemoveObjectInstanceOperand Operand;
        public VMEntity Target;
        /// <summary>The target was null or already deleted when the call started.</summary>
        public bool TargetMissing;
        public VMPrimitiveExitCode Result;
    }

    public class VMRemoveObjectInstanceOperand : VMPrimitiveOperand
    {
        public short Target { get; set; }
        public byte Flags { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Target = io.ReadInt16();
                Flags = io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Target);
                io.Write(Flags);
            }
        }
        #endregion

        public bool ReturnImmediately
        {
            get
            {
                return ((Flags & 1) == 1);
            }
            set
            {
                if (value) Flags |= 1;
                else Flags &= unchecked((byte)~1);
            }
        }

        public bool CleanupAll
        {
            get
            {
                return ((Flags & 2) == 2);
            }
            set
            {
                if (value) Flags |= 2;
                else Flags &= unchecked((byte)~2);
            }
        }
    }
}

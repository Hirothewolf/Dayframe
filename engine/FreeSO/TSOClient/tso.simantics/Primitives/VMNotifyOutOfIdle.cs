using FSO.SimAntics.Engine;
using FSO.Files.Utils;

namespace FSO.SimAntics.Primitives
{
    public class VMNotifyOutOfIdle : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            if (context.VM.TS1)
            {
                // TS1 (batch6 SOCIAL-01 B1.1-B1.7, 0x452199): no persistent interrupt latch; zero Args[0] on the target frame only if its current opcode is Sleep (0) or Idle for Input (17). Never touches NotifiedByIdleForInput.
                var obj = context.StackObject;
                var th = obj?.Thread;
                if (th == null || th.Stack.Count == 0) return VMPrimitiveExitCode.GOTO_TRUE;
                var f = th.TS1NotifyTarget();
                if (f == null || f.Routine?.Instructions == null || f.InstructionPointer >= f.Routine.Instructions.Length)
                    return VMPrimitiveExitCode.GOTO_TRUE;
                var op = f.GetCurrentInstruction().Opcode;
                if ((op == 17 || op == 0) && f.Args != null && f.Args.Length > 0)
                {
                    f.Args[0] = 0;
                    context.VM.Scheduler.RescheduleInterrupt(obj);
                }
                return VMPrimitiveExitCode.GOTO_TRUE;
            }
            if (context.StackObject?.Thread != null)
            {
                context.VM.Scheduler.RescheduleInterrupt(context.StackObject);
                context.StackObject.Thread.Interrupt = true;
            }
            return VMPrimitiveExitCode.GOTO_TRUE;
        }
    }

    public class VMNotifyOutOfIdleOperand : VMPrimitiveOperand
    {
        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes){
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN)){

            }
        }

        public void Write(byte[] bytes) { }
        #endregion
    }
}

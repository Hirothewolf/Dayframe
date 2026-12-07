using FSO.SimAntics.Engine;
using FSO.Files.Utils;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Engine.Utils;
using System;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    // Generally something bad has happened when this is called.

    public class VMBreakPoint : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMBreakPointOperand)args;
            if (context.VM.TS1)
            {
                // DF-VM-02: the original game (Sims.exe, read statically) evaluates the condition. When it holds,
                // the game raises its "tree break" object error, which resets the object; otherwise it goes on true.
                if (VMMemory.GetVariable(context, operand.Scope, operand.Data) != 0)
                    throw new VMTreeBreakException($"{operand.Scope}[{operand.Data}]");
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            // Outside TS1 execution still continues on true. The condition only decides whether the game data's
            // "should not happen" point was reached, which is reported once per site.
            short condition;
            try
            {
                condition = VMMemory.GetVariable(context, operand.Scope, operand.Data);
            }
            catch (Exception)
            {
                condition = 1; // an unreadable condition is itself worth reporting
            }
            if (condition != 0)
                context.Thread?.ReportWarning(VMFailureKind.Breakpoint, "execution continues on the true branch",
                    $"breakpoint condition {operand.Scope}[{operand.Data}] holds");
            return VMPrimitiveExitCode.GOTO_TRUE;
        }
    }

    public class VMBreakPointOperand : VMPrimitiveOperand
    {
        public short Data { get; set; }
        public VMVariableScope Scope { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Data = io.ReadInt16();
                Scope = (VMVariableScope)io.ReadUInt16();
            }
        }

        public void Write(byte[] bytes)
        {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Data);
                io.Write((ushort)Scope);
            }
        }
        #endregion
    }
}

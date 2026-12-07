using System;
using System.IO;
using FSO.Files.Utils;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Engine.Utils;

namespace FSO.SimAntics.Primitives
{
    /// <summary>Dayframe measurement aid: one TS1 UI Effect (prim 34) call, handed to VMUIEffect.TS1Trace when set.</summary>
    public class VMUIEffectTrace
    {
        public VMStackFrame Frame;
        public VMUIEffectOperand Operand;
        public short TargetValue;
        public bool Evaluated;
        public bool Show;
        public VMPrimitiveExitCode Result;
    }

    /// <summary>
    /// TS1 primitive 34, "ui_effect" (D1 VM registration): validates mode/scope/index, resolves the target value via
    /// VMMemory.GetVariable when Mode &lt;= 2, and always returns GOTO_TRUE without yielding.
    /// </summary>
    public class VMUIEffect : VMPrimitiveHandler
    {
        /// <summary>Dayframe measurement aid (TS1 only, set by probes).</summary>
        public static Action<VMUIEffectTrace> TS1Trace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMUIEffectOperand)args;
            bool show = (operand.Flags & 0x01) != 0;

            if (operand.Mode > 2)
            {
                TS1Trace?.Invoke(new VMUIEffectTrace
                {
                    Frame = context,
                    Operand = operand,
                    TargetValue = 0,
                    Evaluated = false,
                    Show = show,
                    Result = VMPrimitiveExitCode.GOTO_TRUE
                });
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            if (operand.Scope > 38 || operand.Scope == 2 || operand.Scope == 5)
                throw new VMSimAnticsError(VMSimAnticsError.BadVariableScope, $"UI Effect: bad variable scope {operand.Scope}");

            var scope = (VMVariableScope)operand.Scope;
            var data = operand.Data;
            if (scope == VMVariableScope.Parameters)
            {
                int count = context.Args == null ? 0 : (context.Routine != null ? Math.Min(context.Routine.Arguments, context.Args.Length) : context.Args.Length);
                if (data < 0 || data >= count)
                    throw new VMSimAnticsError(VMSimAnticsError.VariableIndexOutOfRange, "UI Effect: parameter " + data + " of " + count);
            }
            else if (scope == VMVariableScope.Local)
            {
                int count = context.Locals == null ? 0 : (context.Routine != null ? Math.Min(context.Routine.Locals, context.Locals.Length) : context.Locals.Length);
                if (data < 0 || data >= count)
                    throw new VMSimAnticsError(VMSimAnticsError.VariableIndexOutOfRange, "UI Effect: local " + data + " of " + count);
            }

            short targetVal = VMMemory.GetVariable(context, scope, data);
            TS1Trace?.Invoke(new VMUIEffectTrace
            {
                Frame = context,
                Operand = operand,
                TargetValue = targetVal,
                Evaluated = true,
                Show = show,
                Result = VMPrimitiveExitCode.GOTO_TRUE
            });
            return VMPrimitiveExitCode.GOTO_TRUE;
        }
    }

    public class VMUIEffectOperand : VMPrimitiveOperand
    {
        public byte Mode { get; set; }
        public byte Scope { get; set; }
        public short Data { get; set; }
        public byte Flags { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Mode = io.ReadByte();
                Scope = io.ReadByte();
                Data = io.ReadInt16();
                Flags = io.ReadByte();
            }
        }

        public void Write(byte[] bytes)
        {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Mode);
                io.Write(Scope);
                io.Write(Data);
                io.Write(Flags);
            }
        }
        #endregion
    }
}

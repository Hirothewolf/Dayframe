using FSO.Files.Utils;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    /// <summary>
    /// M1 (SPEC-OP10): TS1 primitive 10, "tutorial". One lot-global slot (<see cref="VM.TS1TutorialOwner"/>) names the
    /// object that owns the tutorial. Begin (action 0) takes the slot when it is free or already held by the caller;
    /// end (action 1) frees it when the caller holds it. Any other action is SimAntics error 53. The UI side (tutorial
    /// highlight and icon, R4) is not implemented.
    /// </summary>
    public class VMTutorial : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMTutorialOperand)args;
            var vm = context.VM;
            var caller = context.Caller.ObjectID;
            switch (operand.Action)
            {
                case VMTutorialAction.Begin:
                    if (vm.TS1TutorialOwner != 0 && vm.TS1TutorialOwner != caller) return VMPrimitiveExitCode.GOTO_FALSE;
                    vm.TS1TutorialOwner = caller;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMTutorialAction.End:
                    if (vm.TS1TutorialOwner != caller) return VMPrimitiveExitCode.GOTO_FALSE;
                    vm.TS1TutorialOwner = 0;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                default:
                    throw new VMSimAnticsError(VMSimAnticsError.InvalidTutorialAction, $"invalid action {(byte)operand.Action} in tutorial primitive");
            }
        }
    }

    public class VMTutorialOperand : VMPrimitiveOperand
    {
        public VMTutorialAction Action { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Action = (VMTutorialAction)io.ReadByte();
            }
        }

        public void Write(byte[] bytes)
        {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write((byte)Action);
            }
        }
        #endregion
    }

    public enum VMTutorialAction : byte
    {
        Begin = 0,
        End = 1
    }
}

using FSO.SimAntics.Engine;
using FSO.Files.Utils;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    public class VMStopAllSounds : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMStopAllSoundsOperand)args;

            // Dayframe (SPEC-SOUND-01 S9): in TS1 the stack object is the source when operand word 0 is non-zero.
            var stackSource = context.VM.TS1 ? operand.Word0 != 0 : operand.Flags == 1;
            var owner = stackSource?context.StackObject:context.Caller;
            if (owner == null) return VMPrimitiveExitCode.GOTO_TRUE;
            var threads = owner.SoundThreads;

            for (int i = 0; i < threads.Count; i++)
            {
                threads[i].Sound.RemoveOwner(owner.ObjectID);
            }
            threads.Clear();
            context.VM.SoundEntities.Remove(owner);

            return VMPrimitiveExitCode.GOTO_TRUE;
        }
    }

    public class VMStopAllSoundsOperand : VMPrimitiveOperand
    {
        public byte Flags;
        public ushort Word0; // Dayframe: first operand word (bytes 0-1), read-only; Write keeps writing Flags only
        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Flags = io.ReadByte();
                Word0 = (ushort)(Flags | ((bytes.Length > 1 ? bytes[1] : 0) << 8));
            }
        }
        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Flags);
            }
        }
        #endregion
    }
}

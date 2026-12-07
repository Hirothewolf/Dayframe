using System;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Files.Utils;
using FSO.LotView.Model;
using FSO.SimAntics.Engine.Utils;
using FSO.SimAntics.Engine.Scopes;
using System.IO;

namespace FSO.SimAntics.Engine.Primitives
{
    public class VMGotoRoutingSlot : VMPrimitiveHandler {
        // Optional diagnostic trace hook for LotSweep DAYFRAME_GOTO_CHECK; strictly null in normal runs.
        public static Action<VMStackFrame, VMGotoRoutingSlotOperand, SLOTItem, VMPrimitiveExitCode> TS1GotoSlotTrace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMGotoRoutingSlotOperand)args;

            if (context.Thread.IsCheck) return VMPrimitiveExitCode.GOTO_FALSE;

            var obj = context.StackObject;
            if (obj == null)
            {
                if (context.VM.TS1) TS1GotoSlotTrace?.Invoke(context, operand, null, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            // C-GOTO 6: unroutable (OUT_OF_WORLD) target returns False immediately without pushing a routing frame or failure trees.
            if (context.VM.TS1 && obj.Position == LotTilePos.OUT_OF_WORLD)
            {
                TS1GotoSlotTrace?.Invoke(context, operand, null, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            var slot = VMMemory.GetSlot(context, operand.Type, operand.Data);
            if (slot == null)
            {
                if (context.VM.TS1) TS1GotoSlotTrace?.Invoke(context, operand, null, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            //Routing slots must be type 3.
            if (slot.Type == 3)
            {
                if (context.VM.TS1) TS1GotoSlotTrace?.Invoke(context, operand, slot, VMPrimitiveExitCode.CONTINUE);
                var pathFinder = context.Thread.PushNewRoutingFrame(context, !operand.NoFailureTrees);
                pathFinder.InitRoutes(slot, context.StackObject);

                return VMPrimitiveExitCode.CONTINUE;
            }
            else
            {
                if (context.VM.TS1) TS1GotoSlotTrace?.Invoke(context, operand, slot, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }
        }
    }

    public class VMGotoRoutingSlotOperand : VMPrimitiveOperand
    {
        public ushort Data { get; set; }
        public VMSlotScope Type { get; set; }
        public byte Flags { get; set; }

        public bool NoFailureTrees
        {
            get
            {
                return (Flags & 1) > 0;
            }
            set
            {
                if (value) Flags |= 1;
                else Flags &= 254;
            }
        }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes){
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN)){
                Data = io.ReadUInt16();
                Type = (VMSlotScope)io.ReadUInt16();
                Flags = io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Data);
                io.Write((ushort)Type);
                io.Write(Flags);
            }
        }
        #endregion

        public override string ToString()
        {
            return "Go To Routing Slot (" + Type.ToString() + ": #" + Data + ")";
        }
    }

}

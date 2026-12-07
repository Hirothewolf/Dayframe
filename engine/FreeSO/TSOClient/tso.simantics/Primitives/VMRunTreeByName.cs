using FSO.Files.Utils;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.Engine.Diagnostics;
using System.IO;

namespace FSO.SimAntics.Engine.Primitives
{
    public class VMRunTreeByName : VMPrimitiveHandler
    {
        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMRunTreeByNameOperand)args;
            // FS-10 (DF-VM-07): in TS1 only destinations 0 to 2 exist; any other value is the original's error 44.
            if (context.VM.TS1 && operand.Destination > 2)
                throw new VMSimAnticsError(VMSimAnticsError.BadCallByNameParameter, $"run tree by name destination {operand.Destination}");
            if (context.StackObject == null) return VMPrimitiveExitCode.GOTO_FALSE;

            string name;
            STR res = null;
            if (operand.StringScope == 1)
            {//global
                res = context.Global.Resource.Get<STR>(operand.StringTable);
            }
            else
            {//local
                if (context.Routine.ID >= 8192 && context.ScopeResource.SemiGlobal != null) res = context.ScopeResource.SemiGlobal.Get<STR>(operand.StringTable);
                if (res == null) res = context.ScopeResource.Get<STR>(operand.StringTable); 
            }
            if (res == null) return VMPrimitiveExitCode.GOTO_FALSE;
            name = res.GetString(operand.StringID-1);

            if (context.StackObject.TreeByName == null) return VMPrimitiveExitCode.GOTO_FALSE;
            if (context.StackObject.TreeByName.ContainsKey(name))
            {
                var tree = context.StackObject.TreeByName[name];

                if (operand.Destination == 2)
                {
                    var depth = context.Thread.Stack.Count;
                    context.Thread.ExecuteSubRoutine(context, (VMRoutine)tree.bhav, context.StackObject.Object, new VMSubRoutineOperand(context.Thread.TempRegisters));
                    // TS1 (FIRE-and-callee 2.1): the push is a record of the callee vector {StackObject, depth}; the frame keeps its Callee (what runs is unchanged)
                    if (context.VM.TS1 && context.Thread.Stack.Count > depth) context.Thread.Stack[context.Thread.Stack.Count - 1].TS1RecordCallee = context.StackObject;
                    return VMPrimitiveExitCode.CONTINUE;
                    //push onto my stack - acts like a subroutine.
                }
                else if (operand.Destination == 0)
                {
                    var result = context.Thread.RunInMyStack((VMRoutine)tree.bhav, context.StackObject.Object, context.Thread.TempRegisters, context.StackObject)
                        ? VMPrimitiveExitCode.GOTO_TRUE : VMPrimitiveExitCode.GOTO_FALSE;
                    return (context.VM.Aborting) ? VMPrimitiveExitCode.ERROR : result;
                    //run in my stack
                }
                else
                {
                    // FS-10: not gated; it only prevents a NullReferenceException (an object without a thread).
                    if (context.StackObject.Thread == null) return VMPrimitiveExitCode.GOTO_FALSE;
                    var result = context.StackObject.Thread.RunInMyStack((VMRoutine)tree.bhav, context.StackObject.Object, context.Thread.TempRegisters, context.StackObject)
                        ? VMPrimitiveExitCode.GOTO_TRUE : VMPrimitiveExitCode.GOTO_FALSE;
                    return (context.VM.Aborting) ? VMPrimitiveExitCode.ERROR : result;
                    //run in stack obj's stack
                }
                //found it! now lets call the tree ;)
            }
            else
            {
                return VMPrimitiveExitCode.GOTO_FALSE;
            }
        }
    }

    public class VMRunTreeByNameOperand : VMPrimitiveOperand
    {
        public ushort StringTable { get; set; }
        public byte StringScope { get; set; }
        public byte Unused;
        public byte StringID { get; set; }
        public byte Destination { get; set; }

        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                StringTable = io.ReadUInt16();
                StringScope = io.ReadByte();
                Unused = io.ReadByte();
                StringID = io.ReadByte();
                Destination = io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(StringTable);
                io.Write(StringScope);
                io.Write(Unused);
                io.Write(StringID);
                io.Write(Destination);
            }
        }
    }
}

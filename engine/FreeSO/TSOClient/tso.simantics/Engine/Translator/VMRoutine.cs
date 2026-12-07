using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Primitives;

namespace FSO.SimAntics
{
    public class VMRoutine
    {
        public VMRoutine(){
        }

        public byte Type;
        public VMInstruction[] Instructions;
        public ushort Locals;
        public ushort Arguments;
        public ushort ID;

        /** Run time info **/
        public VMFunctionRTI Rti;

        public BHAV Chunk;
        public uint RuntimeVer;

        /// <summary>The highest primitive opcode TS1 knows (FS-11).</summary>
        public const ushort MaxTS1Primitive = 0x33;

        public virtual VMPrimitiveExitCode Execute(VMStackFrame frame, out VMInstruction instruction)
        {
            instruction = frame.GetCurrentInstruction();
            var opcode = instruction.Opcode;

            if (opcode >= 256)
            {
                frame.Thread.ExecuteSubRoutine(frame, opcode, (VMSubRoutineOperand)instruction.Operand);
                return VMPrimitiveExitCode.CONTINUE;
            }


            // FS-11 (QE-2): TS1 has primitives 0 to 0x33 only. A node with a higher primitive opcode is an object error
            // (code 5), even where FreeSO registers a TSO primitive. No shipped TS1 tree uses one (scan, P-05).
            if (opcode > MaxTS1Primitive && frame.Thread?.Context?.VM?.TS1 == true)
                throw new Engine.Diagnostics.VMSimAnticsError(Engine.Diagnostics.VMSimAnticsError.UnknownPrimitive,
                    $"primitive opcode {opcode} (0x{opcode:X2}) does not exist in TS1");

            var primitive = VMContext.Primitives[opcode];
            if (primitive == null)
            {
                frame.Thread?.ReportWarning(Engine.Diagnostics.VMFailureKind.UnimplementedPrimitive, "the true branch is taken",
                    $"opcode {opcode} has no implementation");
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            VMPrimitiveHandler handler = primitive.GetHandler();
            return handler.Execute(frame, instruction.Operand);
        }
    }


    public class VMFunctionRTI
    {
        public string Name;
    }
}

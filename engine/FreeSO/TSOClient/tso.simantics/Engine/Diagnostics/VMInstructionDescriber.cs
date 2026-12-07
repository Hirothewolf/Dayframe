using System;
using System.Collections.Generic;
using System.Reflection;
using FSO.Content;
using FSO.SimAntics.Engine.Primitives;
using FSO.SimAntics.Primitives;

namespace FSO.SimAntics.Engine.Diagnostics
{
    /// <summary>Readable names for routines, objects and instructions, used by failure reports and tools.</summary>
    public static class VMInstructionDescriber
    {
        private const int MaxOperandParts = 12;

        public static string RoutineName(VMRoutine routine)
        {
            if (routine == null) return "(no routine)";
            var name = routine.Rti?.Name;
            if (string.IsNullOrWhiteSpace(name)) name = routine.Chunk?.ChunkLabel;
            return string.IsNullOrWhiteSpace(name) ? $"#{routine.ID}" : name.Trim();
        }

        public static string RoutineLabel(VMRoutine routine)
            => routine == null ? "(no routine)" : $"{RoutineName(routine)} (0x{routine.ID:X4})";

        public static string ObjectLabel(GameObject obj)
        {
            if (obj?.OBJ == null) return "(no object)";
            var name = obj.OBJ.ChunkLabel;
            return string.IsNullOrWhiteSpace(name) ? $"[{obj.OBJ.GUID:X8}]" : $"{name.Trim()} [{obj.OBJ.GUID:X8}]";
        }

        /// <summary>The registered primitive name, or "unimplemented_N" for an opcode FreeSO does not implement.</summary>
        public static string PrimitiveName(ushort opcode)
        {
            if (opcode >= 256) return "call";
            var primitive = opcode < VMContext.Primitives.Length ? VMContext.Primitives[opcode] : null;
            return primitive?.Name ?? $"unimplemented_{opcode}";
        }

        /// <summary>253 is the "error" exit; 254 and 255 return true and false.</summary>
        public static string Pointer(byte pointer)
        {
            switch (pointer)
            {
                case 253: return "error";
                case 254: return "return true";
                case 255: return "return false";
                default: return pointer.ToString();
            }
        }

        public static VMInstruction InstructionAt(VMRoutine routine, byte node)
            => routine?.Instructions != null && node < routine.Instructions.Length ? routine.Instructions[node] : null;

        public static string Branches(VMRoutine routine, byte node)
        {
            var instruction = InstructionAt(routine, node);
            return instruction == null ? "" : $"true->{Pointer(instruction.TruePointer)} false->{Pointer(instruction.FalsePointer)}";
        }

        /// <summary>"primitive operands" for the instruction at <paramref name="node"/> of the frame's routine.</summary>
        public static string DescribeInstruction(VMStackFrame frame, byte node)
        {
            var instruction = InstructionAt(frame?.Routine, node);
            if (instruction == null) return $"node {node} is outside the routine";
            if (instruction.Opcode < 256)
                return (PrimitiveName(instruction.Opcode) + " " + DescribeOperand(instruction.Operand)).TrimEnd();
            return $"call {DescribeCallTarget(ResolveCall(frame, instruction.Opcode), instruction.Opcode)} {DescribeOperand(instruction.Operand)}".TrimEnd();
        }

        public static string DescribeCallTarget(VMRoutine target, ushort opcode)
        {
            if (target == null) return $"missing routine 0x{opcode:X4}";
            var empty = target.Instructions == null || target.Instructions.Length == 0 ? " [empty]" : "";
            return RoutineLabel(target) + empty;
        }

        /// <summary>The routine a call opcode reaches from this frame, as VMThread resolves it; null if there is none.</summary>
        public static VMRoutine ResolveCall(VMStackFrame frame, ushort opcode)
        {
            try
            {
                if (opcode >= 8192) return frame.ScopeResource.SemiGlobal?.GetRoutine(opcode) as VMRoutine;
                if (opcode >= 4096) return frame.ScopeResource.GetRoutine(opcode) as VMRoutine;
                return frame.Global?.Resource?.GetRoutine(opcode) as VMRoutine;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Operand fields as "Name=Value". Expressions and calls get a compact form.</summary>
        public static string DescribeOperand(VMPrimitiveOperand operand)
        {
            switch (operand)
            {
                case null:
                    return "";
                case VMExpressionOperand e:
                    return $"{e.LhsOwner}[{e.LhsData}] {e.Operator} {e.RhsOwner}[{e.RhsData}]";
                case VMSubRoutineOperand s:
                    return $"args=[{string.Join(",", s.Arguments ?? Array.Empty<short>())}]" + (s.UseTemp0 ? " (temps)" : "");
            }

            var parts = new List<string>();
            foreach (var member in operand.GetType().GetMembers(BindingFlags.Public | BindingFlags.Instance))
            {
                if (parts.Count >= MaxOperandParts) break;
                object value;
                try
                {
                    if (member is PropertyInfo property && property.CanRead && property.GetIndexParameters().Length == 0 && IsSimple(property.PropertyType))
                        value = property.GetValue(operand);
                    else if (member is FieldInfo field && IsSimple(field.FieldType))
                        value = field.GetValue(operand);
                    else
                        continue;
                }
                catch (Exception)
                {
                    continue;
                }
                parts.Add($"{member.Name}={value}");
            }
            return string.Join(" ", parts);
        }

        private static bool IsSimple(Type type) => type.IsPrimitive || type.IsEnum || type == typeof(string);
    }
}

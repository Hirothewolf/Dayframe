using System;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.Files.Utils;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    /// <summary>TS1 (C-FX, A2): decoded Special Effect (prim 35) event payload emitted via VM.OnTS1SpecialEffect.</summary>
    public struct VMSpecialEffectEvent
    {
        public VMEntity Caller;
        public VMEntity StackObject;
        public bool IsCameraCenter;
        public bool PiPShow;
        public bool PiPHide;
        public bool NoViewportClip;
        public bool TakePhoto;
        public int SizePx;
        public int Zoom;
        public int TimeoutMs;
        public string Caption;
    }

    /// <summary>Dayframe measurement aid: one TS1 Special Effect (prim 35) step, handed to VMSpecialEffect.TS1FxTrace when set.</summary>
    public class VMSpecialEffectTrace
    {
        public VMStackFrame Frame;
        public VMSpecialEffectOperand Operand;
        public VMSpecialEffectEvent Event;
        public byte StepBefore;
        public byte StepAfter;
        public bool IsCheck;
        public bool Dispatched;
        public bool ThrewNullError;
        public VMPrimitiveExitCode Result;
    }

    public class VMSpecialEffect : VMPrimitiveHandler
    {
        /// <summary>Dayframe measurement aid (TS1 only, set by probes).</summary>
        public static Action<VMSpecialEffectTrace> TS1FxTrace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            //string table 305 used by this primitive for screenshot caption
            var operand = (VMSpecialEffectOperand)args;
            if (!context.VM.TS1)
                return VMPrimitiveExitCode.GOTO_TRUE;

            if (context.StackObject == null)
            {
                TS1FxTrace?.Invoke(new VMSpecialEffectTrace
                {
                    Frame = context,
                    Operand = operand,
                    IsCheck = context.Thread.IsCheck,
                    ThrewNullError = true,
                    Result = VMPrimitiveExitCode.ERROR
                });
                throw new VMSimAnticsError(VMSimAnticsError.SpecialEffectNullTarget, "Special Effect: null StackObject");
            }

            if (context.Thread.IsCheck)
            {
                var evt = DispatchTS1Effect(context, operand);
                TS1FxTrace?.Invoke(new VMSpecialEffectTrace
                {
                    Frame = context,
                    Operand = operand,
                    Event = evt,
                    IsCheck = true,
                    Dispatched = true,
                    Result = VMPrimitiveExitCode.GOTO_TRUE
                });
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            if (context.SpecialEffectNode != context.InstructionPointer)
            {
                context.SpecialEffectNode = context.InstructionPointer;
                context.SpecialEffectStep = 0;
            }

            byte stepBefore = context.SpecialEffectStep;
            switch (stepBefore)
            {
                case 0:
                    // C-FX 2 (0x44aae6 -> 0x46dae0(0xb, 1)): State 0 sets SimGlobals[11] = 1.
                    context.VM.SetGlobalValue(11, 1);
                    context.SpecialEffectStep = 1;
                    TS1FxTrace?.Invoke(new VMSpecialEffectTrace
                    {
                        Frame = context,
                        Operand = operand,
                        StepBefore = 0,
                        StepAfter = 1,
                        Result = VMPrimitiveExitCode.CONTINUE_NEXT_TICK
                    });
                    return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                case 1:
                    context.SpecialEffectStep = 2;
                    var evt = DispatchTS1Effect(context, operand);
                    TS1FxTrace?.Invoke(new VMSpecialEffectTrace
                    {
                        Frame = context,
                        Operand = operand,
                        Event = evt,
                        StepBefore = 1,
                        StepAfter = 2,
                        Dispatched = true,
                        Result = VMPrimitiveExitCode.CONTINUE_NEXT_TICK
                    });
                    return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                default:
                    context.SpecialEffectStep = 0;
                    TS1FxTrace?.Invoke(new VMSpecialEffectTrace
                    {
                        Frame = context,
                        Operand = operand,
                        StepBefore = stepBefore,
                        StepAfter = 0,
                        Result = VMPrimitiveExitCode.GOTO_TRUE
                    });
                    return VMPrimitiveExitCode.GOTO_TRUE;
            }
        }

        private static VMSpecialEffectEvent DispatchTS1Effect(VMStackFrame context, VMSpecialEffectOperand operand)
        {
            byte flags = (byte)operand.Flags;
            bool isCameraCenter = (flags & 0x08) != 0;
            bool pipShow = !isCameraCenter && (flags & 0x01) != 0;
            bool pipHide = !isCameraCenter && (flags & 0x01) == 0;
            bool noViewportClip = (flags & 0x04) != 0;
            bool takePhoto = (flags & 0x10) != 0;
            int sizePx = operand.Size <= 0 ? 100 : operand.Size == 1 ? 200 : 300;
            int timeoutMs = operand.Timeout * 1000;

            string caption = null;
            if (operand.StrIndex > 0)
            {
                var strTable = ResolveStr305(context);
                var raw = strTable?.GetString(operand.StrIndex - 1);
                if (raw != null)
                {
                    caption = context.Caller != null
                        ? VMDialogHandler.ParseDialogString(context, raw, strTable)
                        : raw;
                }
            }

            if (isCameraCenter)
            {
                if (VM.TS1AutoCenter)
                {
                    if (VM.UseWorld && context.StackObject.WorldUI != null)
                        context.VM.Context.World?.CenterTo(context.StackObject.WorldUI);
                }
                else
                {
                    // A2.3: when Auto-Center is disabled, skip centering and clear photo capture.
                    takePhoto = false;
                }
            }

            var evt = new VMSpecialEffectEvent
            {
                Caller = context.Caller,
                StackObject = context.StackObject,
                IsCameraCenter = isCameraCenter,
                PiPShow = pipShow,
                PiPHide = pipHide,
                NoViewportClip = noViewportClip,
                TakePhoto = takePhoto,
                SizePx = sizePx,
                Zoom = operand.Zoom,
                TimeoutMs = timeoutMs,
                Caption = caption
            };
            context.VM.SignalTS1SpecialEffect(evt);
            return evt;
        }

        public static STR ResolveStr305(VMStackFrame context)
        {
            STR strTable = null;
            var id = context.Routine?.ID ?? 0;
            if (id > 0 && id < 4096)
                strTable = context.Global?.Resource?.Get<STR>(305);
            else if (id >= 8192)
                strTable = context.CodeOwner?.Resource?.SemiGlobal?.Get<STR>(305);
            if (strTable == null)
                strTable = context.CodeOwner?.Resource?.Get<STR>(305);
            return strTable;
        }
    }

    public class VMSpecialEffectOperand : VMPrimitiveOperand
    {
        public ushort Timeout;
        public sbyte Size;
        public sbyte Zoom;
        public sbyte Flags;
        public sbyte StrIndex;

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN)){
                Timeout = io.ReadUInt16();
                Size = (sbyte)io.ReadByte();
                Zoom = (sbyte)io.ReadByte();
                Flags = (sbyte)io.ReadByte();
                StrIndex = (sbyte)io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(Timeout);
                io.Write(Size);
                io.Write(Zoom);
                io.Write(Flags);
                io.Write(StrIndex);
            }
        }
        #endregion
    }
}

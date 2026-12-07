using System;
using FSO.SimAntics.Engine;
using FSO.Files.Utils;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using System.IO;

namespace FSO.SimAntics.Primitives
{
    public class VMGotoRelativePosition : VMPrimitiveHandler
    {
        // TS1 (C-GOTO 4): Location 0..7 cardinal-only side masks; odd diagonals enable the two adjacent cardinal sides.
        private static readonly byte[] TS1LocationSideMasks = { 0x01, 0x05, 0x04, 0x14, 0x10, 0x50, 0x40, 0x41 };

        // Optional diagnostic trace hook for LotSweep DAYFRAME_GOTO_CHECK; strictly null in normal runs.
        public static Action<VMStackFrame, VMGotoRelativePositionOperand, SLOTItem, VMPrimitiveExitCode> TS1GotoRelativeTrace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMGotoRelativePositionOperand)args;

            if (context.Thread.IsCheck) return VMPrimitiveExitCode.GOTO_FALSE;

            var obj = context.StackObject;
            if (obj == null)
            {
                if (context.VM.TS1) TS1GotoRelativeTrace?.Invoke(context, operand, null, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            if (obj.Position == LotTilePos.OUT_OF_WORLD)
            {
                if (context.VM.TS1) TS1GotoRelativeTrace?.Invoke(context, operand, null, VMPrimitiveExitCode.GOTO_FALSE);
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            var slot = new SLOTItem { Type = 3, Standing = 1 };

            if (context.VM.TS1)
            {
                var loc = (int)operand.Location;
                if (operand.Location == VMGotoRelativeLocation.OnTopOf)
                {
                    slot.MinProximity = 16;
                    slot.MaxProximity = 16;
                    slot.OptimalProximity = 16;
                }
                else if (loc >= 0 && loc <= 7)
                {
                    slot.MinProximity = 16;
                    slot.MaxProximity = 16;
                    slot.OptimalProximity = 16;
                    slot.Rsflags |= (SLOTFlags)TS1LocationSideMasks[loc];
                }
                else
                {
                    // AnywhereNear (-1) or out-of-range (< -2 or > 7): cardinal sides 0, 2, 4, 6 (0x55), prox (16, 32, 16).
                    slot.MinProximity = 16;
                    slot.MaxProximity = 32;
                    slot.OptimalProximity = 16;
                    slot.Rsflags |= (SLOTFlags)0x55;
                }

                // C-GOTO 3 & 8 (B1-goto-routing.md): operand [op+6] bit 0x04 maps to SLOT bit 15 (0x8000 = AllowDifferentAlts)
                // which skips the 4-corner same-room / diagonal-split check in 0x481663 without bypassing portals or 0x435a8f.
                if (operand.IgnoreRooms) slot.Rsflags |= SLOTFlags.AllowDifferentAlts;

                // C-GOTO 5 & 11 (B1-goto-routing.md, 0x45c4fa & 0x483fc1):
                // -2 = FaceTowardsObject, -1 = FaceAwayFromObject everywhere (-3 = FaceAnywhere), 0..7 = rotated dir.
                slot.Facing = (SLOTFacing)operand.Direction;
            }
            else
            {
                if (operand.Location != VMGotoRelativeLocation.OnTopOf) { //default slot is on top of

                    if (operand.Location == VMGotoRelativeLocation.AnywhereNear) {
                        slot.MinProximity = 16;
                        slot.MaxProximity = 32; //diamond shaped
                        slot.OptimalProximity = 16;
                        slot.Rsflags |= (SLOTFlags)255;
                    }
                    else
                    {
                        slot.MinProximity = 16;
                        slot.MaxProximity = 24;
                        slot.Rsflags |= (SLOTFlags)(1 << (((int)operand.Location) % 8));
                    }
                }

                if (operand.Direction == VMGotoRelativeDirection.AnyDirection) slot.Facing = SLOTFacing.FaceAnywhere; //TODO: verify. not sure where this came from?
                else slot.Facing = (SLOTFacing)operand.Direction;
            }

            if (context.VM.TS1) TS1GotoRelativeTrace?.Invoke(context, operand, slot, VMPrimitiveExitCode.CONTINUE);

            var pathFinder = context.Thread.PushNewRoutingFrame(context, !operand.NoFailureTrees);
            pathFinder.InitRoutes(slot, context.StackObject);

            return VMPrimitiveExitCode.CONTINUE;
        }
    }

    public class VMGotoRelativePositionOperand : VMPrimitiveOperand
    {
        /** How long to meander around objects **/
        public ushort OldTrapCount { get; set; }
        public VMGotoRelativeLocation Location { get; set; }
        public VMGotoRelativeDirection Direction { get; set; }
        public ushort RouteCount { get; set; }
        public VMGotoRelativeFlags Flags { get; set; }

        public bool NoFailureTrees
        {
            get
            {
                return (Flags & VMGotoRelativeFlags.NoFailureTrees) > 0;
            }
            set
            {
                Flags = (Flags & ~VMGotoRelativeFlags.NoFailureTrees);
                if (value) Flags |= VMGotoRelativeFlags.NoFailureTrees;
            }
        }

        public bool AllowDiffAlt
        {
            get
            {
                return (Flags & VMGotoRelativeFlags.AllowDiffAlt) > 0;
            }
            set
            {
                Flags = (Flags & ~VMGotoRelativeFlags.AllowDiffAlt);
                if (value) Flags |= VMGotoRelativeFlags.AllowDiffAlt;
            }
        }

        public bool IgnoreRooms
        {
            get
            {
                return (Flags & VMGotoRelativeFlags.IgnoreRooms) > 0;
            }
            set
            {
                Flags = (Flags & ~VMGotoRelativeFlags.IgnoreRooms);
                if (value) Flags |= VMGotoRelativeFlags.IgnoreRooms;
            }
        }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes){
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN)){
                OldTrapCount = io.ReadUInt16();
                Location = (VMGotoRelativeLocation)((sbyte)io.ReadByte());
                Direction = (VMGotoRelativeDirection)((sbyte)io.ReadByte());
                RouteCount = io.ReadUInt16();
                Flags = (VMGotoRelativeFlags)io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write(OldTrapCount);
                io.Write((byte)Location);
                io.Write((byte)Direction);
                io.Write(RouteCount);
                io.Write((byte)Flags);
            }
        }
        #endregion
    }

    public enum VMGotoRelativeDirection
    {
        Facing = -2,
        AnyDirection = -1,
        SameDirection = 0,
        FortyFiveDegreesRightOfSameDirection = 1,
        NinetyDegreesRightOfSameDirection = 2,
        FortyFiveDegreesLeftOfOpposingDirection = 3,
        OpposingDirection = 4,
        FortyFiveDegreesRightOfOpposingDirection = 5,
        NinetyDegreesRightOfOpposingDirection = 6,
        FortyFiveDegreesLeftOfSameDirection = 7
    }

    public enum VMGotoRelativeLocation {
        OnTopOf = -2,
        AnywhereNear = -1,
        InFrontOf = 0,
        FrontAndToRightOf = 1,
        ToTheRightOf = 2,
        BehindAndToRightOf = 3,
        Behind = 4,
        BehindAndToTheLeftOf = 5,
        ToTheLeftOf = 6,
        InFrontAndToTheLeftOf = 7
    }

    [Flags]
    public enum VMGotoRelativeFlags : byte
    {
        AllowDiffAlt = 0x1,
        NoFailureTrees = 0x2,
        IgnoreRooms = 0x4
    }
}

using System;
using System.Collections.Generic;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.Files.Utils;
using FSO.LotView;
using FSO.LotView.Model;
using FSO.Files.Formats.IFF.Chunks;
using System.IO;
using FSO.SimAntics.Model;

namespace FSO.SimAntics.Primitives
{
    /// <summary>Dayframe measurement aid: one TS1 Look Towards (prim 22) call, handed to VMLookTowards.TS1LookTrace when set.</summary>
    public class VMLookTowardsTrace
    {
        public VMStackFrame Frame;
        public VMLookTowardsMode Mode;
        public short Posture;
        public short StackObjectID;
        public bool StackObjectNull;
        public bool PushedRoutingFrame;
        public bool ThrewNullError;
        public float TargetRadianDirection;
        public VMPrimitiveExitCode Result;
    }

    // This primitive allows the sim to look at objects or other people eg. when talking to them. Not important right now
    // but crucial for tv/eating conversations to make sense

    public class VMLookTowards : VMPrimitiveHandler
    {
        /// <summary>Dayframe measurement aid (TS1 only, set by probes).</summary>
        public static Action<VMLookTowardsTrace> TS1LookTrace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMLookTowardsOperand)args;
            //TODO: primitive fails if object calls it
            VMAvatar sim = (VMAvatar)context.Caller;
            bool ts1 = context.VM.TS1;
            short posture = ts1 ? sim.GetPersonData(VMPersonDataVariable.Posture) : (short)0;

            var result = new VMFindLocationResult();
            result.Position = new LotTilePos(sim.Position);

            LotTilePos pos = new LotTilePos();
            switch (operand.Mode)
            {
                case VMLookTowardsMode.HeadTowardsObject:
                    //set default state
                    // TS1 (C-LOOK 3): HeadSeekState = 1 only when StackObjectID != 0, else 0.
                    sim.SetPersonData(VMPersonDataVariable.HeadSeekObject, context.StackObjectID);
                    sim.SetPersonData(VMPersonDataVariable.HeadSeekState, (short)(ts1 && context.StackObjectID == 0 ? 0 : 1));
                    sim.SetPersonData(VMPersonDataVariable.HeadSeekLimitAction, 1); //look back on limit?
                    sim.SetPersonData(VMPersonDataVariable.HeadSeekFinishAction, 0); //unknown
                    sim.SetPersonData(VMPersonDataVariable.HeadSeekTimeout, 0); //forever
                    if (ts1)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = context.StackObject == null,
                            Result = VMPrimitiveExitCode.GOTO_TRUE
                        });
                    }
                    return VMPrimitiveExitCode.GOTO_TRUE; //TODO: turning head towards things, with head seek timeout
                case VMLookTowardsMode.BodyTowardsCamera:
                    if (!ts1) return VMPrimitiveExitCode.GOTO_TRUE; //does not work in TSO
                    // TS1 (C-LOOK 4): Modes 1..3 require Posture == 0, else return GOTO_FALSE immediately without standing up.
                    if (posture != 0)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = context.StackObject == null,
                            Result = VMPrimitiveExitCode.GOTO_FALSE
                        });
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    }
                    var rot = context.VM.Context.World?.State.Rotation ?? WorldRotation.TopLeft;
                    GetCameraForwardDelta(rot, out int dx, out int dy);
                    var camTarget = new LotTilePos((short)(sim.Position.x + dx), (short)(sim.Position.y + dy), sim.Position.Level);
                    result.RadianDirection = (float)GetDirectionTo(sim.Position, camTarget);
                    sim.SetValue(VMStackObjectVariable.RoutePrefference, 0);
                    break;
                case VMLookTowardsMode.BodyTowardsStackObj:
                    if (ts1 && posture != 0)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = context.StackObject == null,
                            Result = VMPrimitiveExitCode.GOTO_FALSE
                        });
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    }
                    if (ts1 && context.StackObject == null)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = true,
                            ThrewNullError = true,
                            Result = VMPrimitiveExitCode.ERROR
                        });
                        throw new VMSimAnticsError(VMSimAnticsError.LookTowardsNullTarget, "LookTowards Mode 2: null StackObject");
                    }
                    result.RadianDirection = (float)GetDirectionTo(sim.Position, context.StackObject.Position);
                    break;
                case VMLookTowardsMode.BodyAwayFromStackObj:
                    if (ts1 && posture != 0)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = context.StackObject == null,
                            Result = VMPrimitiveExitCode.GOTO_FALSE
                        });
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    }
                    if (ts1 && context.StackObject == null)
                    {
                        TS1LookTrace?.Invoke(new VMLookTowardsTrace
                        {
                            Frame = context,
                            Mode = operand.Mode,
                            Posture = posture,
                            StackObjectID = context.StackObjectID,
                            StackObjectNull = true,
                            ThrewNullError = true,
                            Result = VMPrimitiveExitCode.ERROR
                        });
                        throw new VMSimAnticsError(VMSimAnticsError.LookTowardsNullTarget, "LookTowards Mode 3: null StackObject");
                    }
                    result.RadianDirection = (float)GetDirectionTo(sim.Position, context.StackObject.Position);
                    result.RadianDirection = (float)((result.RadianDirection + Math.PI) % (Math.PI*2));
                    break;
                case VMLookTowardsMode.BodyTowardsAverageStackObj:
                    foreach (var obj in context.StackObject.MultitileGroup.Objects)
                        pos += obj.Position;
                    pos /= context.StackObject.MultitileGroup.Objects.Count;
                    result.RadianDirection = (float)GetDirectionTo(sim.Position, pos);
                    break;
                case VMLookTowardsMode.BodyAwayFromAverageStackObj:
                    foreach (var obj in context.StackObject.MultitileGroup.Objects)
                        pos += obj.Position;
                    pos /= context.StackObject.MultitileGroup.Objects.Count;
                    result.RadianDirection = (float)GetDirectionTo(sim.Position, pos);
                    result.RadianDirection = (float)((result.RadianDirection + Math.PI) % (Math.PI * 2));
                    break;
            }

            if (context.Thread.IsCheck)
            {
                if (ts1)
                {
                    TS1LookTrace?.Invoke(new VMLookTowardsTrace
                    {
                        Frame = context,
                        Mode = operand.Mode,
                        Posture = posture,
                        StackObjectID = context.StackObjectID,
                        StackObjectNull = context.StackObject == null,
                        TargetRadianDirection = result.RadianDirection,
                        Result = VMPrimitiveExitCode.GOTO_FALSE
                    });
                }
                return VMPrimitiveExitCode.GOTO_FALSE;
            }

            if (operand.Mode == VMLookTowardsMode.FSODirectControl)
            {
                var directControl = context.Thread.PushNewDirectControlFrame(context);
                directControl.Init();
            }
            else
            {
                var pathFinder = context.Thread.PushNewRoutingFrame(context, false); //use the path finder to do the turn animation.
                pathFinder.InitRoutes(new List<VMFindLocationResult>() { result });
                if (ts1)
                {
                    TS1LookTrace?.Invoke(new VMLookTowardsTrace
                    {
                        Frame = context,
                        Mode = operand.Mode,
                        Posture = posture,
                        StackObjectID = context.StackObjectID,
                        StackObjectNull = context.StackObject == null,
                        PushedRoutingFrame = true,
                        TargetRadianDirection = result.RadianDirection,
                        Result = VMPrimitiveExitCode.CONTINUE
                    });
                }
            }

            return VMPrimitiveExitCode.CONTINUE;
        }

        // C-LOOK 5 (0x45aafa): literal Sims.exe world delta per camera rotation (0..3).
        private static void GetCameraForwardDelta(WorldRotation rot, out int dx, out int dy)
        {
            switch (rot)
            {
                case WorldRotation.TopRight: dx = -16; dy = 16; break;
                case WorldRotation.BottomRight: dx = -16; dy = -16; break;
                case WorldRotation.BottomLeft: dx = 16; dy = -16; break;
                default: dx = 16; dy = 16; break; // TopLeft
            }
        }

        private double GetDirectionTo(LotTilePos pos1, LotTilePos pos2)
        {
            return Math.Atan2(pos2.x - pos1.x, -(pos2.y - pos1.y));
        }
        private SLOTFlags RadianToFlags(double rad)
        {
            int result = (int)(Math.Round((rad / (Math.PI * 2)) * 8) + 80) % 8; //for best results, make sure rad is >-pi and <pi
            return (SLOTFlags)(1 << result);
        }
    }

    public class VMLookTowardsOperand : VMPrimitiveOperand
    {
        public VMLookTowardsMode Mode { get; set; }

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Mode = (VMLookTowardsMode)io.ReadByte();
            }
        }

        public void Write(byte[] bytes) {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write((byte)Mode);
            }
        }
        #endregion
    }

    public enum VMLookTowardsMode : byte
    {
        HeadTowardsObject = 0,
        BodyTowardsCamera = 1,
        BodyTowardsStackObj = 2,
        BodyAwayFromStackObj = 3,
        BodyTowardsAverageStackObj = 4,
        BodyAwayFromAverageStackObj = 5,

        FSODirectControl = 255
    }
}

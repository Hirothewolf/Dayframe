using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.Common.Utils;
using FSO.SimAntics.Model.Routing;
using FSO.SimAntics.Marshals.Threads;
using FSO.SimAntics.Model;

namespace FSO.SimAntics.Engine
{
    public class VMSlotParser
    {
        public const double ANGLE_ERROR = -0.1f;

        public List<VMFindLocationResult> Results;
        public VMRouteFailCode FailCode = VMRouteFailCode.NoValidGoals;
        public VMEntity Blocker = null;

        public SLOTItem Slot;

        /// <summary>
        /// SPEC-SNAP-01 (TS1 snap only): test walls on the move from the moving entity's current position to the
        /// candidate (W2-W5) instead of the raycast from the candidate to the slot's object. Routing goals leave it off.
        /// </summary>
        public bool Ts1SnapWallCheck;

        // Optional diagnostic trace hook for LotSweep DAYFRAME_GOTO_CHECK; strictly null in normal runs.
        public static Action<VMTS1SlotGoalTrace> TS1SlotGoalTrace;

        private static VMRouteFailCode[] FailPrio = {
            VMRouteFailCode.NoValidGoals,
            VMRouteFailCode.NoChair,
            VMRouteFailCode.DestTileOccupiedPerson,
            VMRouteFailCode.DestTileOccupied,
        };

        private SLOTFlags Flags;
        private int MinProximity;
        private int MaxProximity;
        private int DesiredProximity;

        private bool OnlySit
        {
            get
            {
                return (Slot.Sitting > 0 && Slot.Standing == 0);
            }
        }

        public VMSlotParser(SLOTItem slot)
        {
            Slot = slot;
            Flags = slot.Rsflags;

            MinProximity = slot.MinProximity;
            MaxProximity = slot.MaxProximity;
            DesiredProximity = slot.OptimalProximity;


            if (MaxProximity == 0) { MaxProximity = MinProximity; }
            if (DesiredProximity == 0) { DesiredProximity = MinProximity; }
        }

        // TODO: float values may desync if devices are not both x86 or using a different C# library. 
        // Might need to replace with fixed point library for position and rotation

        /// <summary>
        /// This method will find all the avaliable locations within the criteria ordered by proximity to the optimal proximity
        /// External functions can then decide which is most desirable. E.g. the nearest slot to the object may be the longest route if
        /// its in another room.
        /// </summary>
        /// <param name="obj"></param>
        /// <param name="slot"></param>
        /// <param name="context"></param>
        /// <returns></returns>
        public List<VMFindLocationResult> FindAvaliableLocations(VMEntity obj, VMContext context, VMEntity caller)
        {
            /**
             * Start at min proximity and circle around the object to find the avaliable locations.
             * Then pick the one nearest to the optimal value
             */

            /**
             * ------ MAJOR TODO: ------
             * Avoid vector math at all costs! Small differences in hardware could cause desyncs.
             * This really goes for all areas of the SimAntics engine, but here it's particularly bad. 
             */
            Vector2 center;
            if (OnlySit) FailCode = VMRouteFailCode.NoChair;

            // if we need to use the average location of an object group, it needs to be calculated.
            if (((Flags & SLOTFlags.UseAverageObjectLocation) > 0) && (obj.MultitileGroup.MultiTile)) {
                center = new Vector2(0, 0);
                var objs = obj.MultitileGroup.Objects;
                for (int i = 0; i < objs.Count; i++)
                {
                    center += new Vector2(objs[i].Position.x/16f, objs[i].Position.y/16f);
                }
                center /= objs.Count;
            } else center = new Vector2(obj.Position.x/16f, obj.Position.y/16f);

            var onPoint = ((int)Flags & 255) == 0 || Slot.Offset != new Vector3(); //

            //add offset of slot if it exists. must be rotated to be relative to object
            var dir = ((Flags & SLOTFlags.Absolute) > 0 && !onPoint) ? 0 : obj.RadianDirection;
            var rotOff = Vector3.Transform(Slot.Offset, Matrix.CreateRotationZ(dir));
            var circleCtr = new Vector2(center.X + rotOff.X / 16, center.Y + rotOff.Y / 16);

            sbyte level = (sbyte)(obj.Position.Level + (int)Math.Floor(Slot.Offset.Z / 15));

            ushort room = context.VM.Context.GetRoomAt(obj.Position);
            Results = new List<VMFindLocationResult>();

            if ((Flags & SLOTFlags.SnapToDirection) > 0)
            { //snap to the specified direction, on the specified point.
                double baseRot;
                if (Slot.Facing > SLOTFacing.FaceAwayFromObject)
                {
                    // bit of a legacy thing here. Facing field did not use to exist,
                    // which is why SnapToDirection was hacked to use the directional flags.
                    // now that it exists, it is used instead, to encode the same information...
                    // just transform back into old format.
                    Flags |= (SLOTFlags)(1 << (int)Slot.Facing);
                }
                else
                {
                    if (((int)Flags & 255) == 0) Flags |= SLOTFlags.NORTH;
                }

                var flagRot = DirectionUtils.PosMod(dir+FlagsAsRad(Flags), Math.PI*2);
                if (flagRot > Math.PI) flagRot -= Math.PI * 2;

                VerifyAndAddLocation(obj, circleCtr, center, Flags, Double.MaxValue, context, caller, (float)flagRot, level); 
                return Results;
            }
            else
            {
                if (onPoint)
                {
                    //exact position
                    //Flags |= (SLOTFlags)255;

                    // special case, walk directly to point. 
                    VerifyAndAddLocation(obj, circleCtr, center, Flags, Double.MaxValue, context, caller, float.NaN, level);
                    return Results;
                }
                var maxScore = Math.Max(DesiredProximity - MinProximity, MaxProximity - DesiredProximity) + (LotTilePos.Distance(obj.Position, caller.Position)+MaxProximity)/3 + 2;
                bool ts1Routing = context.VM.TS1 && !Ts1SnapWallCheck;
                // C-GOTO 8 (B1-goto-routing.md, 0x481593):
                // - bit 11 (0x0800 = SLOTFlags.IgnoreRooms) skips levelRoomGrid (roomMismatch) and 0x435a8f wall check.
                // - bit 15 (0x8000 = SLOTFlags.AllowDifferentAlts, set by Prim 27 bit 0x04) skips the 4-corner same-room /
                //   diagonal-split check (0x481663).
                bool skipRoomGrid = (Flags & SLOTFlags.IgnoreRooms) > 0;
                bool skipSplitTile = ts1Routing ? ((Flags & SLOTFlags.AllowDifferentAlts) > 0) : skipRoomGrid;
                var ignoreRooms = ts1Routing ? (skipRoomGrid || skipSplitTile) : skipRoomGrid;
                // C-GOTO 4 (B1-goto-routing.md, 0x483572): range searches (e.g. AnywhereNear 16..32, mask 0x55) include
                // 45-degree diagonal tiles (x+-1, y+-1) at d^2=512; fixed-radius searches (16..16) exclude them.
                bool ts1Inclusive45 = ts1Routing && MinProximity != MaxProximity;

                SLOTEnumerationFunction((x, y, distance) =>
                {
                    var pos = new Vector2(circleCtr.X + x / 16.0f, circleCtr.Y + y / 16.0f);
                    if (distance >= MinProximity - 0.5 && distance <= MaxProximity + 0.5) //slot is within proximity
                    {
                        var roomProbePos = new LotTilePos((short)Math.Round(pos.X * 16), (short)Math.Round(pos.Y * 16), obj.Position.Level);
                        bool roomMismatch = context.VM.Context.GetRoomAt(roomProbePos) != room;
                        bool splitTile = ts1Routing && IsTs1SplitTile(context.Architecture, roomProbePos);
                        bool roomOk = ts1Routing
                            ? ((skipRoomGrid || skipSplitTile || !roomMismatch) && (skipSplitTile || !splitTile))
                            : (skipRoomGrid || !roomMismatch);

                        var searchDir = ts1Inclusive45 ? GetSearchDirectionTs1(circleCtr, pos, dir) : GetSearchDirection(circleCtr, pos, dir);
                        var routeEntryFlags = (searchDir & Flags); //the route needs to know what conditions it fulfilled
                        if (routeEntryFlags > 0) //within search location
                        {
                            if (!roomOk)
                            {
                                if (ts1Routing && TS1SlotGoalTrace != null)
                                {
                                    TS1SlotGoalTrace.Invoke(new VMTS1SlotGoalTrace
                                    {
                                        Obj = obj,
                                        Caller = caller,
                                        Slot = Slot,
                                        TargetPos = new LotTilePos(roomProbePos.x, roomProbePos.y, level),
                                        IgnoreRooms = ignoreRooms,
                                        RoomMismatch = roomMismatch,
                                        SplitTile = splitTile,
                                        Accepted = false
                                    });
                                }
                                return;
                            }

                            double baseScore;
                            if ((Flags & SLOTFlags.FSOEqualProximityScore) != 0)
                            {
                                baseScore = maxScore;
                            }
                            else
                            {
                                baseScore = context.VM.Context.NextRandom(1024) / 1024.0f;
                                if ((Flags & (SLOTFlags.RandomScoring)) == 0)
                                {
                                    baseScore += maxScore - Math.Abs(DesiredProximity - distance);
                                }
                            }
                            VerifyAndAddLocation(obj, pos, center, routeEntryFlags, baseScore, context, caller, float.NaN, level, roomMismatch, splitTile);
                        }
                    }
                });
            }
            /** Sort by how close they are to desired proximity **/
            
            if (Results.Count > 1) Results = Results.OrderBy(x => -x.Score).ToList(); //avoid sort because it acts incredibly unusually
            if (Results.Count > 0) FailCode = VMRouteFailCode.Success;
            return Results;
        }

        private void SLOTEnumerationFunction (Callback<int, int, double> outputFunc)
        {
            if (Slot.MaxProximity == Slot.MinProximity)
            {
                //circle. pick points in the 8 directions to check.
                for (int i = 0; i < 8; i++)
                {
                    var angle = (i * Math.PI) / 4.0;
                    var x = (int)Math.Round(Math.Sin(angle) * Slot.MinProximity); //most directions shouldn't cause floating point issues here.
                    var y = (int)Math.Round(Math.Cos(angle) * Slot.MinProximity);
                    outputFunc(x, y, Slot.MinProximity);
                }
            }
            else
            {
                //range. use the resolution settings.
                var resolutionBound = (MaxProximity / Slot.Resolution) * Slot.Resolution;
                bool square = (Slot.Rsflags & SLOTFlags.FSOSquare) != 0;

                for (int x = -resolutionBound; x <= resolutionBound; x += Slot.Resolution)
                {
                    for (int y = -resolutionBound; y <= resolutionBound; y += Slot.Resolution)
                    {
                        double distance = square ? Math.Max(Math.Abs(x), Math.Abs(y)) : Math.Sqrt(x * x + y * y);
                        outputFunc(x, y, distance);
                    }
                }
            }
        }

        private void VerifyAndAddLocation(VMEntity obj, Vector2 pos, Vector2 center, SLOTFlags entryFlags, double score, VMContext context, VMEntity caller, float facingDir, sbyte level, bool roomMismatch = false, bool splitTile = false)
        {
            //note: verification is not performed if snap target slot is enabled.
            var tpos = new LotTilePos((short)Math.Round(pos.X * 16), (short)Math.Round(pos.Y * 16), level);

            if (context.IsOutOfBounds(tpos)) return;

            if ((Flags & SLOTFlags.RandomScoring) == 0)
            {
                score -= LotTilePos.Distance(tpos, caller.Position) / 3.0;
            }

            bool ts1Routing = context.VM.TS1 && !Ts1SnapWallCheck;
            bool faceAnywhere = false;
            bool onTopOf = false;
            if (float.IsNaN(facingDir))
            {
                var obj3P = obj.Position.ToVector3();
                var objP = new Vector2(obj3P.X, obj3P.Y);
                // if we need to use the average location of an object group, it needs to be calculated.
                if (((Flags & SLOTFlags.UseAverageObjectLocation) > 0) && (obj.MultitileGroup.MultiTile))
                {
                    objP = new Vector2(0, 0);
                    var objs = obj.MultitileGroup.Objects;
                    for (int i = 0; i < objs.Count; i++)
                    {
                        objP += new Vector2(objs[i].Position.x / 16f, objs[i].Position.y / 16f);
                    }
                    objP /= objs.Count;
                }
                if (ts1Routing && ((int)Flags & 255) == 0 && (pos - objP).LengthSquared() < 1e-6f)
                {
                    // C-GOTO 5 & 11 (B1-goto-routing.md, 0x45c70a): OnTopOf (side mask 0, dest == obj.Pos)
                    // uses StackObject.Direction for -2, and StackObject.Direction + 4 mod 8 (+PI) for -1,
                    // instead of Atan2(0,0) = 0.0f forced North.
                    onTopOf = true;
                    switch (Slot.Facing)
                    {
                        case SLOTFacing.FaceTowardsObject:
                            facingDir = obj.RadianDirection;
                            break;
                        case SLOTFacing.FaceAwayFromObject:
                            facingDir = (float)DirectionUtils.Normalize(obj.RadianDirection + Math.PI);
                            break;
                        case SLOTFacing.FaceAnywhere:
                            faceAnywhere = true;
                            facingDir = 0.0f;
                            break;
                        default:
                            int intDir = (int)Math.Round(Math.Log((double)obj.Direction, 2));
                            var rotatedF = ((int)Slot.Facing + intDir) % 8;
                            facingDir = (float)(((int)rotatedF > 4) ? ((double)rotatedF * Math.PI / 4.0) : (((double)rotatedF - 8.0) * Math.PI / 4.0));
                            break;
                    }
                }
                else
                {
                    switch (Slot.Facing)
                    {
                        case SLOTFacing.FaceTowardsObject:
                            facingDir = (float)GetDirectionTo(pos, objP); break;
                        case SLOTFacing.FaceAwayFromObject:
                            facingDir = (float)GetDirectionTo(objP, pos); break;
                        case SLOTFacing.FaceAnywhere:
                            faceAnywhere = true;
                            facingDir = 0.0f; break;
                        default:
                            int intDir = (int)Math.Round(Math.Log((double)obj.Direction, 2));
                            var rotatedF = ((int)Slot.Facing + intDir) % 8;
                            facingDir = (float)(((int)rotatedF > 4) ? ((double)rotatedF * Math.PI / 4.0) : (((double)rotatedF - 8.0) * Math.PI / 4.0)); break;
                    }
                }
            }

            bool raycastBlocked = false;
            bool ts1WallBlocked = false;
            if (Slot.SnapTargetSlot < 0)
            {
                bool blocked;
                if (Ts1SnapWallCheck)
                {
                    blocked = Ts1SnapMoveBlocked(context.Architecture, caller.Position, tpos);
                }
                else if (context.VM.TS1)
                {
                    // C-GOTO 9 (B1-goto-routing.md): bit 11 (0x0800 = SLOTFlags.IgnoreRooms) skips 0x435a8f wall check;
                    // bit 15 (0x8000 = AllowDifferentAlts / Prim 27 bit 0x04) does NOT skip 0x435a8f.
                    ts1WallBlocked = (Flags & SLOTFlags.IgnoreRooms) == 0 && Ts1GoalWallBlocked(context.Architecture, tpos, obj.Position);
                    if (TS1SlotGoalTrace != null)
                        raycastBlocked = context.Architecture.RaycastWall(new Point((int)pos.X, (int)pos.Y), new Point(obj.Position.TileX, obj.Position.TileY), level);
                    blocked = ts1WallBlocked;
                }
                else
                {
                    blocked = context.Architecture.RaycastWall(new Point((int)pos.X, (int)pos.Y), new Point(obj.Position.TileX, obj.Position.TileY), level);
                }

                if (blocked)
                {
                    if (ts1Routing && TS1SlotGoalTrace != null)
                    {
                        TS1SlotGoalTrace.Invoke(new VMTS1SlotGoalTrace
                        {
                            Obj = obj,
                            Caller = caller,
                            Slot = Slot,
                            TargetPos = tpos,
                            IgnoreRooms = (Flags & (SLOTFlags.IgnoreRooms | SLOTFlags.AllowDifferentAlts)) > 0,
                            RoomMismatch = roomMismatch,
                            SplitTile = splitTile,
                            OnTopOf = onTopOf,
                            FacingDir = facingDir,
                            FaceAnywhere = faceAnywhere,
                            RaycastBlocked = raycastBlocked,
                            Ts1WallBlocked = ts1WallBlocked,
                            Accepted = false
                        });
                    }
                    SetFail(VMRouteFailCode.WallInWay, null);
                    return;
                }
            }

            VMFindLocationResult result = new VMFindLocationResult
            {
                Position = new LotTilePos((short)Math.Round(pos.X * 16), (short)Math.Round(pos.Y * 16), level),
                RadianDirection = facingDir,
                FaceAnywhere = faceAnywhere,
                RouteEntryFlags = entryFlags
            };
            var avatarInWay = false;
            if (Slot.SnapTargetSlot < 0)
            {
                var solid = caller.PositionValid(tpos, Direction.NORTH, context, VMPlaceRequestFlags.AcceptSlots | VMPlaceRequestFlags.AllAvatarsSolid);
                if (solid.Status != Model.VMPlacementError.Success)
                {
                    if (solid.Object != null)
                    {
                        if (solid.Object is VMGameObject)
                        {
                            if (Slot.Sitting > 0 && solid.Object.EntryPoints[26].ActionFunction != 0)
                            {
                                result.Chair = solid.Object;
                            }
                            else
                            {
                                SetFail(VMRouteFailCode.DestTileOccupied, solid.Object);
                                return;
                            }
                        } else
                        {
                            avatarInWay = true;
                        }
                    } 
                }

                if (context.ObjectQueries.GetObjectsAt(tpos)?.Any(
                    x => ((VMEntityFlags2)x.GetValue(VMStackObjectVariable.FlagField2) & VMEntityFlags2.ArchitectualDoor) > 0) ?? false)
                    avatarInWay = true; //prefer not standing in front of a door. (todo: merge with above check?)

                if (result.Chair != null && (Math.Abs(DirectionUtils.Difference(result.Chair.RadianDirection, facingDir)) > Math.PI / 4))
                    return; //not a valid goal.
                if (result.Chair == null && OnlySit) return;

                score = score * ((result.Chair != null) ? Slot.Sitting : Slot.Standing);
                //if an avatar is in or going to our destination positon, we this spot becomes low priority as getting into it will require a shoo.
                if (!avatarInWay)
                {
                    foreach (var avatar in context.ObjectQueries.Avatars)
                    {
                        if (avatar == caller) continue;
                        //search for routing frame. is its destination the same as ours?
                        if (avatar.Thread != null)
                        {
                            var intersects = avatar.Thread.Stack.Any(x => x is VMRoutingFrame && ((VMRoutingFrame)x).IntersectsOurDestination(result));
                            if (intersects)
                            {
                                score = score / 100000;
                                break;
                            }
                        }
                    }
                }
                else score = score / 100000;
            }
            result.Score = score;

            if (ts1Routing && TS1SlotGoalTrace != null)
            {
                TS1SlotGoalTrace.Invoke(new VMTS1SlotGoalTrace
                {
                    Obj = obj,
                    Caller = caller,
                    Slot = Slot,
                    TargetPos = tpos,
                    IgnoreRooms = (Flags & (SLOTFlags.IgnoreRooms | SLOTFlags.AllowDifferentAlts)) > 0,
                    RoomMismatch = roomMismatch,
                    SplitTile = splitTile,
                    OnTopOf = onTopOf,
                    FacingDir = facingDir,
                    FaceAnywhere = faceAnywhere,
                    RaycastBlocked = raycastBlocked,
                    Ts1WallBlocked = ts1WallBlocked,
                    Accepted = true
                });
            }

            Results.Add(result);
        }

        private static bool IsTs1SplitTile(VMArchitecture arch, LotTilePos tpos)
        {
            if (tpos.TileX < 0 || tpos.TileX >= arch.Width || tpos.TileY < 0 || tpos.TileY >= arch.Height) return false;
            if (tpos.Level < 1 || tpos.Level > arch.Stories) return false;
            uint tileRoom = arch.Rooms[tpos.Level - 1].Map[tpos.TileX + tpos.TileY * arch.Width];
            return (tileRoom & 0xFFFF) != ((tileRoom >> 16) & 0x7FFF);
        }

        /// <summary>
        /// C-GOTO 9 / B1-goto-routing.md (D3, 0x481593 + 0x435a8f): destination tile wall check.
        /// shift_dir = (side_dir - 4) &amp; 7 = dest -> obj (8-way). 0x435a8f rotates dest's cardinal edge mask
        /// (N=0x01, E=0x04, S=0x10, W=0x40) RIGHT by shift_dir bits: out bit 0 = shift_dir, bit 1 = (shift_dir+1)&amp;7,
        /// bit 7 = (shift_dir-1)&amp;7. Blocks if bit 0 set (cardinal), or if shift_dir is odd and bit 0x82 set.
        /// </summary>
        private static bool Ts1GoalWallBlocked(VMArchitecture arch, LotTilePos tpos, LotTilePos objPos)
        {
            if (tpos.TileX == objPos.TileX && tpos.TileY == objPos.TileY) return false;
            int tx = tpos.TileX, ty = tpos.TileY;
            sbyte level = tpos.Level;
            if (tx < 1 || ty < 1 || tx >= arch.Width - 1 || ty >= arch.Height - 1) return false;
            if (level < 1 || level > arch.Stories) return false;

            double dirRad = GetDirectionTo(new Vector2(tx + 0.5f, ty + 0.5f), new Vector2(objPos.TileX + 0.5f, objPos.TileY + 0.5f));
            int shiftDir = (int)Math.Round(DirectionUtils.PosMod(dirRad, Math.PI * 2) / (Math.PI / 4.0)) % 8;

            bool edgeN = arch.GetWall((short)tx, (short)ty, level).TopRightSolid;
            bool edgeE = arch.GetWall((short)(tx + 1), (short)ty, level).TopLeftSolid;
            bool edgeS = arch.GetWall((short)tx, (short)(ty + 1), level).TopRightSolid;
            bool edgeW = arch.GetWall((short)tx, (short)ty, level).TopLeftSolid;

            switch (shiftDir)
            {
                case 0: return edgeN;
                case 1: return edgeN || edgeE;
                case 2: return edgeE;
                case 3: return edgeE || edgeS;
                case 4: return edgeS;
                case 5: return edgeS || edgeW;
                case 6: return edgeW;
                case 7: return edgeW || edgeN;
                default: return false;
            }
        }

        /// <summary>
        /// TS1 range-search direction check (B1-goto-routing.md D2, 0x483572): inclusive +-45 deg cardinal sectors
        /// so 45-degree diagonal tiles (x+-1, y+-1) at d^2=512 are included for AnywhereNear (mask 0x55, 16..32).
        /// </summary>
        private static SLOTFlags GetSearchDirectionTs1(Vector2 pos1, Vector2 pos2, float rotShift)
        {
            const double err = 0.1;
            double dir = Math.Atan2(Math.Floor(pos2.X) - Math.Floor(pos1.X), Math.Floor(pos1.Y) - Math.Floor(pos2.Y)) * (180.0 / Math.PI);
            dir = DirectionUtils.NormalizeDegrees(dir - rotShift * (180.0 / Math.PI));
            SLOTFlags result = (SLOTFlags)0;

            if (dir >= -45.0 - err && dir <= 45.0 + err) result |= SLOTFlags.NORTH;
            if (dir >= 0.0 - err && dir <= 90.0 + err) result |= SLOTFlags.NORTH_EAST;
            if (dir >= 45.0 - err && dir <= 135.0 + err) result |= SLOTFlags.EAST;
            if ((dir >= 90.0 - err && dir <= 180.0 + err) || (dir <= -180.0 + err)) result |= SLOTFlags.SOUTH_EAST;
            if (dir >= 135.0 - err || dir <= -135.0 + err) result |= SLOTFlags.SOUTH;
            if ((dir >= -180.0 - err && dir <= -90.0 + err) || (dir >= 180.0 - err)) result |= SLOTFlags.SOUTH_WEST;
            if (dir >= -135.0 - err && dir <= -45.0 + err) result |= SLOTFlags.WEST;
            if (dir >= -90.0 - err && dir <= 0.0 + err) result |= SLOTFlags.NORTH_WEST;

            return result;
        }

        /// <summary>
        /// SPEC-SNAP-01 W2-W5. The move is classified in 8 directions from the tile delta (an axis dominates when the
        /// other is less than half of it). A diagonal move is never blocked by walls. A cardinal move is blocked by a
        /// wall on the current tile's edge in that direction or on the target tile's edge in the opposite direction.
        /// FreeSO layout: an x-edge wall is TopLeftSolid of the tile on its +x side, a y-edge wall is TopRightSolid
        /// of the tile on its +y side.
        /// </summary>
        private static bool Ts1SnapMoveBlocked(VMArchitecture arch, LotTilePos from, LotTilePos to)
        {
            int fx = from.TileX, fy = from.TileY, tx = to.TileX, ty = to.TileY;
            //W5: no direction test when the entity's own tile is out of bounds (1 <= tile < size - 1) or the tile does not change.
            if (fx < 1 || fy < 1 || fx >= arch.Width - 1 || fy >= arch.Height - 1) return false;
            int dx = tx - fx, dy = ty - fy;
            if (dx == 0 && dy == 0) return false;
            int adx = Math.Abs(dx), ady = Math.Abs(dy);
            sbyte fromLevel = from.Level, toLevel = to.Level;
            if (fromLevel < 1 || toLevel < 1 || fromLevel > arch.Stories || toLevel > arch.Stories) return false;

            if (ady * 2 < adx)
            {
                //along x
                if (dx > 0) return arch.GetWall((short)(fx + 1), (short)fy, fromLevel).TopLeftSolid || arch.GetWall((short)tx, (short)ty, toLevel).TopLeftSolid;
                return arch.GetWall((short)fx, (short)fy, fromLevel).TopLeftSolid || arch.GetWall((short)(tx + 1), (short)ty, toLevel).TopLeftSolid;
            }
            if (adx * 2 < ady)
            {
                //along y
                if (dy > 0) return arch.GetWall((short)fx, (short)(fy + 1), fromLevel).TopRightSolid || arch.GetWall((short)tx, (short)ty, toLevel).TopRightSolid;
                return arch.GetWall((short)fx, (short)fy, fromLevel).TopRightSolid || arch.GetWall((short)tx, (short)(ty + 1), toLevel).TopRightSolid;
            }
            return false; //W4: diagonal
        }

        private void SetFail(VMRouteFailCode code, VMEntity blocker)
        {
            if (Array.IndexOf(FailPrio, code) > Array.IndexOf(FailPrio, FailCode))
            {
                FailCode = code;
                Blocker = blocker;
            }
        }

        private static double FlagsAsRad(SLOTFlags dir)
        {
            double value = Math.Round(Math.Log((int)dir & 255, 2))*Math.PI/4;
            //if (value > Math.PI) value -= 2*Math.PI;
            return value;
        }

        /// <summary>
        /// Returns which search direction (n/s/e/w/ne/nw/se/sw) a target is in relation to an object. (absolute)
        /// </summary>
        /// <param name="pos1">The position of the source.</param>
        /// <param name="pos2">The position of the target.</param>
        /// <returns></returns>
        public static SLOTFlags GetSearchDirection(Vector2 pos1, Vector2 pos2, float rotShift){

            double dir = Math.Atan2(Math.Floor(pos2.X) - Math.Floor(pos1.X), Math.Floor(pos1.Y) - Math.Floor(pos2.Y)) * (180.0/Math.PI);
            dir = DirectionUtils.NormalizeDegrees(dir - rotShift * (180.0 / Math.PI));
            SLOTFlags result = (SLOTFlags)0;

            if (dir >= -45.0 - ANGLE_ERROR && dir <= 45.0 + ANGLE_ERROR) result |= SLOTFlags.NORTH;
            if (dir >= 0.0 - ANGLE_ERROR && dir <= 90.0 + ANGLE_ERROR) result |= SLOTFlags.NORTH_EAST;
            if (dir >= 45.0 - ANGLE_ERROR && dir <= 135.0 + ANGLE_ERROR) result |= SLOTFlags.EAST;
            if ((dir >= 90.0 - ANGLE_ERROR && dir <= 180.0 + ANGLE_ERROR) || (dir <= -180.0 + ANGLE_ERROR)) result |= SLOTFlags.SOUTH_EAST;
            if (dir >= 135.0 - ANGLE_ERROR || dir <= -135.0 + ANGLE_ERROR) result |= SLOTFlags.SOUTH;
            if ((dir >= -180.0 - ANGLE_ERROR && dir <= -90.0 + ANGLE_ERROR) || (dir >= 180.0 - ANGLE_ERROR)) result |= SLOTFlags.SOUTH_WEST;
            if (dir >= -135.0 - ANGLE_ERROR && dir <= -45.0 + ANGLE_ERROR) result |= SLOTFlags.WEST;
            if (dir >= -90.0 - ANGLE_ERROR && dir <= 0.0 + ANGLE_ERROR) result |= SLOTFlags.NORTH_WEST; 

            return result;
        }

        public static SLOTFlags RadianToFlags(double rad)
        {
            int result = (int)(Math.Round((rad / (Math.PI * 2)) * 8) + 80) % 8; //for best results, make sure rad is >-pi and <pi
            return (SLOTFlags)(1 << result);
        }

        public static double GetDirectionTo(Vector2 pos1, Vector2 pos2)
        {
            return Math.Atan2(pos2.X - pos1.X, -(pos2.Y - pos1.Y));
        }
    }

    public struct VMTS1SlotGoalTrace
    {
        public VMEntity Obj;
        public VMEntity Caller;
        public SLOTItem Slot;
        public LotTilePos TargetPos;
        public bool IgnoreRooms;
        public bool RoomMismatch;
        public bool SplitTile;
        public bool OnTopOf;
        public float FacingDir;
        public bool FaceAnywhere;
        public bool RaycastBlocked;
        public bool Ts1WallBlocked;
        public bool Accepted;
    }

    public class VMFindLocationResult
    {
        public float RadianDirection;
        public LotTilePos Position;
        public double Score;
        public bool FaceAnywhere = false;
        public VMEntity Chair;
        public SLOTFlags RouteEntryFlags = SLOTFlags.NORTH;

        public VMFindLocationResult() { }

        #region VM Marshalling Functions
        public VMFindLocationResultMarshal Save()
        {
            return new VMFindLocationResultMarshal
            {
                RadianDirection = RadianDirection,
                Position = Position,
                Score = Score,
                FaceAnywhere = FaceAnywhere,
                Chair = (Chair == null) ? (short)0 : Chair.ObjectID,
                RouteEntryFlags = RouteEntryFlags
            };
        }

        public void Load(VMFindLocationResultMarshal input, VMContext context)
        {
            RadianDirection = input.RadianDirection;
            Position = input.Position;
            Score = input.Score;
            FaceAnywhere = input.FaceAnywhere;
            Chair = context.VM.GetObjectById(input.Chair);
            RouteEntryFlags = input.RouteEntryFlags;
        }

        public VMFindLocationResult(VMFindLocationResultMarshal input, VMContext context)
        {
            Load(input, context);
        }
        #endregion
    }
}

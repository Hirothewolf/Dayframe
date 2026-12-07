using System;
using System.Collections.Generic;
using System.Linq;
using FSO.SimAntics.Model;
using Microsoft.Xna.Framework;
using FSO.LotView.Model;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Components;
using FSO.Common.Utils;
using FSO.SimAntics.Engine.Routing;
using FSO.SimAntics.Model.Routing;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.Marshals.Threads;
using FSO.SimAntics.Engine.Diagnostics;

namespace FSO.SimAntics.Engine
{
    /// <summary>
    /// Determines the path to a set destination from an avatar and provides a system to walk them there. First finds the
    /// set of room portals to get to the target's room (calls their portal functions in order), then pathfinds to the relevant 
    /// position once in the same room.
    /// 
    /// If in the same room or a flag is set to "ignore rooms", the room step is ignored and the character is directly routed 
    /// to the specified position. Pathfinders are normally pushed to the stack, but behave completely differently from
    /// stack frames. You can imagine an example case, where the avatar is currently routing to a door, but the final destination
    /// is the piano.
    /// 
    /// STACK:
    /// Private: Interaction - Play (piano)
    /// Private: route to piano and sit (piano)
    /// VMPathFinder: Go on top of, opposing direction. (this is passed as a position and direction.)
    /// Semi-global: Portal function (door)
    /// Semi-global: Goto door and gace through (door)
    /// VMPathFinder: Go on top of, same direction. (passed as position direction, but this time destination is in same room, so we call no portal functions)
    /// 
    /// Once the first portal function returns true, we will pop back to the initial VMPathFinder to route to the second or the object.
    /// This can repeat many times. 
    /// 
    /// However, if a portal function returns false, we will need to re-evaluate the portal route to the
    /// destination, discounting the route from the previous portal to the portal we failed to route to. (nodes are no longer connected) 
    /// The Sims 1 does not do this, but routing problems annoy me as much as everyone else. :)
    /// </summary>
    public class VMRoutingFrame : VMStackFrame
    {
        public static bool DEBUG_DRAW = false;

        // Optional diagnostic trace hook for LotSweep DAYFRAME_GOTO_CHECK; strictly null in normal runs.
        public static Action<VMRoutingFrame, VMRouteFailCode, VMEntity, VMRoutine, FSO.Content.GameObject, bool> TS1HardFailTrace;

        private static ushort ROUTE_FAIL_TREE = 398;
        private static uint GOTO_GUID = 0x000007C4;
        private static short SHOO_INTERACTION = 3;
        private static ushort SHOO_TREE = 4107;

        //each within-room route gets these allowances separately.
        private static int WAIT_TIMEOUT = 10 * 30; //10 seconds
        private static int MAX_RETRIES = 5;

        private Stack<VMRoomPortal> Rooms = new Stack<VMRoomPortal>();
        private VMRoomPortal CurrentPortal;
        // DF-TSK-03 RF-02: the object each planned portal resolved to while planning. A portal id alone goes stale when
        // the object is deleted, and a freed id is handed to the next object created.
        private Dictionary<VMRoomPortal, VMEntity> PortalObjects = new Dictionary<VMRoomPortal, VMEntity>();

        /// <summary>
        /// DF-TSK-03 RF-03: why this restored frame cannot run, or null. VM.Load resets the Sim of such a frame (TS1).
        /// </summary>
        public string LoadInvalidReason { get; private set; }

        public LinkedList<VMIPathSegment> WalkTo;
        private double WalkDirection;
        private double TargetDirection;
        private bool IgnoreRooms;

        public VMRoutingFrameState State = VMRoutingFrameState.INITIAL;
        public int PortalTurns = 0;
        public int WaitTime = 0;
        private int Timeout = WAIT_TIMEOUT;
        private int Retries = MAX_RETRIES;

        private bool AttemptedChair = false;
        // Dayframe (SPEC-ROUTE-01 R4/R5): in TS1 a standing route never returns true in the tick it starts, even when the goal is
        // the person's own tile. Set once the turn-only route has yielded its first tick.
        private bool TurnOnlyYielded = false;
        private float TurnTweak = 0;
        private int TurnFrames = 0;

        private int MoveTotalFrames = 0;
        private int MoveFrames = 0;
        private int Velocity = 0;
        private VMRoutingFrame ParentRoute;

        private short WalkStyle
        {
            get
            {
                return (InPool)?(short)0:Caller.GetValue(VMStackObjectVariable.WalkStyle);
            }
            set
            {
                Caller.SetValue(VMStackObjectVariable.WalkStyle, value);
            }
        }

        private bool InPool
        {
            get
            {
                return VM.Context.RoomInfo[VM.Context.GetRoomAt(Caller.Position)].Room.IsPool;
            }
        }

        public bool CallFailureTrees = false;

        private HashSet<VMRoomPortal> IgnoredRooms = new HashSet<VMRoomPortal>();
        private HashSet<VMAvatar> AvatarsToConsider = new HashSet<VMAvatar>();

        private LotTilePos PreviousPosition;
        private VMIPathSegment CurrentPath;

        private bool RoomRouteInvalid;
        private SLOTItem Slot;
        private VMEntity Target;
        private List<VMFindLocationResult> Choices;
        private VMFindLocationResult CurRoute;
        private short LastWalkStyle = -1;

        public VMRoutingFrame() { }
        
        private void Init()
        {
            ParentRoute = GetParentFrame();
            if (ParentRoute != null)
            {
                AvatarsToConsider = new HashSet<VMAvatar>(ParentRoute.AvatarsToConsider);
            }
            else
            {
                foreach (var obj in VM.Entities)
                {
                    if (obj is VMAvatar)
                    {
                        var colAvatar = (VMAvatar)obj;
                        var colTopFrame = colAvatar.Thread.Stack.LastOrDefault();

                        if (colTopFrame != null && colTopFrame is VMRoutingFrame)
                        {
                            var colRoute = (VMRoutingFrame)colTopFrame;
                            if (colRoute.WaitTime > 0) AvatarsToConsider.Add(colAvatar);
                        }
                    }
                }
            }
        }

        public bool IntersectsOurDestination(VMFindLocationResult target)
        {
            if (CurRoute == null) return false;
            if (target.Chair != null && target.Chair == CurRoute.Chair) return true;
            var pos = CurRoute.Position;
            var tpos = target.Position;
            var obs = new VMObstacle(pos.x - 6, pos.y - 6, pos.x + 6, pos.y + 6);
            return obs.Contains(new Point(tpos.x, tpos.y));
        }

        /// <summary>
        /// DF-TSK-03 RF-01: whether an object this frame refers to may still be used: it exists, is not deleted, is the
        /// object that now holds its id, and is in the world. Outside TS1 only a null reference counts as unusable, so
        /// TSO keeps its behaviour except where it would have thrown.
        /// </summary>
        private bool IsUsable(VMEntity ent)
        {
            if (ent == null) return false;
            if (!VM.TS1) return true;
            return !ent.Dead && ReferenceEquals(VM.GetObjectById(ent.ObjectID), ent) && ent.Position != LotTilePos.OUT_OF_WORLD;
        }

        /// <summary>
        /// DF-TSK-03 RF-02: a planned portal may be entered when its object is usable, is still a portal, and (TS1) the
        /// portal is still listed in the room map.
        /// </summary>
        private bool IsUsablePortal(VMRoomPortal portal, VMEntity ent)
        {
            if (!IsUsable(ent)) return false;
            if (!VM.TS1) return true;
            if (ent.EntryPoints == null || ent.EntryPoints.Length <= 15 || !ent.Portal) return false;
            var room = VM.Context.GetObjectRoom(ent);
            var rooms = VM.Context.RoomInfo;
            return rooms != null && room < rooms.Length && rooms[room].Portals != null && rooms[room].Portals.Contains(portal);
        }

        private static string Describe(VMEntity ent)
        {
            if (ent == null) return "an object that no longer exists";
            string name;
            try { name = ent.ToString(); } catch (Exception) { name = "object"; }
            return $"{name} (id {ent.ObjectID}{(ent.Dead ? ", deleted" : "")})";
        }

        /// <summary>DF-TSK-03 RF-01: one warning per site, through the 0020 machinery.</summary>
        private void ReportTargetLost(string what, VMEntity ent, string outcome)
        {
            Thread?.ReportWarning(VMFailureKind.RouteTargetLost, outcome, $"The {what} of this route, {Describe(ent)}, can no longer be used.");
        }

        public bool InitRoutes(SLOTItem slot, VMEntity target)
        {
            Init();

            Slot = slot;
            if (!IsUsable(target))
            {
                // DF-TSK-03 RF-01: the routing target is already gone; fail now instead of walking to where it stood.
                ReportTargetLost("routing target", target, "the route fails (no valid goals)");
                HardFail(VMRouteFailCode.NoValidGoals, null);
                return false;
            }
            Target = target;
            var found = AttemptRoute(null);

            if (found == VMRouteFailCode.Success) return true;
            else HardFail(found, null);
            return false;
        }

        public bool InitRoutes(List<VMFindLocationResult> choices) //returns false if we can't find a single route
        {
            Init();

            Choices = choices; //should be ordered by most preferred first, with a little bit of random shuffling to keep things interesting for "wander"
            //style movements. Also includes flags dictating if this route goes through walls etc.
            var found = VMRouteFailCode.NoValidGoals;
            while (found != VMRouteFailCode.Success && Choices.Count > 0) {
                found = AttemptRoute(Choices[0]);
                Choices.RemoveAt(0);
            }

            if (found == VMRouteFailCode.Success) return true;
            else HardFail(found, null);
            return false;
        }

        public void InvalidateRoomRoute()
        {
            RoomRouteInvalid = true;
        }

        public void SoftFail(VMRouteFailCode code, VMEntity blocker)
        {
            var found = VMRouteFailCode.NoValidGoals;
            while (found != VMRouteFailCode.Success && Choices != null && Choices.Count > 0)
            {
                found = AttemptRoute(Choices[0]);
                Choices.RemoveAt(0);
            }

            if (found != VMRouteFailCode.Success) HardFail(code, blocker);
        }

        /// <summary>
        /// DF-TSK-03 RF-01: the chosen seat can no longer be used. Forget it and move on to the next goal (SoftFail);
        /// when one is found, start again from INITIAL so the walk is planned toward it.
        /// </summary>
        private void SeatLost()
        {
            CurRoute.Chair = null;
            AttemptedChair = false;
            SoftFail(VMRouteFailCode.NoChair, null);
            if (State != VMRoutingFrameState.FAILED)
            {
                WaitTime = 0;
                State = VMRoutingFrameState.INITIAL;
            }
        }

        /// <summary>
        /// DF-TSK-03 RF-02: the portal just popped cannot be used. Plan the room route again from the current room,
        /// never through that portal nor any portal already found unusable on this route; without a route the frame
        /// fails. The ignore list is kept (not cleared as a wall change does): each lost portal is added to it and is
        /// never planned again, so repeated losses within one tick end (at worst in NoRoomRoute) instead of
        /// alternating between two unusable portals until the thread's loop limit resets the Sim.
        /// </summary>
        private void ReplanAfterLostPortal()
        {
            var lost = CurrentPortal;
            RoomRouteInvalid = false;
            if (lost != null) IgnoredRooms.Add(lost);
            WalkTo = null;
            State = VMRoutingFrameState.INITIAL;
            if (!DoRoomRoute(CurRoute))
            {
                if (CurRoute != null) SoftFail(VMRouteFailCode.NoRoomRoute, null);
                else HardFail(VMRouteFailCode.NoRoomRoute, null);
            }
        }

        /// <summary>
        /// DF-TSK-03 RF-01: the caller's container can no longer be used; unlink the caller from it. Through the
        /// container's own ClearSlot when it still holds the caller in that slot, otherwise directly.
        /// </summary>
        private void ForgetUnusableContainer(VMEntity container)
        {
            if (!ReferenceEquals(Caller.Container, container)) return;
            var slot = Caller.ContainerSlot;
            VMEntity held = null;
            try { if (slot >= 0) held = container.GetSlot(slot); } catch (Exception) { held = null; }
            if (ReferenceEquals(held, Caller)) container.ClearSlot(slot);
            if (Caller.Container != null)
            {
                Caller.Container = null;
                Caller.ContainerSlot = -1;
                if (VM.UseWorld && Caller.WorldUI != null)
                {
                    Caller.WorldUI.Container = null;
                    Caller.WorldUI.ContainerSlot = -1;
                }
            }
        }

        private void HardFail(VMRouteFailCode code, VMEntity blocker)
        {
            State = VMRoutingFrameState.FAILED;
            var avatar = (VMAvatar)Caller;
            if (VM.TS1)
            {
                // C-GOTO 10 & SCOPE-02 P5: normalize 0 -> 1, write RouteResult before pushing feedback,
                // and look up "Route failure feedback" on Target (private -> semi-global -> global #398).
                if (code == VMRouteFailCode.Success) code = VMRouteFailCode.Unknown;
                avatar.SetPersonData(VMPersonDataVariable.RouteResult, (short)code);
                VMRoutine bhav = null;
                FSO.Content.GameObject owner = null;
                bool customFeedback = false;
                if (CallFailureTrees && ParentRoute == null)
                {
                    var treeTable = Target?.TreeByName ?? Target?.Object?.Resource?.TreeByName;
                    if (treeTable != null && treeTable.TryGetValue("Route failure feedback", out var customTree) && customTree?.bhav is VMRoutine customRoutine)
                    {
                        bhav = customRoutine;
                        owner = Target.Object;
                        customFeedback = true;
                    }
                    else
                    {
                        bhav = (VMRoutine)Global.Resource.GetRoutine(ROUTE_FAIL_TREE);
                        owner = Target?.Object ?? CodeOwner;
                    }
                    if (bhav != null)
                    {
                        var depth = Thread.Stack.Count;
                        Thread.ExecuteSubRoutine(this, bhav, owner, new VMSubRoutineOperand(new short[] { (short)code, (blocker == null) ? (short)0 : blocker.ObjectID, 0, 0 }));
                        if (Target != null && Thread.Stack.Count > depth)
                        {
                            Thread.Stack[Thread.Stack.Count - 1].StackObject = Target;
                        }
                    }
                }
                TS1HardFailTrace?.Invoke(this, code, blocker, bhav, owner, customFeedback);
                return;
            }
            if (CallFailureTrees && ParentRoute == null)
            {
                var bhav = (VMRoutine)Global.Resource.GetRoutine(ROUTE_FAIL_TREE);
                Thread.ExecuteSubRoutine(this, bhav, CodeOwner, new VMSubRoutineOperand(new short[] { (short)code, (blocker==null)?(short)0:blocker.ObjectID, 0, 0 }));
            }
            avatar.SetPersonData(VMPersonDataVariable.RouteResult, (short)code);
        }

        private bool DoRoomRoute(VMFindLocationResult route)
        {
            Rooms = new Stack<VMRoomPortal>();
            PortalObjects = new Dictionary<VMRoomPortal, VMEntity>();

            LotTilePos dest;
            if (Slot != null && !IsUsable(Target))
            {
                // DF-TSK-03 RF-01: no room route toward an object that is gone; callers map false to NoRoomRoute.
                ReportTargetLost("routing target", Target, "no room route is planned toward it");
                return false;
            }
            if (VM.TS1 && route != null)
            {
                // C-GOTO 8 (D1): route room portals to the chosen candidate tile's room, not always Target.Position.
                dest = route.Position;
            }
            else if (Slot != null)
            {
                //take destination pos from object. Estimate room closeness using distance to object, not destination.
                dest = Target.Position;
            }
            else
            {
                if (route != null) dest = route.Position;
                else return false; //???
            }

            var DestRoom = VM.Context.GetRoomAt(dest);
            var MyRoom = VM.Context.GetRoomAt(Caller.Position);

            IgnoreRooms = (Slot != null && (Slot.Rsflags & SLOTFlags.IgnoreRooms) > 0);
            bool inPortalTraversal = ParentRoute != null && ParentRoute.State == VMRoutingFrameState.ROOM_PORTAL;

            if (DestRoom == MyRoom || IgnoreRooms || (VM.TS1 && inPortalTraversal)) return true; //we don't have to do any room finding for this
            else
            {
                //find shortest room traversal to destination. Simple A* pathfind.
                //Portals are considered nodes to allow multiple portals between rooms to be considered.

                var openSet = new List<VMRoomPortal>(); //we use this like a queue, but we need certain functions for sorted queue that are only provided by list.
                var closedSet = new HashSet<VMRoomPortal>();

                var gScore = new Dictionary<VMRoomPortal, double>();
                var fScore = new Dictionary<VMRoomPortal, double>();
                var parents = new Dictionary<VMRoomPortal, VMRoomPortal>();
                var objects = new Dictionary<VMRoomPortal, VMEntity>(); // DF-TSK-03 RF-02: resolved once per portal

                var StartPortal = new VMRoomPortal(Caller.ObjectID, MyRoom); //consider the sim as a portal to this room (as a starting point)
                objects[StartPortal] = Caller;
                openSet.Add(StartPortal);
                gScore[StartPortal] = 0;
                fScore[StartPortal] = GetDist(Caller.Position, dest);

                while (openSet.Count != 0)
                {
                    var current = openSet[0];
                    openSet.RemoveAt(0);

                    if (current.TargetRoom == DestRoom)
                    {
                        //this portal gets us to the room.
                        while (current != StartPortal) //push previous portals till we get to our first "portal", the sim in its current room (we have already "traversed" this portal)
                        {
                            Rooms.Push(current);
                            PortalObjects[current] = objects[current];
                            current = parents[current];
                        }
                        return true;
                    }

                    closedSet.Add(current);

                    var portals = VM.Context.RoomInfo[current.TargetRoom].Portals;

                    foreach (var portal in portals)
                    { //evaluate all neighbor portals
                        if (IgnoredRooms.Contains(portal) || closedSet.Contains(portal)) continue; //already evaluated, or couldn't get to the portal.

                        // DF-TSK-03 RF-02: a listed portal whose object cannot be used is skipped, not dereferenced.
                        var portalObj = VM.GetObjectById(portal.ObjectID);
                        if (!IsUsable(portalObj)) continue;
                        objects[portal] = portalObj;
                        var pos = portalObj.Position;
                        var gFromCurrent = gScore[current] + GetDist(objects[current].Position, pos);
                        var newcomer = !openSet.Contains(portal);

                        if (newcomer || gFromCurrent < gScore[portal])
                        {
                            parents[portal] = current; //best parent for now
                            gScore[portal] = gFromCurrent;
                            fScore[portal] = gFromCurrent + GetDist(pos, dest);
                            if (newcomer)
                            { //add and move to relevant position
                                OpenSetSortedInsert(openSet, fScore, portal);
                            }
                            else
                            { //remove and reinsert to refresh sort
                                openSet.Remove(portal);
                                OpenSetSortedInsert(openSet, fScore, portal);
                            }
                        }
                    }
                }

                return false;
            }
        }

        private VMRouteFailCode AttemptRoute(VMFindLocationResult route) { //returns false if there is no room portal route to the destination room.
                                                                           //if route is not null, we are on a DIRECT route, where either the SLOT has been resolved or a route has already been passed to us.
                                                                           //resets some variables either way, so that the route can start again.
            if (LastWalkStyle != -1) WalkStyle = LastWalkStyle;
            CurRoute = route;

            if (Caller.PersistID > 0 && !VM.TS1 && Callee?.Object?.GUID != GOTO_GUID)
            {
                AutoWalkSpeed();
            }

            WalkTo = null; //reset routing state
            AttemptedChair = false;
            TurnTweak = 0;

            return (DoRoomRoute(route)) ? VMRouteFailCode.Success : VMRouteFailCode.NoRoomRoute;
        }

        /// <summary>
        /// Pathfinds to the destination position from the current. The room pathfind should get us to the same room before we do this.
        /// </summary>
        private bool AttemptWalk() 
        {
            // A restored or interrupted route may no longer have a selected destination.
            if (CurRoute == null) return false;

            //find shortest path to destination tile. Simple A* pathfind.
            //portals are used to traverse floors, so we do not care about the floor each point is on.
            //when evaluating possible adjacent tiles we use the Caller's current floor.

            LotTilePos startPos = Caller.Position;
            //CurrentPath = VMPathLineSegment.LoP(Caller.Position.ToPoint(), CurRoute.Position.ToPoint());
            //CurrentPath.CalculateTotalFrames();
            //CurrentWaypoint = CurRoute.Position;
            WalkTo = null;

            var startPoint = new Point((int)startPos.x, (int)startPos.y);
            var endPoint = new Point((int)CurRoute.Position.x, (int)CurRoute.Position.y);

            if (startPoint == endPoint)
            {
                State = VMRoutingFrameState.TURN_ONLY;
                return true;
            }

            var myRoom = VM.Context.GetRoomAt(startPos);
            if (myRoom == 0) return false;

            var roomInfo = VM.Context.RoomInfo[myRoom];

            int bx = (roomInfo.Room.Bounds.X-1) << 4;
            int by = (roomInfo.Room.Bounds.Y-1) << 4;
            int width = (roomInfo.Room.Bounds.Width+2) << 4;
            int height = (roomInfo.Room.Bounds.Height+2) << 4;

            var obstacles = new VMObstacleSet(roomInfo.Room.RoutingObstacles);//new List<VMObstacle>();

            obstacles.Add(new VMObstacle(bx-16, by-16, bx+width+16, by));
            obstacles.Add(new VMObstacle(bx-16, by+height, bx+width+16, by+height+16));

            obstacles.Add(new VMObstacle(bx-16, by-16, bx, by+height+16));
            obstacles.Add(new VMObstacle(bx+width, by-16, bx+width+16, by+height+16));

            var considerAvatars = !Caller.GetFlag(VMEntityFlags.AllowPersonIntersection);

            foreach (var obj in roomInfo.Entities)
            {
                var ft = obj.Footprint;

                var flags = (VMEntityFlags)obj.GetValue(VMStackObjectVariable.Flags);
                if (obj != Caller && ft != null &&
                    (obj is VMGameObject || (considerAvatars && AvatarsToConsider.Contains(obj))) &&
                    ((flags & VMEntityFlags.DisallowPersonIntersection) > 0 || (flags & VMEntityFlags.AllowPersonIntersection) == 0)
                    && (!(Caller.ExecuteEntryPoint(5, VM.Context, true, obj, new short[] { obj.ObjectID, 1, 0, 0 })
                        || obj.ExecuteEntryPoint(5, VM.Context, true, Caller, new short[] { Caller.ObjectID, 1, 0, 0 }))))
                    obstacles.Add(new VMObstacle(ft.x1-3, ft.y1-3, ft.x2+3, ft.y2+3));
            }

            if (obstacles.SearchForIntersect(new VMObstacle(startPoint, startPoint))) return false;

            var router = new VMRectRouter(obstacles);

            int dir = (int)DirectionUtils.PosMod(Math.Round(Caller.RadianDirection / (Math.PI / 2f)), 4);

            var rectRoute = router.Route(startPoint, endPoint, dir);// (6-dir)%4);
            var parent = ParentRoute ?? this;
            var inDir = (parent.State == VMRoutingFrameState.ROOM_PORTAL || parent.PortalTurns > 0) ? Caller.RadianDirection : (float?)null;
            router.OptimizeLines(rectRoute, endPoint, inDir);
            var useBezier = (VM.Tuning?.GetTuning("feature", 0, 1) ?? 0) == 0;
            if (useBezier)
            {
                WalkTo = VMPathBezierSegment.GeneratePath(rectRoute, endPoint,
                    inDir,
                    CurRoute.FaceAnywhere ? (float?)null : CurRoute.RadianDirection);
            } else
            {
                WalkTo = VMPathLineSegment.GeneratePath(rectRoute, endPoint);
            }
            if (DEBUG_DRAW) DebugDraw(rectRoute);
            if (WalkTo != null)
            {
                //if (WalkTo.First.Value.Source != endPoint && WalkTo.Count > 1) WalkTo.RemoveFirst();
                AdvanceWaypoint();
            }
            return (WalkTo != null);
        }

        private void DebugDraw(LinkedList<VMWalkableRect> rects)
        {
            if (rects == null || !VM.UseWorld) return;
            var component = new DebugLinesComponent(VM.Context.Blueprint);
            component.Level = Caller.Position.Level;
            component.Owner = this;

            foreach (var rect in rects)
            {
                component.AddRectangle(rect.ToRectangle(), Color.White);
            }

            var path = new List<Vector2>();
            bool start = true;
            foreach (var segment in WalkTo)
            {
                segment.AddToPath(path, start);
                segment.AddDebugExtras(component);
                start = false;
            }
            component.AddPath(path, Color.Red);

            VM.Context.Blueprint.DebugLines.Add(component);
        }

        public void DebugRemove()
        {
            var toRemove = VM.Context.Blueprint.DebugLines.Where(x => x.Owner == this).ToList();
            foreach (var remove in toRemove)
            {
                remove.Dispose();
                VM.Context.Blueprint.DebugLines.Remove(remove);
            }
        }

        private void OpenSetSortedInsert(List<VMRoomPortal> set, Dictionary<VMRoomPortal, double> fScore, VMRoomPortal portal)
        {
            var myScore = fScore[portal];
            for (int i = 0; i < set.Count; i++)
            {
                if (myScore < fScore[set[i]])
                {
                    set.Insert(i, portal);
                    return;
                }
            }
            set.Add(portal);
        }

        private double GetDist(LotTilePos pos1, LotTilePos pos2)
        {
            return Math.Sqrt(Math.Pow(pos1.x - pos2.x, 2) + Math.Pow(pos1.y - pos2.y, 2))/16.0 + Math.Abs(pos1.Level-pos2.Level)*10;
        }

        private bool PushEntryPoint(int entryPoint, VMEntity ent) {
            if (ent.EntryPoints[entryPoint].ActionFunction != 0)
            {
                bool Execute;
                if (ent.EntryPoints[entryPoint].ConditionFunction != 0) //check if we can definitely execute this...
                {
                    var Behavior = ent.GetRoutineWithOwner(ent.EntryPoints[entryPoint].ConditionFunction, VM.Context);
                    if (Behavior != null)
                    {
                        Execute = (VMThread.EvaluateCheck(VM.Context, Caller, new VMStackFrame()
                        {
                            Caller = Caller,
                            Callee = ent,
                            CodeOwner = Behavior.owner,
                            StackObject = ent,
                            Routine = Behavior.routine,
                            Args = new short[4]
                        }) == VMPrimitiveExitCode.RETURN_TRUE);
                    }
                    else Execute = true;

                }
                else
                {
                    Execute = true;
                }

                if (Execute)
                {
                    //push it onto our stack, except now the object owns our soul! when we are returned to we can evaluate the result and determine if the action failed.
                    var Behavior = ent.GetRoutineWithOwner(ent.EntryPoints[entryPoint].ActionFunction, VM.Context);
                    if (Behavior == null) return false; //invalid id
                    var routine = Behavior.routine;
                    var childFrame = new VMStackFrame
                    {
                        Routine = routine,
                        Caller = Caller,
                        Callee = ent,
                        CodeOwner = Behavior.owner,
                        StackObject = ent,
                        ActionTree = ActionTree
                    };
                    childFrame.Args = new short[routine.Arguments];
                    Thread.Push(childFrame);
                    return true;
                }
                else
                {
                    return false; //could not execute portal function. todo: re-evaluate room route
                }
            }
            else
            {
                return false;
            }
        }

        public VMPrimitiveExitCode Tick()
        {
            VM.Context.NextRandom(1); //rng cycle - for desync detect
            var avatar = (VMAvatar)Caller;

            if (State != VMRoutingFrameState.FAILED && avatar.GetFlag(VMEntityFlags.InteractionCanceled) && avatar.GetPersonData(VMPersonDataVariable.NonInterruptable) == 0)
            {
                HardFail(VMRouteFailCode.Interrupted, null);
                return VMPrimitiveExitCode.CONTINUE;
            }

            // DF-TSK-03 RF-01: re-check, every tick, the objects this route depends on. A lost target fails the route;
            // a lost seat moves on to the next goal. Neither resets the Sim, so its interaction queue is kept.
            // TS1 only: outside TS1 a frame with a null target (e.g. an id that did not resolve on load) keeps walking
            // as before; only the slot parse below, which would throw, refuses it there.
            if (VM.TS1 && State != VMRoutingFrameState.FAILED)
            {
                if (Slot != null && !IsUsable(Target))
                {
                    ReportTargetLost("routing target", Target, "the route fails (no valid goals)");
                    HardFail(VMRouteFailCode.NoValidGoals, null);
                    return VMPrimitiveExitCode.CONTINUE;
                }
                if (CurRoute?.Chair != null && !IsUsable(CurRoute.Chair))
                {
                    ReportTargetLost("seat", CurRoute.Chair, "the next goal is tried, else the route fails (no seat)");
                    SeatLost();
                    return VMPrimitiveExitCode.CONTINUE;
                }
            }

            if (WaitTime > 0)
            {
                if (Velocity > 0) Velocity--;

                if (avatar.Animations.Count < 3) StartWalkAnimation();
                avatar.Animations[0].Weight = (8 - Velocity) / 8f;
                avatar.Animations[1].Weight = (Velocity / 8f) * 0.66f;
                avatar.Animations[2].Weight = (Velocity / 8f) * 0.33f;

                WaitTime--;
                Timeout--;
                if (Timeout <= 0)
                {
                    //try again. not sure if we should reset timeout for the new route
                    SoftFail(VMRouteFailCode.NoPath, null);
                    if (State != VMRoutingFrameState.FAILED) {
                        Velocity = 0;
                        State = VMRoutingFrameState.WALKING;
                    }
                } else return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
            }

            if (RoomRouteInvalid && State != VMRoutingFrameState.BEGIN_TURN && State != VMRoutingFrameState.END_TURN && State != VMRoutingFrameState.FAILED && State != VMRoutingFrameState.TURN_ONLY)
            {
                RoomRouteInvalid = false;
                IgnoredRooms.Clear();

                WalkTo = null; //reset routing state
                if (!DoRoomRoute(CurRoute))
                {
                    if (CurRoute != null) SoftFail(VMRouteFailCode.NoRoomRoute, null);
                    else HardFail(VMRouteFailCode.NoRoomRoute, null);
                }
                else if (Rooms.Count > 0)
                {
                    State = VMRoutingFrameState.INITIAL;
                }
            }

            switch (State)
            {
                case VMRoutingFrameState.STAND_FUNC:
                    if (Thread.LastStackExitCode == VMPrimitiveExitCode.RETURN_TRUE)
                    {
                        State = VMRoutingFrameState.INITIAL;
                        if (avatar.GetPersonData(VMPersonDataVariable.Posture) == 1) avatar.SetPersonData(VMPersonDataVariable.Posture, 0);
                    }
                    else {
                        var resultID = avatar.GetValue(VMStackObjectVariable.PrimitiveResultID);
                        SoftFail(VMRouteFailCode.CantStand, (resultID == 0)? null : VM.GetObjectById(resultID));
                    }
                    return VMPrimitiveExitCode.CONTINUE;
                case VMRoutingFrameState.INITIAL:
                case VMRoutingFrameState.ROOM_PORTAL:
                    //check if the room portal that just finished succeeded.
                    if (State == VMRoutingFrameState.ROOM_PORTAL) { 
                        if (Thread.LastStackExitCode != VMPrimitiveExitCode.RETURN_TRUE)
                        {
                            IgnoredRooms.Add(CurrentPortal);
                            State = VMRoutingFrameState.INITIAL;
                            if (!DoRoomRoute(CurRoute))
                            {
                                SoftFail(VMRouteFailCode.NoRoomRoute, null); //todo: reattempt room route with portal we tried removed.
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                        }
                    }

                    if (Rooms.Count > 0)
                    { //push portal function of next portal
                        CurrentPortal = Rooms.Pop();
                        // DF-TSK-03 RF-02: use the object planned with (rebuilt from the id after a load) and check it is
                        // still that portal; otherwise plan the room route again instead of running a missing or other
                        // object's portal function. Outside TS1 the id is resolved as before (only a null is refused).
                        VMEntity ent;
                        if (!VM.TS1 || !PortalObjects.TryGetValue(CurrentPortal, out ent)) ent = VM.GetObjectById(CurrentPortal.ObjectID);
                        if (!IsUsablePortal(CurrentPortal, ent))
                        {
                            ReportTargetLost($"planned portal (object id {CurrentPortal.ObjectID})", ent, "the room route is planned again from the current room");
                            ReplanAfterLostPortal();
                            return VMPrimitiveExitCode.CONTINUE;
                        }
                        State = VMRoutingFrameState.ROOM_PORTAL;
                        if (!PushEntryPoint(15, ent)) //15 is portal function
                            SoftFail(VMRouteFailCode.NoRoomRoute, null); //could not execute portal function
                        return VMPrimitiveExitCode.CONTINUE;
                    }

                    //if we're here, room route is OK. start routing to a destination.
                    if (Choices == null)
                    {
                        //perform slot parse.
                        if (Slot == null)
                        {
                            HardFail(VMRouteFailCode.Unknown, null);
                            return VMPrimitiveExitCode.CONTINUE; //this should never happen. If it does, someone has used the routing system incorrectly.
                        }
                        if (!IsUsable(Target))
                        {
                            // DF-TSK-03 RF-01: the slot parse dereferences the target. In TS1 the check at the top of Tick
                            // already failed the route; outside TS1 this replaces a NullReferenceException (Sim reset).
                            ReportTargetLost("routing target", Target, "the route fails (no valid goals)");
                            HardFail(VMRouteFailCode.NoValidGoals, null);
                            return VMPrimitiveExitCode.CONTINUE;
                        }

                        var parser = new VMSlotParser(Slot);

                        Choices = parser.FindAvaliableLocations(Target, VM.Context, avatar);
                        if (Choices.Count == 0)
                        {
                            HardFail(parser.FailCode, parser.Blocker);
                            return VMPrimitiveExitCode.CONTINUE;
                        }
                        else
                        {
                            CurRoute = Choices[0];
                            Choices.RemoveAt(0);
                            if (VM.TS1 && !IgnoreRooms && (ParentRoute == null || ParentRoute.State != VMRoutingFrameState.ROOM_PORTAL) && VM.Context.GetRoomAt(CurRoute.Position) != VM.Context.GetRoomAt(Caller.Position))
                            {
                                var found = AttemptRoute(CurRoute);
                                while (found != VMRouteFailCode.Success && Choices.Count > 0)
                                {
                                    var next = Choices[0];
                                    Choices.RemoveAt(0);
                                    found = AttemptRoute(next);
                                }
                                if (found != VMRouteFailCode.Success)
                                {
                                    HardFail(found, null);
                                    return VMPrimitiveExitCode.CONTINUE;
                                }
                                if (Rooms.Count > 0)
                                {
                                    State = VMRoutingFrameState.INITIAL;
                                    return VMPrimitiveExitCode.CONTINUE;
                                }
                            }
                        }
                    }

                    //do we need to sit in a seat? it should take over.
                    if (CurRoute.Chair != null)
                    {
                        if (!AttemptedChair)
                        {
                            if (!IsUsable(CurRoute.Chair))
                            {
                                // DF-TSK-03 RF-01: never run the sit routine of a seat that is gone.
                                ReportTargetLost("seat", CurRoute.Chair, "the next goal is tried, else the route fails (no seat)");
                                SeatLost();
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                            AttemptedChair = true;
                            if (PushEntryPoint(26, CurRoute.Chair)) return VMPrimitiveExitCode.CONTINUE;
                            else
                            {
                                SoftFail(VMRouteFailCode.CantSit, null);
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                        }
                        else
                        {
                            if (Thread.LastStackExitCode == VMPrimitiveExitCode.RETURN_TRUE)
                            {
                                PreExit();
                                return VMPrimitiveExitCode.RETURN_TRUE;
                            }
                            else
                            {
                                SoftFail(VMRouteFailCode.CantSit, null);
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                        }
                    }

                    //If we are sitting, and the target is not this seat we need to call the stand function on the object we are contained within.
                    if (avatar.GetPersonData(VMPersonDataVariable.Posture) == 1)
                    {
                        State = VMRoutingFrameState.STAND_FUNC;
                        //push it onto our stack, except now the portal owns our soul! when we are returned to we can evaluate the result and determine if the route failed.
                        var chair = Caller.Container;
                        if (chair != null && !IsUsable(chair))
                        {
                            // DF-TSK-03 RF-01 (QR-4 unanswered): the seat is gone, so stand up without its stand routine,
                            // and drop the link to it (as the seat's ClearSlot would): a container that cannot be used
                            // must not stay the Sim's container (ContainerId, later stands, saves naming a reused id).
                            ReportTargetLost("seat being left", chair, "the Sim stands up without it");
                            ForgetUnusableContainer(chair);
                            chair = null;
                        }

                        if (chair == null) avatar.SetPersonData(VMPersonDataVariable.Posture, 0); //we're sitting, but are not bound to a chair. Just instantly get up..
                        else
                        {
                            if (!PushEntryPoint(27, chair)) //27 is stand. TODO: set up an enum for these
                                HardFail(VMRouteFailCode.CantStand, null);
                            return VMPrimitiveExitCode.CONTINUE;
                        }
                    }

                    //no chair, we just need to walk to the spot. Start the within-room routing.
                    if (WalkTo == null)
                    {
                        if (!AttemptWalk())
                        {
                            SoftFail(VMRouteFailCode.NoPath, null);
                            return VMPrimitiveExitCode.CONTINUE;
                        }
                    }
                    if (State != VMRoutingFrameState.TURN_ONLY) BeginWalk();

                    return VMPrimitiveExitCode.CONTINUE;
                case VMRoutingFrameState.FAILED:
                    PreExit();
                    return VMPrimitiveExitCode.RETURN_FALSE;
                case VMRoutingFrameState.TURN_ONLY:
                    if (VM.TS1 && !TurnOnlyYielded)
                    {
                        TurnOnlyYielded = true;
                        return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                    }
                    if (EndWalk())
                    {
                        PreExit();
                        return VMPrimitiveExitCode.RETURN_TRUE;
                    } else
                    {
                        return VMPrimitiveExitCode.CONTINUE;
                    }
                case VMRoutingFrameState.SHOOED:
                    StartWalkAnimation();
                    State = VMRoutingFrameState.WALKING;
                    return VMPrimitiveExitCode.CONTINUE;
                case VMRoutingFrameState.BEGIN_TURN:
                case VMRoutingFrameState.END_TURN:
                    if (avatar.CurrentAnimationState.EndReached)
                    {
                        if (State == VMRoutingFrameState.BEGIN_TURN)
                        {
                            State = VMRoutingFrameState.WALKING;
                            WalkDirection = TargetDirection;
                            avatar.RadianDirection = (float)TargetDirection;
                            StartWalkAnimation();
                            return VMPrimitiveExitCode.CONTINUE;
                        }
                        else
                        {
                            if (!CurRoute.FaceAnywhere) avatar.RadianDirection = CurRoute.RadianDirection;

                            //reset animation, so that we're facing the correct direction afterwards.
                            avatar.Animations.Clear();

                            var anims = InPool ? avatar.SwimAnimations : avatar.WalkAnimations;

                            var animation = FSO.Content.Content.Get().AvatarAnimations.Get(anims[3] + ".anim");
                            var state = new VMAnimationState(animation, false);
                            state.Loop = true;
                            avatar.Animations.Add(state);

                            PreExit();
                            return VMPrimitiveExitCode.RETURN_TRUE; //we are here!
                        }
                    }
                    else
                    {
                        avatar.TurnVelocity = TurnTweak;
                        avatar.RadianDirection += TurnTweak; //while we're turning, adjust our direction
                        return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
                    }
                case VMRoutingFrameState.WALKING:
                    if (WalkTo == null)
                    {
                        if (!AttemptWalk())
                        {
                            SoftFail(VMRouteFailCode.NoPath, null);
                        }
                        return VMPrimitiveExitCode.CONTINUE;
                    }

                    if (WalkTo.Count == 0 && MoveTotalFrames - MoveFrames <= 28 && CanPortalTurn()) //7+6+5+4...
                    {
                        //tail off
                        if (Velocity <= 0) Velocity = 1;
                        if (Velocity > 1) Velocity--;
                    }
                    else
                    {
                        //get started
                        if (Velocity < 8) Velocity++;
                    }

                    avatar.Animations[0].Weight = (8 - Velocity) / 8f;
                    avatar.Animations[1].Weight = (Velocity / 8f) * 0.66f;
                    avatar.Animations[2].Weight = (Velocity / 8f) * 0.33f;

                    MoveFrames += Velocity;
                    if (MoveFrames >= MoveTotalFrames)
                    {
                        MoveFrames = MoveTotalFrames;
                        //move us to the final spot, then attempt an advance.
                    }
                    //normal sims can move 0.05 units in a frame.
                    
                    /*
                    if (TurnFrames > 0)
                    {
                        var newDir = (float)(TargetDirection + DirectionUtils.Difference(TargetDirection, WalkDirection) * (TurnFrames / Math.Min(MoveTotalFrames, 10.0)));
                        avatar.TurnVelocity = DirectionUtils.Difference(newDir, avatar.RadianDirection);
                        avatar.RadianDirection = newDir;
                        TurnFrames--;
                    }
                    else
                        avatar.RadianDirection = (float)TargetDirection;
                        */

                    //time to shine
                    var step = CurrentPath.NextPointAndVel(MoveFrames);

                    //var diff = CurrentWaypoint - PreviousPosition;
                    //diff.x = (short)((diff.x * MoveFrames) / MoveTotalFrames);
                    //diff.y = (short)((diff.y * MoveFrames) / MoveTotalFrames);
                    var pos = step.Item1;
                    pos.Level = PreviousPosition.Level;

                    var storedDir = avatar.RadianDirection;
                    VMPlacementResult result;
                    if (VM.TS1)
                    {
                        short mask = avatar.GetPersonData(VMPersonDataVariable.RouteFootprintMask);
                        if (mask != 0) avatar.SetPersonData(VMPersonDataVariable.FootprintExtension, mask);
                        try
                        {
                            result = Caller.SetPosition(pos, avatar.Direction, VM.Context);
                        }
                        finally
                        {
                            if (mask != 0)
                            {
                                avatar.SetPersonData(VMPersonDataVariable.FootprintExtension, 0);
                                avatar.Footprint = avatar.GetObstacle(avatar.Position, avatar.Direction, false);
                            }
                        }
                    }
                    else
                    {
                        result = Caller.SetPosition(pos, Direction.NORTH, VM.Context);
                    }
                    avatar.RadianDirection = storedDir;
                    if (result.Status != VMPlacementError.Success && result.Status != VMPlacementError.CantBeThroughWall)
                    {
                        //route failure, either something changed or we hit an avatar
                        //on both cases try again, but if we hit an avatar then detect if they have a routing frame and stop us for a bit.
                        //we stop the first collider because in most cases they're walking across our walk direction and the problem will go away after a second once they're past.
                        //
                        //if we need to route around a stopped avatar we add them to our "avatars to consider" set.

                        CurrentPath.ResetToFrame(MoveFrames);
                        bool routeAround = true;
                        VMRoutingFrame colRoute = null;

                        if (result.Object != null && result.Object is VMAvatar)
                        {
                            var colAvatar = (VMAvatar)result.Object;
                            var colTopFrame = colAvatar.Thread.Stack.LastOrDefault();

                            //we already attempted to move around this avatar... if this happens too much give up.
                            if (AvatarsToConsider.Contains(colAvatar) && --Retries <= 0)
                            {
                                SoftFail(VMRouteFailCode.NoPath, avatar);
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                            bool jobLot = VM.GetGlobalValue(11) > -1;
                            if (Retries <= MAX_RETRIES - 3 && jobLot && !VM.TS1)
                            {
                                Caller.SetFlag(VMEntityFlags.AllowPersonIntersection, true);
                                routeAround = true;
                            }
                            else
                            {
                                if (colTopFrame != null && colTopFrame is VMRoutingFrame)
                                {
                                    colRoute = (VMRoutingFrame)colTopFrame;
                                    routeAround = (colRoute.WaitTime > 0);
                                }
                                else
                                {
                                    --Retries;
                                }
                                if (routeAround) AvatarsToConsider.Add(colAvatar);
                            }
                        }

                        if (result.Object == null || result.Object is VMGameObject)
                        {
                            //this should not happen often. An object or other feature has blocked our path due to some change in its position.
                            //repeated occurances indicate that we are stuck in something.
                            //todo: is this safe for the robot lot?
                            if (--Retries <= 0)
                            {
                                SoftFail(VMRouteFailCode.NoPath, avatar);
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                        }

                        if (routeAround)
                        {
                            var oldWalk = new LinkedList<VMIPathSegment>(WalkTo);
                            if (AttemptWalk()) return VMPrimitiveExitCode.CONTINUE;
                            else
                            {
                                //failed to walk around the object
                                if (result.Object is VMAvatar)
                                {
                                    WalkTo = oldWalk;
                                    //if they're a person, shoo them away.
                                    //if they're in a routing frame we can push the tree directly onto their stack
                                    //otherwise we push an interaction and just hope they move (todo: does tso do this?)

                                    //DO NOT push tree if:
                                    // - sim is already being shooed. (the parent of the top routing frame is in state "SHOOED" or shoo interaction is present)
                                    // - we are being shooed.
                                    // - sim is waiting on someone they just shooed. (presumably can move out of our way once they finish waiting)
                                    //instead just wait a small duration and try again later.

                                    //cases where we cannot continue moving increase the retry count. if this is greater than RETRY_COUNT then we fail.
                                    //not sure how the original game works.


                                    if (CanShooAvatar((VMAvatar)result.Object))
                                    {
                                        AvatarsToConsider.Remove((VMAvatar)result.Object);
                                        VMEntity callee = VM.Context.CreateObjectInstance(GOTO_GUID, new LotTilePos(result.Object.Position), Direction.NORTH).Objects[0];
                                        if (colRoute != null)
                                        {
                                            colRoute.State = VMRoutingFrameState.SHOOED;
                                            colRoute.WalkTo = null;
                                            colRoute.AvatarsToConsider.Add(avatar); //just to make sure they don't try route through us.

                                            var tree = callee.GetRoutineWithOwner(SHOO_TREE, VM.Context);
                                            result.Object.Thread.ExecuteSubRoutine(colRoute, tree.routine, tree.owner, new VMSubRoutineOperand());
                                            var frame = result.Object.Thread.Stack.LastOrDefault();
                                            frame.StackObject = callee;
                                            frame.Callee = callee;

                                            WalkInterrupt(60);
                                        }
                                        else
                                        {
                                            callee.PushUserInteraction(SHOO_INTERACTION, result.Object, VM.Context, false);
                                            WalkInterrupt(60);
                                        }
                                    }
                                    else
                                    {
                                        WalkInterrupt(60); //wait for a little while, they're moving out of the way.
                                    }
                                    return VMPrimitiveExitCode.CONTINUE;
                                }
                                SoftFail(VMRouteFailCode.DestTileOccupied, result.Object);
                                return VMPrimitiveExitCode.CONTINUE;
                            }
                        }
                        else
                        {
                            WalkInterrupt(30);
                            return VMPrimitiveExitCode.CONTINUE;
                        }

                    }
                    avatar.VisualPosition = new Vector3(step.Item2, (PreviousPosition.Level-1) * 2.95f);//Vector3.Lerp(PreviousPosition.ToVector3(), CurrentWaypoint.ToVector3(), MoveFrames / (float)MoveTotalFrames);
                    avatar.VisualPositionStart = avatar.VisualPosition;

                    avatar.RadianDirection = (float)TargetDirection; //(float)Math.Atan2(avatar.Velocity.X, -avatar.Velocity.Y); //y+ as north. x+ is -90 degrees.

                    var velocity = new Vector3(step.Item3 * Velocity, 0);
                    var newTarget = Math.Atan2(velocity.X, -velocity.Y); //y+ as north. x+ is -90 degrees.
                    var diff = DirectionUtils.Difference(newTarget, avatar.RadianDirection);
                    var aDiff = Math.Abs(diff);
                    if (aDiff > 0.25) {
                        if (diff > 0) diff = 0.25;
                        else diff = -0.25;
                        if (aDiff > 0.5)
                        {
                            if (Velocity > 4) Velocity -= 2;
                            if (aDiff > 1)
                            {
                                if (Velocity > 2) Velocity -= 2;
                                if (aDiff > Math.PI / 2) Velocity = 0; 
                            }
                        }
                    }
                    
                    TargetDirection = DirectionUtils.Normalize(avatar.RadianDirection - diff);
                    avatar.TurnVelocity = diff;
                    //var velocity = Vector3.Lerp(PreviousPosition.ToVector3(), CurrentWaypoint.ToVector3(), Velocity / (float)MoveTotalFrames) - PreviousPosition.ToVector3();
                    velocity.Z = 0;
                    avatar.Velocity = velocity;

                    if (MoveTotalFrames == MoveFrames)
                    {
                        MoveTotalFrames = 0;
                        while (MoveTotalFrames == 0)
                        {
                            var remains = AdvanceWaypoint();
                            if (!remains)
                            {
                                MoveTotalFrames = -1;
                                if (EndWalk())
                                {
                                    PreExit();
                                    return VMPrimitiveExitCode.RETURN_TRUE;
                                }
                            }
                        }
                    }
                return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
            }
            return VMPrimitiveExitCode.GOTO_FALSE; //???
        }

        private void PreExit()
        {
            //about to exit the routing frame
            if (DEBUG_DRAW && VM.UseWorld) DebugRemove();
            if (ParentRoute == null)
            {
                var obj = (VMAvatar)Caller;
                if (VM.TS1)
                {
                    obj.SetPersonData(VMPersonDataVariable.RouteFootprintMask, 0);
                    obj.SetPersonData(VMPersonDataVariable.FootprintExtension, 0);
                }
                obj.SetObstacleStatic(true);
                if (obj.Animations.Count > 1)
                {
                    while (obj.Animations.Count > 1)
                    {
                        obj.Animations.RemoveAt(obj.Animations.Count - 1);
                    }
                    obj.Animations[0].Weight = 1; //return to standing
                }
                if (Caller.PersistID > 0 && Caller.GetFlag(VMEntityFlags.AllowPersonIntersection)
                    && !VM.Context.DisableAvatarCollision)
                {
                    //reset person intersection if we set it
                    Caller.SetFlag(VMEntityFlags.AllowPersonIntersection, false);
                    if (Caller.SetPosition(Caller.Position, Direction.NORTH, VM.Context).Status != VMPlacementError.Success)
                    {
                        //we can't become solid right now
                        Caller.SetFlag(VMEntityFlags.AllowPersonIntersection, true);
                    }
                }
            }
            if (LastWalkStyle != -1) WalkStyle = LastWalkStyle;
        }

        private bool CanShooAvatar(VMAvatar avatar)
        {
            VMRoutingFrame topRoute = null;
            //look for top frame
            for (int i = avatar.Thread.Stack.Count - 1; i >= 0; i--)
            {
                var frame = avatar.Thread.Stack[i];
                if (frame is VMRoutingFrame)
                {
                    topRoute = (VMRoutingFrame)frame;
                }
            }

            //check both the top route frame its parent for ones postponed by shooing, 
            //as the top frame will most likely be walking as part of the shoo, and the postponed frame will be the parent.
            //check the parent too just in case they got shooed this frame by another avatar
            if (topRoute != null && (topRoute.State == VMRoutingFrameState.SHOOED || (topRoute.ParentRoute != null && topRoute.ParentRoute.State == VMRoutingFrameState.SHOOED)))
                return false;

            //check if the shoo interaction is present on their action queue. callee GUID (destination obj) and 
            //interaction id must match.
            if (avatar.Thread.Queue.Any(x => x.Callee != null && x.Callee.Object.GUID == GOTO_GUID && x.InteractionNumber == SHOO_INTERACTION)) return false;

            return true;
        }

        public void WalkInterrupt(int waitTime)
        {
            if (State == VMRoutingFrameState.WALKING)
            {
                //only wait if we're walking
                WaitTime = Math.Max(waitTime, WaitTime);
            }
        }

        private VMRoutingFrame GetParentFrame()
        {
            //look for parent frame
            for (int i = Thread.Stack.Count - 2; i >= 0; i--)
            {
                var frame = Thread.Stack[i];
                if (frame is VMRoutingFrame)
                {
                    return (VMRoutingFrame)frame;
                    
                }
            }
            return null;
        }

        private bool CanPortalTurn()
        {
            var rf = ParentRoute;
            if (rf == null) rf = this;
            return (rf.State != VMRoutingFrameState.ROOM_PORTAL || rf.PortalTurns++ == 0);
        }

        private void AutoWalkSpeed()
        {
            LastWalkStyle = WalkStyle;
            var dist = ((CurRoute?.Position ?? Target.Position) - Caller.Position).ToVector3().Length();
            if (dist > 10)
            {
                WalkStyle = 1;
            }
        }

        private void BeginWalk()
        { //faces the avatar towards the initial walk direction and begins walking.
            WalkDirection = Caller.RadianDirection;
            var directionDiff = DirectionUtils.Difference(Caller.RadianDirection, TargetDirection);

            bool hardStart = CanPortalTurn();
            Velocity = (hardStart) ? 0 : 8;

            if (hardStart && Turn(directionDiff))
            {
                State = VMRoutingFrameState.BEGIN_TURN;
            }
            else
            {
                State = VMRoutingFrameState.WALKING;
                Caller.RadianDirection = (float)TargetDirection;
                StartWalkAnimation();
            }
        }

        private bool EndWalk() //returns true if we should exit immediately.
        {
            var avatar = (VMAvatar)Caller;
            WalkDirection = Caller.RadianDirection;
            TargetDirection = CurRoute.RadianDirection;

            avatar.SetPersonData(VMPersonDataVariable.RouteEntryFlags, (short)CurRoute.RouteEntryFlags);

            var directionDiff = DirectionUtils.Difference(Caller.RadianDirection, TargetDirection);
            if (!CurRoute.FaceAnywhere && CanPortalTurn() && Turn(directionDiff))
            {
                State = VMRoutingFrameState.END_TURN;
            }
            else
            {
                if (!CurRoute.FaceAnywhere) avatar.RadianDirection = CurRoute.RadianDirection;
                return true; //we are here!
            }
            return false;
        }

        private bool Turn(double directionDiff)
        {
            var obj = (VMAvatar)Caller;
            int off = (directionDiff > 0) ? 0 : 1;
            var absDiff = Math.Abs(directionDiff);
            var anims = (InPool) ? obj.SwimAnimations : obj.WalkAnimations;

            string animName;
            if (absDiff >= Math.PI - 0.01) //full 180 turn
            {
                animName = anims[4 + off];
                TurnTweak = 0;
            }
            else if (absDiff >= (Math.PI / 2) - 0.01) //>=90 degree turn
            {
                animName = anims[6 + off];
                TurnTweak = (float)(absDiff - (Math.PI / 2));
            }
            else if (absDiff >= (Math.PI / 4) - 0.01) //>=45 degree turn
            {
                animName = anims[8 + off];
                TurnTweak = (float)(absDiff - (Math.PI / 4));
            }
            else
            {
                //turning animation not needed for small rotations!
                return false;
            }

            obj.Animations.Clear();
            var anim = PlayAnim(animName, obj);
            if (WalkStyle == 1) anim.Speed = 2f;
            TurnTweak /= anim.Anim.NumFrames/anim.Speed;
            if (off == 1) TurnTweak = -TurnTweak;
            return true;
        }

        private void StartWalkAnimation()
        {
            var obj = (VMAvatar)Caller;
            obj.SetObstacleStatic(false);
            var pool = VM.Context.RoomInfo[VM.Context.GetRoomAt(Caller.Position)].Room.IsPool;
            var anims = (pool) ? obj.SwimAnimations:obj.WalkAnimations;

            if (obj.Animations.Count == 3 && 
                obj.Animations[0].Anim.Name == anims[3] &&
                obj.Animations[1].Anim.Name == anims[(WalkStyle == 1) ? 21 : 20]) return; //hacky check to test if we're already doing a walking animation. 

            //we set up a very specific collection of animations.
            //The original game gets its walk animation by confusingly combining two of the walk animations and running them at 1.5x speed.
            //We also want to store the standing pose in the first animation slot so that we can blend into and out of it with velocity.

            obj.Animations.Clear();
            var anim = PlayAnim(anims[3], obj); //stand animation (TODO: what about swimming?)
            anim.Weight = 0f;
            anim.Loop = true;
            anim = PlayAnim(anims[(WalkStyle==1)?21:20], obj); //Run full:Walk Full
            anim.Weight = 0.66f;
            anim.Speed = 1.5f;
            anim.Loop = true;
            var hWalkAnim = anims[(WalkStyle == 1 || pool) ? 21 : (obj.IsPet ? 20 : 25)];
            if (hWalkAnim == "") hWalkAnim = anims[(WalkStyle == 1) ? 21 : 20];
            anim = PlayAnim(hWalkAnim, obj); //Run full:Walk Half
            anim.Weight = 0.33f;
            anim.Speed = 1.5f;
            anim.Loop = true;
        }

        private VMAnimationState PlayAnim(string name, VMAvatar avatar)
        {
            var animation = FSO.Content.Content.Get().AvatarAnimations.Get(name + ".anim");
            var state = new VMAnimationState(animation, false);
            avatar.Animations.Add(state);
            return state;
        }

        private bool AdvanceWaypoint()
        {
            if (WalkTo.Count == 0) return false;

            var point = WalkTo.First.Value;
            WalkTo.RemoveFirst();
            CurrentPath = point;
            /*
            if (WalkTo.Count > 0)
            {
                CurrentPath = point;
                //CurrentWaypoint = new LotTilePos((short)point.X, (short)point.Y, Caller.Position.Level);
            }
            else CurrentPath = new VMPathLineSegment(Caller.Position.ToPoint(), CurRoute.Position.ToPoint()); //go directly to position at last
            // not particularly sure about the above - seems like this failsafe causes impossible routes to be ran through
            */
            PreviousPosition = Caller.Position;
            MoveFrames = 0;

            MoveTotalFrames = CurrentPath.CalculateTotalFrames(); //((LotTilePos.Distance(CurrentWaypoint, Caller.Position) * 20) / 2);
            var avatar = (VMAvatar)Caller;
            if ((avatar.IsPet && avatar.GetPersonData(VMPersonDataVariable.PersonType) < 254) || InPool) MoveTotalFrames *= 2;
            MoveTotalFrames = Math.Max(1, MoveTotalFrames/((WalkStyle == 1) ? 3 : 1));
            CurrentPath.UpdateTotalFrames(MoveTotalFrames);

            WalkDirection = Caller.RadianDirection;
            if (State == VMRoutingFrameState.WALKING) TargetDirection = WalkDirection;
            else TargetDirection = Math.Atan2(CurrentPath.Destination.X - Caller.Position.x * 0x8000, Caller.Position.y * 0x8000 - CurrentPath.Destination.Y); //y+ as north. x+ is -90 degrees.
            TurnFrames = Math.Min(10, MoveTotalFrames);
            return true;
        }

        #region VM Marshalling Functions
        /// <summary>DF-TSK-03 RF-03: a goal is saved with its seat only while that seat can still be used.</summary>
        private VMFindLocationResultMarshal SaveGoal(VMFindLocationResult goal)
        {
            var saved = goal.Save();
            if (goal.Chair != null && !IsUsable(goal.Chair)) saved.Chair = 0;
            return saved;
        }

        public override VMStackFrameMarshal Save()
        {
            var start = base.Save();

            // DF-TSK-03 RF-03: a null entry (an id that did not resolve on load) no longer breaks every later save.
            var aliveAvatars = AvatarsToConsider.Where(x => x != null && !x.Dead).ToList();

            var atC = new short[aliveAvatars.Count];
            int i = 0;
            foreach (var item in aliveAvatars)
            {
                atC[i++] = item.ObjectID;
            }

            VMFindLocationResultMarshal[] choices = null;

            if (Choices != null)
            {
                choices = new VMFindLocationResultMarshal[Choices.Count];
                i = 0;
                foreach (var item in Choices)
                {
                    choices[i++] = SaveGoal(item);
                }
            }

            return new VMRoutingFrameMarshal
            {
                RoutineID = start.RoutineID,
                InstructionPointer = start.InstructionPointer,
                Caller = start.Caller,
                Callee = start.Callee,
                StackObject = start.StackObject,
                CodeOwnerGUID = start.CodeOwnerGUID,
                Locals = start.Locals,
                Args = start.Args,
                ActionTree = start.ActionTree,
                //above is stack frame stuff

                Rooms = Rooms.ToArray(),
                CurrentPortal = CurrentPortal,

                WalkTo = (WalkTo == null) ? null : WalkTo.ToArray(),
                WalkDirection = WalkDirection,
                TargetDirection = TargetDirection,
                IgnoreRooms = IgnoreRooms,

                State = State,
                PortalTurns = PortalTurns,
                WaitTime = WaitTime,
                Timeout = Timeout,
                Retries = Retries,

                AttemptedChair = AttemptedChair,
                TurnTweak = TurnTweak,
                TurnFrames = TurnFrames,

                MoveTotalFrames = MoveTotalFrames,
                MoveFrames = MoveFrames,
                Velocity = Velocity,

                CallFailureTrees = CallFailureTrees,

                IgnoredRooms = IgnoredRooms.ToArray(),
                AvatarsToConsider = atC,

                PreviousPosition = PreviousPosition,
                CurrentPath = CurrentPath,

                RoomRouteInvalid = RoomRouteInvalid,
                Slot = Slot, //NULLable
                // DF-TSK-03 RF-03: only usable references are written; a deleted object's id may name another object later.
                Target = (!IsUsable(Target)) ? (short)0 : Target.ObjectID, //object id
                Choices = choices, //NULLable
                CurRoute = (CurRoute == null) ? null : SaveGoal(CurRoute), //NULLable
                LastWalkStyle = LastWalkStyle
            };
        }

        public override void Load(VMStackFrameMarshal input, VMContext context)
        {
            base.Load(input, context);
            var inR = (VMRoutingFrameMarshal)input;

            Rooms = new Stack<VMRoomPortal>();
            for (int i=inR.Rooms.Length-1; i>=0; i--) Rooms.Push(inR.Rooms[i]);
            CurrentPortal = inR.CurrentPortal;

            ParentRoute = GetParentFrame(); //should be able to, since all arrays are generated left to right, including the stacks.

            WalkTo = (inR.WalkTo == null)?null:new LinkedList<VMIPathSegment>(inR.WalkTo);
            WalkDirection = inR.WalkDirection;
            TargetDirection = inR.TargetDirection;
            IgnoreRooms = inR.IgnoreRooms;

            State = inR.State;
            PortalTurns = inR.PortalTurns;
            WaitTime = inR.WaitTime;
            Timeout = inR.Timeout;
            Retries = inR.Retries;

            AttemptedChair = inR.AttemptedChair;
            TurnTweak = inR.TurnTweak;
            TurnFrames = inR.TurnFrames;

            MoveTotalFrames = inR.MoveTotalFrames;
            MoveFrames = inR.MoveFrames;
            Velocity = inR.Velocity;

            CallFailureTrees = inR.CallFailureTrees;

            IgnoredRooms = new HashSet<VMRoomPortal>(inR.IgnoredRooms);
            AvatarsToConsider = new HashSet<VMAvatar>();

            //these can be dead
            // DF-TSK-03 RF-03: an id that does not resolve, or names an object that is not a Sim, is skipped (it used to
            // add null, which broke every later save, or throw InvalidCastException, which stopped the lot loading).
            foreach (var avatar in inR.AvatarsToConsider)
            {
                if (context.VM.GetObjectById(avatar) is VMAvatar consider) AvatarsToConsider.Add(consider);
            }

            PreviousPosition = inR.PreviousPosition;
            CurrentPath = inR.CurrentPath;

            RoomRouteInvalid = inR.RoomRouteInvalid;
            Slot = inR.Slot; //NULLable
            Target = context.VM.GetObjectById(inR.Target); //object id
            if (inR.Choices != null)
            {
                Choices = new List<VMFindLocationResult>();
                foreach (var c in inR.Choices) Choices.Add(new VMFindLocationResult(c, context));
            }
            else Choices = null;
            CurRoute = (inR.CurRoute == null)?null:new VMFindLocationResult(inR.CurRoute, context); //NULLable

            LastWalkStyle = inR.LastWalkStyle;

            // DF-TSK-03 RF-02: references for the planned portals are rebuilt from the saved ids.
            PortalObjects = new Dictionary<VMRoomPortal, VMEntity>();
            foreach (var portal in Rooms) PortalObjects[portal] = context.VM.GetObjectById(portal.ObjectID);

            LoadInvalidReason = ValidateLoaded(inR, context);
            if (LoadInvalidReason == null && context.VM.TS1
                && (State == VMRoutingFrameState.INITIAL || State == VMRoutingFrameState.ROOM_PORTAL) && Rooms.Count > 0)
            {
                // DF-TSK-03 RF-03: the marshal stores portal ids without GUIDs, and ids are reused, so a saved portal
                // plan is not trusted: plan the room route again from where the Sim stands (the wall-change path).
                Rooms = new Stack<VMRoomPortal>();
                PortalObjects = new Dictionary<VMRoomPortal, VMEntity>();
                RoomRouteInvalid = true;
            }
        }

        /// <summary>
        /// DF-TSK-03 RF-03: whether a restored routing frame can run. Returns the reason it cannot, or null. A frame
        /// whose walk was saved without enough animations is not invalid: it re-plans from INITIAL.
        /// </summary>
        private string ValidateLoaded(VMRoutingFrameMarshal inR, VMContext context)
        {
            if (!Enum.IsDefined(typeof(VMRoutingFrameState), State)) return $"unknown routing state {(byte)State}";
            if (!(Caller is VMAvatar)) return "the routing Sim does not resolve";
            if (Routine == null || Routine.Instructions == null || InstructionPointer >= Routine.Instructions.Length)
                return "the routine the route returns into does not resolve";
            if (Slot != null && Target == null) return $"the routing target (id {inR.Target}) does not resolve";
            var needsGoal = State == VMRoutingFrameState.TURN_ONLY || State == VMRoutingFrameState.END_TURN || State == VMRoutingFrameState.WALKING;
            if (needsGoal && CurRoute == null) return $"state {State} without a current goal";
            if (Choices != null && CurRoute == null && State != VMRoutingFrameState.INITIAL) return $"state {State} with goals but no current goal";
            if (State == VMRoutingFrameState.WALKING && WalkTo != null && (CurrentPath == null || inR.CurrentPathMissing))
                return "a walk without its current path segment";

            // A walk reads three blended walk animations, a turn reads the one turn animation (CurrentAnimationState).
            var resolved = ((VMAvatar)Caller).Animations?.Count(x => x?.Anim != null) ?? 0;
            var turning = State == VMRoutingFrameState.BEGIN_TURN || State == VMRoutingFrameState.END_TURN;
            if (context.VM.TS1 && ((State == VMRoutingFrameState.WALKING && resolved < 3) || (turning && resolved < 1)))
            {
                // Not enough animations to resume (RF-04 rebuilds them): walk again from the current position.
                State = VMRoutingFrameState.INITIAL;
                WalkTo = null;
            }
            return null;
        }

        public VMRoutingFrame(VMStackFrameMarshal input, VMContext context, VMThread thread)
        {
            Thread = thread;
            Load(input, context);
        }
        #endregion

    }

    public enum VMRoutingFrameState : byte
    {
        INITIAL,
    
        BEGIN_TURN,
        WALKING,
        TURN_ONLY,
        END_TURN,

        SHOOED, //recalculate route once the stack gets back here.
        ROOM_PORTAL,
        STAND_FUNC,
        FAILED
    }
}

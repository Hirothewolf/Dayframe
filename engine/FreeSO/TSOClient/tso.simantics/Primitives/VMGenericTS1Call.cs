using FSO.Files.Formats.IFF.Chunks;
using FSO.Files.Utils;
using FSO.LotView;
using FSO.LotView.Components;
using FSO.LotView.Model;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using FSO.SimAntics.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FSO.SimAntics.Primitives
{
    /// <summary>Dayframe measurement aid: one TS1 Generic Call 3/12/13/15 execution, handed to VMGenericTS1Call.TS1GenCallTrace when set.</summary>
    public class VMGenericTS1CallTrace
    {
        public VMStackFrame Frame;
        public VMGenericTS1CallMode Call;
        public short Temp0Before;
        public short Temp0After;
        public int Rotation;
        public bool ThrewError;
        public VMPrimitiveExitCode Result;
    }

    public class VMGenericTS1Call : VMPrimitiveHandler
    {
        /// <summary>Dayframe diagnostic (SPEC-TRAVEL-02, optional): lot, Temp 1, Temp 2, clock hours, clock minutes and house number when call 17 runs.</summary>
        public static Action<short, short, short, int, int, int> ChangeLotTrace;
        /// <summary>Dayframe measurement aid (TS1 only, set by probes): trace for Generic Calls 3, 12, 13, and 15.</summary>
        public static Action<VMGenericTS1CallTrace> TS1GenCallTrace;

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            var operand = (VMGenericTS1CallOperand)args;

            var inventoryInd = 10;
            switch (operand.Call)
            {
                // 0. HOUSE TUTORIAL COMPLETE
                case VMGenericTS1CallMode.SwapMyAndStackObjectsSlots: //1
                    var cont1 = context.Caller.Container;
                    var cont2 = context.StackObject.Container;
                    var contS1 = context.Caller.ContainerSlot;
                    var contS2 = context.StackObject.ContainerSlot;
                    if (cont1 != null && cont2 != null)
                    {
                        context.Caller.PrePositionChange(context.VM.Context);
                        context.StackObject.PrePositionChange(context.VM.Context);
                        cont1.ClearSlot(contS1);
                        cont2.ClearSlot(contS2);
                        cont1.PlaceInSlot(context.StackObject, contS1, true, context.VM.Context);
                        cont2.PlaceInSlot(context.Caller, contS2, true, context.VM.Context);
                    }
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.SetActionIconToStackObject: //2
                    context.Thread.ActiveAction.IconOwner = context.StackObject;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.PullDownTaxiDialog: //3
                    // C-GENCALLS 3 / A3.1-A3.2: no splash overlay in Simitone; matches return code GOTO_TRUE.
                    TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                    {
                        Frame = context,
                        Call = operand.Call,
                        Temp0Before = context.Thread.TempRegisters[0],
                        Temp0After = context.Thread.TempRegisters[0],
                        Result = VMPrimitiveExitCode.GOTO_TRUE
                    });
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.AddToFamily: //4
                    if (context.VM.TS1State.CurrentFamily == null || context.VM.TS1State.CurrentFamily.FamilyGUIDs.Length >= 8)
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    // Dayframe (SPEC-FAM-01 F1): the stack object's neighbour is read like call 33 does (NeighborId person data).
                    // The original raises a SimAntics error (0x37) for a missing neighbour; Simitone keeps returning false.
                    var fneigh = GetStackNeighbour(context);
                    if (fneigh == null) return VMPrimitiveExitCode.GOTO_FALSE;
                    // The helper removes the neighbour from the family it belongs to first (any family, including the active
                    // one, so a repeated call removes and re-adds it and is true); false when that removal fails or when
                    // the GUID is still a member afterwards.
                    if (!AddToFamily(context.VM.TS1State.CurrentFamily, fneigh, context.VM)) return VMPrimitiveExitCode.GOTO_FALSE;
                    var runtime = context.VM.TS1State.CurrentFamily.RuntimeSubset.ToList();
                    if (!runtime.Contains(fneigh.GUID)) runtime.Add(fneigh.GUID);
                    context.VM.TS1State.CurrentFamily.RuntimeSubset = runtime.ToArray();
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.CombineAssetsOfFamilyInTemp0: //5
                    //adds the family in temp 0's assets to our budget. (for move in)
                    var family = Content.Content.Get().Neighborhood.GetFamily((ushort)context.Thread.TempRegisters[0]);
                    // Dayframe (SPEC-FAM-01 F3): a missing family (or no current family) is false, not an exception.
                    if (family == null || context.VM.TS1State.CurrentFamily == null) return VMPrimitiveExitCode.GOTO_FALSE;
                    // BUDGET-globals B1 row 17: the original calls AlterBudget(2, -assets) (nothing changes in free mode).
                    var assets = unchecked(family.ValueInArch + family.Budget);
                    context.VM.TS1State.AlterBudget(context.VM, unchecked(-assets), "CombineAssets");
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.RemoveFromFamily: //6
                    // Dayframe (SPEC-FAM-01 F4/F6): the stack object's neighbour leaves the family its own family number names
                    // (not necessarily the active family). No family, family not found or GUID not a member: false. A family
                    // left empty is kept (the original never deletes it). A missing neighbour is an error (0x37) in the
                    // original; Simitone keeps returning false.
                    fneigh = GetStackNeighbour(context);
                    if (fneigh == null) return VMPrimitiveExitCode.GOTO_FALSE;
                    return RemoveFromFamily(fneigh, context.VM) ? VMPrimitiveExitCode.GOTO_TRUE : VMPrimitiveExitCode.GOTO_FALSE;
                /*
               MakeNewNeighbor = 7, //this one is "depracated". there's a dedicated primitive for this.
               FamilyTutorialComplete = 8,
               ArchitectureTutorialComplete = 9, */

                case VMGenericTS1CallMode.DisableBuildBuy: //10
                    context.VM.Context.Architecture.BuildBuyEnabled = false;
                    context.VM.SignalGenericVMEvt(VMEventType.TS1BuildBuyChange, 0);
                    break;
                case VMGenericTS1CallMode.EnableBuildBuy: //11
                    context.VM.Context.Architecture.BuildBuyEnabled = true;
                    context.VM.SignalGenericVMEvt(VMEventType.TS1BuildBuyChange, 1);
                    break;
                case VMGenericTS1CallMode.GetDistanceToCameraInTemp0: //12
                {
                    // C-GENCALLS 12 (0x44fd8b -> 0x434ffd -> 0x6de81c): requires non-null StackObject (error 10).
                    short t0Before = context.Thread.TempRegisters[0];
                    if (context.StackObject == null)
                    {
                        TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                        {
                            Frame = context,
                            Call = operand.Call,
                            Temp0Before = t0Before,
                            Temp0After = t0Before,
                            ThrewError = true,
                            Result = VMPrimitiveExitCode.ERROR
                        });
                        throw new VMSimAnticsError(VMSimAnticsError.NullStackObject, "GetDistanceToCameraInTemp0: null StackObject");
                    }
                    var objPos = context.StackObject.Position;
                    int x = -1, y = -1;
                    if (objPos != LotTilePos.OUT_OF_WORLD && objPos.TileX >= 0 && objPos.TileX <= 63 && objPos.TileY >= 0 && objPos.TileY <= 63)
                    {
                        x = objPos.TileX;
                        y = objPos.TileY;
                    }
                    int rot = (int)(context.VM.Context.World?.State.Rotation ?? WorldRotation.TopLeft) & 3;
                    int xr, yr;
                    if (x < 0 || y < 0)
                    {
                        xr = -1;
                        yr = -1;
                    }
                    else
                    {
                        switch (rot)
                        {
                            case 1: xr = 63 - y; yr = x; break;
                            case 2: xr = 63 - x; yr = 63 - y; break;
                            case 3: xr = y; yr = 63 - x; break;
                            default: xr = x; yr = y; break;
                        }
                    }
                    short t0After = (short)-((sbyte)xr + (sbyte)yr);
                    context.Thread.TempRegisters[0] = t0After;
                    TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                    {
                        Frame = context,
                        Call = operand.Call,
                        Temp0Before = t0Before,
                        Temp0After = t0After,
                        Rotation = rot,
                        Result = VMPrimitiveExitCode.GOTO_TRUE
                    });
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }
                case VMGenericTS1CallMode.AbortInteractions: //13
                {
                    // C-GENCALLS 13 (0x44fe16 -> 0x444346 -> 0x45e8fd): unwind all avatars referencing StackObject without deleting it.
                    short t0Before = context.Thread.TempRegisters[0];
                    if (context.StackObject == null)
                    {
                        TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                        {
                            Frame = context,
                            Call = operand.Call,
                            Temp0Before = t0Before,
                            Temp0After = t0Before,
                            ThrewError = true,
                            Result = VMPrimitiveExitCode.ERROR
                        });
                        throw new VMSimAnticsError(VMSimAnticsError.NullStackObject, "AbortInteractions: null StackObject");
                    }
                    foreach (var person in new List<VMEntity>(context.VM.Context.ObjectQueries.Avatars))
                    {
                        if (!person.Dead && person.Thread != null)
                            person.Thread.TS1UnwindForDeletedObject(context.StackObject);
                    }
                    TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                    {
                        Frame = context,
                        Call = operand.Call,
                        Temp0Before = t0Before,
                        Temp0After = t0Before,
                        Result = VMPrimitiveExitCode.GOTO_TRUE
                    });
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }
                case VMGenericTS1CallMode.HouseRadioStationEqualsTemp0: //14
                    context.VM.SetGlobalValue(31, context.Thread.TempRegisters[0]);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.MyRoutingFootprintEqualsTemp0: //15
                {
                    // C-GENCALLS 15 (0x44fe7c): person-only (error 28), sets PersonData[72]=Temp0, [73]=0, re-syncs Footprint when Temp0==0.
                    short t0 = context.Thread.TempRegisters[0];
                    if (!(context.Caller is VMAvatar sim))
                    {
                        TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                        {
                            Frame = context,
                            Call = operand.Call,
                            Temp0Before = t0,
                            Temp0After = t0,
                            ThrewError = true,
                            Result = VMPrimitiveExitCode.ERROR
                        });
                        throw new VMSimAnticsError(VMSimAnticsError.CallerNotPerson, "MyRoutingFootprintEqualsTemp0: caller is not a person");
                    }
                    sim.SetPersonData(VMPersonDataVariable.RouteFootprintMask, t0);
                    sim.SetPersonData(VMPersonDataVariable.FootprintExtension, 0);
                    if (t0 == 0)
                        sim.Footprint = sim.GetObstacle(sim.Position, sim.Direction, false);
                    TS1GenCallTrace?.Invoke(new VMGenericTS1CallTrace
                    {
                        Frame = context,
                        Call = operand.Call,
                        Temp0Before = t0,
                        Temp0After = t0,
                        Result = VMPrimitiveExitCode.GOTO_TRUE
                    });
                    return VMPrimitiveExitCode.GOTO_TRUE;
                }
                // 16. Change Normal Outfit
                case VMGenericTS1CallMode.ChangeToLotInTemp0: //17
                    //-1 is this family's home lot
                    var switchLotId = (uint)context.Thread.TempRegisters[0];
                    var vacation = switchLotId >= 40 && switchLotId < 50;
                    // Dayframe (SPEC-TRAVEL-01 T5): the original's call 17 never checks occupancy and always succeeds;
                    // an occupied vacation lot is refused by the vacation map (T6), not here.
                    var crossData = Content.Content.Get().Neighborhood.GameState;
                    crossData.ActiveFamily = context.VM.TS1State.CurrentFamily;
                    crossData.DowntownSimGUID = context.Caller.Object.OBJ.GUID;
                    crossData.LotTransitInfo = (vacation) ? (short)1 : context.VM.GetGlobalValue(34);
                    var people = new List<VMAvatar>();

                    people.Add((VMAvatar)context.Caller);
                    if (crossData.LotTransitInfo >= 1)
                    {
                        foreach (VMAvatar person in context.VM.Context.ObjectQueries.Avatars)
                        {
                            if (person.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == crossData.ActiveFamily.ChunkID && person != context.Caller)
                                people.Add(person);
                        }
                    }

                    int pi = 0;
                    foreach (var person in people)
                    {
                        Model.TS1Platform.VMTS1LotState.SyncPersonDataToNeighbor(person);
                        var nid = person.GetPersonData(VMPersonDataVariable.NeighborId);
                        var dtInv = InitInventory(nid);

                        SaveIData(dtInv, 0, person.GetMotiveData(VMMotive.Bladder));
                        SaveIData(dtInv, 1, person.GetMotiveData(VMMotive.Comfort));
                        SaveIData(dtInv, 2, person.GetMotiveData(VMMotive.Energy));
                        SaveIData(dtInv, 3, person.GetMotiveData(VMMotive.Fun));
                        SaveIData(dtInv, 4, person.GetMotiveData(VMMotive.Hunger));
                        SaveIData(dtInv, 5, person.GetMotiveData(VMMotive.Hygiene));
                        SaveIData(dtInv, 6, person.GetMotiveData(VMMotive.Social));

                        if (crossData.LotTransitInfo > 1)
                            SaveIData(dtInv, 9, (short)context.VM.TS1State.CurrentFamily.FamilyGUIDs.Length);

                        if (pi++ == 0)
                        {
                            // Dayframe (SPEC-TRAVEL-02 A1-A4): the clock stored for the arrival is the arrival time, not the departure clock.
                            // Temp 1 = hours, Temp 2 = minutes of the travel time. Unless the current lot is residential and the destination is a
                            // vacation lot (40-49), where Temp 1:Temp 2 is the arrival time itself, arrival = clock + Temp 1:Temp 2 (minutes carry
                            // into hours, hours wrap at 24, no day change). A value of 0 is not stored. Entries left by an earlier trip are cleared
                            // first (the original consumes them on arrival; Simitone clears them on return, and a stale value must not be added to).
                            var t1 = (int)context.Thread.TempRegisters[1];
                            var t2 = (int)context.Thread.TempRegisters[2];
                            var clockH = context.VM.Context.Clock.Hours;
                            var clockM = context.VM.Context.Clock.Minutes;
                            var homeLot = context.VM.GetGlobalValue(10);
                            int arrH, arrM;
                            if (vacation && Model.TS1Platform.VMTS1LotState.IsResidentialLot(homeLot))
                            {
                                arrH = t1; arrM = t2;
                            }
                            else
                            {
                                var totalM = clockM + t2;
                                arrM = totalM % 60;
                                arrH = clockH + t1 + totalM / 60;
                            }
                            arrH = ((arrH % 24) + 24) % 24;
                            arrM = ((arrM % 60) + 60) % 60;
                            ChangeLotTrace?.Invoke((short)switchLotId, (short)t1, (short)t2, clockH, clockM, homeLot);
                            dtInv.RemoveAll(x => x.Type == 2 && (x.GUID == 7 || x.GUID == 8));
                            AddIDataCapped(dtInv, 7, arrH);
                            AddIDataCapped(dtInv, 8, arrM);
                        }
                    }

                    //the original game sends avatar motive data along in their inventory under type 2
                    //this is called "inventory sim data effects"


                    context.VM.SignalLotSwitch(switchLotId);
                    return VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK;
                case VMGenericTS1CallMode.BuildTheDowntownSimAndPlaceObjIDInTemp0: //18
                    //spawn downtown sim out of world

                    var crossDataDT = Content.Content.Get().Neighborhood.GameState;

                    var control = context.VM.Context.CreateObjectInstance(crossDataDT.DowntownSimGUID, LotTilePos.OUT_OF_WORLD, Direction.NORTH)?.BaseObject;
                    ((VMAvatar)control).AvatarState.Permissions = Model.TSOPlatform.VMTSOAvatarPermissions.Owner;
                    context.VM.SetGlobalValue(3, control.ObjectID);
                    context.VM.SendCommand(new VMNetChangeControlCmd() { TargetID = control.ObjectID });
                    crossDataDT.ActiveFamily.SelectOneMember(crossDataDT.DowntownSimGUID);
                    context.VM.TS1State.ActivateFamily(context.VM, crossDataDT.ActiveFamily);

                    context.Thread.TempRegisters[0] = context.VM.GetGlobalValue(3);
                    if (VM.UseWorld) context.VM.Context.World.CenterTo((AvatarComponent)(context.VM.GetObjectById(context.VM.GetGlobalValue(3))?.WorldUI));
                    break;
                case VMGenericTS1CallMode.SpawnDowntownDateOfPersonInTemp0: //18
                    //spawn our autofollow sim
                    var neighbourhood = Content.Content.Get().Neighborhood;
                    var ntarget = (VMAvatar)context.VM.GetObjectById(context.Thread.TempRegisters[0]);
                    context.Thread.TempRegisters[0] = -1;
                    if (ntarget == null) return VMPrimitiveExitCode.GOTO_FALSE; //vacation?
                    var neighbour = ntarget.GetPersonData(Model.VMPersonDataVariable.NeighborId);
                    var inventory = neighbourhood.GetInventoryByNID(neighbour);
                    if (inventory != null)
                    {
                        var toSpawn = inventory.FirstOrDefault(x => x.Type == 2 && x.GUID == inventoryInd)?.Count;
                        if (toSpawn != null)
                        {
                            var spawntarg = neighbourhood.GetNeighborByID((short)toSpawn);
                            var autofollow = context.VM.Context.CreateObjectInstance(spawntarg.GUID, LotTilePos.OUT_OF_WORLD, Direction.NORTH)?.BaseObject;
                            context.Thread.TempRegisters[0] = autofollow.ObjectID;
                            inventory.RemoveAll(x => x.Type == 2 && x.GUID == inventoryInd);
                        }
                    }
                    break;
                case VMGenericTS1CallMode.SpawnTakeBackHomeDataOfPersonInTemp0:
                    inventoryInd = 11;
                    goto case VMGenericTS1CallMode.SpawnDowntownDateOfPersonInTemp0;
                case VMGenericTS1CallMode.SpawnInventorySimDataEffects:
                    //for the caller? stack object?
                    //do caller for now
                    var eperson = (VMAvatar)context.VM.GetObjectById(context.Thread.TempRegisters[0]);
                    var eInv = InitInventory(eperson.GetPersonData(VMPersonDataVariable.NeighborId));

                    eInv.RemoveAll(x => x.Type == 2 && (x.GUID == 7 || x.GUID == 8));
                    if (eInv.Count(x => x.Type == 2 && x.GUID < 7 && x.GUID >= 0) == 0)
                        return VMPrimitiveExitCode.GOTO_TRUE;

                    eperson.SetMotiveData(VMMotive.Bladder, GetIData(eInv, 0));
                    eperson.SetMotiveData(VMMotive.Comfort, GetIData(eInv, 1));
                    eperson.SetMotiveData(VMMotive.Energy, GetIData(eInv, 2));
                    eperson.SetMotiveData(VMMotive.Fun, GetIData(eInv, 3));
                    eperson.SetMotiveData(VMMotive.Hunger, GetIData(eInv, 4));
                    eperson.SetMotiveData(VMMotive.Hygiene, GetIData(eInv, 5));
                    eperson.SetMotiveData(VMMotive.Social, GetIData(eInv, 6));

                    //remove the effects since we've used em
                    //7 and 8, time, were used to start the lot. they arent really used on return
                    //9 is not used by fso

                    eInv.RemoveAll(x => x.Type == 2 && x.GUID <= 8 && x.GUID >= 0);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.SelectDowntownLot: //22
                    // SPEC-TRAVEL-02 A7 (deviation kept): the original has no body here and raises the "unsupported generic call" error;
                    // Simitone keeps a no-op true (the district dialog of patch 0047 already writes the lot) so Hot Date 'Ask for Lot' keeps working.
                    //TODO: this is a pre-unleashed system I believe. likely need to add this if we want to support older TS1 versions (need testers)
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.GetDowntownTimeFromSOInventory: //23
                    // Dayframe (SPEC-TRAVEL-02 A6): the caller must be a person (otherwise a SimAntics error, as the original). From its
                    // neighbour's inventory: key 7 present -> Temp 0 = value and delete; then key 8 present -> Temp 1 = value and delete;
                    // a missing key leaves that temp and stops. Always true.
                    var timePerson = context.Caller as VMAvatar;
                    if (timePerson == null) throw new VMSimanticsException("Get downtown time: the caller is not a person.", context);
                    var timeInv = InitInventory(timePerson.GetPersonData(VMPersonDataVariable.NeighborId));
                    var timeHour = timeInv.FirstOrDefault(x => x.Type == 2 && x.GUID == 7);
                    if (timeHour != null)
                    {
                        context.Thread.TempRegisters[0] = (short)timeHour.Count;
                        timeInv.Remove(timeHour);
                        var timeMinute = timeInv.FirstOrDefault(x => x.Type == 2 && x.GUID == 8);
                        if (timeMinute != null)
                        {
                            context.Thread.TempRegisters[1] = (short)timeMinute.Count;
                            timeInv.Remove(timeMinute);
                        }
                    }
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.HotDateChangeSuitsPermanentlyCall:
                    //temp 0: outfit type
                    //temp 1: outfit index
                    context.Thread.TempRegisters[1] = VMTS1PurchasableOutfitHelper.SetSuit(
                        (VMAvatar)context.Caller, 
                        context.Thread.TempRegisters[0],
                        context.Thread.TempRegisters[1]);

                    return VMPrimitiveExitCode.GOTO_TRUE;

                // 25. SaveSimPersistentData (motives, relationships?)
                case VMGenericTS1CallMode.SaveSimPersistentData:
                    Model.TS1Platform.VMTS1LotState.SyncPersonDataToNeighbor(context.StackObject as VMAvatar);
                    Model.TS1Platform.VMTS1LotState.SyncPersonDataToNeighbor(context.Caller as VMAvatar);
                    Model.TS1Platform.VMTS1LotState.SyncLotAvatarsToNeighborhood(context.VM);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.BuildVacationFamilyPutFamilyNumInTemp0: //26
                    //in our implementation, vacation lots build the family in the same way as normal lots.
                    var crossData2 = Content.Content.Get().Neighborhood.GameState;
                    if (crossData2.LotTransitInfo >= 1)
                    {
                        crossData2.ActiveFamily.SelectWholeFamily();
                        context.VM.TS1State.ActivateFamily(context.VM, crossData2.ActiveFamily);
                        context.Thread.TempRegisters[0] = context.VM.GetGlobalValue(9);

                        //set to 1 if we spawned a whole family.
                        //seems to be from globals 34 on the lot we exited. Magic town uses 0 for a single sim, and 1 for whole family 
                        //(blimp, though 1 is still set for whole family when theres only one person in it!)

                        context.VM.TS1State.VerifyFamily(context.VM);
                        context.VM.SendCommand(new VMNetChangeControlCmd() { TargetID = context.VM.Context.ObjectQueries.GetObjectsByGUID(crossData2.DowntownSimGUID).FirstOrDefault()?.ObjectID ?? 0 });
                    }
                    else
                    {
                        var control2 = context.VM.Context.CreateObjectInstance(crossData2.DowntownSimGUID, LotTilePos.OUT_OF_WORLD, Direction.NORTH)?.BaseObject;
                        ((VMAvatar)control2).AvatarState.Permissions = Model.TSOPlatform.VMTSOAvatarPermissions.Owner;
                        context.VM.SetGlobalValue(3, control2.ObjectID);
                        context.VM.SendCommand(new VMNetChangeControlCmd() { TargetID = control2.ObjectID });
                        crossData2.ActiveFamily.SelectOneMember(crossData2.DowntownSimGUID);
                        context.VM.TS1State.ActivateFamily(context.VM, crossData2.ActiveFamily);

                        context.Thread.TempRegisters[0] = context.VM.GetGlobalValue(3);
                    }

                    context.Thread.TempRegisters[1] = (short)((crossData2.LotTransitInfo >= 1) ? 1 : 0);
                    break;
                case VMGenericTS1CallMode.ReturnNumberOfAvaiableVacationLotsInTemp0: //27
                    //TODO: vacation lots are disabled when other people have saved the game there! that's what this primitive checks.
                    short availableVacationLots = 9;
                    var vacNeigh = Content.Content.Get()?.Neighborhood;
                    if (vacNeigh != null)
                    {
                        for (short lot = 40; lot <= 48; lot++)
                        {
                            if (vacNeigh.GetFamilyForHouse(lot) != null)
                                availableVacationLots--;
                        }
                    }
                    context.Thread.TempRegisters[0] = availableVacationLots;
                    break;
                case VMGenericTS1CallMode.ReturnZoningTypeOfLotInTemp0: //28
                    var zones = Content.Content.Get().Neighborhood.ZoningDictionary;
                    short result = 1;
                    if (zones.TryGetValue(context.Thread.TempRegisters[0], out result))
                        context.Thread.TempRegisters[0] = result;
                    else context.Thread.TempRegisters[0] = (short)((context.Thread.TempRegisters[0] >= 81 && context.Thread.TempRegisters[0] <= 89) ? 2 : (context.Thread.TempRegisters[0] >= 90 && context.Thread.TempRegisters[0] <= 92) ? 0 : 1);
                    return VMPrimitiveExitCode.GOTO_TRUE;

                case VMGenericTS1CallMode.SetStackObjectsSuit:
                    context.Thread.TempRegisters[1] = VMTS1PurchasableOutfitHelper.SetSuit(
                        (VMAvatar)context.StackObject, 
                        context.Thread.TempRegisters[0],
                        context.Thread.TempRegisters[1]);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.GetStackObjectsSuit:
                    context.Thread.TempRegisters[1] = VMTS1PurchasableOutfitHelper.GetSuitIndex((VMAvatar)context.StackObject, context.Thread.TempRegisters[0]);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.CountStackObjectSuits:
                    var validSuits = VMTS1PurchasableOutfitHelper.GetValidOutfits((VMAvatar)context.StackObject, context.Thread.TempRegisters[0]);
                    context.Thread.TempRegisters[0] = (short)validSuits.Length;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                // 32. CreatePurchasedPetsNearOwner
                case VMGenericTS1CallMode.CreatePurchasedPetsNearOwner:
                    context.VM.TS1State.CurrentFamily.SelectWholeFamily();
                    context.VM.TS1State.VerifyFamily(context.VM);
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.AddToFamilyInTemp0:
                    family = Content.Content.Get().Neighborhood.GetFamily((ushort)context.Thread.TempRegisters[0]);
                    if (family == null || family.FamilyGUIDs.Length >= 8)
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    // Dayframe (SPEC-FAM-01 F2): a Sim's neighbour is the one in its NeighborId person data. Its object id is not
                    // the neighbour id on a loaded lot (e.g. a household cat has object 35 and neighbour 114).
                    fneigh = GetStackNeighbour(context);
                    if (fneigh == null) return VMPrimitiveExitCode.GOTO_FALSE;
                    // Dayframe (SPEC-FAM-01 F2): the receiving family is the Temp 0 family (the original moves the stack
                    // object there, e.g. a pet running away). Same order as call 4 (F1): the neighbour leaves the family it
                    // belongs to first, even the receiving one, so a repeated call is true.
                    if (!AddToFamily(family, fneigh, context.VM)) return VMPrimitiveExitCode.GOTO_FALSE;
                    if (family == context.VM.TS1State.CurrentFamily)
                    {
                        var runtime33 = family.RuntimeSubset.ToList();
                        if (!runtime33.Contains(fneigh.GUID)) runtime33.Add(fneigh.GUID);
                        family.RuntimeSubset = runtime33.ToArray();
                    }
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.PromoteFameIfNeeded: //34
                    // DF-FAME-01: the game's rules from GameData/fame.iff (Model/TS1Platform/TS1FameRules).
                    return Model.TS1Platform.TS1Fame.TryPromote(context.StackObject as VMAvatar ?? context.Caller as VMAvatar, context.VM)
                        ? VMPrimitiveExitCode.GOTO_TRUE : VMPrimitiveExitCode.GOTO_FALSE;
                case VMGenericTS1CallMode.TakeTaxiHook: //35
                    //not sure where this one is called, seems to have been added for studiotown
                    break;
                case VMGenericTS1CallMode.DemoteFameIfNeeded: //36
                    // DF-FAME-01: one level down when the score falls below what the current level needed.
                    return Model.TS1Platform.TS1Fame.TryDemote(context.StackObject as VMAvatar ?? context.Caller as VMAvatar)
                        ? VMPrimitiveExitCode.GOTO_TRUE : VMPrimitiveExitCode.GOTO_FALSE;
                // 37. CancelPieMenu
                case VMGenericTS1CallMode.GetTokensFromString: //38
                    // Dayframe (SPEC-FAM-01 F5): Temp 0 = STR# id in the running tree's resource, Temp 1 = 0-based string index.
                    // Up to 7 unsigned decimal numbers (any non-digit separates them) go to Temp 1..7, Temp 0 = count.
                    // Temp 0 == 0: true, nothing changes. Missing table or string: Temp 0 = -1, false.
                    var tokTemps = context.Thread.TempRegisters;
                    if (tokTemps[0] == 0) return VMPrimitiveExitCode.GOTO_TRUE;
                    var tokTable = context.ScopeResource?.Get<STR>((ushort)tokTemps[0]);
                    var tokText = (tokTable != null && tokTemps[1] >= 0) ? tokTable.GetString(tokTemps[1]) : null;
                    if (tokText == null)
                    {
                        tokTemps[0] = -1;
                        return VMPrimitiveExitCode.GOTO_FALSE;
                    }
                    var tokValues = new List<short>();
                    for (int ti = 0; ti < tokText.Length && tokValues.Count < 7;)
                    {
                        if (tokText[ti] < '0' || tokText[ti] > '9') { ti++; continue; }
                        int tokNum = 0;
                        while (ti < tokText.Length && tokText[ti] >= '0' && tokText[ti] <= '9')
                        {
                            tokNum = unchecked(tokNum * 10 + (tokText[ti] - '0'));
                            ti++;
                        }
                        tokValues.Add((short)tokNum);
                    }
                    for (int ti = 0; ti < tokValues.Count; ti++) tokTemps[ti + 1] = tokValues[ti];
                    tokTemps[0] = (short)tokValues.Count;
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.ChildToAdult: //39
                    // Dayframe (SPEC-GROW-01 G1-G5): Temp 0 = the target's object id. Queues the rebuild and yields; the VM runs it
                    // at the end of the tick; then Temp 1 = the new object id (Temp 0 = 0 when the id changed), Temp 1 = 0 on failure.
                    return Model.TS1Platform.VMTS1GrowUp.Execute(context);
                case VMGenericTS1CallMode.PetToAdult: //40
                    // Dayframe (SPEC-GROW-01 G6): same protocol as call 39, but the target is rebuilt as a human adult from the human
                    // template (Temp 0 = 0 and Temp 1 = the new object id on success, Temp 1 = 0 on failure).
                    return Model.TS1Platform.VMTS1GrowUp.Execute(context, true);
                // 41. HeadFlush
                // 42. MakeTemp0SelectedSim,
                case VMGenericTS1CallMode.MakeTemp0SelectedSim:
                    //right now assume there's only one ts1 client, and that's us.
                    var vm = context.VM;
                    var target = vm.GetObjectById(context.Thread.TempRegisters[0]);
                    if (target == null || target is VMGameObject) return VMPrimitiveExitCode.GOTO_FALSE;

                    var caller = vm.GetAvatarByPersist(vm.MyUID);
                    if (caller != null)
                    {
                        //relinquish previous control
                        vm.Context.ObjectQueries.RemoveAvatarPersist(caller.PersistID);
                        caller.PersistID = 0;
                    }

                    target.PersistID = vm.MyUID;
                    vm.Context.ObjectQueries.RegisterAvatarPersist((VMAvatar)target, target.PersistID);
                    vm.SetGlobalValue(3, target.ObjectID);
                    
                    return VMPrimitiveExitCode.GOTO_TRUE;
                case VMGenericTS1CallMode.FamilySpellsIntoController: //43
                    // Dayframe (SPEC-FAM-02 S4): family spell words into the Magic controller's attributes 0-5 (max-merge); always true.
                    context.VM.TS1State.FamilySpellsIntoController(context.VM);
                    return VMPrimitiveExitCode.GOTO_TRUE;
            }
            return VMPrimitiveExitCode.GOTO_TRUE;
        }

        private short GetIData(List<InventoryItem> inventory, uint guid)
        {
            return (short)(inventory.FirstOrDefault(x => x.Type == 2 && x.GUID == guid)?.Count ?? 0);
        }

        // Dayframe (SPEC-TRAVEL-02 A4): a value 0 is not stored; an existing entry is added to, capped at 32767.
        private void AddIDataCapped(List<InventoryItem> inventory, uint guid, int data)
        {
            if (data == 0) return;
            var existing = inventory.FirstOrDefault(x => x.Type == 2 && x.GUID == guid);
            if (existing == null)
            {
                existing = new InventoryItem() { Type = 2, GUID = guid };
                inventory.Add(existing);
            }
            existing.Count = (ushort)Math.Min(32767, existing.Count + data);
        }

        private void SaveIData(List<InventoryItem> inventory, uint guid, short data)
        {
            var replace = inventory.FirstOrDefault(x => x.Type == 2 && x.GUID == guid);
            if (replace == null)
            {
                replace = new InventoryItem() { Type = 2, GUID = guid };
                inventory.Add(replace);
            }
            replace.Count = (ushort)data;
        }

        private List<InventoryItem> InitInventory(short neighbour)
        {
            var neighbourhood = Content.Content.Get().Neighborhood;
            var inventory = neighbourhood.GetInventoryByNID(neighbour);
            if (inventory == null)
            {
                //set up this neighbour's inventory...
                inventory = new List<InventoryItem>();
                neighbourhood.SetInventoryForNID(neighbour, inventory);
            }
            return inventory;
        }

        // Dayframe (SPEC-FAM-01 F4/F6): removes the neighbour from the family its family number names. False when it has
        // no family, the family does not exist or the GUID is not a member. The family is kept even if it becomes empty.
        private bool RemoveFromFamily(Neighbour neigh, VM vm)
        {
            if (neigh.PersonData == null) return false;
            var famID = neigh.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber];
            if (famID == 0) return false;
            var fam = Content.Content.Get().Neighborhood.GetFamily((ushort)famID);
            if (fam == null || fam.ChunkID == 0 || !fam.FamilyGUIDs.Contains(neigh.GUID)) return false;

            var guids = fam.FamilyGUIDs.ToList();
            guids.Remove(neigh.GUID);
            fam.FamilyGUIDs = guids.ToArray();
            neigh.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber] = 0;
            GetRuntimeNeigh(vm, (ushort)neigh.NeighbourID)?.SetPersonData(VMPersonDataVariable.TS1FamilyNumber, 0);
            return true;
        }

        // Dayframe (SPEC-FAM-01 F1/F6, original order): a neighbour that already belongs to an existing family (any family,
        // including the receiving one) leaves it first (removal failure: false; the old family is not deleted). Then it is
        // added; false only if the GUID is still a member of the receiving family (the removal did not take it out).
        private bool AddToFamily(FAMI family, Neighbour neigh, VM vm)
        {
            //was the neighbor already in a family?
            if (neigh.PersonData != null) {
                var famID = neigh.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber];
                var oldFam = Content.Content.Get().Neighborhood.GetFamily((ushort)famID);
                if (oldFam != null && oldFam.ChunkID != 0 && !RemoveFromFamily(neigh, vm)) return false;
            }
            if (family.FamilyGUIDs.Contains(neigh.GUID)) return false;
            if (neigh.PersonData != null)
                neigh.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber] = (short)family.ChunkID;

            var guids = family.FamilyGUIDs.ToList();
            guids.Add(neigh.GUID);
            family.FamilyGUIDs = guids.ToArray();

            //if the sim is on the lot, change their runtime person data to reflect the new family id.
            var runtime = (VMAvatar)vm.Context.ObjectQueries.Avatars.FirstOrDefault(x => ((VMAvatar)x).GetPersonData(VMPersonDataVariable.NeighborId) == neigh.NeighbourID);
            runtime?.SetPersonData(VMPersonDataVariable.TS1FamilyNumber, (short)family.ChunkID);
            return true;
        }

        private Neighbour GetStackNeighbour(VMStackFrame context)
        {
            var neighbourhood = Content.Content.Get().Neighborhood;
            if (context.StackObject is VMAvatar person)
                return neighbourhood.GetNeighborByID(person.GetPersonData(VMPersonDataVariable.NeighborId));
            return neighbourhood.GetNeighborByID(context.StackObjectID);
        }

        private VMAvatar GetRuntimeNeigh(VM vm, ushort neighborID)
        {
            return (VMAvatar)vm.Context.ObjectQueries.Avatars.FirstOrDefault(x => ((VMAvatar)x).GetPersonData(VMPersonDataVariable.NeighborId) == neighborID);
        }
    }

    public class VMGenericTS1CallOperand : VMPrimitiveOperand
    {
        public VMGenericTS1CallMode Call;

        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
                Call = (VMGenericTS1CallMode)io.ReadByte();
            }
        }

        public void Write(byte[] bytes)
        {
            using (var io = new BinaryWriter(new MemoryStream(bytes)))
            {
                io.Write((byte)Call);
            }
        }
        #endregion
    }
}

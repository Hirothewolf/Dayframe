using FSO.SimAntics.Model.Platform;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.Utils;
using System;

namespace FSO.SimAntics.Model.TS1Platform
{
    /// <summary>
    /// Dayframe (SPEC-CAM-02 V1): the camera view saved in the house file (HOUS chunk 0).
    /// Zoom 1 = far, 2 = medium, 3 = close. Scroll is in 800x500 pane pixels. Rotation 0-3. Floor 1 = ground.
    /// </summary>
    public struct VMTS1SavedView
    {
        public int Zoom;
        public int ScrollX;
        public int ScrollY;
        public int Rotation;
        public int Floor;
    }

    /// <summary>Dayframe measurement aid: one change of the TS1 budget through VMTS1LotState.SetBudget / AlterBudget.</summary>
    public class VMTS1BudgetChange
    {
        public VM VM;
        /// <summary>"SetBudget" or "AlterBudget".</summary>
        public string Kind;
        /// <summary>Which path made the change (Alter Budget, Transaction, CombineAssets, ActivateFamily ...).</summary>
        public string Source;
        /// <summary>The argument: the new budget (SetBudget) or the debit (AlterBudget).</summary>
        public int Value;
        public int Before, After;
        /// <summary>False when the original does nothing (global 32 guard).</summary>
        public bool Applied;
    }

    public class VMTS1LotState : VMAbstractLotState
    {
        public SIMI SimulationInfo;
        public FAMI CurrentFamily;

        /// <summary>What the budget reads in free build mode (global 32 == 1).</summary>
        public const int FreeBuildBudget = 999999;

        /// <summary>
        /// The live budget of a lot that has no family (the original's [simulator + 0x90] after SetBudget(0); BUDGET-globals B2 row 4).
        /// Not saved: there is no family to take it back to.
        /// </summary>
        private int noFamilyBudget;

        /// <summary>Dayframe measurement aid (TS1 only, set by probes).</summary>
        public static Action<VMTS1BudgetChange> TS1BudgetTrace;

        /// <summary>Set when a house file is loaded (not serialized). Null when the house has no usable HOUS view (SPEC-CAM-02 V2).</summary>
        public VMTS1SavedView? SavedView;

        public VMTS1LotState() : base() { }
        public VMTS1LotState(int version) : base(version) { }

        public void ActivateFamily(VM vm, FAMI family)
        {
            if (family == null) return;
            vm.SetGlobalValue(9, (short)family.ChunkID);
            CurrentFamily = family;
            // BUDGET-globals B1 rows 10/11: the original clears global 32, attaches the family, then SetBudget(family funds).
            vm.SetGlobalValue(32, 0);
            SetBudget(vm, family.Budget, "ActivateFamily");
        }

        // ---- The TS1 budget (BUDGET-globals B1/B2/B3). Every change of the household funds on a lot goes through SetBudget or
        // AlterBudget, which write global 14 = (int16)(budget / 10000) and global 13 = (int16)(budget % 10000) (signed, truncating) in
        // the same step. int32 arithmetic wraps and the globals truncate to 16 bits, as in the original (no clamp anywhere).

        /// <summary>The budget as the original's GetBudget reads it: 999,999 with global 32 == 1, else the family funds (0 with no family).</summary>
        public int GetBudget(VM vm)
        {
            if (vm.GetGlobalValue(32) == 1) return FreeBuildBudget;
            return CurrentFamily != null ? CurrentFamily.Budget : noFamilyBudget;
        }

        /// <summary>Writes globals 14 and 13 for a budget (the split of both original writers, 0x46da06 / 0x46da6a).</summary>
        public static void WriteBudgetGlobals(VM vm, int budget)
        {
            vm.SetGlobalValue(14, unchecked((short)(budget / 10000)));
            vm.SetGlobalValue(13, unchecked((short)(budget % 10000)));
        }

        private void StoreBudget(VM vm, int budget)
        {
            if (CurrentFamily != null) CurrentFamily.Budget = budget;
            else noFamilyBudget = budget;
            WriteBudgetGlobals(vm, budget);
        }

        /// <summary>
        /// The original's SetBudget (0x46d9f8): does nothing unless global 32 is 0. Otherwise the funds (the family's, or the loose budget of a
        /// lot without a family) become the value and globals 14/13 follow. Returns whether it applied.
        /// </summary>
        public bool SetBudget(VM vm, int budget, string source)
        {
            int before = GetBudget(vm);
            bool applied = vm.GetGlobalValue(32) == 0;
            if (applied) StoreBudget(vm, budget);
            TS1BudgetTrace?.Invoke(new VMTS1BudgetChange { VM = vm, Kind = "SetBudget", Source = source, Value = budget, Before = before, After = GetBudget(vm), Applied = applied });
            return applied;
        }

        /// <summary>
        /// The original's AlterBudget (0x46da38): does nothing when global 32 is 1. Otherwise the budget drops by the debit (a negative debit
        /// is a credit) and globals 14/13 follow. Returns whether it applied.
        /// </summary>
        public bool AlterBudget(VM vm, int debit, string source)
        {
            int before = GetBudget(vm);
            bool applied = vm.GetGlobalValue(32) != 1;
            if (applied) StoreBudget(vm, unchecked(before - debit));
            TS1BudgetTrace?.Invoke(new VMTS1BudgetChange { VM = vm, Kind = "AlterBudget", Source = source, Value = debit, Before = before, After = GetBudget(vm), Applied = applied });
            return applied;
        }

        /// <summary>
        /// Whether a change of the funds by delta (negative = a debit) is affordable: only a debit is gated, against the budget as read
        /// (cTool::CanAfford 0x492b81; a credit never fails).
        /// </summary>
        public bool CanAffordDelta(VM vm, int delta)
        {
            if (delta >= 0) return true;
            return (long)GetBudget(vm) + delta >= 0;
        }

        /// <summary>
        /// BUDGET-globals B2 rows 2/3: whether a lot entered in edit mode with no family is in free build mode (global 32 = 1). True for lot 0,
        /// a lot registered in the zoning table, and the away-district ranges Downtown 21-30, Vacation 40-49, Studio Town 81-89 and Magic
        /// Town 93-99. A lot with no family that is none of these (an unregistered one) stays 0 with a budget of 0.
        /// </summary>
        public static bool IsFreeBuildLot(int house)
        {
            if (house == 0) return true;
            if ((house >= 21 && house <= 30) || (house >= 40 && house <= 49) || (house >= 81 && house <= 89) || (house >= 93 && house <= 99)) return true;
            var zoning = Content.Content.Get()?.Neighborhood?.ZoningDictionary;
            return zoning != null && zoning.ContainsKey((short)house);
        }

        /// <summary>
        /// Sets global 32 after the lot is loaded and the family (if any) attached, as the original's lot entry does: 1 only when the lot is
        /// entered in edit mode with no family (noFamilyEntry) and IsFreeBuildLot(lot), else 0.
        /// </summary>
        public void SetFreeBuildMode(VM vm, bool noFamilyEntry)
        {
            bool free = noFamilyEntry && CurrentFamily == null && IsFreeBuildLot(vm.GetGlobalValue(10));
            vm.SetGlobalValue(32, (short)(free ? 1 : 0));
        }

        /// <summary>
        /// Ensure all members of the family are present on the lot.
        /// Spawns missing family members at the mailbox.
        /// </summary>
        public void VerifyFamily(VM vm)
        {
            // Lot load (BUDGET-globals B1 rows 10/11): global 32 is cleared, the family attached and SetBudget(family funds) runs, SetBudget(0)
            // with no family. The host then sets global 32 for an edit-mode entry (SetFreeBuildMode, B2); a lot with no family is 0 until then.
            vm.SetGlobalValue(32, 0);
            if (CurrentFamily == null)
            {
                SetBudget(vm, 0, "VerifyFamily");
                return;
            }
            vm.SetGlobalValue(9, (short)CurrentFamily.ChunkID);
            SetBudget(vm, CurrentFamily.Budget, "VerifyFamily");
            var subset = CurrentFamily.RuntimeSubset ?? CurrentFamily.FamilyGUIDs ?? new uint[0];
            var missingMembers = new HashSet<uint>(subset);
            foreach (var avatar in vm.Context.ObjectQueries.Avatars)
            {
                missingMembers.Remove(avatar.Object.OBJ.GUID);
            }

            foreach (var member in missingMembers)
            {
                var instance = vm.Context.CreateObjectInstance(member, LotView.Model.LotTilePos.OUT_OF_WORLD, LotView.Model.Direction.NORTH);
                if (instance?.Objects == null || instance.Objects.Count == 0) continue;
                var sim = instance.Objects[0] as VMAvatar;
                if (sim == null) continue;
                sim.SetPersonData(VMPersonDataVariable.TS1FamilyNumber, (short)CurrentFamily.ChunkID);
                var mailbox = vm.Entities.FirstOrDefault(x => (x.Object.OBJ.GUID == 0xEF121974 || x.Object.OBJ.GUID == 0x1D95C9B0));
                if (mailbox != null) VMFindLocationFor.FindLocationFor(sim, mailbox, vm.Context, VMPlaceRequestFlags.Default);
                sim.AvatarState.Permissions = Model.TSOPlatform.VMTSOAvatarPermissions.Owner;

                vm.Scheduler.RescheduleInterrupt(sim);
            }
        }


        public override void Deserialize(BinaryReader reader)
        {
            if (reader.ReadBoolean())
            {
                SimulationInfo = new SIMI() { ChunkID = 1, ChunkLabel = "", ChunkType = "SIMI" };
                SimulationInfo.Read(null, reader.BaseStream);
            }

            //this is really only here for future networking. families should be activated (see abover) when joining lots for the first time
            var famID = reader.ReadUInt16(); 
            if (famID < 65535)
            {
                CurrentFamily = new FAMI() { ChunkID = famID, ChunkLabel = "", ChunkType = "FAMI" };
                CurrentFamily.Read(null, reader.BaseStream);
            }
        }

        public override void SerializeInto(BinaryWriter writer)
        {
            writer.Write(SimulationInfo != null);
            SimulationInfo?.Write(null, writer.BaseStream);
            writer.Write(CurrentFamily?.ChunkID ?? 65535);
            if (CurrentFamily != null) CurrentFamily.Write(null, writer.BaseStream);
        }

        public override void Tick(VM vm, object owner)
        {
        }

        /// <summary>The Makin' Magic controller object (MagicMasterSpells.iff).</summary>
        public const uint SpellControllerGUID = 0xB6C90029;

        /// <summary>
        /// Dayframe (SPEC-FAM-02 S3/S4 gate): the lot is residential. Same zoning convention as generic call 28: the zoning
        /// dictionary value 0 is residential; lots missing from it are 81-89 community-2, 90-92 residential, others community.
        /// </summary>
        public static bool IsResidentialLot(int house)
        {
            if (house <= 0) return false;
            short zone;
            var zoning = Content.Content.Get()?.Neighborhood?.ZoningDictionary;
            if (zoning == null || !zoning.TryGetValue((short)house, out zone))
                zone = (short)((house >= 81 && house <= 89) ? 2 : (house >= 90 && house <= 92) ? 0 : 1);
            return zone == 0;
        }

        /// <summary>
        /// SPEC-FAM-02 S3/S4/S5 common gate: an active family whose number is non-zero and equals global 9 (Simitone stores the
        /// family's ChunkID there, see ActivateFamily), a residential lot, and the first instance of the controller. Null when any fails.
        /// </summary>
        private VMEntity GetSpellController(VM vm, bool requireLoaded)
        {
            var family = CurrentFamily;
            if (family == null || family.ChunkID == 0 || family.ChunkID != (ushort)vm.GetGlobalValue(9)) return null;
            if (requireLoaded && !family.SpellsLoaded) return null;
            var house = vm.GetGlobalValue(10);
            if (house == 0 || !IsResidentialLot(house)) return null;
            return vm.Context.ObjectQueries.GetObjectsByGUID(SpellControllerGUID)?.FirstOrDefault(x => !x.Dead);
        }

        /// <summary>
        /// Dayframe (SPEC-FAM-02 S3): on every family save, each spell word becomes max(word, controller attribute i), i = 0..5.
        /// Run just before the lot family is serialized (UpdateSIMI, called by the save).
        /// </summary>
        public void SaveFamilySpells(VM vm)
        {
            var controller = GetSpellController(vm, false);
            if (controller == null) return;
            if (CurrentFamily.SpellWords == null || CurrentFamily.SpellWords.Length < 6) CurrentFamily.SpellWords = new short[6];
            for (int i = 0; i < 6; i++)
                CurrentFamily.SpellWords[i] = System.Math.Max(CurrentFamily.SpellWords[i], controller.GetAttribute(i));
        }

        /// <summary>
        /// Dayframe (SPEC-FAM-02 S4, generic call 43): controller attribute i becomes max(attribute, word i), i = 0..5, when the
        /// family's spell words were loaded. Does nothing otherwise.
        /// </summary>
        public void FamilySpellsIntoController(VM vm)
        {
            var controller = GetSpellController(vm, true);
            if (controller == null) return;
            for (int i = 0; i < 6; i++)
                controller.SetAttribute(i, System.Math.Max(controller.GetAttribute(i), CurrentFamily.SpellWords[i]));
        }

        public void UpdateSIMI(VM vm)
        {
            SaveFamilySpells(vm);
            SyncLotAvatarsToNeighborhood(vm);
            if (SimulationInfo == null) return;

            var objValue = VMArchitectureStats.GetObjectValue(vm);
            SimulationInfo.ArchitectureValue = VMArchitectureStats.GetArchValue(vm.Context.Architecture) + objValue.Item2;
            SimulationInfo.ObjectsValue = objValue.Item1;
            SimulationInfo.Version = SimulationInfo.Version > 0x3F ? SimulationInfo.Version : 0x3E;
            SimulationInfo.GlobalData = vm.GlobalState;
        }

        public static void SyncPersonDataToNeighbor(VMAvatar avatar)
        {
            if (avatar == null) return;
            var neighProvider = Content.Content.Get()?.Neighborhood;
            if (neighProvider == null) return;
            var nid = avatar.GetPersonData(VMPersonDataVariable.NeighborId);
            var neigh = nid > 0 ? neighProvider.GetNeighborByID(nid) : null;
            if (neigh == null && avatar.Object?.OBJ != null)
            {
                var fallbackNid = neighProvider.GetNeighborIDForGUID(avatar.Object.OBJ.GUID);
                if (fallbackNid != null) neigh = neighProvider.GetNeighborByID(fallbackNid.Value);
            }
            if (neigh == null) return;
            if (neigh.PersonData == null || neigh.PersonData.Length != 88)
            {
                var resized = new short[88];
                if (neigh.PersonData != null)
                    System.Array.Copy(neigh.PersonData, resized, System.Math.Min(neigh.PersonData.Length, 88));
                neigh.PersonData = resized;
            }
            var src = avatar.GetPersonDataClone();
            System.Array.Copy(src, neigh.PersonData, System.Math.Min(src.Length, neigh.PersonData.Length));
        }

        public static void SyncLotAvatarsToNeighborhood(VM vm)
        {
            if (vm?.Context?.ObjectQueries?.Avatars == null) return;
            foreach (VMAvatar avatar in vm.Context.ObjectQueries.Avatars)
            {
                SyncPersonDataToNeighbor(avatar);
            }
        }

        public override void ActivateValidator(VM vm)
        {
            Validator = new VMDefaultValidator(vm);
        }
    }
}

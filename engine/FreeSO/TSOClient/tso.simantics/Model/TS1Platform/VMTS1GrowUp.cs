using FSO.Content.Framework;
using FSO.Content.TS1;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace FSO.SimAntics.Model.TS1Platform
{
    /// <summary>
    /// Dayframe (SPEC-GROW-01 G1-G5): generic TS1 call 39 (child to adult). The Makin' Magic spells "Grow Me" (CharmsKid 0x100F) and
    /// "Magic - Kid to Adult" (SocialsMagic 0x1073) call it; the second one runs on the child itself, so the object that is replaced
    /// can be the caller. The call therefore never rebuilds inside the caller's own primitive step (G1): the first run stores a
    /// request keyed by the calling thread and yields; the rebuild runs once per tick at the end of VM.InternalTick (outside every
    /// entity tick, so no thread is mid-step and deletion is immediate), and the next run of the primitive reports the outcome.
    /// Generic call 40 (SPEC-GROW-01 G6, "Magic - Pet to Adult - Person B", 0x1072) uses the same protocol, but rebuilds its target
    /// (a pet, which is also the caller there) as a human adult from the human template.
    /// </summary>
    public static class VMTS1GrowUp
    {
        /// <summary>Person data 58 for an adult built from the age string "27" (G4 port note).</summary>
        public const short AdultAge = 27;
        public const string AdultAgeText = "27";

        private class Request
        {
            public VMThread Thread;
            public VMEntity Caller;
            public bool ToHuman; // call 40 (G6) instead of call 39
            public short TargetID;
            public bool Done;
            public uint DoneTick;
            public bool Success;
            public short OldID;
            public short NewID;
        }

        private static readonly ConditionalWeakTable<VM, List<Request>> Requests = new ConditionalWeakTable<VM, List<Request>>();

        /// <summary>
        /// The primitive side (G1). First run: queue and yield. While the rebuild is pending: yield. Then Temp 1 = new object id and
        /// Temp 0 = 0 when the id changed, or Temp 1 = 0 on failure; always true.
        /// </summary>
        public static VMPrimitiveExitCode Execute(VMStackFrame context, bool toHuman = false)
        {
            var list = Requests.GetOrCreateValue(context.VM);
            var temps = context.Thread.TempRegisters;
            var request = list.FirstOrDefault(x => x.Thread == context.Thread);
            if (request == null)
            {
                list.Add(new Request { Thread = context.Thread, Caller = context.Caller, TargetID = temps[0], ToHuman = toHuman });
                return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
            }
            if (!request.Done) return VMPrimitiveExitCode.CONTINUE_NEXT_TICK;

            list.Remove(request);
            if (request.Success)
            {
                temps[1] = request.NewID;
                if (request.ToHuman || request.NewID != request.OldID) temps[0] = 0; // G6: Temp 0 = 0 on success
            }
            else temps[1] = 0;
            return VMPrimitiveExitCode.GOTO_TRUE;
        }

        /// <summary>The safe point (G1): called at the end of VM.InternalTick, after the entity ticks and the deferred deletions.</summary>
        public static void ProcessPending(VM vm)
        {
            if (!vm.TS1 || !Requests.TryGetValue(vm, out var list) || list.Count == 0) return;
            var tick = vm.Scheduler.CurrentTickID;
            // A finished request is consumed when its caller resumes on the next tick; anything older was abandoned (reset caller).
            list.RemoveAll(x => x.Done && x.DoneTick < tick);
            foreach (var request in list.Where(x => !x.Done).ToList())
            {
                try { request.Success = request.ToHuman ? RebuildAsHuman(vm, request) : Rebuild(vm, request); }
                catch (Exception e)
                {
                    request.Success = false;
                    vm.SignalTraceLog("Generic call " + (request.ToHuman ? "40 (pet to adult)" : "39 (child to adult)") + " failed: " + e.GetType().Name + ": " + e.Message, false);
                }
                request.Done = true;
                request.DoneTick = tick;
                // The caller was the replaced object: its thread is gone, nobody will read the outcome.
                if (request.Caller == null || request.Caller.Dead) list.Remove(request);
            }
        }

        private static bool Rebuild(VM vm, Request request)
        {
            // G2: the lot person whose object id is Temp 0. Pets are not part of this call (it builds a human adult).
            var target = vm.GetObjectById(request.TargetID) as VMAvatar;
            if (target == null || target.Dead || target.IsPet) return false;
            if (target.BodyType != VMAvatarType.Child && target.BodyType != VMAvatarType.Adult) return false;

            var provider = Content.Content.Get().Neighborhood;
            var guid = (uint)target.Object.OBJ.GUID;
            var neigh = FindNeighbour(provider, target, guid);
            if (neigh == null) return false;
            var bodyStrings = target.Object.Resource.Get<STR>(target.Object.OBJ.BodyStringID);
            if (bodyStrings == null) return false;

            // G3: gender from person data 65 & 1, skin from the character's skin string (person data 60 is the fallback).
            var female = (target.GetPersonData(VMPersonDataVariable.Gender) & 1) != 0;
            var skin = (bodyStrings.GetString(14) ?? "").Trim().ToLowerInvariant();
            if (skin != "lgt" && skin != "med" && skin != "drk")
            {
                // The original's numbering: 1 light, 2 dark, 3 medium.
                switch (target.GetPersonData(VMPersonDataVariable.SkinColor))
                {
                    case 2: skin = "drk"; break;
                    case 3: skin = "med"; break;
                    default: skin = "lgt"; break;
                }
            }
            var strings = BuildAdultStrings(vm.Context, female, skin);
            if (strings == null) return false;

            // Everything that can fail without side effects is done; a failure from here on puts the strings and person data back.
            VMTS1LotState.SyncPersonDataToNeighbor(target);
            var oldPersonData = (short[])neigh.PersonData.Clone();
            var oldStrings = strings.Keys.ToDictionary(x => x, x => bodyStrings.GetString(x));
            var pos = target.Position;
            var dir = target.Direction;
            var oldID = target.ObjectID;
            var selected = vm.GetGlobalValue(3) == oldID;
            var persist = target.PersistID;
            VMAvatar adult = null;
            try
            {
                foreach (var item in strings) bodyStrings.SetString(item.Key, item.Value);

                // G4: keep person data 80 and 81, 82 = old 81, clear the skills (10, 11, 12, 15, 17, 18) and the job (56, 57); the
                // age (58) becomes the adult value Simitone derives from the age string "27" so the VM sees an adult.
                var data = neigh.PersonData;
                data[(int)VMPersonDataVariable.SkillLockCharisma] = data[(int)VMPersonDataVariable.SkillLockBody];
                foreach (var index in new[] { 10, 11, 12, 15, 17, 18, 56, 57 }) data[index] = 0;
                data[(int)VMPersonDataVariable.PersonsAge] = AdultAge;

                // G5: recreate from the same GUID at the same tile and direction; InheritNeighbor runs inside CreateObjectInstance.
                adult = vm.Context.CreateObjectInstance(guid, LotTilePos.OUT_OF_WORLD, dir)?.BaseObject as VMAvatar;
            }
            finally
            {
                if (adult == null)
                {
                    foreach (var item in oldStrings) if (item.Value != null) bodyStrings.SetString(item.Key, item.Value);
                    Array.Copy(oldPersonData, neigh.PersonData, Math.Min(oldPersonData.Length, neigh.PersonData.Length));
                }
            }
            if (adult == null) return false;

            Swap(vm, target, adult, pos, dir, selected, persist);

            // The character file is rewritten on the next neighbourhood save.
            provider.AvatarChanged(guid);
            request.OldID = oldID;
            request.NewID = adult.ObjectID;
            return true;
        }

        private static Neighbour FindNeighbour(TS1NeighborhoodProvider provider, VMAvatar target, uint guid)
        {
            var nid = target.GetPersonData(VMPersonDataVariable.NeighborId);
            var neigh = nid > 0 ? provider.GetNeighborByID(nid) : null;
            if (neigh == null)
            {
                var byGuid = provider.GetNeighborIDForGUID(guid);
                if (byGuid != null) neigh = provider.GetNeighborByID(byGuid.Value);
            }
            return neigh;
        }

        /// <summary>The old object is deleted; the new one takes its place, motives, control and selection (G2, G5).</summary>
        private static void Swap(VM vm, VMAvatar target, VMAvatar replacement, LotTilePos pos, Direction dir, bool selected, uint persist)
        {
            // Port choice: the Sim keeps its motives.
            for (int i = 0; i < 16; i++) replacement.SetMotiveData((VMMotive)i, target.GetMotiveData((VMMotive)i));

            target.Delete(true, vm.Context);
            if (pos != LotTilePos.OUT_OF_WORLD)
            {
                replacement.SetPosition(pos, dir, vm.Context);
                if (replacement.Position != pos) replacement.SetPosition(pos, dir, vm.Context, VMPlaceRequestFlags.AllowIntersection);
            }

            // Control and selection pass to the new object (G2 deselects the old one, G5 selects the new one).
            if (persist != 0)
            {
                replacement.PersistID = persist;
                vm.Context.ObjectQueries.RegisterAvatarPersist(replacement, persist);
            }
            if (selected) vm.SetGlobalValue(3, replacement.ObjectID);
        }

        /// <summary>
        /// SPEC-GROW-01 G6: rebuilds the target (the lot person whose object id is Temp 0, a pet in the real content) as a human adult
        /// from the human template 0x7FD96B54, keeping its GUID, neighbour id, names, persisted person data and relationships. The
        /// character of that GUID is replaced (OBJD and IFF, the file is overwritten on the next neighbourhood save); the old object
        /// is deleted and the new one stands at its tile and direction.
        /// </summary>
        private static bool RebuildAsHuman(VM vm, Request request)
        {
            var target = vm.GetObjectById(request.TargetID) as VMAvatar;
            if (target == null || target.Dead) return false;

            var provider = Content.Content.Get().Neighborhood;
            var guid = (uint)target.Object.OBJ.GUID;
            var neigh = FindNeighbour(provider, target, guid);
            if (neigh == null) return false;

            // G6: gender = old person data 65 & 1; skin = old person data 60 when it is 1 (light), 2 (dark) or 3 (medium), else random.
            var female = (target.GetPersonData(VMPersonDataVariable.Gender) & 1) != 0;
            var skinCode = target.GetPersonData(VMPersonDataVariable.SkinColor);
            if (skinCode < 1 || skinCode > 3) skinCode = (short)(1 + vm.Context.NextRandom(3));
            var skin = skinCode == 1 ? "lgt" : skinCode == 2 ? "drk" : "med";
            var strings = BuildAdultStrings(vm.Context, female, skin);
            if (strings == null) return false;

            // The names stay: the catalog strings of the old character (name, description).
            var oldNames = target.Object.Resource.Get<CTSS>(target.Object.OBJ.CatalogStringsID);
            var info = new SimTemplateCreateInfo(female ? "fafat" : "mafat", skin) // sets Gender (0/1) and SkinTone (Simitone's 0 light, 1 medium, 2 dark)
            {
                Name = oldNames?.GetString(0) ?? target.Name ?? "",
                Bio = oldNames?.GetString(1) ?? "",
                BodyStringReplace = strings
            };

            VMTS1LotState.SyncPersonDataToNeighbor(target);
            var oldPersonData = (short[])neigh.PersonData.Clone();
            var pos = target.Position;
            var dir = target.Direction;
            var oldID = target.ObjectID;
            var selected = vm.GetGlobalValue(3) == oldID;
            var persist = target.PersistID;
            Action undo = null;
            VMAvatar adult = null;
            try
            {
                // The character file of the GUID is replaced by the human character (OBJD, IFF, object catalog entry).
                SimitoneNeighbourGenerator.ReplaceCharacter(guid, info, out undo);

                // Person data: the neighbour's persisted values stay; the job (56, 57) is cleared, the age is 27 (58), the skin (60)
                // and the gender (65) are the new human's codes as the character creation stores them.
                var data = neigh.PersonData;
                data[56] = 0;
                data[57] = 0;
                data[(int)VMPersonDataVariable.PersonsAge] = AdultAge;
                data[(int)VMPersonDataVariable.SkinColor] = info.SkinTone;
                data[(int)VMPersonDataVariable.Gender] = info.Gender;

                // Recreate from the same GUID (the provider now returns the human character); InheritNeighbor runs inside.
                adult = vm.Context.CreateObjectInstance(guid, LotTilePos.OUT_OF_WORLD, dir)?.BaseObject as VMAvatar;
            }
            finally
            {
                if (adult == null)
                {
                    undo?.Invoke();
                    Array.Copy(oldPersonData, neigh.PersonData, Math.Min(oldPersonData.Length, neigh.PersonData.Length));
                }
            }
            if (adult == null) return false;

            Swap(vm, target, adult, pos, dir, selected, persist);
            request.OldID = oldID;
            request.NewID = adult.ObjectID;
            return true;
        }

        /// <summary>
        /// G3: the STR#200 entries of an adult, built the way Simitone's character creation builds one (SimTemplateCreateInfo for the
        /// type, gender, skin, age and suit strings; the body, head and hand strings of TS1CASScreen.CASToNeighGen), with a random body
        /// and a random head from the adult catalog for the gender and skin, drawn from the VM's random source (head first, then body).
        /// Null when the catalog has no usable head or body.
        /// </summary>
        public static Dictionary<int, string> BuildAdultStrings(VMContext context, bool female, string skin)
        {
            var content = Content.Content.Get();
            var type = female ? "fa" : "ma";
            if (!content.BCFGlobal.CollectionsByName.TryGetValue("c", out var headCollection)
                || !content.BCFGlobal.CollectionsByName.TryGetValue("b", out var bodyCollection)
                || !headCollection.ClothesByAvatarType.TryGetValue(type, out var headList)) return null;
            var heads = headList.Distinct().ToList();
            var bodies = bodyCollection.GeneralAvatarType(type).Distinct().ToList();
            var texnames = TextureProvider(content).GetAllNames().ToList();

            string headTex = null, bodyTex = null;
            var head = Pick(context, heads, skin, texnames, false, out headTex);
            // Bodies that have a texture in the skin come first; a body without one keeps the first texture of any skin, as the
            // character creation screen does, only when no body has the skin.
            var body = Pick(context, bodies.ToList(), skin, texnames, false, out bodyTex) ?? Pick(context, bodies, skin, texnames, true, out bodyTex);
            if (head == null || body == null) return null;

            var ind = body.IndexOf('_');
            if (ind < 3) return null;
            var info = new SimTemplateCreateInfo(type + body.Substring(ind - 3, 3), skin);
            var strings = new Dictionary<int, string>(info.BodyStringReplace);
            strings[1] = body + ",BODY=" + bodyTex;
            strings[2] = head + ",HEAD-HEAD=" + headTex;

            var handgroup = RemoveExt(texnames.FirstOrDefault(y => y == "huao" + FindHG(body))) ?? "huao" + skin;
            var hg = handgroup.Substring(4);
            var hand = female ? "f" : "m";
            strings[17] = "H" + hand + "LO,HAND=" + "huao" + hg;
            strings[18] = "H" + hand + "RO,HAND=" + "huao" + hg;
            strings[19] = "H" + hand + "LP,HAND=" + "huao" + hg;
            strings[20] = "H" + hand + "RP,HAND=" + "huao" + hg;
            strings[21] = "H" + hand + "LO,HAND=" + "huao" + hg;
            strings[22] = "H" + hand + "RC,HAND=" + "huao" + hg;
            return strings;
        }

        // The avatar texture provider only exists when the content has a graphics device; a headless VM (the probes) lists the same
        // globals names through a provider of its own.
        private static TS1AvatarTextureProvider headlessTextures;
        private static TS1Provider headlessOwner;

        private static TS1AvatarTextureProvider TextureProvider(Content.Content content)
        {
            if (content.AvatarTextures is TS1AvatarTextureProvider provider) return provider;
            lock (typeof(VMTS1GrowUp))
            {
                if (headlessTextures == null || !ReferenceEquals(headlessOwner, content.TS1Global))
                {
                    var created = new TS1AvatarTextureProvider(content.TS1Global);
                    created.Init();
                    headlessTextures = created;
                    headlessOwner = content.TS1Global;
                }
                return headlessTextures;
            }
        }

        // A uniform random pick among the items that have a texture for the skin (the character creation screen drops the others).
        private static string Pick(VMContext context, List<string> items, string skin, List<string> texnames, bool bodyFallback, out string texture)
        {
            texture = null;
            while (items.Count > 0)
            {
                var index = (int)context.NextRandom((ulong)items.Count);
                var item = items[index];
                var tex = texnames.FirstOrDefault(y => y.StartsWith(ExtractID(item, skin), StringComparison.Ordinal));
                if (tex == null && bodyFallback) tex = texnames.FirstOrDefault(y => y.StartsWith(ExtractID(item, ""), StringComparison.Ordinal));
                if (tex != null)
                {
                    texture = RemoveExt(tex);
                    return item;
                }
                items.RemoveAt(index);
            }
            return null;
        }

        private static string FindHG(string item)
        {
            var ind = item.IndexOf('_');
            if (ind != -1) item = item.Substring(ind);
            return item;
        }

        private static string RemoveExt(string item)
        {
            if (item == null) return null;
            var ind = item.LastIndexOf('.');
            if (ind != -1) return item.Substring(0, ind);
            return item;
        }

        private static string ExtractID(string item, string skncol)
        {
            var ind = item.IndexOf('_');
            if (ind != -1) item = item.Substring(0, ind);
            return item + skncol;
        }
    }
}

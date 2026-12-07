using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FSO.SimAntics.Model.TS1Platform
{
    /// <summary>
    /// Connects TS1FameRules to the running game. It loads GameData/fame.iff once and gathers a Sim's
    /// inputs: person data, and friends' star power from the neighbourhood. Then it applies Generic
    /// TS1 Calls 34 (promote) and 36 (demote).
    /// </summary>
    public static class TS1Fame
    {
        private static readonly object Gate = new object();
        private static bool loaded;
        private static TS1FameRules rules;

        /// <summary>The game's rules, or null when GameData/fame.iff is missing or unreadable. Fame then never changes.</summary>
        public static TS1FameRules Rules
        {
            get
            {
                lock (Gate)
                {
                    if (!loaded)
                    {
                        rules = Load();
                        loaded = true;
                    }
                    return rules;
                }
            }
        }

        private static TS1FameRules Load()
        {
            try
            {
                var basePath = Content.Content.Get()?.TS1BasePath;
                if (string.IsNullOrEmpty(basePath)) return null;
                var path = Path.Combine(basePath, "GameData", "fame.iff");
                return File.Exists(path) ? TS1FameRules.FromIff(new IffFile(path)) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (InvalidDataException) { return null; }
            catch (ArgumentException) { return null; }
        }

        /// <summary>Generic call 34. True when the Sim rose one level; the high watermark follows.</summary>
        public static bool TryPromote(VMAvatar sim, VM vm)
        {
            var current = Rules;
            if (sim == null || current == null) return false;
            short level = sim.GetPersonData(VMPersonDataVariable.TS1FameStarPower);
            short score = sim.GetPersonData(VMPersonDataVariable.TS1FameScore);
            if (!current.CanPromote(level, score, skill => sim.GetPersonData(skill), FriendsStarPower(sim, vm))) return false;

            var next = (short)(level + 1);
            sim.SetPersonData(VMPersonDataVariable.TS1FameStarPower, next);
            if (sim.GetPersonData(VMPersonDataVariable.TS1FameStarHighWatermark) < next)
                sim.SetPersonData(VMPersonDataVariable.TS1FameStarHighWatermark, next);
            VMTS1LotState.SyncPersonDataToNeighbor(sim);
            return true;
        }

        /// <summary>Generic call 36. True when the Sim dropped one level; the high watermark stays.</summary>
        public static bool TryDemote(VMAvatar sim)
        {
            var current = Rules;
            if (sim == null || current == null) return false;
            short level = sim.GetPersonData(VMPersonDataVariable.TS1FameStarPower);
            if (!current.ShouldDemote(level, sim.GetPersonData(VMPersonDataVariable.TS1FameScore))) return false;

            sim.SetPersonData(VMPersonDataVariable.TS1FameStarPower, (short)(level - 1));
            VMTS1LotState.SyncPersonDataToNeighbor(sim);
            return true;
        }

        /// <summary>
        /// Sum, in half stars, of the star power of the Sim's friends in other families. A friend has a
        /// daily relationship of at least 25 in both directions.
        /// - Relationships come from the neighbourhood, where TS1 keeps them live (VMRelationship writes there).
        /// - Person data comes from a Sim's avatar while it is on the lot, otherwise from the neighbourhood.
        /// - The game also filters on a type flag whose meaning is unknown. It is not reproduced here;
        ///   the Sims it would exclude (pets, NPCs) have no star power.
        /// </summary>
        public static int FriendsStarPower(VMAvatar sim, VM vm)
        {
            var neighbourhood = Content.Content.Get()?.Neighborhood;
            var neighbours = neighbourhood?.Neighbors;
            if (sim == null || neighbours == null) return 0;
            short simId = sim.GetPersonData(VMPersonDataVariable.NeighborId);
            short family = sim.GetPersonData(VMPersonDataVariable.TS1FamilyNumber);
            var simEntry = simId > 0 ? neighbourhood.GetNeighborByID(simId) : null;
            if (simEntry?.Relationships == null) return 0;

            var onLot = new Dictionary<short, VMAvatar>();
            var avatars = vm?.Context?.ObjectQueries?.Avatars;
            if (avatars != null)
            {
                foreach (var avatar in avatars.OfType<VMAvatar>())
                {
                    var nid = avatar.GetPersonData(VMPersonDataVariable.NeighborId);
                    if (nid > 0 && !onLot.ContainsKey(nid)) onLot[nid] = avatar;
                }
            }

            int total = 0;
            foreach (var friend in neighbours.NeighbourByID.Values)
            {
                if (friend == null || friend.NeighbourID == simId || friend.Relationships == null) continue;
                onLot.TryGetValue(friend.NeighbourID, out var friendAvatar);
                short friendFamily = PersonValue(friend, friendAvatar, VMPersonDataVariable.TS1FamilyNumber);
                if (friendFamily == 0 || friendFamily == family) continue;
                if (!TS1FameRules.AreFriends(Daily(simEntry, friend.NeighbourID), Daily(friend, simId))) continue;
                total += PersonValue(friend, friendAvatar, VMPersonDataVariable.TS1FameStarPower);
            }
            return total;
        }

        private static int Daily(Neighbour from, short toId) =>
            from.Relationships.TryGetValue(toId, out var values) && values != null && values.Count > 0 ? values[0] : 0;

        private static short PersonValue(Neighbour neighbour, VMAvatar avatar, VMPersonDataVariable variable)
        {
            if (avatar != null) return avatar.GetPersonData(variable);
            var data = neighbour.PersonData;
            return data != null && (int)variable < data.Length ? data[(int)variable] : (short)0;
        }
    }
}

using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FSO.Content.TS1
{
    /// <summary>
    /// Rules for importing Unleashed Patch/*.FAM families (Dayframe DF-DATA-03), aligned with the
    /// original game as recorded in Dayframe docs/NATIVE_BEHAVIOUR_TS1.md §2:
    /// - the game consumes each file once (it becomes HouseNN.iff or is deleted). Dayframe moves it
    ///   to Patch/Imported/ so nothing is lost and a deleted family does not come back;
    /// - a file whose family ID is used by a different family is imported under a new ID, not skipped;
    /// - an occupied house is never overwritten. The game appears to move the occupant out; Dayframe
    ///   keeps the occupant and imports the newcomers without a house instead.
    /// </summary>
    public static class TS1PatchImportRules
    {
        public const string ArchiveFolderName = "Imported";

        /// <summary>Family IDs from here up are special (4000 = strays) and are never reassigned.</summary>
        public const ushort FirstSpecialFamilyId = 4000;

        /// <summary>FAMI flag bit 1: the family lives in a house.</summary>
        public const int InHouseFlag = 1;

        /// <summary>
        /// True when importing the candidate would duplicate a family: all its members are already
        /// neighbours, or the family registered under the same ID shares a member with it.
        /// </summary>
        public static bool IsAlreadyImported(NBRS neighbors, FAMI familyWithSameId, FAMI candidate)
        {
            var members = candidate?.FamilyGUIDs ?? new uint[0];
            if (members.Length == 0) return false;
            if (neighbors != null && members.All(guid => neighbors.DefaultNeighbourByGUID.ContainsKey(guid))) return true;
            return familyWithSameId?.FamilyGUIDs != null && familyWithSameId.FamilyGUIDs.Intersect(members).Any();
        }

        public static bool CanReassignFamilyId(ushort id) => id > 0 && id < FirstSpecialFamilyId;

        /// <summary>Lowest family ID below 4000 that no family uses (family IDs fill gaps in game).</summary>
        public static ushort AllocateFamilyId(IEnumerable<FAMI> families)
        {
            var used = new HashSet<ushort>((families ?? Enumerable.Empty<FAMI>()).Select(f => f.ChunkID));
            for (ushort id = 1; id < FirstSpecialFamilyId; id++)
            {
                if (!used.Contains(id)) return id;
            }
            throw new InvalidOperationException("No free family ID below " + FirstSpecialFamilyId + ".");
        }

        public static bool IsHouseOccupied(IEnumerable<FAMI> families, int houseNumber, FAMI except)
        {
            if (houseNumber <= 0) return false;
            return (families ?? Enumerable.Empty<FAMI>()).Any(f => !ReferenceEquals(f, except) && f.HouseNumber == houseNumber);
        }

        /// <summary>Patch/Imported/&lt;name&gt;, numbered when that name is already archived.</summary>
        public static string GetArchivePath(string patchDir, string famPath)
        {
            var directory = Path.Combine(patchDir, ArchiveFolderName);
            var name = Path.GetFileName(famPath);
            var target = Path.Combine(directory, name);
            for (int i = 1; File.Exists(target); i++)
            {
                target = Path.Combine(directory, Path.GetFileNameWithoutExtension(name) + "." + i + Path.GetExtension(name));
            }
            return target;
        }

        /// <summary>
        /// Moves consumed files out of Patch/. A file that cannot be moved stays where it is; the next
        /// load recognises it as already imported and tries again.
        /// </summary>
        public static int ArchiveFiles(string patchDir, IEnumerable<string> famPaths)
        {
            int moved = 0;
            foreach (var path in famPaths ?? Enumerable.Empty<string>())
            {
                try
                {
                    if (!File.Exists(path)) continue;
                    var target = GetArchivePath(patchDir, path);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    File.Move(path, target);
                    moved++;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            return moved;
        }
    }
}

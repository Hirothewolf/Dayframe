using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FSO.Content.TS1
{
    /// <summary>One TS1 neighbourhood: UserData (ID 0) to UserData8 (ID 7).</summary>
    public sealed class TS1NeighborhoodEntry
    {
        public int Id;
        public string Folder;
        /// <summary>A complete copy already exists in the user folder (it was played or prepared before).</summary>
        public bool InUserFolder;
        /// <summary>Families that live in a house, from the FAMI chunks of Neighborhood.iff.</summary>
        public int FamiliesInHouses;
    }

    /// <summary>
    /// DF-UI-02: the neighbourhoods that can be loaded, and the user copy each one is played from. Dayframe
    /// never writes to the game folder: a neighbourhood is copied to the user folder the first time it loads.
    /// Everything here works on folders only, so it can be tested without the rest of the content system.
    /// </summary>
    public static class TS1NeighborhoodCatalog
    {
        /// <summary>The original game lists UserData* folders; UserData to UserData8 ship with the Complete Collection.</summary>
        public const int MaxNeighborhoods = 8;
        public const string IncompleteMarker = ".dayframe-seed-incomplete";
        public const string CurrentFile = "dayframe-current-neighborhood.txt";

        public static string FolderName(int id)
        {
            if (id < 0) throw new ArgumentOutOfRangeException(nameof(id));
            return "UserData" + ((id == 0) ? "" : (id + 1).ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>A complete copy in the user folder: Neighborhood.iff present and no interrupted copy.</summary>
        public static bool HasUserCopy(int id, string userDir)
        {
            var path = Path.Combine(userDir, FolderName(id));
            return File.Exists(Path.Combine(path, "Neighborhood.iff")) && !File.Exists(Path.Combine(path, IncompleteMarker));
        }

        public static bool IsAvailable(int id, string userDir, string gameDir)
            => HasUserCopy(id, userDir) || File.Exists(Path.Combine(gameDir, FolderName(id), "Neighborhood.iff"));

        /// <summary>Available neighbourhoods in ID order. Reads Neighborhood.iff files; changes nothing.</summary>
        public static List<TS1NeighborhoodEntry> List(string userDir, string gameDir)
        {
            var result = new List<TS1NeighborhoodEntry>();
            for (int id = 0; id < MaxNeighborhoods; id++)
            {
                var inUser = HasUserCopy(id, userDir);
                if (!inUser && !IsAvailable(id, userDir, gameDir)) continue;
                var folder = FolderName(id);
                result.Add(new TS1NeighborhoodEntry
                {
                    Id = id,
                    Folder = folder,
                    InUserFolder = inUser,
                    FamiliesInHouses = CountFamiliesInHouses(Path.Combine(inUser ? userDir : gameDir, folder)),
                });
            }
            return result;
        }

        /// <summary>
        /// Occupied houses: those of the families in Neighborhood.iff, plus the free houses of Unleashed families
        /// still waiting in Patch/*.FAM, which the first load imports (patch 0018). Files in Patch/Imported were
        /// already imported and are not counted again.
        /// </summary>
        public static int CountFamiliesInHouses(string neighborhoodFolder)
        {
            var houses = new HashSet<int>();
            ReadFamiHouseNumbers(Path.Combine(neighborhoodFolder, "Neighborhood.iff"), houses);
            var patchDir = Path.Combine(neighborhoodFolder, "Patch");
            if (Directory.Exists(patchDir))
            {
                foreach (var fam in Directory.EnumerateFiles(patchDir)
                    .Where(f => Path.GetExtension(f).Equals(".FAM", StringComparison.OrdinalIgnoreCase)))
                {
                    ReadFamiHouseNumbers(fam, houses, firstOnly: true);
                }
            }
            return houses.Count;
        }

        // DF-UI-07: scan only IFF chunk headers and FAMI HouseNumber (offset 12) instead of decoding every chunk in all 8 Neighborhood.iff files.
        private static void ReadFamiHouseNumbers(string path, HashSet<int> houses, bool firstOnly = false)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                long len = fs.Length;
                if (len < 64) throw new InvalidDataException("Invalid IFF header: " + path);
                var header = new byte[64];
                if (ReadExact(fs, header, 0, 64) < 64) throw new InvalidDataException("Truncated IFF header: " + path);
                var id = System.Text.Encoding.ASCII.GetString(header, 0, 60).Replace("\0", "");
                if (id != "IFF FILE 2.5:TYPE FOLLOWED BY SIZE JAMIE DOORNBOS & MAXIS 1"
                    && id != "IFF FILE 2.0:TYPE FOLLOWED BY SIZE JAMIE DOORNBOS & MAXIS 1")
                    throw new InvalidDataException("Invalid iff file: " + path);

                var chunkHdr = new byte[76];
                var famiHead = new byte[16];
                while (fs.Position + 76 <= len)
                {
                    long chunkStart = fs.Position;
                    if (ReadExact(fs, chunkHdr, 0, 76) < 76) break;
                    uint chunkSize = ((uint)chunkHdr[4] << 24) | ((uint)chunkHdr[5] << 16) | ((uint)chunkHdr[6] << 8) | chunkHdr[7];
                    if (chunkSize < 76) break;
                    long nextPos = chunkStart + chunkSize;
                    if (nextPos > len) nextPos = len;

                    if (chunkHdr[0] == (byte)'F' && chunkHdr[1] == (byte)'A' && chunkHdr[2] == (byte)'M' && chunkHdr[3] == (byte)'I')
                    {
                        if (nextPos - (chunkStart + 76) >= 16 && ReadExact(fs, famiHead, 0, 16) == 16)
                        {
                            int house = famiHead[12] | (famiHead[13] << 8) | (famiHead[14] << 16) | (famiHead[15] << 24);
                            if (house > 0) houses.Add(house);
                            if (firstOnly) return;
                        }
                    }
                    fs.Position = nextPos;
                }
            }
        }

        private static int ReadExact(Stream s, byte[] buf, int offset, int count)
        {
            int total = 0;
            while (total < count)
            {
                int n = s.Read(buf, offset + total, count - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        /// <summary>
        /// Makes sure the user folder has a complete copy of the neighbourhood and returns its path. The
        /// source is checked before anything is created, so a missing neighbourhood leaves nothing behind.
        /// An interrupted copy (marker present) is copied again.
        /// </summary>
        public static string PrepareUserCopy(int id, string userDir, string gameDir)
        {
            var folder = FolderName(id);
            var userPath = Path.Combine(userDir, folder + "/");
            var incompleteMarker = Path.Combine(userPath, IncompleteMarker);
            if (Directory.Exists(userPath) && !File.Exists(incompleteMarker)) return userPath;

            var source = Path.Combine(gameDir, folder + "/");
            if (!Directory.Exists(source))
                throw new DirectoryNotFoundException($"Neighbourhood {id + 1} ({folder}) is in neither the user folder nor the game folder.");

            Directory.CreateDirectory(userPath);
            File.WriteAllText(incompleteMarker, "seeding");
            foreach (var dirPath in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(userPath, Path.GetRelativePath(source, dirPath)));
            foreach (var file in Directory.GetFiles(source, "*.*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(userPath, Path.GetRelativePath(source, file));
                var targetDir = Path.GetDirectoryName(target);
                if (!string.IsNullOrEmpty(targetDir)) Directory.CreateDirectory(targetDir);
                File.Copy(file, target, true);
            }
            File.Delete(incompleteMarker);
            return userPath;
        }

        /// <summary>The neighbourhood last loaded in this user folder; 0 when none was recorded or the record is invalid.</summary>
        public static int ReadCurrent(string userDir)
        {
            try
            {
                var path = Path.Combine(userDir, CurrentFile);
                if (!File.Exists(path)) return 0;
                return int.TryParse(File.ReadAllText(path).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                    && id >= 0 && id < MaxNeighborhoods ? id : 0;
            }
            catch (IOException)
            {
                return 0;
            }
        }

        /// <summary>Records the loaded neighbourhood, like the original game's current-neighbourhood setting. Written only when it changes.</summary>
        public static void WriteCurrent(string userDir, int id)
        {
            if (ReadCurrent(userDir) == id) return;
            Directory.CreateDirectory(userDir);
            var path = Path.Combine(userDir, CurrentFile);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, id.ToString(CultureInfo.InvariantCulture));
            File.Move(temporary, path, true);
        }
    }
}

using FSO.Common;
using FSO.Files.FAR1;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FSO.Content.TS1
{
    /// <summary>
    /// Provides families, neighbors, neighborhood structure and more given a current userdata folder. Should also allow the game to save these things.
    /// </summary>
    public class TS1NeighborhoodProvider
    {
        //injected from game. requires instantiating a vm and getting the person data after Init runs.
        public Func<uint, short[]> PreparePersonDataFromObject;

        public IffFile MainResource;
        public IffFile LotLocations;
        public IffFile LotZoning;
        public IffFile StreetNames;
        public IffFile NeighbourhoodDesc;
        public IffFile STDesc;
        public IffFile MTDesc;
        public Dictionary<short, short> ZoningDictionary = new Dictionary<short, short>();
        public NBRS Neighbors;
        public NGBH Neighborhood;
        public TATT TypeAttributes;
        public Dictionary<short, FAMI> FamilyForHouse = new Dictionary<short, FAMI>();
        public Content ContentManager;
        public TS1GameState GameState = new TS1GameState();
        public string UserPath;
        public int CurrentNeighborhoodID { get; private set; }
        public int NextSim;

        public HashSet<uint> DirtyAvatars = new HashSet<uint>();
        /// <summary>
        /// FS-04: what went wrong with the Unleashed Patch/*.FAM import on the last load (files that could not be read,
        /// or an import whose save failed). Those files stay in Patch/ and are tried again on the next load.
        /// </summary>
        public IReadOnlyList<string> ImportFailures { get; private set; } = new List<string>();
        private readonly HashSet<string> PendingCharacterFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, byte[]> CleanVacationLotTemplates = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

        public TS1NeighborhoodProvider(Content contentManager)
        {
            ContentManager = contentManager;
            // DF-UI-02: start in the neighbourhood that was loaded last in this user folder.
            var start = TS1NeighborhoodCatalog.ReadCurrent(FSOEnvironment.UserDir);
            if (start != 0 && TS1NeighborhoodCatalog.IsAvailable(start, FSOEnvironment.UserDir, ContentManager.TS1BasePath))
            {
                try
                {
                    InitSpecific(start);
                    return;
                }
                catch (Exception error) when (error is IOException || error is InvalidDataException)
                {
                    // Keep the game startable: fall back to the first neighbourhood, which records 0 as current.
                    Console.Error.WriteLine($"Neighbourhood {start + 1} could not be loaded; loading neighbourhood 1 instead. {error.Message}");
                }
            }
            InitSpecific(0);
        }

        /// <summary>
        /// Intializes a specific neighbourhood. Also counts as a save discard, since it unloads the current neighbourhood.
        /// </summary>
        /// <param name="id"></param>
        public void InitSpecific(int id)
        {
            if (id < 0) throw new ArgumentOutOfRangeException(nameof(id));

            //simitone shouldn't modify existing ts1 data, since our house saves are incompatible.
            //therefore we should copy to the simitone user data.
            // DF-UI-02: the copy checks the source first, so a missing neighbourhood leaves no empty folder behind.
            var userPath = TS1NeighborhoodCatalog.PrepareUserCopy(id, FSOEnvironment.UserDir, ContentManager.TS1BasePath);

            TS1SaveTransaction.RecoverInterruptedTransactions(userPath);

            // Read and validate before replacing live neighborhood references.
            var MainResource = ReadNeighborhoodIff(Path.Combine(userPath, "Neighborhood.iff"));
            var lotLocations = ReadNeighborhoodIff(Path.Combine(userPath, "LotLocations.iff"));
            var lotZoning = ReadNeighborhoodIff(Path.Combine(userPath, "LotZoning.iff"));
            var streetNames = ReadNeighborhoodIff(Path.Combine(userPath, "StreetNames.iff"));
            var neighbourhoodDesc = ReadNeighborhoodIff(Path.Combine(userPath, "Houses/NeighborhoodDesc.iff"));
            var stDesc = ReadNeighborhoodIff(Path.Combine(userPath, "Houses/STDesc.iff"));
            var mtDesc = ReadNeighborhoodIff(Path.Combine(userPath, "Houses/MTDesc.iff"));

            var ZoningDictionary = new Dictionary<short, short>();
            NBRS Neighbors;
            NGBH Neighborhood;
            TATT TypeAttributes;
            var zones = lotZoning.Get<STR>(1);
            for (int i = 0; i < zones.Length; i++)
            {
                // FORK-01j: rows that are not lots do not stop the neighbourhood from loading.
                if (!TS1LotZoning.TryReadInternalRow(zones, i, out var internalZone)) continue;
                ZoningDictionary[internalZone.Key] = internalZone.Value;
            }
            for (short mtLot = 90; mtLot <= 98; mtLot++)
            {
                if (!ZoningDictionary.ContainsKey(mtLot))
                    ZoningDictionary[mtLot] = (short)(mtLot <= 92 ? 0 : 1);
            }
            Neighbors = MainResource.List<NBRS>().FirstOrDefault();
            Neighborhood = MainResource.List<NGBH>().FirstOrDefault();
            TypeAttributes = MainResource.List<TATT>().FirstOrDefault();

            var importFailures = new List<string>();
            try
            {
                ApplyNeighborhoodPatches(userPath, MainResource, Neighbors, importFailures);
            }
            catch (Exception error) when (!TS1SaveTransaction.IsFatal(error))
            {
                // FS-04: a failed import must not stop the neighbourhood from loading. Its save was rolled back and its
                // .FAM files stay in Patch/ for the next load. It had already changed the neighbourhood in memory, so the
                // neighbourhood is read again from disk and loads without it.
                importFailures.Add("The Unleashed families in Patch/ could not be imported and will be tried again on the next load: " + error.Message);
                Console.Error.WriteLine("Unleashed Patch/*.FAM import failed; the neighbourhood loads without it. " + error);
                MainResource = ReadNeighborhoodIff(Path.Combine(userPath, "Neighborhood.iff"));
                Neighbors = MainResource.List<NBRS>().FirstOrDefault();
                Neighborhood = MainResource.List<NGBH>().FirstOrDefault();
                TypeAttributes = MainResource.List<TATT>().FirstOrDefault();
            }

            var familyForHouse = new Dictionary<short, FAMI>();
            var families = MainResource.List<FAMI>();
            if (families != null)
            {
                foreach (var fam in families)
                {
                    if (Neighbors != null && fam.FamilyGUIDs != null && fam.FamilyGUIDs.Length > 0)
                    {
                        var validGuids = fam.FamilyGUIDs.Where(g => Neighbors.DefaultNeighbourByGUID.ContainsKey(g)).ToArray();
                        if (validGuids.Length != fam.FamilyGUIDs.Length)
                        {
                            fam.FamilyGUIDs = validGuids;
                            if (fam.RuntimeSubset != null)
                                fam.RuntimeSubset = fam.RuntimeSubset.Where(g => Neighbors.DefaultNeighbourByGUID.ContainsKey(g)).ToArray();
                        }
                    }
                    familyForHouse[(short)fam.HouseNumber] = fam;
                }
            }
            PopulateVacationLotOccupants(userPath, MainResource, familyForHouse);

            int nextSim;
            HashSet<uint> people;
            var characters = ReadCharacters(userPath, out nextSim, out people);

            DiscardPendingCharacterFiles();
            ApplyCharacters(characters, people, nextSim, true);
            UserPath = userPath;
            this.MainResource = MainResource;
            LotLocations = lotLocations;
            LotZoning = lotZoning;
            StreetNames = streetNames;
            NeighbourhoodDesc = neighbourhoodDesc;
            STDesc = stDesc;
            MTDesc = mtDesc;
            this.ZoningDictionary = ZoningDictionary;
            this.Neighbors = Neighbors;
            this.Neighborhood = Neighborhood;
            this.TypeAttributes = TypeAttributes;
            FamilyForHouse = familyForHouse;
            GameState = new TS1GameState();
            DirtyAvatars.Clear();
            ImportFailures = importFailures;
            CurrentNeighborhoodID = id;
            TS1NeighborhoodCatalog.WriteCurrent(FSOEnvironment.UserDir, id);
        }

        private void ApplyNeighborhoodPatches(string userPath, IffFile mainResource, NBRS neighbors, List<string> failures)
        {
            if (mainResource == null || neighbors == null) return;
            var patchDir = Path.Combine(userPath, "Patch");
            if (!Directory.Exists(patchDir)) return;

            var famFiles = Directory.EnumerateFiles(patchDir)
                .Where(f => Path.GetExtension(f).Equals(".FAM", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (famFiles.Count == 0) return;

            var pendingFams = new List<Tuple<string, IffFile, FAMI>>();
            // DF-DATA-03: like the game, each file is consumed once. Imported (or already imported)
            // files are moved to Patch/Imported/ after the save, so a deleted family does not return.
            var consumedFams = new List<string>();
            foreach (var famPath in famFiles)
            {
                try
                {
                    var famIff = new IffFile(famPath, true);
                    var fami = famIff.List<FAMI>()?.FirstOrDefault();
                    if (fami == null) continue;
                    if (TS1PatchImportRules.IsAlreadyImported(neighbors, mainResource.Get<FAMI>(fami.ChunkID), fami))
                    {
                        consumedFams.Add(famPath);
                        continue;
                    }
                    pendingFams.Add(Tuple.Create(famPath, famIff, fami));
                }
                catch (Exception error) when (!TS1SaveTransaction.IsFatal(error))
                {
                    // FS-04: reported, not swallowed. The file stays in Patch/ and is read again on the next load.
                    failures.Add(Path.GetFileName(famPath) + " could not be read: " + error.Message);
                    Console.Error.WriteLine("Unleashed import skipped " + famPath + ": " + error);
                }
            }

            if (pendingFams.Count == 0)
            {
                TS1PatchImportRules.ArchiveFiles(patchDir, consumedFams);
                return;
            }

            var templateCache = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var charDir = Path.Combine(userPath, "Characters");
            Directory.CreateDirectory(charDir);
            var housesDir = Path.Combine(userPath, "Houses");
            Directory.CreateDirectory(housesDir);

            int nextUserId = 0;
            foreach (var existingFile in Directory.EnumerateFiles(charDir))
            {
                if (!Path.GetExtension(existingFile).Equals(".iff", StringComparison.OrdinalIgnoreCase)) continue;
                var fileName = Path.GetFileName(existingFile);
                if (fileName.Length > 8 && int.TryParse(fileName.Substring(4, 5), out int parsedId) && parsedId >= nextUserId)
                {
                    nextUserId = parsedId + 1;
                }
            }

            bool anyImported = false;
            // Character files are committed with Neighborhood.iff in one transaction, and only for
            // families whose members all succeeded. Writing them per member left orphan
            // User*.iff files when a later member failed, and the retry on the next load wrote more.
            var newCharacterFiles = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase);
            // FS-04: imported houses join the same transaction, written from their bytes. An existing house file is
            // replaced with a backup and restored when the save fails, as the game does with its .tmp copy.
            var importedHouses = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in pendingFams)
            {
                int familyFirstUserId = nextUserId;
                var familyCharacterFiles = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase);
                var famPath = item.Item1;
                var famIff = item.Item2;
                var fami = item.Item3;
                var famNbrs = famIff.List<NBRS>()?.FirstOrDefault();
                var expi = famIff.List<EXPI>()?.FirstOrDefault();
                if (famNbrs == null || fami.FamilyGUIDs == null) continue;

                var familyWithSameId = mainResource.Get<FAMI>(fami.ChunkID);
                if (TS1PatchImportRules.IsAlreadyImported(neighbors, familyWithSameId, fami))
                {
                    // e.g. the same family twice in Patch/: the earlier file already brought it in.
                    consumedFams.Add(famPath);
                    continue;
                }
                if (familyWithSameId != null)
                {
                    // The game gives the family a new ID when its ID is taken; skipping it would lose it.
                    if (!TS1PatchImportRules.CanReassignFamilyId(fami.ChunkID)) continue;
                    fami.ChunkID = TS1PatchImportRules.AllocateFamilyId(mainResource.List<FAMI>());
                }

                var memberGuids = fami.FamilyGUIDs;
                var importedNeighbors = new List<Neighbour>();
                var nidRemap = new Dictionary<short, short>();
                bool allMembersReady = true;

                for (int mIdx = 0; mIdx < memberGuids.Length; mIdx++)
                {
                    uint memberGuid = memberGuids[mIdx];
                    if (neighbors.DefaultNeighbourByGUID.ContainsKey(memberGuid)) continue;

                    var famNeigh = famNbrs.Entries.FirstOrDefault(n => n != null && n.GUID == memberGuid);
                    if (famNeigh == null)
                    {
                        allMembersReady = false;
                        break;
                    }

                    ushort memberChunkId = (ushort)famNeigh.NeighbourID;
                    var uchr = famIff.Get<UCHR>(memberChunkId);
                    if (uchr == null && expi?.MemberChunkIDs != null)
                    {
                        int revIdx = expi.MemberChunkIDs.Length - 1 - mIdx;
                        if (revIdx >= 0 && revIdx < expi.MemberChunkIDs.Length)
                        {
                            memberChunkId = expi.MemberChunkIDs[revIdx];
                            uchr = famIff.Get<UCHR>(memberChunkId);
                        }
                    }

                    if (uchr == null)
                    {
                        allMembersReady = false;
                        break;
                    }

                    string kind = "person";
                    var bodyTypeStr = (uchr.GetString(0) ?? "").Trim();
                    if (bodyTypeStr.StartsWith("dog", StringComparison.OrdinalIgnoreCase)) kind = "dog";
                    else if (bodyTypeStr.StartsWith("kat", StringComparison.OrdinalIgnoreCase)
                          || bodyTypeStr.StartsWith("cat", StringComparison.OrdinalIgnoreCase)) kind = "cat";

                    if (!templateCache.TryGetValue(kind, out byte[] templateBytes))
                    {
                        templateBytes = LoadCharacterTemplateBytes(kind);
                        templateCache[kind] = templateBytes;
                    }

                    if (templateBytes == null)
                    {
                        allMembersReady = false;
                        break;
                    }

                    var famCtss = famIff.Get<CTSS>((ushort)(2000 + memberChunkId)) ?? famIff.Get<CTSS>(memberChunkId);
                    var famBmp = famIff.Get<BMP>(memberChunkId);
                    string displayName = famCtss?.GetString(0);
                    if (string.IsNullOrEmpty(displayName)) displayName = famNeigh.Name ?? ("Sim" + nextUserId);

                    int assignedUserId = nextUserId++;
                    var charIff = BuildCharacterIffFromTemplate(templateBytes, memberGuid, assignedUserId, displayName, uchr, famCtss, famBmp);
                    if (charIff == null)
                    {
                        allMembersReady = false;
                        break;
                    }

                    var charFilePath = Path.Combine(charDir, "User" + assignedUserId.ToString("D5") + ".iff");
                    familyCharacterFiles[charFilePath] = charIff;

                    short oldNid = famNeigh.NeighbourID;
                    short targetNid = oldNid;
                    if (targetNid <= 0 || neighbors.NeighbourByID.ContainsKey(targetNid) || importedNeighbors.Any(n => n.NeighbourID == targetNid))
                    {
                        targetNid = neighbors.GetFreeID(id => importedNeighbors.Any(n => n.NeighbourID == id));
                    }
                    nidRemap[oldNid] = targetNid;

                    var personData = new short[88];
                    if (famNeigh.PersonData != null)
                        Array.Copy(famNeigh.PersonData, personData, Math.Min(famNeigh.PersonData.Length, 88));
                    personData[61] = (short)fami.ChunkID;

                    var clonedNeigh = new Neighbour
                    {
                        NeighbourID = targetNid,
                        GUID = memberGuid,
                        Name = "user" + assignedUserId.ToString("D5"),
                        PersonMode = famNeigh.PersonMode > 0 ? famNeigh.PersonMode : 9,
                        PersonData = personData,
                        Relationships = famNeigh.Relationships ?? new Dictionary<int, List<short>>()
                    };
                    importedNeighbors.Add(clonedNeigh);
                }

                if (!allMembersReady)
                {
                    nextUserId = familyFirstUserId;
                    continue;
                }
                foreach (var file in familyCharacterFiles) newCharacterFiles[file.Key] = file.Value;

                foreach (var imported in importedNeighbors)
                {
                    var remappedRels = new Dictionary<int, List<short>>();
                    if (imported.Relationships != null)
                    {
                        foreach (var kvp in imported.Relationships)
                        {
                            short relKey = (short)kvp.Key;
                            if (nidRemap.TryGetValue(relKey, out short mapped)) relKey = mapped;
                            remappedRels[relKey] = new List<short>(kvp.Value);
                        }
                    }
                    imported.Relationships = remappedRels;
                    neighbors.AddNeighbor(imported);
                }

                if (TS1PatchImportRules.IsHouseOccupied(mainResource.List<FAMI>(), fami.HouseNumber, fami))
                {
                    // Never overwrite a lived-in house: the newcomers start without a house (family bin).
                    fami.HouseNumber = 0;
                    fami.Unknown &= ~TS1PatchImportRules.InHouseFlag;
                }

                fami.RuntimeSubset = fami.FamilyGUIDs.ToArray();
                fami.ChunkProcessed = true;
                fami.AddedByPatch = true;
                mainResource.AddChunk(fami);

                var fams = famIff.Get<FAMs>(fami.ChunkID) ?? famIff.List<FAMs>()?.FirstOrDefault();
                if (fams == null)
                {
                    fams = new FAMs
                    {
                        ChunkID = fami.ChunkID,
                        ChunkType = "FAMs",
                        ChunkLabel = "",
                        ChunkProcessed = true,
                        AddedByPatch = true
                    };
                    fams.InsertString(0, new STRItem { Value = Path.GetFileNameWithoutExtension(famPath), Comment = "" });
                }
                else
                {
                    fams.ChunkID = fami.ChunkID;
                    fams.ChunkType = "FAMs";
                    fams.ChunkProcessed = true;
                    fams.AddedByPatch = true;
                }

                var familyCtss = famIff.Get<CTSS>(1000);
                if (familyCtss?.LanguageSets != null && familyCtss.LanguageSets.Length == 20)
                {
                    for (int lang = 0; lang < 20; lang++)
                    {
                        var srcSet = familyCtss.LanguageSets[lang];
                        if (srcSet?.Strings != null && srcSet.Strings.Length > 0 && !string.IsNullOrEmpty(srcSet.Strings[0]?.Value))
                        {
                            fams.LanguageSets[lang].Strings = srcSet.Strings.Select(strItem => new STRItem
                            {
                                Value = strItem.Value,
                                Comment = strItem.Comment,
                                LanguageCode = strItem.LanguageCode
                            }).ToArray();
                        }
                    }
                }
                mainResource.AddChunk(fams);

                if (fami.HouseNumber > 0)
                {
                    var houseBytes = ExtractHouseIffBytes(File.ReadAllBytes(famPath));
                    if (houseBytes != null)
                    {
                        var housePath = Path.Combine(housesDir, "House" + fami.HouseNumber.ToString("D2") + ".iff");
                        importedHouses[housePath] = houseBytes;
                    }
                }

                anyImported = true;
                consumedFams.Add(famPath);
            }

            if (anyImported)
            {
                var neighPath = Path.Combine(userPath, "Neighborhood.iff");
                var saveMap = new Dictionary<string, SavePayload>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in newCharacterFiles) saveMap[file.Key] = new IffPayload(file.Value);
                foreach (var house in importedHouses) saveMap[house.Key] = new RawPayload(house.Value);
                saveMap[neighPath] = new IffPayload(mainResource);
                // New character files are create-only: the transaction refuses to replace an existing one.
                TS1SaveTransaction.CommitCreation(saveMap, new HashSet<string>(newCharacterFiles.Keys, StringComparer.OrdinalIgnoreCase));
            }
            // Only after a successful save; a failed family keeps its file and is retried on the next load.
            TS1PatchImportRules.ArchiveFiles(patchDir, consumedFams);
        }

        private byte[] LoadCharacterTemplateBytes(string kind)
        {
            uint templateGuid = 0x7FD96B54;
            string relFarPath = "GameData/Objects/Objects.far";
            string targetEntryName = "TemplatePerson.iff";

            if (string.Equals(kind, "dog", StringComparison.OrdinalIgnoreCase))
            {
                templateGuid = 0x4A70DF92;
                relFarPath = "ExpansionPack5/ExpansionPack5.far";
                targetEntryName = "TemplateDog.iff";
            }
            else if (string.Equals(kind, "cat", StringComparison.OrdinalIgnoreCase))
            {
                templateGuid = 0x7BEA0977;
                relFarPath = "ExpansionPack5/ExpansionPack5.far";
                targetEntryName = "TemplateCat.iff";
            }

            if (!string.IsNullOrEmpty(ContentManager?.TS1BasePath))
            {
                var farFullPath = Path.Combine(ContentManager.TS1BasePath, relFarPath);
                if (File.Exists(farFullPath))
                {
                    var archive = new FAR1Archive(farFullPath, false);
                    try
                    {
                        var entry = archive.GetAllFarEntries()
                            .FirstOrDefault(e => e.Filename != null && string.Equals(Path.GetFileName(e.Filename.Replace('\\', '/')), targetEntryName, StringComparison.OrdinalIgnoreCase));
                        if (entry != null)
                        {
                            return archive.GetEntry(entry);
                        }
                    }
                    finally
                    {
                        archive.Close();
                    }
                }
            }

            var objs = ContentManager?.WorldObjects as TS1ObjectProvider;
            if (objs?.Entries != null && objs.Entries.ContainsKey(templateGuid))
            {
                var templateObj = objs.Get(templateGuid);
                if (templateObj?.Resource?.MainIff != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        templateObj.Resource.MainIff.Write(ms);
                        return ms.ToArray();
                    }
                }
            }

            return null;
        }

        private static IffFile BuildCharacterIffFromTemplate(byte[] templateBytes, uint guid, int userId, string displayName, UCHR uchr, CTSS famCtss, BMP famBmp)
        {
            var iff = new IffFile { RetainChunkData = true };
            using (var ms = new MemoryStream(templateBytes, false))
            {
                iff.Read(ms);
            }

            var objd = iff.List<OBJD>()?.FirstOrDefault();
            if (objd == null) return null;
            objd.GUID = guid;
            objd.CatalogStringsID = 2000;
            objd.BodyStringID = 200;
            objd.ChunkLabel = "user" + userId.ToString("D5") + " - " + displayName;
            objd.ChunkProcessed = true;

            var ctss = iff.Get<CTSS>(2000);
            if (ctss == null)
            {
                ctss = new CTSS { ChunkID = 2000, ChunkType = "CTSS", ChunkLabel = "", ChunkProcessed = true, AddedByPatch = true };
                iff.AddChunk(ctss);
            }
            if (famCtss?.LanguageSets != null && famCtss.LanguageSets.Length == 20)
            {
                for (int lang = 0; lang < 20; lang++)
                {
                    if (famCtss.LanguageSets[lang]?.Strings != null)
                    {
                        ctss.LanguageSets[lang].Strings = famCtss.LanguageSets[lang].Strings.Select(s => new STRItem
                        {
                            Value = s.Value,
                            Comment = s.Comment,
                            LanguageCode = s.LanguageCode
                        }).ToArray();
                    }
                    else
                    {
                        ctss.LanguageSets[lang].Strings = new STRItem[0];
                    }
                }
            }
            else
            {
                // Dayframe (Spec §7.5): clear inherited template language sets (e.g. TemplateDog/TemplateCat "Luna")
                // so displayName applies across every DisplayLangCode.
                for (int lang = 0; lang < ctss.LanguageSets.Length; lang++)
                    ctss.LanguageSets[lang].Strings = new STRItem[0];
                ctss.InsertString(0, new STRItem { Value = displayName ?? "", Comment = "" });
                ctss.InsertString(1, new STRItem { Value = "", Comment = "" });
            }
            ctss.ChunkProcessed = true;
            ctss.AddedByPatch = true;

            var bodyStr = iff.Get<STR>(200);
            if (bodyStr != null && uchr?.LanguageSets != null && uchr.LanguageSets.Length == 20)
            {
                for (int lang = 0; lang < 20; lang++)
                {
                    if (uchr.LanguageSets[lang]?.Strings != null)
                    {
                        bodyStr.LanguageSets[lang].Strings = uchr.LanguageSets[lang].Strings.Select(s => new STRItem
                        {
                            Value = s.Value,
                            Comment = s.Comment,
                            LanguageCode = s.LanguageCode
                        }).ToArray();
                    }
                    else
                    {
                        bodyStr.LanguageSets[lang].Strings = new STRItem[0];
                    }
                }
                bodyStr.ChunkProcessed = true;
                bodyStr.AddedByPatch = true;
            }

            if (famBmp?.data != null && famBmp.data.Length > 0)
            {
                var charBmp = iff.Get<BMP>(2004);
                if (charBmp == null)
                {
                    charBmp = new BMP { ChunkID = 2004, ChunkType = "BMP_", ChunkLabel = "", ChunkProcessed = true, AddedByPatch = true };
                    iff.AddChunk(charBmp);
                }
                charBmp.data = (byte[])famBmp.data.Clone();
                charBmp.ChunkProcessed = true;
                charBmp.AddedByPatch = true;
            }

            return iff;
        }

        private static byte[] ExtractHouseIffBytes(byte[] famBytes)
        {
            if (famBytes == null || famBytes.Length < 64) return null;
            bool hasHous = false;
            using (var outMs = new MemoryStream())
            {
                outMs.Write(famBytes, 0, 60);
                outMs.Write(new byte[4], 0, 4); // rsmp offset = 0

                int offset = 64;
                while (offset + 76 <= famBytes.Length)
                {
                    string type = Encoding.ASCII.GetString(famBytes, offset, 4);
                    uint size = ((uint)famBytes[offset + 4] << 24)
                              | ((uint)famBytes[offset + 5] << 16)
                              | ((uint)famBytes[offset + 6] << 8)
                              | famBytes[offset + 7];
                    ushort chunkId = (ushort)((famBytes[offset + 8] << 8) | famBytes[offset + 9]);

                    if (size < 76 || offset + (int)size > famBytes.Length) break;

                    bool isHouseChunk = type == "HOUS" || type == "SIMI" || type == "THMB"
                        || type == "WALm" || type == "FLRm" || type == "Arry"
                        || type == "objt" || type == "ObjM" || type == "CARR"
                        || type == "DGRP" || type == "SPR#" || type == "SPR2" || type == "PALT"
                        || (type == "BMP_" && chunkId >= 512);

                    if (isHouseChunk)
                    {
                        if (type == "HOUS") hasHous = true;
                        outMs.Write(famBytes, offset, (int)size);
                    }

                    offset += (int)size;
                }

                return hasHous ? outMs.ToArray() : null;
            }
        }

        public void ReloadCurrent()
        {
            InitSpecific(CurrentNeighborhoodID);
        }

        public void AddMissingNeighbors()
        {
            var objs = (TS1ObjectProvider)ContentManager.WorldObjects;
            var missing = objs.PersonGUIDs.Where(x => !Neighbors.NeighbourByID.Values.Any(y => y.GUID == x)).Select(x => objs.Get(x)).ToList();
            foreach (var obj in missing)
            {
                if (obj == null) continue;
                var personData = PreparePersonDataFromObject?.Invoke((uint)obj.GUID);
                if (personData == null || personData.Length < 88)
                {
                    var padded = new short[88];
                    if (personData != null) Array.Copy(personData, padded, personData.Length);
                    personData = padded;
                }
                var id = Neighbors.GetFreeID();
                Neighbors.AddNeighbor(new Neighbour()
                {
                    NeighbourID = id,
                    GUID = (uint)obj.GUID,
                    Name = Path.GetFileName(obj.Resource.Name).ToLowerInvariant().Replace(".iff", ""),
                    PersonData = personData,
                    PersonMode = 9,
                    Relationships = new Dictionary<int, List<short>>()
                });
            }
        }

        public void LoadCharacters(bool clearLast)
        {
            int nextSim;
            HashSet<uint> people;
            var characters = ReadCharacters(UserPath, out nextSim, out people);
            ApplyCharacters(characters, people, nextSim, clearLast);
        }

        private static IffFile ReadNeighborhoodIff(string path)
        {
            try { return new IffFile(path); }
            catch (Exception error) when (error.GetType() == typeof(Exception) && error.Message == "Invalid iff file!")
            {
                // Normalize the reader's specific format error without hiding programming errors.
                throw new InvalidDataException("Invalid neighborhood IFF: " + path, error);
            }
        }

        private List<GameObjectReference> ReadCharacters(string userPath, out int nextSim, out HashSet<uint> people)
        {
            var objs = (TS1ObjectProvider)ContentManager.WorldObjects;
            nextSim = 0;
            people = new HashSet<uint>();
            if (objs.Entries == null) return null;
            var result = new List<GameObjectReference>();
            var path = Path.Combine(userPath, "Characters/");
            var files = Directory.EnumerateFiles(path);
            foreach (var filename in files)
            {
                if (!Path.GetExtension(filename).Equals(".iff", StringComparison.OrdinalIgnoreCase)) continue;
                if (PendingCharacterFiles.Contains(Path.GetFullPath(filename))) continue;

                int userID;
                var name = Path.GetFileName(filename);
                if (name.Length > 8 && int.TryParse(name.Substring(4, 5), out userID) && userID >= nextSim)
                {
                    nextSim = userID + 1;
                }

                var file = ReadNeighborhoodIff(filename);
                file.MarkThrowaway();

                var objects = file.List<OBJD>();
                if (objects != null)
                {
                    foreach (var obj in objects)
                    {
                        result.Add(new GameObjectReference(objs)
                        {
                            FileName = filename,
                            ID = obj.GUID,
                            Name = obj.ChunkLabel,
                            Source = GameObjectSource.User,
                            Group = (short)obj.MasterID,
                            SubIndex = obj.SubIndex
                        });
                        if (obj.ObjectType == OBJDType.Person) people.Add(obj.GUID);
                    }
                }
            }
            return result;
        }

        private void DiscardPendingCharacterFiles()
        {
            foreach (var pending in PendingCharacterFiles.ToArray())
            {
                if (File.Exists(pending)) File.Delete(pending);
                PendingCharacterFiles.Remove(pending);
            }
        }

        private void ApplyCharacters(List<GameObjectReference> characters, HashSet<uint> people, int nextSim, bool clearLast)
        {
            if (characters == null) return;
            var objs = (TS1ObjectProvider)ContentManager.WorldObjects;
            if (clearLast) objs.InvalidateUserObjects();
            foreach (var entry in characters) objs.Entries[entry.ID] = entry;
            foreach (var guid in people) objs.PersonGUIDs.Add(guid);
            NextSim = nextSim;
        }

        public void SaveNewNeighbour(GameObject obj)
        {
            SaveNewNeighbours(new[] { obj }, null);
        }

        // CAS commits its complete family with its characters. Runtime NPCs
        // retain the existing policy: NBRS stays in memory until neighborhood Save.
        public void SaveNewNeighbours(IList<GameObject> characters, IList<Neighbour> neighbors,
            FAMI family = null, FAMs familyName = null, bool saveNeighborhood = false)
        {
            if (characters == null || characters.Count == 0) throw new ArgumentException("No new characters supplied.", nameof(characters));
            if (NextSim < 0 || NextSim > 99999) throw new InvalidDataException("Character filename ID is outside the supported five-digit range.");
            var objs = (TS1ObjectProvider)ContentManager.WorldObjects;
            lock (objs.Entries)
            {
                var guids = new HashSet<uint>();
                var paths = new List<string>();
                var files = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase);
                var newFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int next = NextSim;
                foreach (var obj in characters)
                {
                    if (obj?.OBJ == null || obj.Resource?.MainIff == null)
                        throw new InvalidDataException("New character resource is incomplete.");
                    var guid = obj.OBJ.GUID;
                    if (guid == 0 || !guids.Add(guid) || objs.Entries.ContainsKey(guid)
                        || Neighbors.NeighbourByID.Values.Any(x => x.GUID == guid))
                        throw new InvalidDataException("New character GUID already exists or is invalid: " + guid);
                    if (!(obj.Resource.MainIff.List<OBJD>()?.Contains(obj.OBJ) ?? false))
                        throw new InvalidDataException("Character OBJD does not belong to its resource.");

                    string path;
                    do
                    {
                        if (next > 99999) throw new InvalidDataException("Character filename IDs are exhausted.");
                        path = OwnedSavePath(Path.Combine(UserPath, "Characters", "User" + next.ToString("D5") + ".iff"));
                        next++;
                    } while (File.Exists(path) || Directory.Exists(path) || newFiles.Contains(path));
                    paths.Add(path);
                    files.Add(path, obj.Resource.MainIff);
                    newFiles.Add(path);
                }

                if (neighbors != null)
                {
                    var ids = new HashSet<short>();
                    foreach (var neighbor in neighbors)
                    {
                        if (neighbor == null || !guids.Contains(neighbor.GUID) || neighbor.NeighbourID <= 0
                            || !ids.Add(neighbor.NeighbourID) || Neighbors.NeighbourByID.ContainsKey(neighbor.NeighbourID)
                            || (neighbor.PersonMode > 0 && (neighbor.PersonData == null || neighbor.PersonData.Length < 88)))
                            throw new InvalidDataException("New neighbor registration is invalid or collides with existing data.");
                    }
                    if (neighbors.Count != characters.Count || neighbors.Select(x => x.GUID).Distinct().Count() != guids.Count)
                        throw new InvalidDataException("New character and neighbor registrations do not match.");
                }
                if ((family == null) != (familyName == null)) throw new InvalidDataException("Family name and data must be supplied together.");
                if (family != null && (!saveNeighborhood || neighbors == null || family.ChunkID != familyName.ChunkID
                    || MainResource.Get<FAMI>(family.ChunkID) != null || MainResource.Get<FAMs>(family.ChunkID) != null
                    || family.FamilyGUIDs.Length != guids.Count || !guids.SetEquals(family.FamilyGUIDs)))
                    throw new InvalidDataException("New family data is inconsistent or already registered.");

                var oldEntries = Neighbors.Entries;
                var oldByID = Neighbors.NeighbourByID;
                var oldByGUID = Neighbors.DefaultNeighbourByGUID;
                var oldIndices = oldEntries.Select(x => x.RuntimeIndex).ToArray();
                var oldNames = neighbors?.Select(x => x.Name).ToArray();
                bool familyAdded = false;
                bool nameAdded = false;
                try
                {
                    if (neighbors != null)
                    {
                        Neighbors.Entries = new List<Neighbour>(oldEntries);
                        Neighbors.NeighbourByID = new Dictionary<short, Neighbour>(oldByID);
                        Neighbors.DefaultNeighbourByGUID = new Dictionary<uint, short>(oldByGUID);
                        foreach (var neighbor in neighbors)
                        {
                            var index = characters.ToList().FindIndex(x => x.OBJ.GUID == neighbor.GUID);
                            neighbor.Name = Path.GetFileNameWithoutExtension(paths[index]);
                            Neighbors.AddNeighbor(neighbor);
                        }
                    }
                    if (family != null)
                    {
                        MainResource.AddChunk(family);
                        familyAdded = true;
                        MainResource.AddChunk(familyName);
                        nameAdded = true;
                    }
                    if (saveNeighborhood)
                        foreach (var file in NeighborhoodSaveFiles(true)) files.Add(file.Key, file.Value);

                    TS1SaveTransaction.CommitCreation(files, newFiles);
                }
                catch
                {
                    Neighbors.Entries = oldEntries;
                    Neighbors.NeighbourByID = oldByID;
                    Neighbors.DefaultNeighbourByGUID = oldByGUID;
                    for (int i = 0; i < oldEntries.Count; i++) oldEntries[i].RuntimeIndex = oldIndices[i];
                    if (neighbors != null)
                        for (int i = 0; i < neighbors.Count; i++) neighbors[i].Name = oldNames[i];
                    if (nameAdded) MainResource.RemoveChunk(familyName);
                    if (familyAdded) MainResource.RemoveChunk(family);
                    throw;
                }

                for (int i = 0; i < characters.Count; i++) objs.RegisterNewUserObject(characters[i], paths[i]);
                NextSim = next;
                if (family != null) FamilyForHouse[(short)family.HouseNumber] = family;
                if (saveNeighborhood)
                {
                    DirtyAvatars.Clear();
                    PendingCharacterFiles.Clear();
                }
                else if (neighbors != null)
                {
                    foreach (var path in paths) PendingCharacterFiles.Add(path);
                }
            }
        }

        /// <summary>
        /// Dayframe (SPEC-GROW-01 G6): replaces the character of an existing GUID (a pet rebuilt as a human adult) in memory and marks
        /// it dirty, so the next neighbourhood save overwrites its character file. The file of a user character is reused; a GUID
        /// that does not come from a user file (or whose file lies outside the user data) gets the next free <c>UserNNNNN.iff</c>.
        /// <paramref name="build"/> receives the user number of the file and returns the new character; its OBJD must keep the GUID.
        /// <paramref name="undo"/> puts the previous character back (used when the rebuild fails afterwards).
        /// </summary>
        public GameObject ReplaceCharacter(uint guid, Func<int, GameObject> build, out Action undo)
        {
            var objs = (TS1ObjectProvider)ContentManager.WorldObjects;
            lock (objs.Entries)
            {
                string path = null;
                int userID = -1;
                int next = NextSim;
                if (objs.Entries.TryGetValue(guid, out var entry) && entry.Source == GameObjectSource.User && !string.IsNullOrEmpty(entry.FileName))
                {
                    try { OwnedSavePath(entry.FileName); path = entry.FileName; } catch (InvalidDataException) { path = null; }
                    var name = Path.GetFileName(entry.FileName);
                    if (path != null && !(name.Length > 8 && int.TryParse(name.Substring(4, 5), out userID))) userID = NextSim;
                }
                if (path == null)
                {
                    do
                    {
                        if (next > 99999) throw new InvalidDataException("Character filename IDs are exhausted.");
                        userID = next;
                        path = OwnedSavePath(Path.Combine(UserPath, "Characters", "User" + next.ToString("D5") + ".iff"));
                        next++;
                    } while (File.Exists(path) || Directory.Exists(path));
                }

                var character = build(userID);
                if (character?.OBJ == null || character.Resource?.MainIff == null || character.OBJ.GUID != guid
                    || !(character.Resource.MainIff.List<OBJD>()?.Contains(character.OBJ) ?? false))
                    throw new InvalidDataException("Replacement character resource is invalid.");

                var restore = objs.ReplaceUserObject(character, path);
                var oldNextSim = NextSim;
                var wasDirty = DirtyAvatars.Contains(guid);
                NextSim = Math.Max(NextSim, next);
                DirtyAvatars.Add(guid);
                undo = () =>
                {
                    lock (objs.Entries)
                    {
                        restore();
                        NextSim = oldNextSim;
                        if (!wasDirty) DirtyAvatars.Remove(guid);
                    }
                };
                return character;
            }
        }

        public Neighbour GetNeighborByID(short ID)
        {
            Neighbour result = null;
            Neighbors.NeighbourByID.TryGetValue(ID, out result);
            return result;
        }

        public FAMI GetFamilyForHouse(short ID)
        {
            FAMI result = null;
            FamilyForHouse.TryGetValue(ID, out result);
            return result;
        }

        public int GetMagicoinsForNeighbor(short ID)
        {
            return GetInventoryByNID(ID)?.FirstOrDefault(x => x.GUID == 0x99E81BEC)?.Count ?? 0;
        }

        public int GetMagicoinsForFamily(FAMI family)
        {
            if (family == null) return 0;
            return family.FamilyGUIDs.Select(x => GetMagicoinsForNeighbor(GetNeighborIDForGUID(x) ?? -1)).Sum();
        }

        public void MoveOut(short houseID)
        {
            // DF-SAVE-07: memory changes only when the disk commit succeeds. On a failed commit the house number and the
            // FamilyForHouse entry are put back, so a later successful save cannot persist a half-applied eviction.
            var old = GetFamilyForHouse(houseID);
            var oldHouseNumber = old?.HouseNumber ?? 0;
            var hadEntry = FamilyForHouse.TryGetValue(houseID, out var oldEntry);
            if (old != null) old.HouseNumber = 0;
            FamilyForHouse.Remove(houseID);
            try
            {
                SaveNeighbourhood(false);
            }
            catch
            {
                if (old != null) old.HouseNumber = oldHouseNumber;
                if (hadEntry) FamilyForHouse[houseID] = oldEntry;
                throw;
            }
        }

        /// <summary>
        /// Dayframe (DF-UI-07 C1): deletes a houseless family from the CAS family bin, removing its FAMI/FAMs chunks, its
        /// NBRS entries, incoming relationship links and saved inventories in one Neighborhood.iff transaction, then unregisters
        /// and deletes its user character files. On a save failure memory is restored intact.
        /// </summary>
        public bool DeleteFamily(ushort familyId)
        {
            if (MainResource == null || Neighbors == null) return false;
            // Reject system/townie/NPC families (FAMI #0 and #2000+ all carry HouseNumber == 0).
            if (familyId == 0 || familyId >= 2000) return false;
            var family = MainResource.Get<FAMI>(familyId);
            if (family == null || family.HouseNumber != 0 || family.FamilyNumber < 0) return false;
            var fams = MainResource.Get<FAMs>(familyId);
            var memberGuids = new HashSet<uint>(family.FamilyGUIDs ?? new uint[0]);

            var objs = ContentManager?.WorldObjects as TS1ObjectProvider;
            var charFiles = new List<string>();
            if (objs != null)
            {
                lock (objs.Entries)
                {
                    foreach (var guid in memberGuids)
                    {
                        if (objs.Entries.TryGetValue(guid, out var entry) && entry.Source == GameObjectSource.User && !string.IsNullOrEmpty(entry.FileName))
                        {
                            try
                            {
                                var owned = OwnedSavePath(entry.FileName);
                                if (!charFiles.Contains(owned, StringComparer.OrdinalIgnoreCase)) charFiles.Add(owned);
                            }
                            catch (InvalidDataException) { }
                        }
                    }
                }
            }

            var removedNids = new HashSet<short>();
            foreach (var n in Neighbors.Entries)
            {
                if (n != null && n.Unknown1 > 0 && memberGuids.Contains(n.GUID)) removedNids.Add(n.NeighbourID);
            }

            var oldEntries = Neighbors.Entries;
            var oldByID = Neighbors.NeighbourByID;
            var oldByGUID = Neighbors.DefaultNeighbourByGUID;
            var oldIndices = oldEntries.Select(x => x.RuntimeIndex).ToArray();
            var removedRels = new List<Tuple<Neighbour, int, List<short>>>();
            var removedInv = new Dictionary<short, List<InventoryItem>>();
            var hadZeroHouse = FamilyForHouse.TryGetValue(0, out var oldZeroFamily) && ReferenceEquals(oldZeroFamily, family);

            try
            {
                MainResource.RemoveChunk(family);
                if (fams != null) MainResource.RemoveChunk(fams);
                if (hadZeroHouse) FamilyForHouse.Remove(0);

                var newEntries = oldEntries.Where(n => n == null || n.Unknown1 <= 0 || !memberGuids.Contains(n.GUID)).ToList();
                var newByID = new Dictionary<short, Neighbour>();
                var newByGUID = new Dictionary<uint, short>();
                for (int i = 0; i < newEntries.Count; i++)
                {
                    var n = newEntries[i];
                    if (n == null) continue;
                    n.RuntimeIndex = i;
                    if (n.Unknown1 > 0)
                    {
                        newByID[n.NeighbourID] = n;
                        newByGUID[n.GUID] = n.NeighbourID;
                        if (n.Relationships != null && removedNids.Count > 0)
                        {
                            foreach (var nid in removedNids)
                            {
                                if (n.Relationships.TryGetValue(nid, out var rel))
                                {
                                    removedRels.Add(Tuple.Create(n, (int)nid, rel));
                                    n.Relationships.Remove(nid);
                                }
                            }
                        }
                    }
                }
                Neighbors.Entries = newEntries;
                Neighbors.NeighbourByID = newByID;
                Neighbors.DefaultNeighbourByGUID = newByGUID;

                if (Neighborhood?.InventoryByID != null)
                {
                    foreach (var nid in removedNids)
                    {
                        if (Neighborhood.InventoryByID.TryGetValue(nid, out var inv))
                        {
                            removedInv[nid] = inv;
                            Neighborhood.InventoryByID.Remove(nid);
                        }
                    }
                }

                SaveNeighbourhood(false);
            }
            catch
            {
                MainResource.AddChunk(family);
                if (fams != null) MainResource.AddChunk(fams);
                if (hadZeroHouse) FamilyForHouse[0] = oldZeroFamily;
                Neighbors.Entries = oldEntries;
                Neighbors.NeighbourByID = oldByID;
                Neighbors.DefaultNeighbourByGUID = oldByGUID;
                for (int i = 0; i < oldEntries.Count; i++) oldEntries[i].RuntimeIndex = oldIndices[i];
                foreach (var r in removedRels) r.Item1.Relationships[r.Item2] = r.Item3;
                if (Neighborhood?.InventoryByID != null)
                {
                    foreach (var kv in removedInv) Neighborhood.InventoryByID[kv.Key] = kv.Value;
                }
                throw;
            }

            foreach (var guid in memberGuids) DirtyAvatars.Remove(guid);
            objs?.RemoveUserObjects(memberGuids);
            foreach (var file in charFiles)
            {
                try
                {
                    if (File.Exists(file)) File.Delete(file);
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    Console.Error.WriteLine("DeleteFamily retained character file " + file + ": " + error.Message);
                }
            }
            return true;
        }

        public short ToggleZone(short houseID)
        {
            short curZone = 0;
            if (!ZoningDictionary.TryGetValue(houseID, out curZone))
                curZone = (short)((houseID >= 81 && houseID <= 89) ? 2 : (houseID >= 90 && houseID <= 92) ? 0 : 1);
            short newZone = (short)(curZone > 0 ? 0 : 1);
            var zones = LotZoning?.Get<STR>(1);
            // DF-SAVE-07: without the zoning STR nothing can be committed, so memory stays as it is.
            if (zones == null) return curZone;
            var hadZone = ZoningDictionary.TryGetValue(houseID, out var oldZone);
            ZoningDictionary[houseID] = newZone;
            var changedRow = -1;
            string oldRowValue = null;
            var rowAdded = false;
            try
            {
                bool found = false;
                for (int i = 0; i < zones.Length; i++)
                {
                    // FORK-01j: rows that are not lots are left untouched and never matched.
                    if (!TS1LotZoning.TryReadInternalRow(zones, i, out var row)) continue;
                    if (row.Key == houseID)
                    {
                        oldRowValue = zones.GetStringEntry(i, STRLangCode.EnglishUS).Value;
                        changedRow = i;
                        zones.SetString(i, houseID + (newZone > 0 ? ", community" : ", residential"), STRLangCode.EnglishUS);
                        found = true;
                        break;
                    }
                }
                if (!found)
                {
                    rowAdded = true;
                    zones.InsertString(zones.Length, new STRItem { LanguageCode = 1, Value = houseID + (newZone > 0 ? ", community" : ", residential"), Comment = "" });
                }
                var files = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase)
                {
                    { OwnedSavePath(Path.Combine(UserPath, "LotZoning.iff")), LotZoning }
                };
                TS1SaveTransaction.Commit(files);
            }
            catch
            {
                // DF-SAVE-07: a failed commit leaves the dictionary and the STR row as they were before the toggle.
                if (hadZone) ZoningDictionary[houseID] = oldZone;
                else ZoningDictionary.Remove(houseID);
                if (rowAdded) zones.RemoveString(zones.Length - 1);
                else if (changedRow >= 0) zones.SetString(changedRow, oldRowValue, STRLangCode.EnglishUS);
                throw;
            }
            return newZone;
        }

        public bool BulldozeHouse(short houseID)
        {
            var houseFileName = "Houses/House" + houseID.ToString().PadLeft(2, '0') + ".iff";
            var templatePath = Path.Combine(Content.TS1HybridBasePath, "TemplateUserData", houseFileName);
            // FS-01: the lot is reset from bytes: the game's template, else the session's base copy of the same house.
            // Re-serializing a native lot fails (chunks without a writer), and stripping the FSOV from a Dayframe save
            // leaves a lot that cannot load, so neither is done.
            var clean = ReadCleanLotBytes(templatePath) ?? ReadCleanLotBytes(BaseCopyHousePath(houseID));
            if (clean == null)
            {
                Console.Error.WriteLine("Lot " + houseID + " was not bulldozed: no clean copy in " + templatePath + " or in the base copy.");
                return false;
            }
            SaveHouseBytes(houseID, clean);
            return true;
        }

        public string ExportLot(short houseID)
        {
            var exportDir = OwnedSavePath(Path.Combine(UserPath, "Export"));
            Directory.CreateDirectory(exportDir);
            var srcHouse = OwnedSavePath(GetHousePath(houseID));
            var destName = "House" + houseID.ToString().PadLeft(2, '0') + ".iff";
            var destPath = Path.Combine(exportDir, destName);
            if (File.Exists(srcHouse))
            {
                File.Copy(srcHouse, destPath, true);
            }
            var fam = GetFamilyForHouse(houseID);
            if (fam != null)
            {
                var famName = GetFamilyString(fam.ChunkID)?.GetString(0) ?? ("Fam" + fam.ChunkID);
                foreach (var c in Path.GetInvalidFileNameChars()) famName = famName.Replace(c, '_');
                var famDest = Path.Combine(exportDir, famName + "_" + fam.ChunkID + ".fam");
                File.Copy(srcHouse, famDest, true);
                return destName + " / " + Path.GetFileName(famDest);
            }
            return destName;
        }

        public void SetFamilyForHouse(short houseID, FAMI family, bool buy)
        {
            family.HouseNumber = houseID;
            if (buy)
            {
                family.Budget -= GetHouse(houseID)?.Get<SIMI>(1)?.PurchaseValue ?? 0;
            }
            FamilyForHouse[houseID] = family;
        }

        public FAMI GetFamily(ushort ID)
        {
            return MainResource.Get<FAMI>(ID);
        }

        public FAMs GetFamilyString(ushort ID)
        {
            return MainResource.Get<FAMs>(ID);
        }

        public short? GetNeighborIDForGUID(uint GUID)
        {
            short result = 0;
            if (Neighbors.DefaultNeighbourByGUID.TryGetValue(GUID, out result))
                return result;
            return null;
        }

        public List<InventoryItem> GetInventoryByNID(short ID)
        {
            List<InventoryItem> result = null;
            Neighborhood.InventoryByID.TryGetValue(ID, out result);
            return result;
        }

        public void SetInventoryForNID(short ID, List<InventoryItem> list)
        {
            Neighborhood.InventoryByID[ID] = list;
        }

        public short SetToNext(short current)
        {
            //short form: if we can find current, then we can get its entry index and add 1.
            var currentN = GetNeighborByID(current);
            if (currentN != null)
            {
                var id = currentN.RuntimeIndex + 1;
                return (short)((id == Neighbors.Entries.Count) ? -1 : Neighbors.Entries[id]?.NeighbourID ?? -1);
            }
            return (short)(Neighbors.Entries.FirstOrDefault(x => x.NeighbourID > current)?.NeighbourID ?? -1);
        }

        public short SetToNext(short current, uint guid)
        {
            IEnumerable<Neighbour> search = Neighbors.Entries;
            var firstNID = GetNeighborIDForGUID(guid);
            if (firstNID != null)
            {
                var firstN = GetNeighborByID(firstNID.Value);
                if (firstN != null)
                    search = search.Skip(firstN.RuntimeIndex);
            }
            return (short)(search.FirstOrDefault(x => x.NeighbourID > current && x.GUID == guid)?.NeighbourID ?? -1);
        }

        public void AvatarChanged(uint guid)
        {
            DirtyAvatars.Add(guid);
        }

        public bool SaveNeighbourhood(bool withSims)
        {
            var files = NeighborhoodSaveFiles(withSims);
            TS1SaveTransaction.Commit(files);
            if (withSims) DirtyAvatars.Clear();
            PendingCharacterFiles.Clear();
            return true;
        }

        public bool SaveHouse(int houseID, IffFile file)
        {
            var files = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase);
            files.Add(OwnedSavePath(GetHousePath(houseID)), file);
            TS1SaveTransaction.Commit(files);
            return true;
        }

        private void SaveHouseBytes(int houseID, byte[] bytes)
        {
            var files = new Dictionary<string, SavePayload>(StringComparer.OrdinalIgnoreCase);
            files.Add(OwnedSavePath(GetHousePath(houseID)), new RawPayload(bytes));
            TS1SaveTransaction.Commit(files);
        }

        public bool SaveHouseAndNeighbourhood(int houseID, IffFile file)
        {
            var files = new Dictionary<string, SavePayload>(StringComparer.OrdinalIgnoreCase);
            files.Add(OwnedSavePath(GetHousePath(houseID)), new IffPayload(file));
            var restoredVacationLots = ReconcileVacationLotSaveState(houseID, file, files);
            foreach (var entry in NeighborhoodSaveFiles(true)) files.Add(entry.Key, new IffPayload(entry.Value));
            TS1SaveTransaction.Commit(files);
            // Released only once their clean copies are on disk: after a failed save the family still holds these
            // lots, so the retry restores them again.
            foreach (var vacLot in restoredVacationLots) FamilyForHouse.Remove(vacLot);
            DirtyAvatars.Clear();
            PendingCharacterFiles.Clear();
            return true;
        }

        private Dictionary<string, IffFile> NeighborhoodSaveFiles(bool withSims)
        {
            var files = new Dictionary<string, IffFile>(StringComparer.OrdinalIgnoreCase);
            if (withSims)
            {
                foreach (var guid in DirtyAvatars)
                {
                    var obj = ContentManager.WorldObjects.Get(guid);
                    if (obj == null) throw new InvalidDataException("Dirty character resource is unavailable: " + guid);
                    files[OwnedSavePath(obj.Resource.Name)] = obj.Resource.MainIff;
                }
            }
            files.Add(OwnedSavePath(Path.Combine(UserPath, "Neighborhood.iff")), MainResource);
            return files;
        }

        private string OwnedSavePath(string path)
        {
            var root = Path.GetFullPath(UserPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(path);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Save target is outside the current neighborhood: " + full);
            for (var entry = new FileInfo(full) as FileSystemInfo; entry != null;)
            {
                if (entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked save target is not supported: " + entry.FullName);
                entry = entry is FileInfo fileInfo ? fileInfo.Directory : ((DirectoryInfo)entry).Parent;
            }
            return full;
        }

        public IffFile GetHouse(int id)
        {
            return new IffFile(Path.Combine(UserPath, "Houses/House"+id.ToString().PadLeft(2, '0')+".iff"));
        }

        public string GetHousePath(int id)
        {
            return Path.Combine(UserPath, "Houses/House" + id.ToString().PadLeft(2, '0') + ".iff");
        }

        private static void PopulateVacationLotOccupants(string userPath, IffFile mainResource, Dictionary<short, FAMI> familyForHouse)
        {
            for (short vacLot = 40; vacLot <= 48; vacLot++)
            {
                var vacPath = Path.Combine(userPath, "Houses/House" + vacLot.ToString().PadLeft(2, '0') + ".iff");
                if (!File.Exists(vacPath)) continue;
                try
                {
                    var fullVacPath = Path.GetFullPath(vacPath);
                    var rawBytes = File.ReadAllBytes(fullVacPath);
                    var vacIff = new IffFile();
                    using (var ms = new MemoryStream(rawBytes, false))
                    {
                        vacIff.Read(ms);
                    }
                    if (TryExtractSavedFamilyFromHouse(vacIff, out ushort vacFamId, out _))
                    {
                        var vacFam = mainResource.Get<FAMI>(vacFamId);
                        if (vacFam != null) familyForHouse[vacLot] = vacFam;
                    }
                    else if ((vacIff.List<FSOV>()?.Count ?? 0) == 0)
                    {
                        CleanVacationLotTemplates[fullVacPath] = rawBytes;
                    }
                }
                catch
                {
                }
            }
        }

        /// <returns>The other vacation lots of the active family that this save restores to a clean copy.</returns>
        private List<short> ReconcileVacationLotSaveState(int houseID, IffFile file, Dictionary<string, SavePayload> files)
        {
            bool hasSavedFam = TryExtractSavedFamilyFromHouse(file, out ushort savedFamId, out FAMI savedFami);
            var activeFam = hasSavedFam ? GetFamily(savedFamId) : GetFamilyForHouse((short)houseID);
            var restored = new List<short>();

            if (houseID >= 40 && houseID <= 48)
            {
                var fullHousePath = Path.GetFullPath(GetHousePath(houseID));
                if (!CleanVacationLotTemplates.ContainsKey(fullHousePath) && File.Exists(fullHousePath))
                {
                    // A vacation lot saved before holds an FSOV: it is simply not cached.
                    var existingBytes = ReadCleanLotBytes(fullHousePath, reportSaved: false);
                    if (existingBytes != null) CleanVacationLotTemplates[fullHousePath] = existingBytes;
                }

                if (activeFam != null && savedFami != null)
                {
                    activeFam.Budget = savedFami.Budget;
                    activeFam.ValueInArch = savedFami.ValueInArch;
                    activeFam.FamilyFriends = savedFami.FamilyFriends;
                    FamilyForHouse[(short)houseID] = activeFam;
                }
            }

            if (activeFam != null)
            {
                for (short vacLot = 40; vacLot <= 48; vacLot++)
                {
                    if (vacLot == houseID) continue;
                    if (FamilyForHouse.TryGetValue(vacLot, out var prevFam) && prevFam != null && prevFam.ChunkID == activeFam.ChunkID)
                    {
                        var vacSavePath = OwnedSavePath(GetHousePath(vacLot));
                        // FS-01: the lot is restored from bytes: the clean copy cached when it was read, else the session's
                        // base copy of the same house. Re-serializing a native lot fails (chunks without a writer), and an
                        // FSOV-stripped lot cannot load, so neither is ever written. With no clean copy the lot is left as
                        // saved, and the family keeps it.
                        if (!CleanVacationLotTemplates.TryGetValue(vacSavePath, out var cleanBytes))
                            cleanBytes = ReadCleanLotBytes(BaseCopyHousePath(vacLot));
                        if (cleanBytes != null)
                        {
                            files[vacSavePath] = new RawPayload(cleanBytes);
                            restored.Add(vacLot);
                        }
                        else
                        {
                            Console.Error.WriteLine("Vacation lot " + vacLot + " was left as saved: no clean copy in memory or at "
                                + (BaseCopyHousePath(vacLot) ?? "<no base copy>") + ".");
                        }
                    }
                }
            }
            return restored;
        }

        /// <summary>
        /// The bytes of a lot file that holds no Dayframe save (no FSOV chunk), exactly as read; null when the file is
        /// missing, cannot be read, or holds a Dayframe save.
        /// </summary>
        private static byte[] ReadCleanLotBytes(string path, bool reportSaved = true)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            try
            {
                var bytes = File.ReadAllBytes(path);
                var iff = new IffFile();
                using (var ms = new MemoryStream(bytes, false))
                {
                    iff.Read(ms);
                }
                if ((iff.List<FSOV>()?.Count ?? 0) == 0) return bytes;
                if (reportSaved) Console.Error.WriteLine("Not a clean lot (it holds a Dayframe save): " + path);
            }
            catch (Exception error) when (!TS1SaveTransaction.IsFatal(error))
            {
                Console.Error.WriteLine("Lot file could not be read as a clean copy: " + path + ": " + error.Message);
            }
            return null;
        }

        /// <summary>The session's base copy of a house of the current neighbourhood: TS1BasePath/UserDataN/Houses/HouseNN.iff.</summary>
        private string BaseCopyHousePath(int houseID)
        {
            var basePath = ContentManager?.TS1BasePath;
            if (string.IsNullOrEmpty(basePath)) return null;
            return Path.Combine(basePath, TS1NeighborhoodCatalog.FolderName(CurrentNeighborhoodID), "Houses",
                "House" + houseID.ToString().PadLeft(2, '0') + ".iff");
        }

        private static bool TryExtractSavedFamilyFromHouse(IffFile house, out ushort famId, out FAMI savedFami)
        {
            famId = 65535;
            savedFami = null;
            var fsov = house?.Get<FSOV>(1) ?? house?.List<FSOV>()?.FirstOrDefault();
            var raw = fsov?.Data;
            if (raw == null || raw.Length < 16) return false;

            byte[] data = raw;
            if (raw[0] == (byte)'F' && raw[1] == (byte)'S' && raw[2] == (byte)'O' && raw[3] == (byte)'v' && raw[8] != 0)
            {
                int compLen = BitConverter.ToInt32(raw, 9);
                if (compLen > 0 && 13 + compLen <= raw.Length)
                {
                    using (var compMs = new MemoryStream(raw, 13, compLen, false))
                    using (var gzip = new System.IO.Compression.GZipStream(compMs, System.IO.Compression.CompressionMode.Decompress))
                    using (var outMs = new MemoryStream())
                    {
                        gzip.CopyTo(outMs);
                        data = outMs.ToArray();
                    }
                }
            }

            for (int i = data.Length - 12; i >= 2; i--)
            {
                if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 0 && data[i + 3] == 0
                    && data[i + 4] == 9 && data[i + 5] == 0 && data[i + 6] == 0 && data[i + 7] == 0
                    && data[i + 8] == (byte)'I' && data[i + 9] == (byte)'M' && data[i + 10] == (byte)'A' && data[i + 11] == (byte)'F')
                {
                    ushort candidateId = BitConverter.ToUInt16(data, i - 2);
                    if (candidateId < 65535)
                    {
                        try
                        {
                            var fami = new FAMI { ChunkID = candidateId, ChunkLabel = "", ChunkType = "FAMI" };
                            using (var ms = new MemoryStream(data, i, data.Length - i, false))
                            {
                                fami.Read(null, ms);
                            }
                            famId = candidateId;
                            savedFami = fami;
                            return true;
                        }
                        catch
                        {
                        }
                    }
                }
            }
            return false;
        }

        public BMP GetHouseThumb(int id)
        {
            return GetHouse(id)?.Get<BMP>(512); //roof on
        }

        public short GetTATT(uint guid, int index)
        {
            short[] dat = null;
            if (TypeAttributes.TypeAttributesByGUID.TryGetValue(guid, out dat))
            {
                if (index >= dat.Length) return 0;
                else return dat[index];
            }
            return 0;
        }

        public Tuple<string, string> GetHouseNameDesc(int houseID)
        {
            STR res;
            if (houseID < 80) res = NeighbourhoodDesc.Get<STR>((ushort)(houseID + 2000));
            else if (houseID < 90) res = STDesc.Get<STR>((ushort)(houseID + 2000));
            else res = MTDesc.Get<STR>((ushort)(houseID + 2000));

            if (res == null) return new Tuple<string, string>("", "");
            else return new Tuple<string, string>(res.GetString(0, STR.DisplayLangCode), res.GetString(1, STR.DisplayLangCode));
        }

        public void SetTATT(uint guid, int index, short value)
        {
            short[] dat = null;
            if (!TypeAttributes.TypeAttributesByGUID.TryGetValue(guid, out dat))
            {
                var obj = ContentManager.WorldObjects.Get(guid);
                if (obj == null) return;
                dat = new short[32];
                TypeAttributes.TypeAttributesByGUID[guid] = dat;
            }
            if (index >= dat.Length) return;
            else dat[index] = value;
        }
    }

    public class TS1GameState
    {
        public FAMI ActiveFamily;
        public uint DowntownSimGUID;
        public short LotTransitInfo;
    }
}

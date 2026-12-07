using FSO.Common.Utils;
using FSO.Content.Framework;
using FSO.Content.Interfaces;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FSO.Content.TS1
{
    public class TS1ObjectProvider : AbstractObjectProvider, IObjectCatalog
    {
        private TS1SubProvider<IffFile> GameObjects;
        private static List<ObjectCatalogItem>[] ItemsByCategory;
        private static Dictionary<uint, ObjectCatalogItem> ItemsByGUID;
        public HashSet<uint> PersonGUIDs = new HashSet<uint>();

        public TS1ObjectProvider(Content contentManager, TS1Provider provider) : base(contentManager)
        {
            GameObjects = new TS1SubProvider<IffFile>(provider, ".iff");
        }

        public void Init()
        {
            GameObjects.Init();

            Entries = new Dictionary<ulong, GameObjectReference>();
            Cache = new TimedReferenceCache<ulong, GameObject>();

            ItemsByGUID = new Dictionary<uint, ObjectCatalogItem>();
            ItemsByCategory = new List<ObjectCatalogItem>[30];
            for (int i = 0; i < 30; i++) ItemsByCategory[i] = new List<ObjectCatalogItem>();

            var lotLoadGlobals = new Dictionary<ulong, GameObjectReference>();
            var allIffs = GameObjects.ListGeneric();
            foreach (var iff in allIffs)
            {
                var file = (IffFile)iff.GetThrowawayGeneric();
                var source = GameObjectSource.Far;
                string filename = Path.GetFileName(iff.ToString().Replace('\\', '/'));
                if (iff is FileContentReference<object>)
                {
                    //if we're in downloads, remember the real filename and set as standalone
                    //for easy editing in volcanic (not patching)
                    var fileIff = iff as FileContentReference<object>;
                    if (fileIff.Filename.Contains("Downloads"))
                    {
                        filename = fileIff.Filename;
                        source = GameObjectSource.Standalone;
                    }
                }
                file.MarkThrowaway();
                var objects = file.List<OBJD>();
                var slots = file.List<SLOT>();
                if (objects != null)
                {
                    foreach (var obj in objects)
                    {
                        Entries[obj.GUID] = new GameObjectReference(this)
                        {
                            FileName = filename,
                            ID = obj.GUID,
                            Name = obj.ChunkLabel,
                            Source = source,
                            Group = (short)obj.MasterID,
                            SubIndex = obj.SubIndex,
                            GlobalSimObject = obj.Global == 1 && obj.ObjectType != OBJDType.GiftToken
                        };
                        if (obj.ObjectType == OBJDType.Person) PersonGUIDs.Add(obj.GUID);
                        if (obj.Global != 0 && (obj.ObjectType == OBJDType.SimType || obj.ObjectType == OBJDType.GiftToken))
                            lotLoadGlobals[obj.GUID] = Entries[obj.GUID];
                        else
                            lotLoadGlobals.Remove(obj.GUID);

                        //does this object appear in the catalog?
                        if ((obj.FunctionFlags > 0 || obj.BuildModeType > 0) && obj.Disabled == 0 && 
                            (obj.IsMultiTile || obj.NumGraphics > 0) && (obj.MasterID == 0 || obj.SubIndex == -1))
                        {
                            //todo: more than one of these set? no normal game objects do this
                            //todo: room sort
                            var cat = (sbyte)Math.Log(obj.FunctionFlags, 2);
                            if (obj.FunctionFlags == 0) cat = (sbyte)(obj.BuildModeType+7);
                            var item = new ObjectCatalogItem()
                            {
                                Category = (sbyte)(cat), //0-7 buy categories. 8-15 build mode categories
                                RoomSort = (byte)obj.RoomFlags,
                                GUID = obj.GUID,
                                DisableLevel = 0,
                                Price = obj.Price,
                                Name = obj.ChunkLabel,

                                Subsort = (byte)obj.FunctionSubsort,
                                CommunitySort = (byte)obj.CommunitySubsort,
                                DowntownSort = (byte)obj.DTSubsort,
                                MagictownSort = (byte)obj.MTSubsort,
                                StudiotownSort = (byte)obj.STSubsort,
                                VacationSort = (byte)obj.VacationSubsort
                            };
                            ItemsByCategory[item.Category].Add(item);
                            ItemsByGUID[item.GUID] = item;
                        }
                    }
                }
            }

            var globalSims = Entries.Values.Where(x => x.GlobalSimObject);
            ControllerObjects.Clear();
            ControllerObjects.AddRange(globalSims);
            LotLoadGlobals.Clear();
            LotLoadGlobals.AddRange(lotLoadGlobals.Values.OrderBy(x => x.ID));

            ContentManager.Neighborhood.LoadCharacters(false);
        }

        public void RegisterNewUserObject(GameObject obj, string filename)
        {
            var guid = obj.OBJ.GUID;
            GameObject oldObject;
            GameObjectResource oldResource;
            Cache.TryRemove(guid, out oldObject);
            ProcessedFiles.TryRemove(filename, out oldResource);
            Entries.Add(guid, new GameObjectReference(this)
            {
                FileName = filename,
                ID = guid,
                Name = obj.OBJ.ChunkLabel,
                Source = GameObjectSource.User,
                Group = (short)obj.OBJ.MasterID,
                SubIndex = obj.OBJ.SubIndex
            });
            if (obj.OBJ.ObjectType == OBJDType.Person) PersonGUIDs.Add(guid);
            obj.GUID = guid;
            obj.Resource.Name = filename;
            obj.Resource.MainIff.RuntimeInfo.Path = filename;
            obj.Resource.MainIff.RuntimeInfo.State = IffRuntimeState.Standalone;
            obj.Resource.MainIff.SetFilename(Path.GetFileName(filename));
        }

        // Dayframe (SPEC-GROW-01 G6): user characters replaced in memory (a pet rebuilt as a human adult). They are held strongly
        // until the next discard: the caches only keep weak references, and a collected replacement would be re-read from the old
        // file on disk before it is saved.
        private readonly Dictionary<uint, GameObject> ReplacedUserObjects = new Dictionary<uint, GameObject>();

        /// <summary>
        /// Dayframe (SPEC-GROW-01 G6): installs <paramref name="obj"/> as the definition of its GUID, stored in <paramref name="filename"/>.
        /// The entry, the GUID cache and the file cache all point to the new object, so the next <c>Get</c> returns the new OBJD and
        /// IFF. Returns the action that puts the previous entry, object and files back.
        /// </summary>
        public Action ReplaceUserObject(GameObject obj, string filename)
        {
            var guid = (uint)obj.OBJ.GUID;
            lock (Entries)
            {
                var oldObject = Get(guid);
                Entries.TryGetValue(guid, out var oldEntry);
                var oldFile = oldEntry?.FileName;
                var oldFileResource = oldFile == null ? null : oldObject?.Resource;
                var wasPerson = PersonGUIDs.Contains(guid);
                ReplacedUserObjects.TryGetValue(guid, out var oldPinned);

                Cache.TryRemove(guid, out _);
                ProcessedFiles.TryRemove(filename, out _);
                Entries[guid] = new GameObjectReference(this)
                {
                    FileName = filename,
                    ID = guid,
                    Name = obj.OBJ.ChunkLabel,
                    Source = GameObjectSource.User,
                    Group = (short)obj.OBJ.MasterID,
                    SubIndex = obj.OBJ.SubIndex
                };
                obj.GUID = guid;
                obj.Resource.Name = filename;
                obj.Resource.MainIff.RuntimeInfo.Path = filename;
                obj.Resource.MainIff.RuntimeInfo.State = IffRuntimeState.Standalone;
                obj.Resource.MainIff.SetFilename(Path.GetFileName(filename));
                ProcessedFiles.GetOrAdd(filename, _ => obj.Resource);
                Cache.GetOrAdd(guid, _ => obj);
                if (obj.OBJ.ObjectType == OBJDType.Person) PersonGUIDs.Add(guid);
                ReplacedUserObjects[guid] = obj;

                return () =>
                {
                    lock (Entries)
                    {
                        Cache.TryRemove(guid, out _);
                        ProcessedFiles.TryRemove(filename, out _);
                        if (oldEntry != null) Entries[guid] = oldEntry; else Entries.Remove(guid);
                        if (oldFile != null && oldFileResource != null)
                        {
                            ProcessedFiles.TryRemove(oldFile, out _);
                            ProcessedFiles.GetOrAdd(oldFile, _ => oldFileResource);
                        }
                        if (oldObject != null) Cache.GetOrAdd(guid, _ => oldObject);
                        if (!wasPerson) PersonGUIDs.Remove(guid);
                        if (oldPinned != null) ReplacedUserObjects[guid] = oldPinned; else ReplacedUserObjects.Remove(guid);
                    }
                };
            }
        }

        public void InvalidateUserObjects()
        {
            ReplacedUserObjects.Clear();
            // Removing only the GUID cache can leave a live, modified IFF in
            // ProcessedFiles. Discard must work while old VM references exist.
            var users = Entries.Values.Where(x => x.Source == GameObjectSource.User).ToArray();
            foreach (var entry in users)
            {
                RemoveObject((uint)entry.ID);
                PersonGUIDs.Remove((uint)entry.ID);
            }
            foreach (var filename in users.Select(x => x.FileName).Distinct())
            {
                GameObjectResource removed;
                ProcessedFiles.TryRemove(filename, out removed);
            }
        }

        /// <summary>
        /// Dayframe (DF-UI-07): removes specific user character definitions from the object provider after a CAS family deletion.
        /// </summary>
        public void RemoveUserObjects(IEnumerable<uint> guids)
        {
            if (guids == null) return;
            lock (Entries)
            {
                foreach (var guid in guids)
                {
                    ReplacedUserObjects.Remove(guid);
                    if (Entries.TryGetValue(guid, out var entry) && entry.Source == GameObjectSource.User)
                    {
                        var file = entry.FileName;
                        RemoveObject(guid);
                        PersonGUIDs.Remove(guid);
                        if (!string.IsNullOrEmpty(file) && !Entries.Values.Any(e => string.Equals(e.FileName, file, StringComparison.OrdinalIgnoreCase)))
                        {
                            GameObjectResource removed;
                            ProcessedFiles.TryRemove(file, out removed);
                        }
                    }
                }
            }
        }

        protected override Func<string, GameObjectResource> GenerateResource(GameObjectReference reference)
        {
            return (fname) =>
            {
                /** Better set this up! **/
                IffFile iff = null;

                if (reference.Source == GameObjectSource.Far)
                {
                    iff = GameObjects.Get(reference.FileName.ToLower());
                    iff.InitHash();
                    if (iff != null) iff.RuntimeInfo.Path = reference.FileName;
                }
                else
                {
                    //unused
                    iff = new IffFile(reference.FileName, reference.Source == GameObjectSource.User);
                    iff.InitHash();
                    iff.RuntimeInfo.Path = reference.FileName;
                    iff.RuntimeInfo.State = IffRuntimeState.Standalone;
                }

                if (iff != null)
                {
                    if (iff != null && iff.RuntimeInfo.State == IffRuntimeState.PIFFPatch)
                    {
                        //OBJDs may have changed due to patch. Remove all file references
                        ResetFile(iff);
                    }
                    iff.RuntimeInfo.UseCase = IffUseCase.Object;
                }

                return new GameObjectResource(iff, null, null, reference.FileName, ContentManager);
            };
        }

        public List<ObjectCatalogItem> All()
        {
            var result = new List<ObjectCatalogItem>();
            foreach (var cat in ItemsByCategory)
            {
                result.AddRange(cat);
            }
            return result;
        }

        public List<ObjectCatalogItem> GetItemsByCategory(sbyte category)
        {
            return ItemsByCategory[category];
        }

        public ObjectCatalogItem? GetItemByGUID(uint guid)
        {
            ObjectCatalogItem item;
            if (ItemsByGUID.TryGetValue(guid, out item))
                return item;
            else return null;
        }

        public List<uint> GetUntradableGUIDs()
        {
            return new List<uint>();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Files.Utils;
using FSO.Common.Utils;

namespace FSO.Files.Formats.IFF
{
    /// <summary>
    /// Interchange File Format (IFF) is a chunk-based file format for binary resource data 
    /// intended to promote a common model for store and use by an executable.
    /// </summary>
    public class IffFile : IFileInfoUtilizer, ITimedCachable
    {
        /// <summary>
        /// Set to true to force the game to retain a copy of all chunk data at time of loading (used to generate piffs)
        /// Should really only be set when the user wants to use the IDE, as it uses a lot more memory.
        /// </summary>
        public static bool RETAIN_CHUNK_DATA = false;
        public static bool TargetTS1 = false;
        public bool TSBO = false;
        public bool RetainChunkData = RETAIN_CHUNK_DATA;
        public object CachedJITModule; //for JIT and AOT modes
        public uint ExecutableHash; //hash of BHAV and BCON chunks

        public string Filename;

        public static Dictionary<string, Type> CHUNK_TYPES = new Dictionary<string, Type>()
        {
            {"STR#", typeof(STR)},
            {"CTSS", typeof(CTSS)},
            {"PALT", typeof(PALT)},
            {"OBJD", typeof(OBJD)},
            {"DGRP", typeof(DGRP)},
            {"SPR#", typeof(SPR)},
            {"SPR2", typeof(SPR2)},
            {"BHAV", typeof(BHAV)},
            {"TPRP", typeof(TPRP)},
            {"SLOT", typeof(SLOT)},
            {"GLOB", typeof(GLOB)},
            {"BCON", typeof(BCON)},
            {"TTAB", typeof(TTAB)},
            {"OBJf", typeof(OBJf)},
            {"TTAs", typeof(TTAs)},
            {"FWAV", typeof(FWAV)},
            {"BMP_", typeof(BMP)},
            {"PIFF", typeof(PIFF) },
            {"TRCN", typeof(TRCN) },

            {"objt", typeof(OBJT) },
            {"Arry", typeof(ARRY) },
            {"ObjM", typeof(OBJM) },
            {"WALm", typeof(WALm) },
            {"FLRm", typeof(FLRm) },
            {"CARR", typeof(CARR) },

            {"NBRS", typeof(NBRS) },
            {"FAMI", typeof(FAMI) },
            {"NGBH", typeof(NGBH) },
            {"FAMs", typeof(FAMs) },
            {"THMB", typeof(THMB) },
            {"SIMI", typeof(SIMI) },
            {"TATT", typeof(TATT) },
            {"HOUS", typeof(HOUS) },
            {"uChr", typeof(UCHR) },
            {"EXPi", typeof(EXPI) },
            //todo: FAMh (family motives ("family house"?)) field encoded.

            {"TREE", typeof(TREE) },
            {"FCNS", typeof(FCNS) },

            {"FSOR", typeof(FSOR) },
            {"FSOM", typeof(FSOM) },
            {"MTEX", typeof(MTEX) },
            {"FSOV", typeof(FSOV) },
            {"PNG_", typeof(PNG) }
        };

        public IffRuntimeInfo RuntimeInfo = new IffRuntimeInfo();
        private Dictionary<Type, Dictionary<ushort, object>> ByChunkId = new Dictionary<Type, Dictionary<ushort, object>>();
        private Dictionary<Type, List<object>> ByChunkType = new Dictionary<Type, List<object>>();
        // Chunks in file order (read order, then added order). Write follows it; ListAll does not.
        private List<IffChunk> Order = new List<IffChunk>();
        public List<IffChunk> RemovedOriginal = new List<IffChunk>();
        public PIFF CurrentPIFF;

        /// <summary>
        /// Constructs a new IFF instance.
        /// </summary>
        public IffFile()
        {
            ByChunkId = new Dictionary<Type, Dictionary<ushort, object>>();
            ByChunkType = new Dictionary<Type, List<object>>();
        }

        /// <summary>
        /// Constructs an IFF instance from a filepath.
        /// </summary>
        /// <param name="filepath">Path to the IFF.</param>
        public IffFile(string filepath) : this()
        {
            using (var stream = File.Open(filepath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                this.Read(stream);
                SetFilename(Path.GetFileName(filepath));
            }
        }

        /// <summary>
        /// Constructs an IFF instance from a filepath.
        /// </summary>
        /// <param name="filepath">Path to the IFF.</param>
        public IffFile(string filepath, bool retainData) : this()
        {
            RetainChunkData = retainData;
            using (var stream = File.Open(filepath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                this.Read(stream);
                SetFilename(Path.GetFileName(filepath));
            }
        }


        private bool WasReferenced = true;
        ~IffFile()
        {
            if (WasReferenced)
            {
                TimedReferenceController.KeepAlive(this, KeepAliveType.DEREFERENCED);
                WasReferenced = false;
                GC.ReRegisterForFinalize(this);
            } else
            {
                var all = SilentListAll();
                foreach (var chunk in all)
                {
                    chunk?.Dispose();
                }
            }
        }
        public void Rereferenced(bool saved)
        {
            WasReferenced = saved;
        }

        public void MarkThrowaway()
        {
            WasReferenced = false;
        }

        /// <summary>
        /// Reads an IFF from a stream.
        /// </summary>
        /// <param name="stream">The stream to read from.</param>
        public void Read(Stream stream)
        {

            using (var io = IoBuffer.FromStream(stream, ByteOrder.BIG_ENDIAN))
            {
                var identifier = io.ReadCString(60, false).Replace("\0", "");
                if (identifier != "IFF FILE 2.5:TYPE FOLLOWED BY SIZE JAMIE DOORNBOS & MAXIS 1")
                {
                    if (identifier != "IFF FILE 2.0:TYPE FOLLOWED BY SIZE JAMIE DOORNBOS & MAXIS 1") //house11.iff, seems to read fine
                        throw new Exception("Invalid iff file!");
                }

                var rsmpOffset = io.ReadUInt32();
                
                while (io.HasBytes(2))
                {
                    var newChunk = AddChunk(stream, io, true);
                }
            }
        }

        public void InitHash()
        {
            if (ExecutableHash != 0) return;
            if (ByChunkType.ContainsKey(typeof(BHAV)))
            {
                IEnumerable<object> executableTypes = ByChunkType[typeof(BHAV)];
                if (ByChunkType.ContainsKey(typeof(BCON))) executableTypes = executableTypes.Concat(ByChunkType[typeof(BCON)]);
                var hash = new xxHashSharp.xxHash();
                hash.Init();
                foreach (IffChunk chunk in executableTypes)
                {
                    hash.Update(chunk.ChunkData ?? chunk.OriginalData, chunk.ChunkData.Length);
                }
                ExecutableHash = hash.Digest();
            }
        }

        public IffChunk AddChunk(Stream stream, IoBuffer io, bool add)
        {
            var chunkType = io.ReadCString(4);
            var chunkSize = io.ReadUInt32();
            var chunkID = io.ReadUInt16();
            var chunkFlags = io.ReadUInt16();
            var chunkLabel = io.ReadCString(64).TrimEnd('\0');
            var chunkDataSize = chunkSize - 76;

            /** Do we understand this chunk type? **/
            if (!CHUNK_TYPES.ContainsKey(chunkType))
            {
                // rsmp is rebuilt from scratch on write (offset 0), so a copied map would carry stale offsets.
                // A header declaring less than its own 76 bytes is corrupt. Both are skipped, as before.
                if (chunkType == "rsmp" || chunkSize < 76)
                {
                    /** Skip it! **/
                    io.Skip(Math.Min(chunkDataSize, stream.Length - stream.Position - 1)); //if the chunk is invalid, it will likely provide a chunk size beyond the limits of the file. (walls2.iff)
                    return null;
                }

                // Any other unknown type (FAMh, XXXX, ...) is kept as raw bytes, so a save writes it back unchanged.
                // A size beyond the end of the file is cut to what is there.
                var available = Math.Max(0, stream.Length - stream.Position);
                var raw = new RawChunk();
                raw.ChunkID = chunkID;
                raw.OriginalID = chunkID;
                raw.ChunkFlags = chunkFlags;
                raw.ChunkLabel = chunkLabel;
                raw.ChunkType = chunkType;
                raw.ChunkData = io.ReadBytes((int)Math.Min(chunkDataSize, available));

                if (RetainChunkData)
                {
                    raw.OriginalLabel = chunkLabel;
                    raw.OriginalData = raw.ChunkData;
                }

                if (add)
                {
                    raw.ChunkParent = this;
                    if (!ByChunkType.ContainsKey(typeof(RawChunk)))
                    {
                        ByChunkType.Add(typeof(RawChunk), new List<object>());
                    }
                    // Not indexed by id: two different FourCCs may share an id (FAMh #0 and XXXX #0).
                    ByChunkType[typeof(RawChunk)].Add(raw);
                    Order.Add(raw);
                }
                return raw;
            }
            else
            {
                Type chunkClass = CHUNK_TYPES[chunkType];
                IffChunk newChunk = (IffChunk)Activator.CreateInstance(chunkClass);
                newChunk.ChunkID = chunkID;
                newChunk.OriginalID = chunkID;
                newChunk.ChunkFlags = chunkFlags;
                newChunk.ChunkLabel = chunkLabel;
                newChunk.ChunkType = chunkType;
                newChunk.ChunkData = io.ReadBytes(chunkDataSize);
                
                if (RetainChunkData)
                {
                    newChunk.OriginalLabel = chunkLabel;
                    newChunk.OriginalData = newChunk.ChunkData;
                }

                if (add)
                {
                    newChunk.ChunkParent = this;

                    if (!ByChunkType.ContainsKey(chunkClass))
                    {
                        ByChunkType.Add(chunkClass, new List<object>());
                    }
                    if (!ByChunkId.ContainsKey(chunkClass))
                    {
                        ByChunkId.Add(chunkClass, new Dictionary<ushort, object>());
                    }

                    ByChunkType[chunkClass].Add(newChunk);
                    if (!ByChunkId[chunkClass].ContainsKey(chunkID)) ByChunkId[chunkClass].Add(chunkID, newChunk);
                    Order.Add(newChunk);
                }
                return newChunk;
            }
        }

        public void Write(Stream stream)
        {
            using (var io = IoWriter.FromStream(stream, ByteOrder.BIG_ENDIAN))
            {
                io.WriteCString("IFF FILE 2.5:TYPE FOLLOWED BY SIZE\0 JAMIE DOORNBOS & MAXIS 1", 60);
                io.WriteUInt32(0); //todo: resource map offset

                // File order: chunks as they were read or added. Anything indexed but missing from Order goes last.
                var present = new HashSet<IffChunk>(SilentListAll());
                var seen = new HashSet<IffChunk>();
                var chunks = new List<IffChunk>();
                foreach (var c in Order)
                {
                    if (present.Contains(c) && seen.Add(c)) chunks.Add(prepare<IffChunk>(c));
                }
                foreach (var c in SilentListAll())
                {
                    if (seen.Add(c)) chunks.Add(prepare<IffChunk>(c));
                }
                foreach (var c in chunks)
                {
                    WriteChunk(io, c);
                }
            }
        }

        public void WriteChunk(IoWriter io, IffChunk c)
        {
            var typeString = CHUNK_TYPES.FirstOrDefault(x => x.Value == c.GetType()).Key;
            var chunkType = (typeString == null) ? c.ChunkType : typeString;

            byte[] data;
            using (var cstr = new MemoryStream())
            {
                if (c.Write(this, cstr)) data = cstr.ToArray();
                else data = c.OriginalData;
            }
            // A chunk type without a writer can only be copied from the bytes it was read with, which are kept only when
            // RetainChunkData is set. Without them nothing correct can be written: name the chunk, and fail before any
            // of its bytes reach the stream.
            if (data == null)
                throw new InvalidDataException($"No serializer and no original bytes for {chunkType} #{c.ChunkID}");

            io.WriteCString(chunkType, 4);

            //todo: exporting PIFF as IFF SHOULD NOT DO THIS
            c.OriginalData = data; //if we revert, it is to the last save.
            c.RuntimeInfo = ChunkRuntimeState.Normal;

            io.WriteUInt32((uint)data.Length + 76);
            io.WriteUInt16(c.ChunkID);
            if (c.ChunkFlags == 0) c.ChunkFlags = 0x10;
            io.WriteUInt16(c.ChunkFlags);
            io.WriteCString(c.ChunkLabel, 64);
            io.WriteBytes(data);
        }

        private T prepare<T>(object input)
        {
            IffChunk chunk = (IffChunk)input;
            if (chunk.ChunkProcessed != true)
            {
                lock (chunk)
                {
                    if (chunk.ChunkProcessed != true)
                    {
                        using (var stream = new MemoryStream(chunk.ChunkData))
                        {
                            chunk.Read(this, stream);
                            chunk.ChunkData = null;
                            chunk.ChunkProcessed = true;
                        }
                    }
                }
            }
            return (T)input;
        }

        /// <summary>
        /// Get a chunk by its type and ID
        /// </summary>
        /// <typeparam name="T">Type of the chunk.</typeparam>
        /// <param name="id">ID of the chunk.</param>
        /// <returns>A chunk.</returns>
        public T Get<T>(ushort id){
            Type typeofT = typeof(T);
            if (ByChunkId.ContainsKey(typeofT))
            {
                var lookup = ByChunkId[typeofT];
                if (lookup.ContainsKey(id))
                {
                    return prepare<T>(lookup[id]);
                }
            }
            return default(T);
        }

        public List<IffChunk> ListAll()
        {
            var result = new List<IffChunk>();
            foreach (var type in ByChunkType.Values)
            {
                foreach (var chunk in type)
                {
                    result.Add(this.prepare<IffChunk>(chunk));
                }
            }
            return result;
        }

        public List<IffChunk> SilentListAll()
        {
            var result = new List<IffChunk>();
            if (ByChunkType == null) return result;
            foreach (var type in ByChunkType.Values)
            {
                if (type == null) continue;
                foreach (var chunk in type)
                {
                    if (chunk is IffChunk iffChunk) result.Add(iffChunk);
                }
            }
            return result;
        }
        
        /// <summary>
        /// List all chunks of a certain type
        /// </summary>
        /// <typeparam name="T">The type of the chunks to list.</typeparam>
        /// <returns>A list of chunks of the type.</returns>
        public List<T> List<T>()
        {
            Type typeofT = typeof(T);

            if (ByChunkType.ContainsKey(typeofT))
            {
                var result = new List<T>();
                foreach (var item in ByChunkType[typeofT])
                {
                    result.Add(this.prepare<T>(item));
                }
                return result;
            }

            return null;
        }

        public void RemoveChunk(IffChunk chunk)
        {
            var type = chunk.GetType();
            if (!(chunk is RawChunk)) ByChunkId[type].Remove(chunk.ChunkID);
            ByChunkType[type].Remove(chunk);
            Order.Remove(chunk);
        }

        public void FullRemoveChunk(IffChunk chunk)
        {
            //register this chunk as one that has been hard removed
            if (!chunk.AddedByPatch) RemovedOriginal.Add(chunk);
            RemoveChunk(chunk);
        }

        public void AddChunk(IffChunk chunk)
        {
            var type = chunk.GetType();
            chunk.ChunkParent = this;

            if (!ByChunkType.ContainsKey(type))
            {
                ByChunkType.Add(type, new List<object>());
            }
            // Raw chunks are not indexed by id: two different FourCCs may share an id.
            if (!(chunk is RawChunk))
            {
                if (!ByChunkId.ContainsKey(type))
                {
                    ByChunkId.Add(type, new Dictionary<ushort, object>());
                }

                ByChunkId[type].Add(chunk.ChunkID, chunk);
            }
            ByChunkType[type].Add(chunk);
            Order.Add(chunk);
        }

        public void MoveAndSwap(IffChunk chunk, ushort targID)
        {
            if (chunk.ChunkID == targID) return;
            var type = chunk.GetType();
            object targ = null;
            if (ByChunkId.ContainsKey(type))
            {
                ByChunkId[type].TryGetValue(targID, out targ);
            }

            IffChunk tChunk = (IffChunk)targ;
            var slot = Order.IndexOf(chunk);
            var tSlot = (tChunk != null) ? Order.IndexOf(tChunk) : -1;

            if (tChunk != null) RemoveChunk(tChunk);
            var oldID = chunk.ChunkID;
            RemoveChunk(chunk);
            chunk.ChunkID = targID;
            AddChunk(chunk);
            if (tChunk != null)
            {
                tChunk.ChunkID = oldID;
                AddChunk(tChunk);
            }

            // Both chunks keep their place in the file: restore the lower slot first so the higher one lands right.
            if (tSlot >= 0 && tSlot < slot)
            {
                RestoreSlot(tChunk, tSlot);
                RestoreSlot(chunk, slot);
            }
            else
            {
                RestoreSlot(chunk, slot);
                if (tSlot >= 0) RestoreSlot(tChunk, tSlot);
            }
        }

        private void RestoreSlot(IffChunk chunk, int slot)
        {
            if (slot < 0 || !Order.Remove(chunk)) return;
            Order.Insert(Math.Min(slot, Order.Count), chunk);
        }

        public void Revert()
        {
            //revert all iffs and rerun patches

            var toRemove = new List<IffChunk>();
            foreach (var chunk in SilentListAll())
            {
                if (chunk.AddedByPatch) chunk.ChunkParent.RemoveChunk(chunk);
                else
                {
                    if (chunk.OriginalData != null)
                    { 
                        //revert if we have a state to revert to. for new chunks this is not really possible.
                        chunk.ChunkData = chunk.OriginalData;
                        chunk.ChunkParent.MoveAndSwap(chunk, chunk.OriginalID);
                        chunk.Dispose();
                        chunk.ChunkProcessed = false;
                    }
                }
            }

            //add back removed chunks
            foreach (var chunk in RemovedOriginal)
            {
                chunk.ChunkParent.AddChunk(chunk);
            }
            RemovedOriginal.Clear();

            //rerun patches
            foreach (var piff in RuntimeInfo.Patches)
            {
                Patch(piff);
            }

            foreach (var type in ByChunkType.Values)
            {
                foreach (IffChunk chunk in type)
                {
                    prepare<IffChunk>(chunk);
                }
            }
        }

        public void Revert<T>(T chunk) where T : IffChunk
        {
            chunk.RuntimeInfo = ChunkRuntimeState.Normal;
            if (RuntimeInfo.State != IffRuntimeState.Standalone && chunk.AddedByPatch)
            {
                //added by piff. 
                foreach (var piff in RuntimeInfo.Patches)
                {
                    var oldC = piff.Get<T>(chunk.ChunkID);
                    if (oldC != null)
                    {
                        chunk.ChunkData = oldC.OriginalData;
                        chunk.Dispose();
                        chunk.ChunkProcessed = false;
                        chunk.RuntimeInfo = ChunkRuntimeState.Patched;
                        prepare<T>(chunk);
                    }
                }
            }
            else
            {
                chunk.ChunkData = chunk.OriginalData;
                foreach (var piffFile in RuntimeInfo.Patches)
                {
                    var piff = piffFile.List<PIFF>()[0];
                    foreach (var e in piff.Entries)
                    { 
                        var type = CHUNK_TYPES[e.Type];
                        if (!(type.IsAssignableFrom(chunk.GetType())) || e.ChunkID != chunk.ChunkID) continue;
                        if (chunk.RuntimeInfo == ChunkRuntimeState.Patched) continue;

                        chunk.ChunkData = e.Apply(chunk.ChunkData);
                        chunk.RuntimeInfo = ChunkRuntimeState.Patched;
                    }
                }
                chunk.ChunkProcessed = false;
                chunk.Dispose();
                prepare<T>(chunk);
            }
        }

        public void Patch(IffFile piffFile)
        {
            if (RuntimeInfo.State == IffRuntimeState.ReadOnly) RuntimeInfo.State = IffRuntimeState.PIFFPatch;
            var piff = piffFile.List<PIFF>()[0];
            CurrentPIFF = piff;

            //patch existing chunks using the PIFF chunk
            //also delete chunks marked for deletion

            var moveChunks = new List<IffChunk>();
            var newIDs = new List<ushort>();

            foreach (var e in piff.Entries)
            {
                var type = CHUNK_TYPES[e.Type];

                Dictionary<ushort, object> chunks = null;
                ByChunkId.TryGetValue(type, out chunks);
                if (chunks == null) continue;
                object objC = null;
                chunks.TryGetValue(e.ChunkID, out objC);
                if (objC == null) continue;

                var chunk = (IffChunk)objC;
                if (e.EntryType == PIFFEntryType.Remove)
                {
                    FullRemoveChunk(chunk); //removed by PIFF
                }
                else if(e.EntryType == PIFFEntryType.Patch)
                {
                    chunk.ChunkData = e.Apply(chunk.ChunkData ?? chunk.OriginalData);
                    chunk.ChunkProcessed = false;
                    if (e.ChunkLabel != "") chunk.ChunkLabel = e.ChunkLabel;
                    chunk.RuntimeInfo = ChunkRuntimeState.Patched;

                    if (e.ChunkID != e.NewChunkID)
                    {
                        moveChunks.Add(chunk);
                        newIDs.Add(e.NewChunkID);
                    }
                }
            }

            for (int i=0; i<moveChunks.Count; i++)
                MoveAndSwap(moveChunks[i], newIDs[i]);

            //add chunks present in the piff to the original file
            foreach (var typeG in piffFile.ByChunkType)
            {
                if (typeG.Key == typeof(PIFF)) continue;
                if (typeG.Key == typeof(RawChunk)) continue; //unknown chunk types in a patch file were never applied
                foreach (var res in typeG.Value)
                {
                    var chunk = (IffChunk)res;
                    chunk.AddedByPatch = true;
                    if (!ByChunkId.ContainsKey(chunk.GetType()) || !ByChunkId[chunk.GetType()].ContainsKey(chunk.ChunkID)) this.AddChunk(chunk);
                }
            }
        }

        public void SetFilename(string filename)
        {
            Filename = filename;
            var piffs = PIFFRegistry.GetPIFFs(filename);
            RuntimeInfo.Patches.Clear();
            if (piffs != null)
            {
                //apply patches
                foreach (var piff in piffs)
                {
                    Patch(piff);
                    if (RetainChunkData) RuntimeInfo.Patches.Add(piff);
                }
            }
        }
    }
}

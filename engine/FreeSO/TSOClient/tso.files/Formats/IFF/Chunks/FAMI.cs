using FSO.Files.Utils;
using System.IO;

namespace FSO.Files.Formats.IFF.Chunks
{
    /// <summary>
    /// This class defines a single family in the neighbourhood, and various properties such as their 
    /// budget and house assignment. These can be modified using GenericTS1Calls, but are mainly
    /// defined within CAS.
    /// </summary>
    public class FAMI : IffChunk
    {
        public uint Version = 0x9;

        public int HouseNumber;
        //this is not a typical family number - it is unique between user created families, but -1 for townies.
        //i believe it is an alternate family UID that basically runs on an auto increment to obtain its value.
        //(in comparison with the ChunkID as family that is used ingame, which appears to fill spaces as they are left)
        public int FamilyNumber;
        public int Budget;
        public int ValueInArch;
        public int FamilyFriends;
        public int Unknown; //19, 17 or 1? could be flags, (1, 16, 2) ... 0 for townies. 24 for CAS created (new 16+8?)
                            //1: in house
                            //2: unknown, but is set sometimes
                            //4: unknown
                            //8: user created?
                            //16: in cas

        public uint[] FamilyGUIDs = new uint[] { };

        // Dayframe (SPEC-FAM-02 S1/S2): the two fields after the member list. Unknown13C is a version >= 8 int32 (original
        // field +0x13C, meaning unknown) and is kept as read. SpellWords are the six int16 spell words of version >= 9, the
        // Makin' Magic spells the family learned (controller attributes 0-5). SpellsLoaded is set only when a version >= 9
        // body was read; nothing else writes the words except the save merge and generic call 43 (VMTS1LotState).
        public int Unknown13C;
        public short[] SpellWords = new short[6];
        public bool SpellsLoaded;

        public uint[] RuntimeSubset = new uint[] { }; //the members of this family currently active. don't save!

        public void SelectWholeFamily()
        {
            RuntimeSubset = FamilyGUIDs;
        }

        public void SelectOneMember(uint guid)
        {
            RuntimeSubset = new uint[] { guid };
        }

        /// <summary>
        /// Reads a FAMI chunk from a stream.
        /// </summary>
        /// <param name="iff">An Iff instance.</param>
        /// <param name="stream">A Stream object holding a OBJf chunk.</param>
        public override void Read(IffFile iff, Stream stream)
        {
            using (var io = IoBuffer.FromStream(stream, ByteOrder.LITTLE_ENDIAN))
            {
                io.ReadUInt32(); //pad
                Version = io.ReadUInt32(); //0x9 for latest game
                string magic = io.ReadCString(4); //IMAF

                HouseNumber = io.ReadInt32();
                FamilyNumber = io.ReadInt32();
                Budget = io.ReadInt32();
                ValueInArch = io.ReadInt32();
                FamilyFriends = io.ReadInt32();
                Unknown = io.ReadInt32();
                FamilyGUIDs = new uint[io.ReadInt32()];
                for (int i=0; i<FamilyGUIDs.Length; i++)
                {
                    FamilyGUIDs[i] = io.ReadUInt32();
                }
                Unknown13C = 0;
                SpellWords = new short[6];
                SpellsLoaded = false;
                try
                {
                    // SPEC-FAM-02 S1/S2. Short or old chunks end early: whatever is missing stays 0 / not loaded.
                    if (Version >= 8)
                        Unknown13C = io.ReadInt32();
                    if (Version >= 9)
                    {
                        var words = new short[6];
                        for (int i = 0; i < 6; i++)
                            words[i] = io.ReadInt16();
                        SpellWords = words;
                        SpellsLoaded = true;
                    }
                } catch
                {
                    //for some reason FAMI "Default" only has 3 zeroes after it, but only if saved by base game.
                }
            }
        }

        public override bool Write(IffFile iff, Stream stream)
        {
            using (var io = IoWriter.FromStream(stream, ByteOrder.LITTLE_ENDIAN))
            {
                io.WriteInt32(0);
                io.WriteUInt32(9);
                io.WriteCString("IMAF", 4);
                io.WriteInt32(HouseNumber);
                io.WriteInt32(FamilyNumber);
                io.WriteInt32(Budget);
                io.WriteInt32(ValueInArch);
                io.WriteInt32(FamilyFriends);
                io.WriteInt32(Unknown);
                io.WriteInt32(FamilyGUIDs.Length);
                foreach (var guid in FamilyGUIDs)
                    io.WriteUInt32(guid);

                // SPEC-FAM-02 S1: version 9 always carries the int32 and the six spell words (16 bytes, as the former zeros).
                io.WriteInt32(Unknown13C);
                for (int i = 0; i < 6; i++)
                    io.WriteInt16((SpellWords != null && i < SpellWords.Length) ? SpellWords[i] : (short)0);
            }
            return true;
        }
    }
}
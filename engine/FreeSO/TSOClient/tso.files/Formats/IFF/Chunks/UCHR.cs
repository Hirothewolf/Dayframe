using FSO.Files.Utils;
using System.IO;

namespace FSO.Files.Formats.IFF.Chunks
{
    public class UCHR : STR
    {
    }

    public class EXPI : IffChunk
    {
        public int Version;
        public int Unknown1;
        public int Unknown2;
        public int Unknown3;
        public ushort[] MemberChunkIDs = new ushort[0];

        public override void Read(IffFile iff, Stream stream)
        {
            using (var io = IoBuffer.FromStream(stream, ByteOrder.LITTLE_ENDIAN))
            {
                if (!io.HasBytes(20)) return;
                Version = io.ReadInt32();
                Unknown1 = io.ReadInt32();
                Unknown2 = io.ReadInt32();
                Unknown3 = io.ReadInt32();
                int count = io.ReadInt32();
                if (count < 0 || count > 64) count = 0;
                MemberChunkIDs = new ushort[count];
                for (int i = 0; i < count && io.HasBytes(4); i++)
                {
                    MemberChunkIDs[i] = (ushort)io.ReadInt32();
                }
            }
        }
    }
}

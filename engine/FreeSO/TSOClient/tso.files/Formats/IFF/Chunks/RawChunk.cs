using System.IO;

namespace FSO.Files.Formats.IFF.Chunks
{
    /// <summary>
    /// A chunk whose type has no reader (such as FAMh or XXXX). Its bytes are kept unchanged, so a save writes the
    /// chunk back exactly as it was read instead of dropping it. The four-letter type stays in ChunkType.
    /// </summary>
    public class RawChunk : IffChunk
    {
        public byte[] Data = new byte[0];

        public override void Read(IffFile iff, Stream stream)
        {
            // IffFile drops ChunkData after Read, so the bytes must be copied here.
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                Data = ms.ToArray();
            }
        }

        public override bool Write(IffFile iff, Stream stream)
        {
            stream.Write(Data, 0, Data.Length);
            return true;
        }
    }
}
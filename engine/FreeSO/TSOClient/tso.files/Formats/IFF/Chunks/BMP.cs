using System.IO;
using Microsoft.Xna.Framework.Graphics;

namespace FSO.Files.Formats.IFF.Chunks
{
    /// <summary>
    /// This chunk type holds an image in BMP format.
    /// </summary>
    public class BMP : IffChunk
    {
        public byte[] data;

        /// <summary>
        /// Reads a BMP chunk from a stream.
        /// </summary>
        /// <param name="iff">An Iff instance.</param>
        /// <param name="stream">A Stream object holding a BMP chunk.</param>
        public override void Read(IffFile iff, Stream stream)
        {
            data = new byte[stream.Length];
            // CA2022: the chunk stream is always a MemoryStream over the retained chunk bytes positioned at 0, so the
            // full-length read cannot end early; ReadExactly documents that contract without changing behaviour.
            stream.ReadExactly(data, 0, data.Length);
        }

        public Texture2D GetTexture(GraphicsDevice device)
        {
            var tex = ImageLoader.FromStream(device, new MemoryStream(data));
            return tex;
            //return Texture2D.FromStream(device, new MemoryStream(data));
        }

        public override bool Write(IffFile iff, Stream stream)
        {
            stream.Write(data, 0, data.Length);
            return true;
        }
    }


}

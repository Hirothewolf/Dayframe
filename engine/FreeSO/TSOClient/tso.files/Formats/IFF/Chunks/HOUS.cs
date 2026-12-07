using FSO.Files.Utils;
using System.IO;

namespace FSO.Files.Formats.IFF.Chunks
{
    public class HOUS : IffChunk
    {
        public int Version;
        public int UnknownFlag;
        public int UnknownOne;
        public int UnknownNumber;
        public int UnknownNegative;
        public short CameraDir;
        public short UnknownOne2;
        public short UnknownFlag2;
        public uint GUID;
        public string RoofName;

        // Dayframe (SPEC-CAM-02 V1): named accessors for the saved camera view. The raw fields above keep their names.
        // Layout after the 12-byte header: int32 wall mode, int32 zoom, int32 scrollX, int32 scrollY,
        // int16 rotation (version >= 9), int16 floor (version >= 0x1D; 1 = ground when absent).
        public int SavedWallMode { get { return UnknownFlag; } }
        public int SavedZoom { get { return UnknownOne; } }
        public int SavedScrollX { get { return UnknownNumber; } }
        public int SavedScrollY { get { return UnknownNegative; } }
        public int SavedRotation { get { return Version >= 9 ? CameraDir : 0; } }
        public int SavedFloor { get { return Version >= 0x1D ? UnknownOne2 : 1; } }

        public override void Read(IffFile iff, Stream stream)
        {
            using (var io = IoBuffer.FromStream(stream, ByteOrder.LITTLE_ENDIAN))
            {
                var zero = io.ReadInt32();
                Version = io.ReadInt32();
                var suoh = io.ReadCString(4);
                UnknownFlag = io.ReadInt32();
                UnknownOne = io.ReadInt32();
                UnknownNumber = io.ReadInt32();
                UnknownNegative = io.ReadInt32();
                CameraDir = io.ReadInt16();
                UnknownOne2 = io.ReadInt16();
                UnknownFlag2 = io.ReadInt16();
                GUID = io.ReadUInt32();
                RoofName = io.ReadNullTerminatedString();
            }
        }
    }
}

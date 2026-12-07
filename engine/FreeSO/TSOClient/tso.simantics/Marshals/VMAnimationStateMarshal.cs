using FSO.SimAntics.NetPlay.Model;
using System.IO;

namespace FSO.SimAntics.Marshals
{
    public class VMAnimationStateMarshal : VMSerializable
    {
        public string Anim;
        public float CurrentFrame;
        public short[] EventQueue;
        public byte EventsRun;
        public bool EndReached;
        public bool PlayingBackwards;
        public float Speed;
        public float Weight;
        public bool Loop;
        public bool Interruptible; //version 41 (TS1 Animate Sim D4)
        public bool TS1Completed; //version 41 (TS1 Animate Sim D3)
        public bool TS1Mode03; //version 42 (batch6 SOCIAL-01 A1.1/Q2.1)
        public int Version = VMMarshal.LATEST_VERSION;
        //time property list is restored from anim

        public VMAnimationStateMarshal() { }
        public VMAnimationStateMarshal(BinaryReader reader)
        {
            Deserialize(reader);
        }
        public VMAnimationStateMarshal(BinaryReader reader, int version)
        {
            Version = version;
            Deserialize(reader);
        }
        public void Deserialize(BinaryReader reader)
        {
            Anim = reader.ReadString();
            CurrentFrame = reader.ReadSingle();
            var size = reader.ReadByte();
            EventQueue = new short[size];
            for (int i = 0; i < EventQueue.Length; i++) EventQueue[i] = reader.ReadInt16();
            EventsRun = reader.ReadByte();
            EndReached = reader.ReadBoolean();
            PlayingBackwards = reader.ReadBoolean();
            Speed = reader.ReadSingle();
            Weight = reader.ReadSingle();
            Loop = reader.ReadBoolean();
            if (Version >= VMMarshal.TS1_ANIM_POSTURE_VERSION)
            {
                Interruptible = reader.ReadBoolean();
                TS1Completed = reader.ReadBoolean();
            }
            if (Version >= VMMarshal.TS1_ANIM_ENGAGED_VERSION)
            {
                TS1Mode03 = reader.ReadBoolean();
            }
            else
            {
                TS1Mode03 = !Loop;
            }
        }

        public void SerializeInto(BinaryWriter writer)
        {
            writer.Write(Anim);
            writer.Write(CurrentFrame);
            writer.Write((byte)EventQueue.Length);
            foreach (var evt in EventQueue) writer.Write(evt);
            writer.Write(EventsRun);
            writer.Write(EndReached);
            writer.Write(PlayingBackwards);
            writer.Write(Speed);
            writer.Write(Weight);
            writer.Write(Loop);
            writer.Write(Interruptible);
            writer.Write(TS1Completed);
            writer.Write(TS1Mode03);
        }
    }
}

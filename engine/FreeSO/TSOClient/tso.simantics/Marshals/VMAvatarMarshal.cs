using FSO.SimAntics.Entities;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model;
using FSO.Vitaboy;
using System;
using System.IO;

namespace FSO.SimAntics.Marshals
{
    public class VMAvatarMarshal : VMEntityMarshal
    {
        public VMAnimationStateMarshal[] Animations;
        public VMAnimationStateMarshal CarryAnimationState; //NULLable
        public bool ManualCarryActive; //version 39 (older saves: derived on load, a looping carry state is a manual one)
        public bool SuppressCarryActive; //version 39
        public VMAnimationStateMarshal PostureAnimationState; //NULLable, version 41 (TS1 Animate Sim D3)
        public bool ManualPostureActive; //version 41
        public bool Bit80SlowClock; //version 41 (TS1 Animate Sim D5)
        public short LastPostureIdle = -1; //version 41
        public bool TS1AnimEngaged; //version 42 (batch6 SOCIAL-01 A1.5/A4/Q1.2, [SAnimator+0xa0])
        public int TS1AnimEventsRun; //version 42 (batch6 SOCIAL-01 A1.5/A4/Q1.2, [SAnimator+0xa4])

        public string Message = "";

        public int MessageTimeout;
        
        public VMMotiveChange[] MotiveChanges = new VMMotiveChange[16];
        public VMIMotiveDecay MotiveDecay;
        public short[] PersonData = new short[101];
        public short[] MotiveData = new short[16];
        public short HandObjectOld;
        public float RadianDirection;
        public int KillTimeout = -1; //version 2

        public VMAvatarDefaultSuits DefaultSuits;
        public VMAvatarDynamicSuits DynamicSuits;
        public VMAvatarDecoration Decoration;
        public string[] BoundAppearances;

        public VMOutfitReference BodyOutfit;
        public VMOutfitReference HeadOutfit;
        public AppearanceType SkinTone;

        public VMAvatarMarshal() { }
        public VMAvatarMarshal(int version, bool ts1) : base(version, ts1) { }

        public override void Deserialize(BinaryReader reader)
        {
            base.Deserialize(reader);

            var anims = reader.ReadInt32();
            Animations = new VMAnimationStateMarshal[anims];
            for (int i = 0; i < anims; i++) Animations[i] = new VMAnimationStateMarshal(reader, Version);

            var carry = reader.ReadBoolean();
            if (carry) CarryAnimationState = new VMAnimationStateMarshal(reader, Version);
            if (Version >= 39)
            {
                ManualCarryActive = reader.ReadBoolean();
                SuppressCarryActive = reader.ReadBoolean();
            }
            else ManualCarryActive = TS1 && CarryAnimationState != null && CarryAnimationState.Loop; //only Animate Sim mode 2 makes a looping carry state
            if (Version >= VMMarshal.TS1_ANIM_POSTURE_VERSION)
            {
                var posture = reader.ReadBoolean();
                if (posture) PostureAnimationState = new VMAnimationStateMarshal(reader, Version);
                ManualPostureActive = reader.ReadBoolean();
                Bit80SlowClock = reader.ReadBoolean();
                LastPostureIdle = reader.ReadInt16();
            }
            if (Version >= VMMarshal.TS1_ANIM_ENGAGED_VERSION)
            {
                TS1AnimEngaged = reader.ReadBoolean();
                TS1AnimEventsRun = reader.ReadInt32();
            }
            else if (TS1 && Animations != null && Animations.Length > 0)
            {
                // Fallback for saves <= v41 (batch6 SOCIAL-01 A4): derive engaged/events from primary track.
                var prim = Animations[0];
                TS1AnimEngaged = !prim.TS1Completed && !prim.Loop;
                TS1AnimEventsRun = prim.EventsRun;
            }

            Message = reader.ReadString();
            MessageTimeout = reader.ReadInt32();

            var motCs = reader.ReadInt32();
            MotiveChanges = new VMMotiveChange[motCs];
            for (int i = 0; i < motCs; i++)
            {
                MotiveChanges[i] = new VMMotiveChange();
                MotiveChanges[i].Deserialize(reader);
            }
            MotiveDecay = (TS1) ? (VMIMotiveDecay)new VMTS1MotiveDecay(Version) : new VMAvatarMotiveDecay();
            MotiveDecay.Deserialize(reader);

            var pdats = reader.ReadInt32();
            PersonData = new short[Math.Max(101,pdats)];
            for (int i = 0; i < pdats; i++) PersonData[i] = reader.ReadInt16();

            var mdats = reader.ReadInt32();
            MotiveData = new short[mdats];
            MotiveData = VMSerializableUtils.ReadArray<short>(reader, mdats);

            HandObjectOld = reader.ReadInt16();
            RadianDirection = reader.ReadSingle();

            if (Version > 1) KillTimeout = reader.ReadInt32();

            DefaultSuits = new VMAvatarDefaultSuits(reader);

            if(Version >= 15)
            {
                DynamicSuits = new VMAvatarDynamicSuits(reader);
                Decoration = new VMAvatarDecoration(reader);
            } else
            {
                DynamicSuits = new VMAvatarDynamicSuits(false);
                Decoration = new VMAvatarDecoration();
            }

            var aprs = reader.ReadInt32();
            BoundAppearances = new string[aprs];
            for (int i = 0; i < aprs; i++) BoundAppearances[i] = reader.ReadString();

            BodyOutfit = new VMOutfitReference(reader);
            HeadOutfit = new VMOutfitReference(reader);
            SkinTone = (AppearanceType)reader.ReadByte();
        }
        public override void SerializeInto(BinaryWriter writer)
        {
            base.SerializeInto(writer);

            writer.Write(Animations.Length);
            foreach (var item in Animations) { item.SerializeInto(writer); }

            writer.Write(CarryAnimationState != null);
            if (CarryAnimationState != null) CarryAnimationState.SerializeInto(writer);
            writer.Write(ManualCarryActive);
            writer.Write(SuppressCarryActive);
            writer.Write(PostureAnimationState != null);
            if (PostureAnimationState != null) PostureAnimationState.SerializeInto(writer);
            writer.Write(ManualPostureActive);
            writer.Write(Bit80SlowClock);
            writer.Write(LastPostureIdle);
            writer.Write(TS1AnimEngaged);
            writer.Write(TS1AnimEventsRun);

            writer.Write(Message);
            writer.Write(MessageTimeout);

            writer.Write(MotiveChanges.Length);
            foreach (var item in MotiveChanges) { item.SerializeInto(writer); }
            MotiveDecay.SerializeInto(writer);
            writer.Write(PersonData.Length);
            VMSerializableUtils.WriteArray(writer, PersonData);
            //foreach (var item in PersonData) { writer.Write(item); }
            writer.Write(MotiveData.Length);
            VMSerializableUtils.WriteArray(writer, MotiveData);
            //foreach (var item in MotiveData) { writer.Write(item); }
            writer.Write(HandObjectOld);
            writer.Write(RadianDirection);

            writer.Write(KillTimeout);

            DefaultSuits.SerializeInto(writer);
            DynamicSuits.SerializeInto(writer);
            Decoration.SerializeInto(writer);

            writer.Write(BoundAppearances.Length);
            foreach (var item in BoundAppearances) { writer.Write(item); }

            if (BodyOutfit == null) writer.Write((ulong)0);
            else BodyOutfit.SerializeInto(writer);
            if (HeadOutfit == null) writer.Write((ulong)0);
            else HeadOutfit.SerializeInto(writer);
            writer.Write((byte)SkinTone);
        }
    }
}

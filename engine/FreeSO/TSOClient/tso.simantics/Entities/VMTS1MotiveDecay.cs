using System;
using FSO.SimAntics.Model;
using System.IO;

namespace FSO.SimAntics.Entities
{
    public class VMTS1MotiveDecay : VMIMotiveDecay
    {
        /// <summary>Dayframe measurement aid (TS1 only, set by probes): avatar, deltaHunger, bladderFrac, clampedHunger.</summary>
        public static Action<VMAvatar, int, int, short> TS1MealTrace;
        public static float[] Constants = new float[]
        {
            180, //energy span 0
            16, //wake hours 1
            7, //wake hour 2
            0.01f, //energy drift 3
            0.3f, //hunger to bladder 4
            0.0021f, //hunger decrement ratio 5
            0.055f, //social decrement base 6
            0.000125f, //social decrement multiplier 7
            0.25f, //ent dec awake 8
            1f, //ent mult asleep 9
            0.17f, //hyg decrement awake 10
            0.08f, //hyg decrement asleep 11
            0.3f, //blad decrement awake 12
            0.15f, //blad decrement asleep 13
            0.4f, //comfort decrement active 14
            0.6f, //comfort decrement lazy 15
            0.5f, //comfort decrement 16
        };

        public static VMMotive[] DecrementMotives = new VMMotive[]
        {
            VMMotive.Hunger,
            VMMotive.Comfort,
            VMMotive.Hygiene,
            VMMotive.Bladder,
            VMMotive.Energy,
            VMMotive.Fun,
            VMMotive.Social
        };

        public short[] MotiveFractions = new short[7]; //in 1/1000ths
        public int LastMinute;
        public short LastHunger;
        public bool HasLastHunger;
        private readonly int Version = 40;

        public VMTS1MotiveDecay() { }
        public VMTS1MotiveDecay(int version) { Version = version; }

        public void Tick(VMAvatar avatar, VMContext context)
        {
            var roomScore = context.GetRoomScore(context.GetRoomAt(avatar.Position));
            avatar.SetMotiveData(VMMotive.Room, roomScore);
            var minutes = context.Clock.Minutes;
            if (minutes/2 == LastMinute || avatar.GetValue(VMStackObjectVariable.Hidden) > 0) return;
            var hours = context.Clock.Hours;
            LastMinute = minutes/2;
            // SPEC-MOTIVE-01 3.2: asleep means SleepState < 0 (any negative value).
            var sleeping = (avatar.GetMotiveData(VMMotive.SleepState) < 0);
            int moodSum = 0;

            // SPEC-MOTIVE-01 3.4 / B-MOT-1 1.2-1.6 (D4): compute deltaHunger before decaying Hunger.
            short preDecayHunger = avatar.GetMotiveData(VMMotive.Hunger);
            int deltaHunger = HasLastHunger ? preDecayHunger - LastHunger : 0;
            int bladderFrac = 0;

            for (int i = 0; i < 7; i++)
            {
                int frac = 0;
                var dm = DecrementMotives[i];
                // SPEC-MOTIVE-01 4.14/1.10: the decay runs on every motive, also while a motive delta fills it.
                var motive = avatar.GetMotiveData(dm);
                var r_Hunger = ToFixed1000(Constants[5]) * (100 + avatar.GetMotiveData(VMMotive.Hunger));
                switch (i)
                {
                    case 0:
                        frac = r_Hunger; break;
                    case 1:
                        // SPEC-MOTIVE-01 3.5: lazy + (active - lazy) x 0.001 x Active, linear in Active (0-1000).
                        var active = avatar.GetPersonData(VMPersonDataVariable.ActivePersonality);
                        frac = ToFixed1000(Constants[15])
                            + (ToFixed1000(Constants[14]) - ToFixed1000(Constants[15])) * active / 1000;
                        break;
                    case 2:
                        frac = ToFixed1000(Constants[sleeping ? 11 : 10]); break;
                    case 3:
                        // B-MOT-1 1.2-1.6 (D4): post-meal Bladder drop when Hunger rose since last decay step; no continuous hunger-linked Bladder decay.
                        frac = ToFixed1000(Constants[sleeping ? 13 : 12]);
                        if (deltaHunger > 0)
                            frac += ToFixed1000(deltaHunger * Constants[4]);
                        bladderFrac = frac;
                        break;
                    case 4:
                        // SPEC-MOTIVE-01 4.3/4.6/4.13: asleep (any SleepState < 0) gains span/(24 - wake hours) per hour,
                        // minus the energy drift while wake hour < hour < wake hour + wake hours. The decay never wakes a Sim.
                        if (sleeping)
                        {
                            frac = -(ToFixed1000(Constants[0]) / (30 * (24 - (int)Constants[1])));
                            if (hours > (int)Constants[2] && hours < (int)Constants[2] + (int)Constants[1])
                                frac += ToFixed1000(Constants[3]);
                        } else
                        {
                            frac = (ToFixed1000(Constants[0]) / (30 * (int)Constants[1]));
                        }
                        //energy span over wake hours. small energy drift applied if asleep during the day.
                       
                        break;
                    case 5:
                        frac = (sleeping)?0:ToFixed1000(Constants[8]);
                        break;
                    case 6:
                        // SPEC-MOTIVE-01 4.9: no Social decay while asleep.
                        frac = sleeping ? 0 : (ToFixed1000(Constants[6]) +
                            ToFixed1000(Constants[7]) * avatar.GetPersonData(VMPersonDataVariable.OutgoingPersonality));
                        break;
                }

                // int accumulator: the post-meal Bladder term (deltaHunger * 0.3 * 1000) can exceed the 16-bit fraction store.
                int fr = MotiveFractions[i] + frac;
                if (fr >= 1000)
                {
                    motive -= (short)(fr / 1000);
                    fr %= 1000;
                    if (motive < -100) motive = -100;
                    avatar.SetMotiveData(DecrementMotives[i], motive);
                }
                if (fr < 0)
                {
                    motive += (short)(1 - fr / 1000);
                    fr += (1 - fr / 1000) * 1000;
                    avatar.SetMotiveData(DecrementMotives[i], motive);
                }
                MotiveFractions[i] = (short)fr;
                moodSum += motive;
            }
            moodSum += roomScore;

            avatar.SetMotiveData(VMMotive.Mood, (short)(moodSum / 8));
            LastHunger = avatar.GetMotiveData(VMMotive.Hunger);
            HasLastHunger = true;
            TS1MealTrace?.Invoke(avatar, deltaHunger, bladderFrac, LastHunger);
        }

        public int ToFixed1000(float input)
        {
            return (int)(input * 1000);
        }

        public int FracMul(int input, int frac)
        {
            return (int)((long)input * frac) / 1000;
        }

        public void SerializeInto(BinaryWriter writer)
        {
            writer.Write(LastMinute);
            for (int i = 0; i < 7; i++)
                writer.Write(MotiveFractions[i]);
            writer.Write(LastHunger);
            writer.Write(HasLastHunger);
        }

        public void Deserialize(BinaryReader reader)
        {
            LastMinute = reader.ReadInt32();
            for (int i = 0; i < 7; i++)
                MotiveFractions[i] = reader.ReadInt16();
            if (Version >= 40)
            {
                LastHunger = reader.ReadInt16();
                HasLastHunger = reader.ReadBoolean();
            }
            else
            {
                HasLastHunger = false;
            }
        }
    }
}

using System.Collections.Generic;
using System.Linq;
using FSO.Vitaboy;
using FSO.SimAntics.Marshals;

namespace FSO.SimAntics.Model
{
    public class VMAnimationState {
        public Animation Anim;
        public float CurrentFrame;
        public List<short> EventQueue = new List<short>();
        public byte EventsRun; //total # of xevts fired during anim. up to short if anything uses more than 255.
        public bool EndReached;
        public bool PlayingBackwards;
        public float Speed = 1.0f;
        public float Weight = 1.0f; //For animation blending. All active animations should add up to 1 but won't break if it doesn't.
        public bool Loop = false;
        /// <summary>TS1 (ANIM-timing-posture D4): initialized from Prim 44 bit 0x08 and updated by "interruptable"/"interruptible" TimeProps.</summary>
        public bool Interruptible = false;
        /// <summary>TS1 (ANIM-timing-posture D3.7/D3.9): true after Mode 0/3 finished and left this primary track holding its end frame.</summary>
        public bool TS1Completed = false;
        /// <summary>TS1 (batch6 SOCIAL-01 A1.1/A2.1/Q2.1): true when this primary track was started by Animate Sim Mode 0/3 (not routing/idle). Saved (marshal version 42).</summary>
        public bool TS1Mode03 = false;
        public List<TimePropertyListItem> TimePropertyLists = new List<TimePropertyListItem>();

        public VMAnimationState(Animation animation, bool backwards)
        {
            Anim = animation;

            if (backwards)
            {
                PlayingBackwards = true;
                CurrentFrame = Anim.NumFrames;
            }

            GetTimeProps();
        }
        
        private void GetTimeProps()
        {
            var animation = Anim;
            foreach (var motion in animation.Motions)
            {
                if (motion.TimeProperties == null) { continue; }

                foreach (var tp in motion.TimeProperties)
                {
                    foreach (var item in tp.Items)
                    {
                        TimePropertyLists.Add(item);
                    }
                }
            }

            /** Sort time property lists by time **/
            //stable sort
            if (FSO.Content.Content.Get()?.TS1 == true)
            {
                //TS1 (SPEC A1.2, A1.3): entries with a time below 0 or above duration + 40 ms never fire; the rest are kept sorted by time.
                var maxMs = MaxEventMs;
                TimePropertyLists = TimePropertyLists.Where(x => x.ID >= 0 && x.ID <= maxMs).OrderBy(x => x.ID).ToList();
            }
            else TimePropertyLists.OrderBy(x => x.ID); //.Sort(new TimePropertyListItemSorter());
        }

        /// <summary>TS1 (SPEC A1.2): last millisecond at which a time property may fire, duration + 40 ms.</summary>
        public int MaxEventMs => (int)(Anim.NumFrames * 1000f / 30f + 40f);

        /// <summary>TS1 (SPEC A1.3): a looping animation fires its time properties again on every loop; the list is rebuilt when it wraps.</summary>
        public void ReloadTimeProps()
        {
            TimePropertyLists = new List<TimePropertyListItem>();
            GetTimeProps();
        }

        #region VM Marshalling Functions
        public VMAnimationStateMarshal Save()
        {
            return new VMAnimationStateMarshal
            {
                Anim = Anim.Name,
                CurrentFrame = CurrentFrame,
                EventQueue = EventQueue.ToArray(),
                EventsRun = EventsRun,
                EndReached = EndReached,
                PlayingBackwards = PlayingBackwards,
                Speed = Speed,
                Weight = Weight,
                Loop = Loop,
                Interruptible = Interruptible,
                TS1Completed = TS1Completed,
                TS1Mode03 = TS1Mode03
            };
        }

        public virtual void Load(VMAnimationStateMarshal input)
        {
            Anim = FSO.Content.Content.Get().AvatarAnimations.Get(input.Anim + ".anim");
            CurrentFrame = input.CurrentFrame;
            EventQueue = new List<short>(input.EventQueue);
            EventsRun = input.EventsRun;
            EndReached = input.EndReached;
            PlayingBackwards = input.PlayingBackwards;
            Speed = input.Speed;
            Weight = input.Weight;
            Loop = input.Loop;
            Interruptible = input.Interruptible;
            TS1Completed = input.TS1Completed;
            TS1Mode03 = input.TS1Mode03;
            GetTimeProps();

            var currentFrame = CurrentFrame;
            var currentTime = (currentFrame * 1000) / 30;
            var timeProps = TimePropertyLists;
            if (!PlayingBackwards)
            {
                for (var i = 0; i < timeProps.Count; i++)
                {
                    var tp = timeProps[i];
                    if (tp.ID > currentTime)
                    {
                        break;
                    }

                    timeProps.RemoveAt(0);
                    i--;
                }
            }
            else
            {
                for (var i = timeProps.Count - 1; i >= 0; i--)
                {
                    var tp = timeProps[i];
                    if (tp.ID < currentTime)
                    {
                        break;
                    }

                    timeProps.RemoveAt(timeProps.Count - 1);
                }
            }
        }

        public VMAnimationState(VMAnimationStateMarshal input)
        {
            Load(input);
        }
        #endregion
    }
}

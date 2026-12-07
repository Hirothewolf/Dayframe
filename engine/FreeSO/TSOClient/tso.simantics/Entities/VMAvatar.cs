using System;
using System.Collections.Generic;
using System.Linq;
using FSO.LotView.Components;
using FSO.Vitaboy;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FSO.SimAntics.Model;
using FSO.LotView.Model;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Common.Utils;
using FSO.SimAntics.Model.Routing;
using FSO.HIT;
using FSO.SimAntics.NetPlay.Model;
using System.IO;
using FSO.SimAntics.Marshals;
using FSO.SimAntics.Entities;
using FSO.SimAntics.Model.TS1Platform;
using FSO.SimAntics.Model.TSOPlatform;
using FSO.SimAntics.Model.Sound;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Primitives;
using FSO.SimAntics.Model.Platform;
using FSO.SimAntics.Model.TS1Platform;

namespace FSO.SimAntics
{
    public class VMAvatar : VMEntity
    {
        public static uint TEMPLATE_PERSON = 0x7FD96B54;

        public VMIAvatarState AvatarState;
        public SimAvatar Avatar;

        /** Animation vars **/

        public List<VMAnimationState> Animations;
        public VMAnimationState CurrentAnimationState
        {
            get
            {
                return (Animations == null || Animations.Count == 0) ? null : Animations[0];
            }
        }
        public VMAnimationState CarryAnimationState;
        /// <summary>TS1 (SPEC C-ANIM 8, 9): a manual carry animation (Animate Sim mode 2 with an animation) is playing; the automatic carry is left alone. Saved (marshal version 39).</summary>
        public bool ManualCarryActive;
        /// <summary>TS1 (SPEC C-ANIM 10, 12): Animate Sim mode 3 is running and suppresses the automatic carry. Saved (marshal version 39).</summary>
        public bool SuppressCarryActive;
        /// <summary>TS1 (ANIM-timing-posture D3): background/posture animation layer (+0x14, prio -10, looping). Saved (marshal version 41).</summary>
        public VMAnimationState PostureAnimationState;
        /// <summary>TS1 (ANIM-timing-posture D3.3): true when Mode 1 explicitly started PostureAnimationState. Saved (marshal version 41).</summary>
        public bool ManualPostureActive;
        /// <summary>TS1 (ANIM-timing-posture D5.5): shared bit 0x80 slow-clock flag ([SAnimator+0xa8]). Saved (marshal version 41).</summary>
        public bool Bit80SlowClock;
        /// <summary>TS1 (ANIM-timing-posture D3.8): last posture value for which automatic posture idle was started (-1 = none). Saved (marshal version 41).</summary>
        public short LastPostureIdle = -1;
        /// <summary>TS1 (batch6 SOCIAL-01 A1.1-A1.3, [SAnimator+0xa0]): true while a Mode 0/3 clip is engaged on this Sim.</summary>
        public bool TS1AnimEngaged;
        /// <summary>TS1 (batch6 SOCIAL-01 A1.1/A2.2, [SAnimator+0xa4]): Mode 0/3 xevt/synthetic event count on this Sim.</summary>
        public int TS1AnimEventsRun;
        /// <summary>TS1 (ADR-015, ANIM-timing-posture D5.6/D5.9): animation frames/tick at 23.81 ticks/s (1.26f when bit 0x80 set = 30.0 fps, 1.5f when clear = 35.71 fps).</summary>
        public float TS1AnimSpeed => Bit80SlowClock ? 1.26f : 1.5f;
        /// <summary>Measurement hook for time properties on TS1 (null in normal runs; LotSweep DAYFRAME_ANIM_CHECK).</summary>
        public static Action<VMAvatar, TimePropertyListItem, VMAnimationState> TS1TimePropTrace;

        private string m_Message = "";
        public string Message
        {
            get { return m_Message; }
            set
            {
                m_Message = value;
                SetPersonData(VMPersonDataVariable.ChatBaloonOn, 1);
                MessageTimeout = 150 + value.Length / 2;
            }
        }

        public int MessageTimeout;
        public Vector3? VisualPositionStart;
        public Vector3 Velocity; //used for 60 fps walking animation
        public double TurnVelocity;

        private VMMotiveChange[] MotiveChanges = new VMMotiveChange[16];
        private VMIMotiveDecay MotiveDecay;
        private short[] PersonData = new short[101];
        private short[] MotiveData = new short[16];
        private float _RadianDirection;

        public int KillTimeout = -1;
        private static readonly int FORCE_DELETE_TIMEOUT = 60 * 30;
        private readonly ushort LEAVE_LOT_TREE = 8373;
        private readonly ushort LEAVE_LOT_ACTION = 173;

        /*
            APPEARANCE DATA
        */
        public VMAvatarDefaultSuits DefaultSuits = new VMAvatarDefaultSuits(false);
        public VMAvatarDynamicSuits DynamicSuits = new VMAvatarDynamicSuits(false);
        public VMAvatarDecoration Decoration = new VMAvatarDecoration();
        public HashSet<string> BoundAppearances = new HashSet<string>();

        private VMOutfitReference _BodyOutfit;
        public VMOutfitReference BodyOutfit
        {
            set
            {
                _BodyOutfit = value;
                if (UseWorld)
                {
                    Avatar.Body = value.GetContent();
                    if (AvatarType == VMAvatarType.Adult || AvatarType == VMAvatarType.Child) Avatar.Handgroup = Avatar.Body;
                }
            }
            get
            {
                return _BodyOutfit;
            }
        }

        private VMOutfitReference _HeadOutfit;
        public VMOutfitReference HeadOutfit
        {
            set
            {
                _HeadOutfit = value;
                if (UseWorld)
                {
                    Avatar.Head = value.GetContent();
                }
            }
            get
            {
                return _HeadOutfit;
            }
        }

        

        private AppearanceType _SkinTone;
        public AppearanceType SkinTone
        {
            set
            {
                _SkinTone = value;
                if (UseWorld) Avatar.Appearance = value;
            }
            get { return _SkinTone; }
        }

        public override Vector3 VisualPosition
        {
            get { return (UseWorld) ? ((AvatarComponent)WorldUI).StoredPosition : new Vector3(); }
            set { if (UseWorld) WorldUI.Position = value; }
        }
        public override float RadianDirection
        {
            get { return _RadianDirection; }
            set
            {
                _RadianDirection = value;
                if (UseWorld) ((AvatarComponent)WorldUI).RadianDirection = value;
            }
        }

        public override Direction Direction
        {
            get
            {
                int midPointDir = (int)DirectionUtils.PosMod(Math.Round(_RadianDirection / (Math.PI / 4f)), 8);
                return (Direction)(1 << (midPointDir));
            }
            set { RadianDirection = DirectionUtils.Log2Int((uint)value) * (float)(Math.PI / 4.0); }
        }

        //inferred properties
        public string[] WalkAnimations = new string[50];
        public string[] SwimAnimations = new string[50];
        private STR BodyStrings;
        private VMAvatarType AvatarType;
        public VMAvatarType BodyType => AvatarType;
        public override bool MovesOften
        {
            get
            {
                return true;
            }
        }

        public override void SubmitHITVars(HITThread thread)
        {
            thread.ObjectVar = new int[29];
            var age = GetPersonData(VMPersonDataVariable.PersonsAge);
            thread.ObjectVar[0] = (age < 18 && age != 0)?2:GetPersonData(VMPersonDataVariable.Gender);
            thread.ObjectVar[2] = Math.Min(100, GetPersonData(VMPersonDataVariable.CookingSkill)/10);
            thread.ObjectVar[5] = Math.Min(100, GetPersonData(VMPersonDataVariable.CreativitySkill)/10);
            //6 unknown
            thread.ObjectVar[7] = Math.Min(100, GetPersonData(VMPersonDataVariable.MechanicalSkill)/10);
            thread.ObjectVar[11] = Math.Min(100, GetPersonData(VMPersonDataVariable.BodySkill) / 10);

            thread.ObjectVar[14] = GetPersonData(VMPersonDataVariable.PersonsAge);
            thread.ObjectVar[15] = GetPersonData(VMPersonDataVariable.NicePersonality) / 10;
            thread.ObjectVar[16] = GetPersonData(VMPersonDataVariable.ActivePersonality) / 10;
            thread.ObjectVar[17] = GetPersonData(VMPersonDataVariable.GenerousPersonality) / 10;
            thread.ObjectVar[18] = GetPersonData(VMPersonDataVariable.PlayfulPersonality) / 10;
            thread.ObjectVar[19] = GetPersonData(VMPersonDataVariable.OutgoingPersonality) / 10;
            thread.ObjectVar[20] = GetPersonData(VMPersonDataVariable.NeatPersonality)/10;
        }

        public bool IsPet
        {
            get
            {
                var gender = GetPersonData(VMPersonDataVariable.Gender);
                return (gender & (8 | 16)) > 0 || AvatarType == VMAvatarType.Dog || AvatarType == VMAvatarType.Cat; //flags are dog, cat.
            }
        }

        public bool IsDog
        {
            get
            {
                var gender = GetPersonData(VMPersonDataVariable.Gender);
                return (gender & 8) > 0 || AvatarType == VMAvatarType.Dog;
            }
        }

        public bool IsCat
        {
            get
            {
                var gender = GetPersonData(VMPersonDataVariable.Gender);
                return (gender & 16) > 0 || AvatarType == VMAvatarType.Cat; //flags are dog, cat.
            }
        }

        public bool IsChild
        {
            get {
                var age = GetPersonData(VMPersonDataVariable.PersonsAge);
                return age < 18;
            }
        }

        public VMAvatar(GameObject obj)
            : base(obj)
        {
            var state = VM.GlobTS1?(VMAbstractEntityState)new VMTS1AvatarState():new VMTSOAvatarState();
            PlatformState = state; //todo: ts1 switch
            AvatarState = (VMIAvatarState)state;
            BodyStrings = Object.Resource.Get<STR>(Object.OBJ.BodyStringID);

            SetAvatarType(BodyStrings);
            SkinTone = AppearanceType.Light;

            if (UseWorld)
            {
                WorldUI = new AvatarComponent();
                var avatarc = (AvatarComponent)WorldUI;
                avatarc.Avatar = Avatar;
                var type = BodyStrings?.GetString(0) ?? "adult";
                if (type != "adult" && type != "child") avatarc.IsPet = true;
            }


            MotiveDecay = (Content.Content.Get().TS1) ? (VMIMotiveDecay)new VMTS1MotiveDecay() : new VMAvatarMotiveDecay();
            for (int i = 0; i < 16; i++)
            {
                MotiveChanges[i] = new VMMotiveChange();
                MotiveChanges[i].Motive = (VMMotive)i;
            }
        }

        public void SetAvatarType(STR data)
        {
            if (data == null)
            {
                AvatarType = VMAvatarType.Adult;
            }
            else
            {
                var type = data.GetString(0);
                if (type == "adult") AvatarType = VMAvatarType.Adult;
                else if (type == "child") AvatarType = VMAvatarType.Child;
                else if (type == "cat" || type == "kat") AvatarType = VMAvatarType.Cat;
                else if (type == "dog") AvatarType = VMAvatarType.Dog;
            }

            Avatar = new SimAvatar(FSO.Content.Content.Get().AvatarSkeletons.Get((data?.GetString(0)??"adult")+".skel"));
            if (UseWorld && !FSO.Content.Content.Get().TS1)
            {
                switch (AvatarType)
                {
                    case VMAvatarType.Adult:
                        Avatar.Head = FSO.Content.Content.Get().AvatarOutfits.Get(0x000003a00000000D); //default to bob newbie, why not
                        Avatar.Body = FSO.Content.Content.Get().AvatarOutfits.Get("mab002_slob.oft");
                        Avatar.Handgroup = Avatar.Body;
                        break;
                    case VMAvatarType.Cat:
                        Avatar.Body = FSO.Content.Content.Get().AvatarOutfits.Get("uaa002cat_calico.oft");
                        break;
                    case VMAvatarType.Dog:
                        Avatar.Body = FSO.Content.Content.Get().AvatarOutfits.Get("uaa012dog_scottish.oft"); //;)
                        break;
                    case VMAvatarType.Child:
                        break;
                }
            }
        }

        public void SetAvatarBodyStrings(STR data, VMContext context)
        {
            if (data == null) return;

            try
            {
                if (context.VM.TS1) {
                    SkinTone = AppearanceType.Light;
                    DefaultSuits.Daywear = new VMOutfitReference(data, false);
                    HeadOutfit = new VMOutfitReference(data, true);
                    BodyOutfit = DefaultSuits.Daywear;
                } else {

                    var skinTone = data.GetString(14);
                    var skinToneSpl = skinTone.Split(';').Where(x => !string.IsNullOrEmpty(x)).ToArray();
                    var randSkinTone = skinToneSpl[context.NextRandom((ulong)skinToneSpl.Length)];

                    if (randSkinTone.Equals("lgt", StringComparison.InvariantCultureIgnoreCase)) SkinTone = AppearanceType.Light;
                    else if (randSkinTone.Equals("med", StringComparison.InvariantCultureIgnoreCase)) SkinTone = AppearanceType.Medium;
                    else if (randSkinTone.Equals("drk", StringComparison.InvariantCultureIgnoreCase)) SkinTone = AppearanceType.Dark;

                    var body = data.GetString(1);
                    var randBody = data.GetString(10);

                    if (randBody != "")
                    {
                        var bodySpl = randBody.Split(';').Where(x => !string.IsNullOrEmpty(x)).ToArray();
                        DefaultSuits.Daywear = VMOutfitReference.Parse(bodySpl[context.NextRandom((ulong)bodySpl.Length)], context.VM.TS1);
                    }
                    else if (body != "")
                    {
                        DefaultSuits.Daywear = VMOutfitReference.Parse(body, context.VM.TS1);
                    }

                    BodyOutfit = DefaultSuits.Daywear;

                    var head = data.GetString(2);
                    var randHead = data.GetString(9);

                    if (randHead != "")
                    {
                        var headSpl = randHead.Split(';').Where(x => !string.IsNullOrEmpty(x)).ToArray();
                        HeadOutfit = VMOutfitReference.Parse(headSpl[context.NextRandom((ulong)headSpl.Length)], context.VM.TS1);
                    }
                    else if (head != "")
                    {
                        HeadOutfit = VMOutfitReference.Parse(head, context.VM.TS1);
                    }
                }
            }
            catch
            {
                //head or body invalid, resort to default.
            }

            var gender = data.GetString(12);
            var genVar = (int)VMPersonDataVariable.Gender;

            if (gender.Equals("male", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 0;
            else if (gender.Equals("female", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 1;
            else if (gender.Equals("dogmale", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 8;
            else if (gender.Equals("dogfemale", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 9;
            else if (gender.Equals("catmale", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 16;
            else if (gender.Equals("catfemale", StringComparison.InvariantCultureIgnoreCase)) PersonData[genVar] = 17;

            var names = data.GetString(11);
            if (names != "")
            {
                var nameSpl = names.Split(';').Where(x => !string.IsNullOrEmpty(x)).ToArray();
                Name = nameSpl[context.NextRandom((ulong)nameSpl.Length)];
            }

            PersonData[(int)VMPersonDataVariable.PersonsAge] = Convert.ToInt16(data.GetString(13));
        }

        public Animation DefaultCarryAnimation()
        {
            if (FSO.Content.Content.Get()?.TS1 == true && TS1AnimationActor.IsPet(this))
            {
                var carryName = WalkAnimations != null && WalkAnimations.Length > 35 ? WalkAnimations[35] : null;
                if (string.IsNullOrEmpty(carryName) || !TS1AnimationActor.IsCompatible(this, carryName))
                    return null;
                return FSO.Content.Content.Get().AvatarAnimations?.Get(carryName + ".anim");
            }
            return FSO.Content.Content.Get()?.AvatarAnimations?.Get("a2o-rarm-carry-loop.anim");
        }

        public void InitBodyData(VMContext context)
        {
            if (context.VM.TS1 && TS1AnimationActor.IsPet(this))
            {
                for (int i = 0; i < WalkAnimations.Length; i++) WalkAnimations[i] = "";
                for (int i = 0; i < SwimAnimations.Length; i++) SwimAnimations[i] = "";
                var petWalk = Object.Resource.Get<STR>(150);
                if (petWalk != null)
                {
                    for (int i = 0; i < petWalk.Length && i < WalkAnimations.Length; i++)
                    {
                        var str = petWalk.GetString(i);
                        if (!string.IsNullOrEmpty(str) && TS1AnimationActor.IsCompatible(this, str))
                            WalkAnimations[i] = str;
                    }
                }
                return;
            }

            //init walking strings
            var age = PersonData[(int)VMPersonDataVariable.PersonsAge];
            var child = (age == 0 || age < 18) && context.VM.TS1;
            var GlobWalk = context.Globals.Resource.Get<STR>((ushort)(child?151:150));
            for (int i = 0; i < GlobWalk.Length; i++)
            {
                WalkAnimations[i] = GlobWalk.GetString(i);
            }

            var GlobSwim = context.Globals.Resource.Get<STR>((ushort)(child?160:158));
            for (int i = 0; i < GlobSwim.Length; i++)
            {
                SwimAnimations[i] = GlobSwim.GetString(i);
            }

            var SpecialWalk = Object.Resource.Get<STR>(150);
            if (SpecialWalk != null)
            {
                for (int i = 0; i < SpecialWalk.Length; i++)
                {
                    var str = SpecialWalk.GetString(i);
                    if (str != "") WalkAnimations[i] = str;
                }
            }
        }

        public override void Init(VMContext context)
        {
            Contained = new VMEntity[3];
            if (UseWorld)
            {
                WorldUI.ObjectID = ObjectID;
                ((AvatarComponent)WorldUI).blueprint = context.Blueprint;
            }
            if (context.VM.TS1)
            {
                // SPEC-MOTIVE-01 3.6 / B-MOT-2 (D6): cXMotive ctor sets Energy = 70, Hunger = -40, all other slots 0 before BHAV Init runs.
                Array.Clear(MotiveData, 0, MotiveData.Length);
                MotiveData[(int)VMMotive.Energy] = 70;
                MotiveData[(int)VMMotive.Hunger] = -40;
            }
            base.Init(context);

            Animations = new List<VMAnimationState>();

            SetAvatarBodyStrings(Object.Resource.Get<STR>(Object.OBJ.BodyStringID), context);
            InitBodyData(context);

            if (!context.VM.TS1)
            {
                for (int i = 0; i < MotiveData.Length; i++)
                {
                    MotiveData[i] = 100;
                }

                SetMotiveData(VMMotive.SleepState, 0); //max all motives except sleep state
            }
            if (context.DisableAvatarCollision || (!context.VM.TS1 && Object.GUID != 0x7fd96b54 && context.VM.GetGlobalValue(11) > -1))
                SetFlag(VMEntityFlags.AllowPersonIntersection, true);
            SetPersonData(VMPersonDataVariable.NeatPersonality, 1000); //for testing wash hands after toilet
        }

        // Dayframe: bound appearance names come both bare (animation "dress" events, saved TS1 accessories) and with ".apr"
        // (suit primitive). The provider needs the ".apr" name and threw on names shorter than it (a blank saved accessory
        // crashed the lot load). Blank names are no appearance.
        private static Appearance GetBoundAppearance(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            if (!name.EndsWith(".apr", StringComparison.OrdinalIgnoreCase)) name += ".apr";
            return FSO.Content.Content.Get().AvatarAppearances.Get(name);
        }

        public override void Reset(VMContext context)
        {
            base.Reset(context);
            SetPersonData(VMPersonDataVariable.Priority, 0);
            if (Animations != null) Animations.Clear();
            if (context.VM.TS1)
            {
                //the primary track is gone: no manual carry or carry suppression outlives it; the automatic carry (C-ANIM 9) takes over again
                //batch6 SOCIAL-01 A1.3/A3.v (0x459a54 -> 0x589254): full animator reset clears [+0xa0] without touching [+0xa4].
                TS1AnimEngaged = false;
                if (ManualCarryActive) CarryAnimationState = null;
                ManualCarryActive = false;
                SuppressCarryActive = false;
                PostureAnimationState = null;
                ManualPostureActive = false;
                LastPostureIdle = -1;
                RestoreAutomaticCarryTS1();
                UpdatePostureIdleTS1(forceRestart: true);
            }
            if (Headline != null)
            {
                HeadlineRenderer?.Dispose();
                Headline = null;
                HeadlineRenderer = null;
            }
            if (VM.UseWorld)
            {
                foreach (var aprName in BoundAppearances)
                {
                    //remove all appearances, so we don't have stuff stuck to us.
                    var apr = GetBoundAppearance(aprName);
                    if (apr != null) Avatar.RemoveAccessory(apr);
                }
            }
            BoundAppearances.Clear();
            if (context.VM.EODHost != null) context.VM.EODHost.ForceDisconnect(this);
        }

        /// <summary>
        /// Frame given to the completion test of an animation. TS1 (SPEC C-ANIM 13): a backwards animation is over when its progress
        /// reaches 0, not when the truncated frame reaches -1.
        /// </summary>
        private static int ProgressFrame(VMAnimationState state, bool ts1)
        {
            if (ts1 && state.PlayingBackwards && state.CurrentFrame <= 0f) return -1;
            return (int)state.CurrentFrame;
        }

        /// <summary>
        /// TS1 (SPEC C-ANIM 8, 9): the automatic carry layer. Unless a manual carry (mode 2) or the suppression of mode 3 is active, a held object
        /// plays the default carry animation and with nothing held the carry track stops. The original runs this every tick; here it runs where
        /// the carry state changes.
        /// </summary>
        public void RestoreAutomaticCarryTS1()
        {
            if (ManualCarryActive || SuppressCarryActive) return;
            if (Contained != null && GetSlot(0) != null)
            {
                if (CarryAnimationState == null)
                {
                    var carryAnim = DefaultCarryAnimation();
                    if (carryAnim != null) CarryAnimationState = new VMAnimationState(carryAnim, false);
                }
            }
            else CarryAnimationState = null;
        }

        /// <summary>
        /// TS1 (ANIM-timing-posture D3.8): maintain the background/posture idle loop (+0x14, prio -10) for Posture 0/1/2
        /// unless Mode 1 manually owns it and Posture has not changed.
        /// </summary>
        public void UpdatePostureIdleTS1(bool forceRestart = false)
        {
            var posture = GetPersonData(VMPersonDataVariable.Posture);
            if (posture != LastPostureIdle)
            {
                PostureAnimationState = null;
                ManualPostureActive = false;
            }
            if (ManualPostureActive && !forceRestart) return;

            bool isPet = GetPersonData(VMPersonDataVariable.Gender) > 1;
            if (PostureAnimationState == null || forceRestart || isPet)
            {
                LastPostureIdle = posture;
                int walkIdx = posture == 0 ? 3 : posture == 1 ? 1 : posture == 2 ? 2 : -1;
                if (walkIdx < 0) return;
                var animName = (WalkAnimations != null && WalkAnimations.Length > walkIdx) ? WalkAnimations[walkIdx] : null;
                if (string.IsNullOrEmpty(animName) || !TS1AnimationActor.IsCompatible(this, animName)) return;
                if (!forceRestart && PostureAnimationState != null && PostureAnimationState.Anim != null
                    && string.Equals(PostureAnimationState.Anim.Name, animName, StringComparison.OrdinalIgnoreCase))
                    return;
                var anim = FSO.Content.Content.Get().AvatarAnimations.Get(animName + ".anim");
                if (anim == null) return;
                PostureAnimationState = new VMAnimationState(anim, false)
                {
                    Loop = true,
                    Speed = TS1AnimSpeed
                };
                ManualPostureActive = false;
            }
        }

        /// <summary>TS1 (SPEC A1.3): on a loop wrap the remaining time properties fire, then the list is rebuilt for the next loop.</summary>
        private void DrainAndReloadTimeProps(VMAnimationState state)
        {
            var timeProps = state.TimePropertyLists;
            while (timeProps.Count > 0)
            {
                var index = state.PlayingBackwards ? timeProps.Count - 1 : 0;
                var tp = timeProps[index];
                timeProps.RemoveAt(index);
                TS1TimePropTrace?.Invoke(this, tp, state);
                HandleTimePropsEvent(tp, state);
            }
            state.ReloadTimeProps();
        }

        private void HandleTimePropsEvent(TimePropertyListItem tp, VMAnimationState state)
        {
            VMAvatar avatar = this;
            bool ts1 = Thread?.Context?.VM?.TS1 == true;
            if (ts1 && state != null)
            {
                //ANIM-timing-posture D4.2: both "interruptable" and "interruptible" TimeProps overwrite Interruptible immediately.
                var inter = tp.Properties["interruptable"] ?? tp.Properties["interruptible"];
                if (inter != null && int.TryParse(inter, out var iv))
                {
                    state.Interruptible = iv != 0;
                }
            }
            var evt = tp.Properties["xevt"];
            if (evt != null)
            {
                short eventValue = 0;
                short.TryParse(evt, out eventValue);
                //TS1: only Animate Sim modes 0 and 3 (never a looping state) take events from the queue; a looping track would grow it on every loop
                var targetState = state ?? avatar.CurrentAnimationState;
                if (targetState != null && !(ts1 && targetState.Loop))
                {
                    targetState.EventQueue.Add(eventValue);
                    if (eventValue < 100)
                    {
                        targetState.EventsRun++;
                        // TS1 (batch6 SOCIAL-01 A1.1/A2.2): Mode 0/3 event counter lives on the Sim ([SAnimator+0xa4]).
                        if (ts1 && targetState.TS1Mode03) avatar.TS1AnimEventsRun++;
                    }
                }
            }
            var rhevt = tp.Properties["righthand"];
            if (rhevt != null)
            {
                var eventValue = short.Parse(rhevt);
                avatar.Avatar.RightHandGesture = (SimHandGesture)eventValue;
            }
            var lhevt = tp.Properties["lefthand"];
            if (lhevt != null)
            {
                var eventValue = short.Parse(lhevt);
                avatar.Avatar.LeftHandGesture = (SimHandGesture)eventValue;
            }

            var soundevt = tp.Properties["sound"];
            var owner = this;
            if (UseWorld && soundevt != null && owner.SoundThreads.FirstOrDefault(x => x.Name == soundevt) == null)
            {
                var thread = FSO.HIT.HITVM.Get().PlaySoundEvent(soundevt);
                if (thread != null)
                {

                    if (thread is HITThread) SubmitHITVars((HITThread)thread);

                    if (!thread.AlreadyOwns(owner.ObjectID)) thread.AddOwner(owner.ObjectID);

                    var entry = new VMSoundEntry()
                    {
                        Sound = thread,
                        Pan = true,
                        Zoom = true,
                        Name = soundevt
                    };
                    owner.SoundThreads.Add(entry);
                    owner.Thread?.Context?.VM?.SoundEntities?.Add(this);
                    owner.TickSounds();
                }
            }

            var dress = tp.Properties["dress"];
            if (dress != null)
            {
                var apr = (VM.UseWorld) ? FSO.Content.Content.Get().AvatarAppearances.Get(dress + ".apr") : null;
                avatar.BoundAppearances.Add(dress);
                if (VM.UseWorld && apr != null) avatar.Avatar.AddAccessory(apr);
            }

            var undress = tp.Properties["undress"];
            if (undress != null)
            {
                var apr = (VM.UseWorld) ? FSO.Content.Content.Get().AvatarAppearances.Get(undress + ".apr") : null;
                avatar.BoundAppearances.Remove(undress);
                if (VM.UseWorld && apr != null) avatar.Avatar.RemoveAccessory(apr);
            }
        }

        public override void Tick()
        {
            Velocity = new Vector3(0, 0, 0);
            TurnVelocity = 0;
            VisualPositionStart = null;
            base.Tick();

            if (Message != "")
            {
                if (MessageTimeout-- > 0)
                {
                    if (MessageTimeout == 0)
                    {
                        SetPersonData(VMPersonDataVariable.ChatBaloonOn, 0);
                        m_Message = "";
                    }
                }
            }

            if (Thread != null && Thread.ThreadBreak == Engine.VMThreadBreakMode.Pause) return;

            if (PersonData.Length > (int)VMPersonDataVariable.OnlineJobStatusFlags && PersonData[(int)VMPersonDataVariable.OnlineJobStatusFlags] == 0) PersonData[(int)VMPersonDataVariable.OnlineJobStatusFlags] = 1;
            if (Thread != null)
            {
                MotiveDecay.Tick(this, Thread.Context);
                if (Position == LotTilePos.OUT_OF_WORLD && (PersistID > 0 || IsPet) && (Container == null || Container.Position == LotTilePos.OUT_OF_WORLD) && !Content.Content.Get().TS1)
                {
                    //uh oh!
                    var mailbox = Thread.Context.VM.Entities.FirstOrDefault(x => (x.Object.OBJ.GUID == 0xEF121974 || x.Object.OBJ.GUID == 0x1D95C9B0));
                    if (mailbox != null) VMFindLocationFor.FindLocationFor(this, mailbox, Thread.Context, VMPlaceRequestFlags.Default);
                }
            }

            //animation update for avatars
            VMAvatar avatar = this;
            bool ts1Anim = Thread?.Context?.VM?.TS1 == true;
            float totalWeight = 0f;
            foreach (var state in Animations)
            {
                totalWeight += state.Weight;
                if (!state.EndReached && state.Weight != 0)
                {
                    if (state.PlayingBackwards) state.CurrentFrame -= state.Speed;
                    else state.CurrentFrame += state.Speed;
                    var currentFrame = state.CurrentFrame;
                    var currentTime = (currentFrame * 1000) / 30;
                    var timeProps = state.TimePropertyLists;
                    if (!state.PlayingBackwards)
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

                            TS1TimePropTrace?.Invoke(this, tp, state);
                            HandleTimePropsEvent(tp, state);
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
                            TS1TimePropTrace?.Invoke(this, tp, state);
                            HandleTimePropsEvent(tp, state);
                        }
                    }
                }
                var status = //(VM.UseWorld) ? Animator.RenderFrame(avatar.Avatar, state.Anim, (int)state.CurrentFrame, state.CurrentFrame % 1f, state.Weight / totalWeight) :
                                Animator.SilentFrameProgress(avatar.Avatar, state.Anim, ProgressFrame(state, ts1Anim));
                if (status != AnimationStatus.IN_PROGRESS)
                {
                    if (state.Loop)
                    {
                        if (ts1Anim && !state.EndReached && state.Weight != 0 && state.Anim.NumFrames > 0) DrainAndReloadTimeProps(state);
                        if (state.PlayingBackwards) state.CurrentFrame += state.Anim.NumFrames;
                        else state.CurrentFrame -= state.Anim.NumFrames;
                    }
                    else
                        state.EndReached = true;
                }
            }
            if (ts1Anim)
            {
                //ANIM-timing-posture D3.9: if a finished Mode 0/3 primary track is held while sitting (TS1FreezeIdle==0) or kneeling, clear it.
                if (CurrentAnimationState != null && CurrentAnimationState.TS1Completed)
                {
                    var posture = GetPersonData(VMPersonDataVariable.Posture);
                    if ((posture == 1 && GetPersonData(VMPersonDataVariable.TS1FreezeIdle) == 0) || posture == 2)
                    {
                        Animations.Clear();
                        LastPostureIdle = -1;
                    }
                }
                //ANIM-timing-posture D3.8: keep background/posture layer (+0x14) synced and advancing.
                if (Position != LotTilePos.OUT_OF_WORLD) UpdatePostureIdleTS1(forceRestart: false);
                if (PostureAnimationState != null && PostureAnimationState.Anim != null)
                {
                    var pState = PostureAnimationState;
                    if (pState.Loop && !pState.EndReached)
                    {
                        if (pState.PlayingBackwards) pState.CurrentFrame -= pState.Speed;
                        else pState.CurrentFrame += pState.Speed;
                        if (Animator.SilentFrameProgress(avatar.Avatar, pState.Anim, ProgressFrame(pState, true)) != AnimationStatus.IN_PROGRESS)
                        {
                            if (pState.Anim.NumFrames > 0)
                            {
                                if (pState.PlayingBackwards) pState.CurrentFrame += pState.Anim.NumFrames;
                                else pState.CurrentFrame -= pState.Anim.NumFrames;
                            }
                        }
                    }
                }
            }
            if (ts1Anim && SuppressCarryActive && Animations.Count == 0)
            {
                //the primary track Animate Sim mode 3 played was removed by something else (a route, a reach, a reset): the suppression ends with it
                SuppressCarryActive = false;
                RestoreAutomaticCarryTS1();
            }
            UpdateHeadSeek();

            if (avatar.CarryAnimationState != null)
            {
                var carry = avatar.CarryAnimationState;
                if (ts1Anim && carry.Loop)
                {
                    //TS1 (SPEC C-ANIM 8): a manual carry (Animate Sim mode 2) is a looping track that advances like the others.
                    if (carry.PlayingBackwards) carry.CurrentFrame -= carry.Speed;
                    else carry.CurrentFrame += carry.Speed;
                    if (Animator.SilentFrameProgress(avatar.Avatar, carry.Anim, ProgressFrame(carry, true)) != AnimationStatus.IN_PROGRESS)
                    {
                        if (carry.PlayingBackwards) carry.CurrentFrame += carry.Anim.NumFrames;
                        else carry.CurrentFrame -= carry.Anim.NumFrames;
                    }
                }
                else
                {
                    var status = //(VM.UseWorld) ? Animator.RenderFrame(avatar.Avatar, avatar.CarryAnimationState.Anim, (int)avatar.CarryAnimationState.CurrentFrame, 0.0f, 1f)
                        //:
                        Animator.SilentFrameProgress(avatar.Avatar, avatar.CarryAnimationState.Anim, (int)avatar.CarryAnimationState.CurrentFrame); //currently don't advance frames... I don't think any of them are animated anyways.
                }
            }

            for (int i = 0; i < 16; i++)
            {
                MotiveChanges[i].Tick(this); //tick over motive changes
            }

            PersonData[(int)VMPersonDataVariable.TickCounter]++;
            if (KillTimeout > -1)
            {
                if (++KillTimeout > FORCE_DELETE_TIMEOUT)
                {
                    if (Thread.Context.VM.EODHost != null) Thread.Context.VM.EODHost.ForceDisconnect(this); //it's unsalvagable!
                    Delete(true, Thread.Context);
                }
                else
                {
                    SetPersonData(VMPersonDataVariable.RenderDisplayFlags, 1);
                    SetMotiveData(VMMotive.SleepState, 0);
                    SetValue(VMStackObjectVariable.Hidden, (short)((KillTimeout % 30) / 15));
                    if (Thread.BlockingState != null) Thread.BlockingState.WaitTime = Math.Max(Thread.BlockingState.WaitTime, 1000000); //make most things time out
                    UserLeaveLot(); //keep forcing
                }
            }
        }

        public void UserLeaveLot()
        {
            //interaction cancel should handle this
            //if (Thread.Context.VM.EODHost != null) Thread.Context.VM.EODHost.ForceDisconnect(this); //try this a lot.
            if (Thread.Queue.Exists(x => x.ActionRoutine.ID == LEAVE_LOT_TREE && Thread.Queue.IndexOf(x) <= Thread.ActiveQueueBlock+1)) return; //we're already leaving
            var actions = new List<VMQueuedAction>(Thread.Queue);
            foreach (var action in actions)
            {
                Thread.CancelAction(action.UID);
            }

            var tree = GetRoutineWithOwner(LEAVE_LOT_TREE, Thread.Context);

            var qaction = GetAction(LEAVE_LOT_ACTION, this, Thread.Context, false);
            if (qaction != null)
            {
                qaction.Flags |= TTABFlags.FSOSkipPermissions;
                Thread.EnqueueAction(qaction);
            }
            else
            {
                KillTimeout = FORCE_DELETE_TIMEOUT;
            }

            if (KillTimeout == -1) KillTimeout = 0;
        }

        private void UpdateHeadSeek()
        {
            //seeking towards an object?
            var seek = PersonData[(int)VMPersonDataVariable.HeadSeekState];
            bool ts1 = Thread?.Context?.VM?.TS1 == true;
            if (seek > 0 && (seek < 8 || (ts1 && Avatar.HeadSeekWeight > 0)) && Thread != null)
            {
                var targ = Thread.Context.VM.GetObjectById(PersonData[(int)VMPersonDataVariable.HeadSeekObject]);
                
                switch (seek)
                {
                    case 1:
                    case 5:
                        if (!ts1 && seek != 1) break;
                        if (targ == null) goto case 4;
                        //keep seeking to target
                        bool yawClamped = false;
                        if (UseWorld)
                        {
                            var hseekdiff = (targ.WorldUI.GetLookTarget() - new Vector3(WorldUI.Position.X, WorldUI.Position.Z, WorldUI.Position.Y)) * 3f;
                            hseekdiff.Y -= 1f;

                            Avatar.HeadSeekTarget = Animator.CalculateHeadSeek(Avatar, hseekdiff, RadianDirection, ts1, out yawClamped);
                            if (Avatar.HeadSeekWeight == 0)
                            {
                                Avatar.HeadSeek = Avatar.HeadSeekTarget;
                            }
                            else
                            {
                                Avatar.SlideHeadToTarget(1 - Avatar.LastSeekFraction);
                                Avatar.LastSeekFraction = 0;
                            }
                        }

                        Avatar.HeadSeekWeight = Math.Min(SimAvatar.HEAD_SEEK_LENGTH, Avatar.HeadSeekWeight + 1);

                        // TS1 (C-LOOK 3b, 0x590790): transition HeadSeekState to 4/5 only when yaw clamps at +-1.5f rad;
                        // when HeadSeekTimeout > 0 decrements to 0, transition to 8.
                        if (ts1 && seek == 1 && yawClamped)
                        {
                            PersonData[(int)VMPersonDataVariable.HeadSeekState] = (short)(PersonData[(int)VMPersonDataVariable.HeadSeekLimitAction] == 1 ? 4 : 5);
                        }

                        if (PersonData[(int)VMPersonDataVariable.HeadSeekTimeout] > 0)
                        {
                            if (--PersonData[(int)VMPersonDataVariable.HeadSeekTimeout] == 0)
                            {
                                //seek ended, time it out bud
                                PersonData[(int)VMPersonDataVariable.HeadSeekState] = (short)(ts1 ? 8 : 4);
                            }
                        }
                        break;
                    case 4:
                    case 8:
                        if (!ts1 && seek != 4) break;
                        //seeking back to idle
                        Avatar.SlideHeadToTarget(1 - Avatar.LastSeekFraction);
                        Avatar.LastSeekFraction = 0;
                        Avatar.HeadSeekWeight--;
                        if (Avatar.HeadSeekWeight <= 0)
                        {
                            Avatar.HeadSeekWeight = 0;
                            if (seek == 4)
                            {
                                PersonData[(int)VMPersonDataVariable.HeadSeekState] = 8;
                                PersonData[(int)VMPersonDataVariable.HeadSeekFinishAction] = 0; // FreeSO: clear flag saying we're looking at an important talker.
                            }
                        }
                        break;
                }
            }
        }

        private void ApplyHeadSeek(float fraction)
        {
            if (Avatar.HeadSeekWeight > 0)
            {
                Avatar.SlideHeadToTarget(fraction - Avatar.LastSeekFraction);
                Avatar.LastSeekFraction = fraction;
                var state = PersonData[(int)VMPersonDataVariable.HeadSeekState];
                bool returning = state == 4 || (Thread?.Context?.VM?.TS1 == true && state == 8);
                var fracEffect = returning ? -fraction : fraction;
                Animator.ApplyHeadSeek(Avatar, Avatar.HeadSeek, Math.Min(1, (Avatar.HeadSeekWeight + fracEffect) / SimAvatar.HEAD_SEEK_LENGTH));
            }
        }

        public void FractionalAnim(float fraction)
        {
            var avatar = (VMAvatar)this;
            bool ts1 = Thread?.Context?.VM?.TS1 == true;
            //ANIM-timing-posture D3.11: render lowest priority first: Posture (-10) -> Primary (1) -> Carry (+10).
            if (ts1 && avatar.PostureAnimationState != null && avatar.PostureAnimationState.Anim != null
                && TS1AnimationActor.IsCompatible(avatar, avatar.PostureAnimationState.Anim))
            {
                var pState = avatar.PostureAnimationState;
                float pFrame = pState.CurrentFrame;
                if (!pState.EndReached)
                {
                    if (pState.PlayingBackwards) pFrame -= pState.Speed * fraction;
                    else pFrame += pState.Speed * fraction;
                }
                if (pFrame < 0f) pFrame = 0f;
                int pInt = (int)pFrame;
                float pFrac = pState.EndReached ? 0.0f : (pFrame - pInt);
                Animator.RenderFrame(avatar.Avatar, pState.Anim, pInt, pFrac, 1f);
            }
            float totalWeight = 0f;
            foreach (var state in Animations)
            {
                if (ts1 && state.Weight <= 0f) continue;
                totalWeight += state.Weight;
                if (!state.EndReached)
                {
                    float visualFrame = state.CurrentFrame;
                    if (state.PlayingBackwards) visualFrame -= state.Speed * fraction;
                    else visualFrame += state.Speed * fraction;

                    if (!ts1 || TS1AnimationActor.IsCompatible(avatar, state.Anim))
                        Animator.RenderFrame(avatar.Avatar, state.Anim, (int)visualFrame, visualFrame % 1, state.Weight / totalWeight);
                }
                else if (ts1 && state.Anim != null && TS1AnimationActor.IsCompatible(avatar, state.Anim))
                {
                    // Dayframe: hold the primary track's end frame as soon as EndReached is set (including the
                    // tick before VMAnimateSim sets TS1Completed or while emitting synthetic events), so
                    // PostureAnimationState (+0x14) never flashes through for a tick at animation end.
                    float holdFrame = Math.Max(0f, Math.Min(state.Anim.NumFrames, state.CurrentFrame));
                    Animator.RenderFrame(avatar.Avatar, state.Anim, (int)holdFrame, 0.0f, state.Weight / totalWeight);
                }
            }
            if (avatar.CarryAnimationState != null && (!ts1 || TS1AnimationActor.IsCompatible(avatar, avatar.CarryAnimationState.Anim)))
                Animator.RenderFrame(avatar.Avatar, avatar.CarryAnimationState.Anim, (int)avatar.CarryAnimationState.CurrentFrame, 0.0f, 1f);
            ApplyHeadSeek(fraction);

            //TODO: if this gets changed to run at variable framerate need to "remember" visual position
            avatar.Avatar.ReloadSkeleton();
            if (VisualPositionStart != null) VisualPosition = VisualPositionStart.Value + fraction * Velocity;
            if (UseWorld) ((AvatarComponent)WorldUI).RadianDirection = (double)(_RadianDirection - TurnVelocity * fraction);
        }

        public virtual short GetPersonData(VMPersonDataVariable variable)
        {
            if ((ushort)variable > 100) throw new Exception("Person Data out of bounds!");
            VMTSOJobInfo jobInfo = null;
            switch (variable)
            {
                case VMPersonDataVariable.OnlineJobGrade:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        return jobInfo.Level;
                    return 0;
                case VMPersonDataVariable.OnlineJobSickDays:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        return jobInfo.SickDays;
                    return 0;
                case VMPersonDataVariable.OnlineJobStatusFlags:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        return jobInfo.StatusFlags;
                    return 0;
                case VMPersonDataVariable.OnlineJobXP:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        return jobInfo.Experience;
                    return 0;
                case VMPersonDataVariable.IsHousemate:
                    var level = AvatarState.Permissions;
                    return (short)((level >= VMTSOAvatarPermissions.BuildBuyRoommate) ? 2 : ((level >= VMTSOAvatarPermissions.Roommate) ? 1 : 0));
                case VMPersonDataVariable.NumOutgoingFriends:
                case VMPersonDataVariable.IncomingFriends:
                    if (Thread?.Context?.VM?.TS1 == true) break;
                    return (short)(MeToPersist.Count(x => x.Key < 16777216 && x.Value.Count > 1 && x.Value[1] >= 60));
                case VMPersonDataVariable.SkillLock:
                    // TS1 (batch6 SOCIAL-01 C4.1/C4.3/C5.1/C5.2): index 70 is zodiac sign (1..12, persisted in house >= v41), read/written with no interception.
                    if (Thread?.Context?.VM?.TS1 == true || VM.GlobTS1) break;
                    // this variable contains a bitmask of skills which should not decay. our skill disable system sets them all,
                    // but perhaps in the original they were used by events
                    if (Thread == null) return 0;
                    return (short)((SkillGameplayMul(Thread.Context.VM) == 0)?0x7FFF:0);
            }
            return PersonData[(ushort)variable];
        }

        public short[] GetPersonDataClone()
        {
            return PersonData.ToArray();
        }

        public bool ForceEnableSkill;
        public int SkillGameplayMul(VM vm)
        {
            if (ForceEnableSkill || PersistID == 0 || vm.TS1) return 1;
            var mode = vm.TSOState.SkillMode;
            if (vm.TSOState.PropertyCategory == 7 && ((VMTSOAvatarState)TSOState).Flags.HasFlag(VMTSOAvatarFlags.NewPlayer)) return 2; //welcome category: 2x for visitors under a week old
            else if (mode == 0) return 1;
            else if (mode == 1)
                return (AvatarState.Permissions == VMTSOAvatarPermissions.Visitor) ? 0 : 1;
            else return 0;
        }

        public virtual void SetMotiveChange(VMMotive motive, short PerHourChange, short MaxValue)
        {
            var temp = MotiveChanges[(int)motive];
            if (temp.Ticked)
            {
                temp.PerHourChange = PerHourChange;
                temp.MaxValue = MaxValue;
                temp.Ticked = false;
            }
        }

        public bool HasMotiveChange(VMMotive motive)
        {
            return MotiveChanges[(int)motive].PerHourChange != 0;
        }

        public virtual void ClearMotiveChanges()
        {
            for (int i = 0; i < 16; i++)
            {
                MotiveChanges[i].Clear();
            }
        }

        public short SkillLocks
        {
            get
            {
                return PersonData[70];
            }
            set
            {
                PersonData[70] = value;
            }
        }

        public virtual bool SetPersonData(VMPersonDataVariable variable, short value)
        {
            if ((ushort)variable > 100) throw new Exception("Person Data out of bounds!");
            VMTSOJobInfo jobInfo;
            switch (variable)
            {
                case VMPersonDataVariable.JobPerformance:
                    if (Thread?.Context?.VM?.TS1 != true && VM.UseWorld)
                    {
                        if (value == 0) ((AvatarComponent)WorldUI).Scale = 1f;
                        else ((AvatarComponent)WorldUI).Scale = value / 100f;
                    }
                    break;
                case VMPersonDataVariable.TS1ScalingSim:
                    if (Thread?.Context?.VM?.TS1 == true && VM.UseWorld)
                        ((AvatarComponent)WorldUI).Scale = value / 100f;
                    break;
                case VMPersonDataVariable.OnlineJobID:
                    if (value > 5) return false;
                    if (!((VMTSOAvatarState)TSOState).JobInfo.ContainsKey(value))
                    {
                        ((VMTSOAvatarState)TSOState).JobInfo[value] = new VMTSOJobInfo();
                        ((VMTSOAvatarState)TSOState).JobInfo[value].StatusFlags = 1;
                    }
                    break;
                case VMPersonDataVariable.OnlineJobGrade:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        jobInfo.Level = value;
                    return true;
                case VMPersonDataVariable.OnlineJobSickDays:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        jobInfo.SickDays = value;
                    return true;
                case VMPersonDataVariable.OnlineJobStatusFlags:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                        jobInfo.StatusFlags = value;
                    return true;
                case VMPersonDataVariable.OnlineJobXP:
                    if (((VMTSOAvatarState)TSOState).JobInfo.TryGetValue(GetPersonData(VMPersonDataVariable.OnlineJobID), out jobInfo))
                    {
                        jobInfo.Experience = value;
                    }
                    return true;
                case VMPersonDataVariable.Priority:
                    if (Thread != null)
                    {
                        Thread.QueueDirty = true;
                    }
                    break;
                case VMPersonDataVariable.MoneyAmmountOverHead:
                    if (value != -32768) ShowMoneyHeadline(value);
                    break;
                case VMPersonDataVariable.RenderDisplayFlags:
                    // TS1 (batch6 SOCIAL-01 C4.1/C4.3/C5.2/C5.3): index 74 is persisted TS1 person data stored without modification (body/UI refresh hook is backlog).
                    if (Thread?.Context?.VM?.TS1 == true || VM.GlobTS1) break;
                    if (WorldUI != null)
                    {
                        var flags = (AvatarDisplayFlags)value;
                        ((AvatarComponent)WorldUI).DisplayFlags = flags;
                        WorldUI.UseNormal = flags.HasFlag(AvatarDisplayFlags.FSOGroundAlign);
                    }
                    return true;
                case VMPersonDataVariable.SkillLock:
                    // TS1 (batch6 SOCIAL-01 C4.1/C4.3/C5.1/C5.2): index 70 (zodiac) stored directly without interception.
                    if (Thread?.Context?.VM?.TS1 == true || VM.GlobTS1) break;
                    return true;
                case VMPersonDataVariable.IsGhost:
                    if (WorldUI != null) ((AvatarComponent)WorldUI).IsDead = value > 0;
                    break;
                case VMPersonDataVariable.BodySkill:
                case VMPersonDataVariable.CharismaSkill:
                case VMPersonDataVariable.CookingSkill:
                case VMPersonDataVariable.CreativitySkill:
                case VMPersonDataVariable.LogicSkill:
                case VMPersonDataVariable.MechanicalSkill:
                    int skillMul = 1;
                    if (Thread != null)
                    {
                        skillMul = SkillGameplayMul(Thread.Context.VM);
                    }
                    if (skillMul == 0) return true;
                    else if (skillMul != 1)
                    {
                        var delta = value - PersonData[(ushort)variable];
                        if (delta > 0 && (skillMul != 0 || delta == 1)) //only improve gradual increases. do not affect decreases.
                        {
                            delta *= skillMul;
                            value = (short)(PersonData[(ushort)variable] + delta);
                        }
                    }
                    break;
                case VMPersonDataVariable.CurrentOutfit:
                    if (Thread.Context.VM.TS1) BodyOutfit = VMSuitProvider.GetPersonSuitTS1(this, (ushort)value);
                    else
                    {
                        var suit = VMSuitProvider.GetSuit(Thread.Stack.LastOrDefault(), Engine.Scopes.VMSuitScope.Person, (ushort)value);
                        if (suit is VMOutfitReference) BodyOutfit = suit as VMOutfitReference;
                        if (suit is ulong) BodyOutfit = new VMOutfitReference((ulong)suit);
                    }
                    break;
                case VMPersonDataVariable.Gender:
                    if (UseWorld)
                    {
                        ((AvatarComponent)WorldUI).Gender = value;
                    }
                    break;
            }
            PersonData[(ushort)variable] = value;
            return true;
        }

        public void InheritNeighbor(Neighbour neigh, FAMI current)
        {
            var lastGender = GetPersonData(VMPersonDataVariable.Gender);
            var lastPersonType = GetPersonData(VMPersonDataVariable.PersonType);
            var sched = GetPersonData(VMPersonDataVariable.VisitorSchedule);
            if (neigh.PersonData != null)
            {
                var pdata = new short[Math.Max(101, neigh.PersonData.Length)];
                Array.Copy(neigh.PersonData, pdata, neigh.PersonData.Length);
                PersonData = pdata;
                // Dayframe (SPEC-PERSON-01): the original never stores priority (33), non-interruptible (71) or auto-follow (77)
                // in the neighbour record and zeroes them when it builds the person; a Sim busy at home used to arrive idle with
                // priority 100 and refuse every pushed interaction.
                pdata[(int)VMPersonDataVariable.Priority] = 0;
                pdata[(int)VMPersonDataVariable.NonInterruptable] = 0;
                pdata[(int)VMPersonDataVariable.TS1AutoFollow] = 0;
            }
            SetPersonData(VMPersonDataVariable.Gender, lastGender); //fixes cats switching to children suddenly
            SetPersonData(VMPersonDataVariable.NeighborId, neigh.NeighbourID);
            if (lastPersonType == 0) SetPersonData(VMPersonDataVariable.PersonType, (short)((GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == current?.ChunkID) ? 0 : 1));
            else SetPersonData(VMPersonDataVariable.PersonType, lastPersonType);
            SetPersonData(VMPersonDataVariable.VisitorSchedule, sched);
            SetPersonData(VMPersonDataVariable.GreetStatus, 0);
            SetPersonData(VMPersonDataVariable.IsGhost, GetPersonData(VMPersonDataVariable.IsGhost));
        }

        public virtual short GetMotiveData(VMMotive variable) //needs special conditions for ones like Mood.
        {
            if ((ushort)variable > 15) throw new Exception("Motive Data out of bounds!");
            return MotiveData[(ushort)variable];
        }

        public virtual bool SetMotiveData(VMMotive variable, short value)
        {
            if ((ushort)variable > 15) throw new Exception("Motive Data out of bounds!");
            var old = MotiveData[(ushort)variable];
            //this run on garbage to access motive overfill is a bit stupid. Refrencing the tuning cache from each avatar might get stupid, though.
            MotiveData[(ushort)variable] = (short)Math.Max(Math.Min(value, Math.Max((int)old, Thread?.Context?.VM?.TuningCache?.GetLimit(variable) ?? 100)), -100);
            return true;
        }


        public void ReplaceMotiveData(short[] dat)
        {
            MotiveData = dat;
        }

        public override VMEntityObstacle GetObstacle(LotTilePos pos, Direction dir, bool temp)
        {
            if ((KillTimeout > -1 && !GetFlag(VMEntityFlags.HasZeroExtent)) || (Container != null && !temp)) return null;
            int dx1 = 0, dy1 = 0, dx2 = 0, dy2 = 0;
            if (Thread?.Context?.VM?.TS1 == true || VM.GlobTS1)
            {
                // C-GENCALLS 15 (0x433dbb): expand +-3 box by 4-bit nibbles of FootprintExtension (PersonData[73]) on cardinal directions only.
                ushort ext = (ushort)GetPersonData(VMPersonDataVariable.FootprintExtension);
                if (ext != 0 && (dir == Direction.NORTH || dir == Direction.EAST || dir == Direction.SOUTH || dir == Direction.WEST))
                {
                    int r = 4 - DirectionToWallOff(dir);
                    dx1 = (ext >> ((r & 3) * 4)) & 0xF;
                    dy2 = (ext >> (((r + 1) & 3) * 4)) & 0xF;
                    dx2 = (ext >> (((r + 2) & 3) * 4)) & 0xF;
                    dy1 = (ext >> (((r + 3) & 3) * 4)) & 0xF;
                }
            }
            if (Footprint == null || temp)
            {
                return new VMEntityObstacle(
                    (pos.x - 3 - dx1),
                    (pos.y - 3 - dy1),
                    (pos.x + 3 + dx2),
                    (pos.y + 3 + dy2),
                    this);
            } else
            {
                Footprint.x1 = (pos.x - 3 - dx1);
                Footprint.y1 = (pos.y - 3 - dy1);
                Footprint.x2 = (pos.x + 3 + dx2);
                Footprint.y2 = (pos.y + 3 + dy2);

                return Footprint;
            }
        }

        public void ShowMoneyHeadline(int value)
        {
            if (HeadlineRenderer != null) HeadlineRenderer.Dispose();

            //(int)(headline.Operand.Flags2 | (ushort)(headline.Operand.Duration << 16));
            uint uval = (uint)value;
            Headline = new VMRuntimeHeadline(new VMSetBalloonHeadlineOperand
            {
                Group = VMSetBalloonHeadlineOperandGroup.Money,
                Flags2 = (ushort)((uint)uval),
                Duration = (short)(((uint)uval) >> 16)
            }, this, null, 0);
            Headline.Duration = 60;
            HeadlineRenderer = Thread?.Context.VM.Headline.Get(Headline);
        }

        public override void PositionChange(VMContext context, bool noEntryPoint, bool roomChange)
        {
            if (GhostImage) return;

            var room = context.GetObjectRoom(this);
            SetRoom(room);

            foreach (var obj in Contained)
            {
                if (obj != null)
                {
                    context.UnregisterObjectPos(obj, roomChange);
                    obj.Position = Position;
                    obj.PositionChange(context, noEntryPoint, roomChange);
                }
            }
            
            Footprint = GetObstacle(Position, Direction, false);
            context.RegisterObjectPos(this, roomChange);
            if (Container != null) return;
            if (Position == LotTilePos.OUT_OF_WORLD) return;

            base.PositionChange(context, noEntryPoint, roomChange);
        }

        public override void PrePositionChange(VMContext context, bool roomChange)
        {
            if (GhostImage && UseWorld)
            {
                if (WorldUI.Container != null)
                {
                    WorldUI.Container = null;
                    WorldUI.ContainerSlot = 0;
                }
                return;
            }

            context.UnregisterObjectPos(this, roomChange);
            if (Container != null)
            {
                Container.ClearSlot(ContainerSlot);
                return;
            }
            if (Position == LotTilePos.OUT_OF_WORLD) return;
            base.PrePositionChange(context, roomChange);
        }

        // Begin Container SLOTs interface

        public override int TotalSlots()
        {
            return 3; //hand, head, pelvis
        }

        public override bool PlaceInSlot(VMEntity obj, int slot, bool cleanOld, VMContext context)
        {
            if (GetSlot(slot) == obj) return true; //already in slot
            if (GetSlot(slot) != null || obj.Dead) return false;
            if (cleanOld) obj.PrePositionChange(context);

            if (!obj.GhostImage)
            {
                Contained[slot] = obj;

                if (slot == 0 && !ManualCarryActive && !SuppressCarryActive)
                {
                    //set default carry animation (TS1: not over a manual carry animation, nor while Animate Sim mode 3 suppresses it; SPEC C-ANIM 9)
                    var carryAnim = DefaultCarryAnimation();
                    CarryAnimationState = carryAnim == null ? null : new VMAnimationState(carryAnim, false);
                }

                obj.Container = this;
                obj.ContainerSlot = (short)slot;
            }
            if (UseWorld)
            {
                obj.WorldUI.Container = this.WorldUI;
                obj.WorldUI.ContainerSlot = slot;
                obj.RecurseSlotFunc(contained =>
                {
                    if (contained is VMGameObject)
                    {
                        ((ObjectComponent)contained.WorldUI).ForceDynamic = true;
                    }
                });
            }
            obj.Position = Position; //TODO: is physical position the same as the slot offset position?
            if (cleanOld) obj.PositionChange(context, false);
            return true;
        }

        public override int GetSlotHeight(int slot)
        {
            return 5; //in hand
            //TODO: verify
        }

        public override VMEntity GetSlot(int slot)
        {
            return Contained[slot];
        }

        public override void ClearSlot(int slot)
        {
            Contained[slot].Container = null;
            Contained[slot].ContainerSlot = -1;
            if (Thread?.Context?.VM?.TS1 == true)
            {
                //TS1 (SPEC C-ANIM 8, 9): only emptying the hand ends the automatic carry, and a manual carry (mode 2) stays until Animate Sim mode 2 with animation 0
                if (slot == 0 && !ManualCarryActive) CarryAnimationState = null;
            }
            else CarryAnimationState = null;

            if (UseWorld)
            {
                Contained[slot].WorldUI.Container = null;
                Contained[slot].WorldUI.ContainerSlot = 0;

                Contained[slot].RecurseSlotFunc(contained =>
                {
                    if (contained is VMGameObject)
                    {
                        ((ObjectComponent)contained.WorldUI).ForceDynamic = false;
                    }
                });
            }

            Contained[slot] = null;
        }

        // End Container SLOTs interface

        public override void SetRoom(ushort room)
        {
            base.SetRoom(room);
            if (VM.UseWorld) WorldUI.Room = (ushort)(GetValue(VMStackObjectVariable.Room) + 1);
        }

        public override Texture2D GetIcon(GraphicsDevice gd, int store)
        {
            if (Avatar.Head == null && Avatar.Body == null) return null;
            var content = FSO.Content.Content.Get();
            Texture2D ico = null;
            if (!content.TS1)
            {
                Outfit ThumbOutfit = (Avatar.Head == null) ? Avatar.Body : Avatar.Head;
                var AppearanceID = ThumbOutfit.GetAppearance(Avatar.Appearance);
                var Appearance = content.AvatarAppearances.Get(AppearanceID);

                if (Appearance == null) return null;
                ico = FSO.Content.Content.Get().AvatarThumbnails.Get(Appearance.ThumbnailTypeID, Appearance.ThumbnailFileID)?.Get(gd);
            }

            //todo: better dispose handling for these icons
            var decimateMul = 1;
            if (ico == null)
            {
                ico = MissingIconProvider(this);
                if (content.TS1) decimateMul = 2;
            }
            return (store > 0 && ico != null)?TextureUtils.Decimate(ico, gd, (1<<(2-store)) * decimateMul, false):ico;
        }

        #region VM Marshalling Functions
        public VMAvatarMarshal Save()
        {
            var anims = new VMAnimationStateMarshal[Animations.Count];
            int i = 0;
            foreach (var anim in Animations) anims[i++] = anim.Save();
            var gameObj = new VMAvatarMarshal
            {
                Animations = anims,
                CarryAnimationState = (CarryAnimationState == null) ? null : CarryAnimationState.Save(), //NULLable
                ManualCarryActive = ManualCarryActive,
                SuppressCarryActive = SuppressCarryActive,
                PostureAnimationState = (PostureAnimationState == null) ? null : PostureAnimationState.Save(),
                ManualPostureActive = ManualPostureActive,
                Bit80SlowClock = Bit80SlowClock,
                LastPostureIdle = LastPostureIdle,
                TS1AnimEngaged = TS1AnimEngaged,
                TS1AnimEventsRun = TS1AnimEventsRun,

                Message = Message,

                MessageTimeout = MessageTimeout,

                MotiveChanges = MotiveChanges,
                MotiveDecay = MotiveDecay,
                PersonData = (short[])PersonData.Clone(),
                MotiveData = (short[])MotiveData.Clone(),
                HandObjectOld = (Contained[0] == null) ? (short)0 : Contained[0].ObjectID,
                RadianDirection = RadianDirection,
                KillTimeout = KillTimeout,
                DefaultSuits = DefaultSuits,
                DynamicSuits = DynamicSuits,
                Decoration = Decoration,

                BoundAppearances = BoundAppearances.ToArray(),
                BodyOutfit = BodyOutfit,
                HeadOutfit = HeadOutfit,
                SkinTone = SkinTone
            };
            SaveEnt(gameObj);
            return gameObj;
        }

        public virtual void Load(VMAvatarMarshal input)
        {
            base.Load(input);
            AvatarState = (VMIAvatarState)PlatformState;
            Animations = new List<VMAnimationState>();
            foreach (var anim in input.Animations)
            {
                var state = new VMAnimationState(anim);
                if (!input.TS1 || TS1AnimationActor.IsCompatible(this, state.Anim))
                    Animations.Add(state);
            }
            var carryState = (input.CarryAnimationState == null) ? null : new VMAnimationState(input.CarryAnimationState);
            CarryAnimationState = (carryState != null && input.TS1 && !TS1AnimationActor.IsCompatible(this, carryState.Anim)) ? null : carryState;
            ManualCarryActive = input.TS1 && input.ManualCarryActive;
            SuppressCarryActive = input.TS1 && input.SuppressCarryActive;
            var postureState = (input.PostureAnimationState == null) ? null : new VMAnimationState(input.PostureAnimationState);
            PostureAnimationState = (postureState != null && input.TS1 && !TS1AnimationActor.IsCompatible(this, postureState.Anim)) ? null : postureState;
            ManualPostureActive = input.TS1 && input.ManualPostureActive;
            Bit80SlowClock = input.TS1 && input.Bit80SlowClock;
            LastPostureIdle = input.TS1 ? input.LastPostureIdle : (short)-1;
            TS1AnimEngaged = input.TS1 && input.TS1AnimEngaged;
            TS1AnimEventsRun = input.TS1 ? input.TS1AnimEventsRun : 0;

            Message = input.Message;

            MessageTimeout = input.MessageTimeout;

            MotiveChanges = input.MotiveChanges;
            MotiveDecay = input.MotiveDecay;
            PersonData = input.PersonData;
            MotiveData = input.MotiveData;
            RadianDirection = input.RadianDirection;
            KillTimeout = input.KillTimeout;
            DefaultSuits = input.DefaultSuits;
            DynamicSuits = input.DynamicSuits;
            Decoration = input.Decoration;

            BoundAppearances = new HashSet<string>(input.BoundAppearances);

            if (VM.UseWorld)
            {
                foreach (var aprN in BoundAppearances)
                {
                    var apr = GetBoundAppearance(aprN);
                    if (apr != null) Avatar.AddAccessory(apr);
                }

                var oftProvider = Content.Content.Get().AvatarOutfits;
                if (oftProvider != null) { 
                    if (Decoration.Back != 0) Avatar.DecorationBack = oftProvider.Get(Decoration.Back);
                    if (Decoration.Head != 0) Avatar.DecorationHead = oftProvider.Get(Decoration.Head);
                    if (Decoration.Tail != 0) Avatar.DecorationTail = oftProvider.Get(Decoration.Tail);
                    if (Decoration.Shoes != 0) Avatar.DecorationShoes = oftProvider.Get(Decoration.Shoes);
                }
            }

            SkinTone = input.SkinTone;

            if (UseWorld)
            {
                WorldUI.ObjectID = ObjectID;
            }
        }

        public virtual void LoadCrossRef(VMAvatarMarshal input, VMContext context)
        {
            if (input.Contained.Length == 0)
            {
                input.Contained = new short[3];
                input.Contained[0] = input.HandObjectOld;
            }
            base.LoadCrossRef(input, context);
            foreach (var obj in Contained)
            {
                if (obj != null && obj is VMGameObject) ((ObjectComponent)obj.WorldUI).ForceDynamic = true;
            }
            //we need to fix the gender, since InitBodyData resets it.
            var gender = GetPersonData(VMPersonDataVariable.Gender);
            InitBodyData(context);
            SetPersonData(VMPersonDataVariable.Gender, gender);
            SetPersonData(VMPersonDataVariable.RenderDisplayFlags, GetPersonData(VMPersonDataVariable.RenderDisplayFlags));
            SetPersonData(VMPersonDataVariable.IsGhost, GetPersonData(VMPersonDataVariable.IsGhost));
            SetPersonData(VMPersonDataVariable.JobPerformance, GetPersonData(VMPersonDataVariable.JobPerformance));
            if (input.TS1)
            {
                SetPersonData(VMPersonDataVariable.CurrentOutfit, GetPersonData(VMPersonDataVariable.CurrentOutfit));
                var bodyStr = Object.Resource.Get<STR>(Object.OBJ.BodyStringID);
                HeadOutfit = new VMOutfitReference(bodyStr, true);
            }
            else
            {
                BodyOutfit = input.BodyOutfit;
                HeadOutfit = input.HeadOutfit;
            }
            
            if (UseWorld) ((AvatarComponent)WorldUI).blueprint = context.Blueprint;
        }
        #endregion
    }

    public enum VMAvatarType : byte
    {
        Adult,
        Child,
        Cat,
        Dog
    }

    public class VMAvatarDefaultSuits : VMSerializable
    {
        public VMOutfitReference Daywear;
        public VMOutfitReference Swimwear;
        public VMOutfitReference Sleepwear;

        public VMAvatarDefaultSuits(bool female)
        {
            Daywear = new VMOutfitReference(0x24C0000000D);
            Swimwear = new VMOutfitReference((ulong)((female) ? 0x620000000D : 0x5470000000D));
            Sleepwear = new VMOutfitReference((ulong)((female) ? 0x5150000000D : 0x5440000000D));
        }

        public VMAvatarDefaultSuits(BinaryReader reader)
        {
            Deserialize(reader);
        }

        public void SerializeInto(BinaryWriter writer)
        {
            Daywear.SerializeInto(writer);
            Swimwear.SerializeInto(writer);
            Sleepwear.SerializeInto(writer);
        }

        public void Deserialize(BinaryReader reader)
        {
            Daywear = new VMOutfitReference(reader);
            Swimwear = new VMOutfitReference(reader);
            Sleepwear = new VMOutfitReference(reader);
        }
    }

    public class VMAvatarDynamicSuits : VMSerializable
    {
        public ulong Daywear;
        public ulong Swimwear;
        public ulong Sleepwear;
        public ulong Costume;

        public VMAvatarDynamicSuits(bool female)
        {
            Daywear = 0x24C0000000D;
            Swimwear = (ulong)((female) ? 0x620000000D : 0x5470000000D);
            Sleepwear = (ulong)((female) ? 0x5150000000D : 0x5440000000D);
            Costume = Daywear;
        }

        public VMAvatarDynamicSuits(BinaryReader reader)
        {
            Deserialize(reader);
        }

        public void SerializeInto(BinaryWriter writer)
        {
            writer.Write(Daywear);
            writer.Write(Swimwear);
            writer.Write(Sleepwear);
            writer.Write(Costume);
        }

        public void Deserialize(BinaryReader reader)
        {
            Daywear = reader.ReadUInt64();
            Swimwear = reader.ReadUInt64();
            Sleepwear = reader.ReadUInt64();
            Costume = reader.ReadUInt64();
        }
    }

    public class VMAvatarDecoration : VMSerializable
    {
        public ulong Head;
        public ulong Back;
        public ulong Shoes;
        public ulong Tail;

        public VMAvatarDecoration()
        {
        }

        public VMAvatarDecoration(BinaryReader reader)
        {
            Deserialize(reader);
        }

        public void SerializeInto(BinaryWriter writer)
        {
            writer.Write(Head);
            writer.Write(Back);
            writer.Write(Shoes);
            writer.Write(Tail);
        }

        public void Deserialize(BinaryReader reader)
        {
            Head = reader.ReadUInt64();
            Back = reader.ReadUInt64();
            Shoes = reader.ReadUInt64();
            Tail = reader.ReadUInt64();
        }
    }
}

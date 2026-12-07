using System;
using System.Collections.Generic;
using System.Linq;
using FSO.SimAntics.Engine;
using FSO.Files.Utils;
using FSO.SimAntics.Model;
using FSO.Files.Formats.IFF.Chunks;
using FSO.LotView.Model;
using FSO.Common.TS1;
using FSO.SimAntics.Model.TS1Platform;

namespace FSO.SimAntics.Primitives
{
    // Finds a suitable action and queues it onto this sim. Used for pet free will.

    // How autonomy works in The Sims:
    // 
    // Each interaction has "motive advertisements" which determine how many autonomy points are given for each interaction.
    //
    // First, each motive is converted into an "effective motive" using the interaction contribution curves.
    // These curves generally make motive changes more evident at lower values, and cap them at a specific value.
    // This prevents people from considering sleeping at 50% energy, but also allows other motives like fun to use a much higher cap.
    // "Happy" is calculated as an average of all "effective motive"s, including mood.
    // (In Hot Date and onwards this may be weighted by the Happy Weight curves)
    //
    // For each interaction, we only evaluate it if it has the following properties:
    // - non-zero motive range for any advertisement
    // - object is not "occupied"
    // - object has use count of 0 (this will be really slow in freeso so we will skip it for now, TODO)
    // - if any advertisements have a non-zero minimum, they are only considered if the motive is below that minimum (TODO: VERIFY)
    // Interaction check trees are evaluated to see if they are usable. "Auto" is passed to the tree as 1 in param 0, indicating this is an autonomous check.
    // When evaluating an interaction's check tree, it may change the motive ad range and minimum.
    // I don't know if anything changes from 0, but if it does then that would really suck for performance.
    //
    // For each interaction a new Happy score is calculated based on the motive deltas applied to the sim's current motives.
    // Motive delta is divided by 1000 for some reason. I don't really agree with this, but it matches numbers with TS 1.0. May be different in HD+.
    // Personality is applied by **some factor** based on your personality, if present. Likely 0-1 multiplier for personality, 0-2 for skill.
    // Remember to re-apply the interaction curves to the new motives here.Room for optimisation to only update the motives that changed.
    //
    // Attenuation is very simple: Score / (1 + (Attenuation* Distance)). It is applied to the *distance from base happy*, which results in the final score.
    // Individual motive scores can be negative to discourage use of interactions at high motives.These are combined with positives from other motives.
    //
    // Final scores below certain values are ignored:
    // 1E-07 for visitors and family, 1E-06 for sims who are sitting. These constants are in FCNS 2 in global.iff.
    // That means negative scores are ignored. Motive ads when you're in the flat part of the curve are ignored.
    // 

    public class VMFindBestAction : VMPrimitiveHandler
    {
        public static VMPersonDataVariable[] VaryByTypes = new VMPersonDataVariable[]
        {
            VMPersonDataVariable.UnusedAndDoNotUse, //0
            VMPersonDataVariable.NicePersonality,
            VMPersonDataVariable.NicePersonality, //inverted
            VMPersonDataVariable.ActivePersonality,
            VMPersonDataVariable.ActivePersonality, //inverted
            VMPersonDataVariable.GenerousPersonality,
            VMPersonDataVariable.GenerousPersonality, //inverted
            VMPersonDataVariable.PlayfulPersonality,
            VMPersonDataVariable.PlayfulPersonality, //inverted
            VMPersonDataVariable.OutgoingPersonality,
            VMPersonDataVariable.OutgoingPersonality, //inverted
            VMPersonDataVariable.NeatPersonality,
            VMPersonDataVariable.NeatPersonality, //inverted


            VMPersonDataVariable.UnusedAndDoNotUse, // cleaning skill -- 13
            VMPersonDataVariable.CookingSkill, // cooking skill
            VMPersonDataVariable.CharismaSkill, // social skill *
            VMPersonDataVariable.MechanicalSkill, // repair skill *
            VMPersonDataVariable.UnusedAndDoNotUse, // gardening skill
            VMPersonDataVariable.UnusedAndDoNotUse, // music skill
            VMPersonDataVariable.CreativitySkill, // creativity skill
            VMPersonDataVariable.UnusedAndDoNotUse, // literacy skill
            VMPersonDataVariable.BodySkill, // physical skill *
            VMPersonDataVariable.LogicSkill // logic skill
        };

        public static VMMotive[] WeightMotives = new VMMotive[]
        {
            VMMotive.Energy,
            VMMotive.Comfort,
            VMMotive.Hunger,
            VMMotive.Hygiene,
            VMMotive.Bladder,
            VMMotive.Mood,
            VMMotive.Room,
            VMMotive.Social,
            VMMotive.Fun
        };

        /// <summary>Dayframe measurement aid (TS1 only): called once per decision when set. Null in normal runs.</summary>
        public static Action<VMFindBestActionTrace> TS1Trace;

        public static int[] MotiveToWeight = Enumerable.Range(0, 16).Select(motive => Array.IndexOf(WeightMotives, (VMMotive)motive)).ToArray();

        public override VMPrimitiveExitCode Execute(VMStackFrame context, VMPrimitiveOperand args)
        {
            if (context.VM.TS1 && !VM.FreeWill && context.Caller is VMAvatar person && FreeWillBlocks(context.VM, person))
                return VMPrimitiveExitCode.GOTO_FALSE; // SPEC-OPT-01 F3/F5: no choice is made and the queue is left untouched

            //if we already have some action, do nothing
            var better = context.Caller.Thread.Queue.FirstOrDefault(x => x.Priority > (context.Caller as VMAvatar).GetPersonData(VMPersonDataVariable.Priority));
            if (better != null) {
                context.StackObject = better.Callee;
                return VMPrimitiveExitCode.GOTO_TRUE;
            }

            var ents = new List<VMEntity>(context.VM.Context.ObjectQueries.WithAutonomy);
            var processed = new HashSet<short>();
            var caller = (VMAvatar)context.Caller;
            var pos1 = caller.Position;

            var visitor = (caller.GetPersonData(VMPersonDataVariable.PersonType) == 1);
            var child = (caller.IsChild && context.VM.TS1);
            var attenTable = visitor ? TTAB.VisitorAttenuationValues : TTAB.AttenuationValues;
            var global = Content.Content.Get().WorldObjectGlobals;
            var interactionCurve = child ? global.InteractionScoreChild : global.InteractionScore;
            var happyCurve = child ? global.HappyWeightChild : global.HappyWeight;

            var house = context.VM.GetGlobalValue(10);
            var lotType1 = house == 0 || VMTS1LotState.IsResidentialLot(house);
            var isStray = caller.IsPet && context.VM.TS1 && lotType1 && caller.GetPersonData(VMPersonDataVariable.GreetStatus) == 0 && caller.GetPersonData(VMPersonDataVariable.PersonType) != 0;

            // === HAPPY CALCULATION ===

            var newStyle = false;
            // TODO: new style
            var weights = newStyle ? new float[9] : new float[9] { 1, 1, 1, 1, 1, 1, 1, 1, 1 }; //TODO: weights from curves for new
            var totalWeight = weights.Sum();
            for (int i = 0; i < 9; i++) weights[i] /= totalWeight;
            var minScore = (caller.GetPersonData(VMPersonDataVariable.Posture) > 0) ? 1e-6 : 1e-7;

            var motives = WeightMotives.Select(x => caller.GetMotiveData(x));
            var happyParts = motives
                .Zip(interactionCurve, (motive, curve) => curve.GetPoint(motive))
                .Zip(weights, (motive, weight) => motive * weight)
                .ToArray();

            float baseHappy = happyParts.Sum();

            // Dayframe (TS1 only): the motive values and current room read by the SPEC-AUTO-01 scoring, and the optional trace.
            var ts1 = context.VM.TS1;
            var motiveValues = ts1 ? WeightMotives.Select(x => caller.GetMotiveData(x)).ToArray() : null;
            var callerRoom = ts1 ? context.VM.Context.GetObjectRoom(caller) : (ushort)0;
            var trace = (ts1 && TS1Trace != null) ? new VMFindBestActionTrace { Caller = caller, Motives = motiveValues } : null;

            List<VMPieMenuInteraction> validActions = new List<VMPieMenuInteraction>();
            foreach (var iobj in ents)
            {
                if (iobj.Position == LotTilePos.OUT_OF_WORLD) continue;
                var obj = iobj.MultitileGroup.GetInteractionGroupLeader(iobj);
                if (processed.Contains(obj.ObjectID) || (obj is VMGameObject && ((VMGameObject)obj).Disabled > 0)) continue;
                processed.Add(obj.ObjectID);

                // SPEC-AUTO-01 2.5 (D8): humans (pd65 <= 1) skip self; pets (pd65 > 1) may consider self.
                if (ts1 && obj == caller && caller.GetPersonData(VMPersonDataVariable.Gender) <= 1) continue;
                // SPEC-AUTO-01 1.10, 2.9 / A-AUTO-6 (D6): only pets consider OBJDType.SimType (7), with distance 0.
                bool isSimType = obj.Object.OBJ.ObjectType == FSO.Files.Formats.IFF.Chunks.OBJDType.SimType;
                if (ts1 && isSimType && !caller.IsPet) continue;

                if (isStray)
                {
                    if (!ts1 && obj is VMGameObject) continue;
                    //determine if the object is indoors
                    var roomID = context.VM.Context.GetObjectRoom(obj);
                    roomID = (ushort)Math.Max(0, Math.Min(context.VM.Context.RoomInfo.Length - 1, roomID));
                    var room = context.VM.Context.RoomInfo[roomID];
                    var outside = room.Room.IsOutside;
                    if (!outside) continue;
                }
                var pos2 = obj.Position;
                var distance = (ts1 && isSimType) ? 0f : (float)Math.Sqrt(Math.Pow(pos1.x - pos2.x, 2) + Math.Pow(pos1.y - pos2.y, 2) + Math.Pow((pos1.Level - pos2.Level) * 320, 2.0)) / 16.0f;
                var inUse = obj.GetFlag(VMEntityFlags.Occupied);

                if (obj.TreeTable == null) continue;
                foreach (var entry in obj.TreeTable.AutoInteractions)
                {
                    var id = entry.TTAIndex;
                    if (inUse && !obj.TreeTable.Interactions.Any(x => x.JoiningIndex == id)) continue;
                    var advertisements = entry.ActiveMotiveEntries; //TODO: cache this
                    if (advertisements.Length == 0) continue; //no ads on this object.

                    var action = obj.GetAction((int)id, caller, context.VM.Context, false);
                    TTAs ttas = obj.TreeTableStrings;

                    caller.ObjectData[(int)VMStackObjectVariable.HideInteraction] = 0;
                    var actionStrings = caller.Thread.CheckAction(action, true);

                    var pie = new List<VMPieMenuInteraction>();
                    if (actionStrings != null)
                    {
                        if (actionStrings.Count > 0)
                        {
                            foreach (var actionS in actionStrings)
                            {
                                if (actionS.Name == null) actionS.Name = ttas?.GetString((int)id) ?? "***MISSING***";
                                actionS.ID = (byte)id;
                                actionS.Entry = entry;
                                actionS.Global = false;
                                pie.Add(actionS);
                            }
                        }
                        else
                        {
                            if (ttas != null)
                            {
                                pie.Add(new VMPieMenuInteraction()
                                {
                                    Name = ttas.GetString((int)id),
                                    ID = (byte)id,
                                    Entry = entry,
                                    Global = false,
                                });
                            }
                        }
                    }
                    var first = pie.FirstOrDefault();
                    if (first != null && ts1)
                    {
                        // SPEC-AUTO-01 1.5-1.8, 1.12 and 3.2 with batch2 A-AUTO-5 (Dayframe, TS1 only).
                        var sameRoom = context.VM.Context.GetObjectRoom(obj) == callerRoom;
                        var cand = (trace != null) ? new VMFindBestActionTrace.Candidate { Callee = obj, Entry = entry, SameRoom = sameRoom, Distance = distance } : null;
                        float score = ScoreTS1(caller, entry, first.MotiveAdChanges, sameRoom, motiveValues, interactionCurve, weights, cand);
                        score -= baseHappy;
                        float atten = (entry.AttenuationCode == 0 || entry.AttenuationCode >= attenTable.Length) ?
                            entry.AttenuationValue : attenTable[entry.AttenuationCode];
                        score = score / (1 + atten * distance);
                        var kept = score > minScore;
                        if (kept)
                        {
                            // 3.2: one record per TTAB entry, whatever number of pie strings the check tree returned.
                            first.Score = score;
                            first.Callee = obj;
                            validActions.Add(first);
                        }
                        if (cand != null)
                        {
                            cand.Score = score;
                            cand.Kept = kept;
                            cand.Record = kept ? first : null;
                            trace.Scored.Add(cand);
                        }
                    }
                    else if (first != null)
                    {
                        // calculate score for this tree.
                        // start with the base happy value, and modify it for each motive changed.
                        float score = baseHappy;
                        for (int i = 0; i < advertisements.Length; i++)
                        {
                            var motiveI = advertisements[i].MotiveIndex;
                            var motiveScore = entry.MotiveEntries[motiveI];
                            short min = motiveScore.EffectRangeMinimum;
                            short max = motiveScore.EffectRangeDelta;
                            short personality = (short)motiveScore.PersonalityModifier;
                            if (first.MotiveAdChanges != null)
                            {
                                first.MotiveAdChanges.TryGetValue((0 << 16) | motiveI, out min);
                                first.MotiveAdChanges.TryGetValue((1 << 16) | motiveI, out max);
                                first.MotiveAdChanges.TryGetValue((2 << 16) | motiveI, out personality);
                            }

                            if (max == 0 && min > 0)
                            {
                                //invalid delta. do from 0..delta instead (fix child-talk preference?)
                                max = min;
                                min = 0;
                            }
                            max += min; //it's a delta, add min to it

                            var myMotive = caller.GetMotiveData((VMMotive)motiveI);
                            if (min != 0 && myMotive > min) continue;

                            // subtract the base contribution for this motive from happy
                            var weightInd = MotiveToWeight[motiveI];
                            if (weightInd == -1) continue;
                            score -= happyParts[weightInd];

                            float personalityMul = 1;
                            if (personality > 0 && personality < VaryByTypes.Length)
                            {
                                personalityMul = caller.GetPersonData(VaryByTypes[personality]);
                                personalityMul /= 1000f;
                                if (personality < 13)
                                {
                                    if ((personality & 1) == 0)
                                    {
                                        personalityMul = 1 - personalityMul;
                                    }
                                } else
                                {
                                    personalityMul *= 2;
                                }
                            }

                            // then add the new contribution for this motive.
                            score += interactionCurve[weightInd].GetPoint(myMotive + (max * personalityMul) / 1000f) * weights[weightInd];
                        }

                        // score relative to base
                        score -= baseHappy;
                        // modify score using attenuation
                        float atten = (entry.AttenuationCode == 0 || entry.AttenuationCode >= attenTable.Length) ?
                            entry.AttenuationValue : attenTable[entry.AttenuationCode];

                        score = score / (1 + atten * distance);

                        if (score > minScore)
                        {
                            foreach (var item in pie)
                            {
                                item.Score = score;
                                item.Callee = obj;
                                validActions.Add(first);
                            }
                        }
                    }
                    //if (attenScore != 0) attenScore += (int)context.VM.Context.NextRandom(31) - 15;
                    
                    //TODO: Lockout interactions that have been used before for a few sim hours (in ts1 ticks. same # of ticks for tso probably)
                    //TODO: special logic for socials?
                }
            }
            List<VMPieMenuInteraction> sorted = validActions.OrderByDescending(x => x.Score).ToList();
            if (ts1)
            {
                // SPEC-AUTO-01 3.4: N = random selection count (4 in Global.iff FCNS #2) - person data 18 / 2000, at least 1.
                var n = Math.Max(1, 4 - caller.GetPersonData(VMPersonDataVariable.LogicSkill) / 2000);
                sorted = TakeTopActions(sorted, n);
                var top = sorted.FirstOrDefault();
                if (trace != null)
                {
                    trace.N = n;
                    trace.Pool = sorted;
                }
                if (top == null)
                {
                    if (trace != null) { trace.ChosenRank = -1; TS1Trace?.Invoke(trace); }
                    return VMPrimitiveExitCode.GOTO_FALSE;
                }
                // 3.5, lot type 1 = residential (batch2 A-AUTO-3): index 0 without randomness when the lot is type 1 and not
                // (household Sim and the top record lacks AutoFirst); otherwise uniform among the top min(N, count).
                var household = caller.GetPersonData(VMPersonDataVariable.PersonType) == 0;
                var deterministic = lotType1 && !(household && !top.Entry.AutoFirst);
                var rank = deterministic ? 0 : (int)context.VM.Context.NextRandom((ulong)sorted.Count);
                if (trace != null)
                {
                    trace.LotType1 = lotType1;
                    trace.Deterministic = deterministic;
                    trace.ChosenRank = rank;
                    TS1Trace?.Invoke(trace);
                }
                return QueueSelection(context, sorted[rank]);
            }
            sorted = TakeTopActions(sorted, 4);
            var selection = sorted.FirstOrDefault();
            if (selection == null) return VMPrimitiveExitCode.GOTO_FALSE;
            if (!selection.Entry.AutoFirst)
            {
                // weighted random selection
                //var slice = sorted.Take(Math.Min(4, sorted.Count)).ToList();
                var totalScore = sorted.Sum(x => x.Score);
                var random = context.VM.Context.NextRandom(10000);

                float randomTotal = 0;
                for (int i=0; i < sorted.Count; i++)
                {
                    var action = sorted[i];
                    randomTotal += (sorted[i].Score / totalScore) * 10000;
                    if (random <= randomTotal)
                    {
                        selection = action;
                        break;
                    }
                }
            }

            return QueueSelection(context, selection);
        }

        private static VMPrimitiveExitCode QueueSelection(VMStackFrame context, VMPieMenuInteraction selection)
        {
            var qaction = selection.Callee.GetAction(selection.ID, context.Caller, context.VM.Context, false, new short[] { selection.Param0, 0, 0, 0 });
            if (qaction != null)
            {
                qaction.Priority = (short)VMQueuePriority.Autonomous;
                context.Caller.Thread.EnqueueAction(qaction);
                context.StackObject = selection.Callee;
                return VMPrimitiveExitCode.GOTO_TRUE;
            } else
            {
                return VMPrimitiveExitCode.GOTO_FALSE;
            }
        }

        /// <summary>
        /// SPEC-AUTO-01 1.6 / batch2 A-AUTO-5 row 4 (table 0x666A68): personality index k (1..22) -> person data field.
        /// Index 0 means no personality. Inverted (1000 - value) for the even k up to 12.
        /// </summary>
        public static readonly short[] TS1PersonalityField = { -1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 9, 10, 11, 12, 55, 55, 15, 55, 17, 18 };
        public static bool TS1PersonalityInverted(int k) => k >= 1 && k <= 12 && (k & 1) == 0;

        /// <summary>
        /// Delta (milli-motive units) of one ad record {personality k, base, scale} for a Sim, SPEC-AUTO-01 1.5 / A-AUTO-5 row 2:
        /// k == 0: base + scale; otherwise base + scale * p * 0.001, p = the person data field of k (0..1000; 1000 - value for the
        /// even k up to 12). No gate on the current motive, no skill doubling. A k past the table (none in content) counts as 0.
        /// </summary>
        public static float TS1AdDelta(VMAvatar caller, int k, int b, int scale, out int p)
        {
            p = -1;
            if (k <= 0 || k >= TS1PersonalityField.Length) return b + scale;
            p = caller.GetPersonData((VMPersonDataVariable)TS1PersonalityField[k]);
            if (TS1PersonalityInverted(k)) p = 1000 - p;
            return scale * p * 0.001f + b;
        }

        /// <summary>
        /// Predicted mood M1 (SPEC-AUTO-01 1.7): the weighted sum over the 9 scored motives of curve(motive + delta * 0.001).
        /// The ad record of each motive is the TTAB entry's {PersonalityModifier = k, EffectRangeMinimum = base,
        /// EffectRangeDelta = scale} (A-AUTO-5 row 1); a check tree change replaces only the field it set. 1.12: when the
        /// object's room differs from the Sim's, the Room (motive 13) record's scale becomes -base.
        /// </summary>
        private static float ScoreTS1(VMAvatar caller, TTABInteraction entry, Dictionary<int, short> changes, bool sameRoom,
            short[] motiveValues, TS1Curve[] curves, float[] weights, VMFindBestActionTrace.Candidate cand)
        {
            float m1 = 0;
            for (int w = 0; w < WeightMotives.Length; w++)
            {
                int motiveI = (int)WeightMotives[w];
                int b = 0, scale = 0, k = 0;
                if (motiveI < entry.MotiveEntries.Length)
                {
                    var ad = entry.MotiveEntries[motiveI];
                    b = ad.EffectRangeMinimum;
                    scale = ad.EffectRangeDelta;
                    k = ad.PersonalityModifier;
                }
                if (changes != null)
                {
                    short v;
                    if (changes.TryGetValue((0 << 16) | motiveI, out v)) b = v;
                    if (changes.TryGetValue((1 << 16) | motiveI, out v)) scale = v;
                    if (changes.TryGetValue((2 << 16) | motiveI, out v)) k = (ushort)v;
                }
                var scaleIn = scale;
                if (motiveI == (int)VMMotive.Room && !sameRoom) scale = -b;
                int p;
                var delta = TS1AdDelta(caller, k, b, scale, out p);
                m1 += curves[w].GetPoint(motiveValues[w] + delta * 0.001f) * weights[w];
                if (cand != null)
                {
                    cand.Base[w] = b; cand.Scale[w] = scaleIn; cand.Personality[w] = k; cand.P[w] = p; cand.Delta[w] = delta;
                }
            }
            return m1;
        }

        /// <summary>
        /// SPEC-OPT-01 F3 (test reproduced literally; F4: everyone else, pets included, keeps autonomy). With Free Will off,
        /// find best action returns false for (i) a person with person data 32 == 0 and (person data 65 &amp; 6) == 0, and
        /// (ii) a person with person data 32 != 0, person data 61 equal to the lot's family number and person data 65 &lt;= 1.
        /// Port mapping of "the lot's family number": the family of the house currently loaded, VMTS1LotState.CurrentFamily
        /// (set by ActivateFamily, which also writes it to global 9 and is what VerifyFamily writes into person data 61 of
        /// its members); its FAMI ChunkID is the value person data 61 (TS1FamilyNumber) holds. With no family loaded there is
        /// no lot family number and rule (ii) matches nobody (-1).
        /// </summary>
        public static bool FreeWillBlocks(VM vm, VMAvatar person)
        {
            var type = person.GetPersonData(VMPersonDataVariable.PersonType);
            var flags = person.GetPersonData(VMPersonDataVariable.Gender);
            if (type == 0) return (flags & 6) == 0;
            int lotFamily = vm.TS1State?.CurrentFamily?.ChunkID ?? -1;
            return person.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == lotFamily && flags <= 1;
        }

        private List<VMPieMenuInteraction> TakeTopActions(List<VMPieMenuInteraction> list, int count)
        {
            var result = new List<VMPieMenuInteraction>();
            foreach (var action in list)
            {
                var users = action.Callee.GetValue(VMStackObjectVariable.UseCount);
                if (users == 0 || action.Callee.TreeTable.Interactions.Any(x => x.JoiningIndex == action.ID))
                {
                    result.Add(action);
                    if (result.Count >= count) break;
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Dayframe measurement aid (TS1 only): one find best interaction decision, handed to VMFindBestAction.TS1Trace when set.
    /// Scored = every entry that passed its check tree (Kept = above the score threshold, i.e. a record in the list);
    /// Pool = the sorted top min(N, count) records; ChosenRank = the picked index in Pool (-1 when the list is empty).
    /// </summary>
    public class VMFindBestActionTrace
    {
        public class Candidate
        {
            public VMEntity Callee;
            public TTABInteraction Entry;
            public bool SameRoom, Kept;
            public float Score, Distance;
            public VMPieMenuInteraction Record;
            // Per scored motive, WeightMotives order: base, scale (after check-tree changes, before the room rule), k, p (-1 = none), delta.
            public int[] Base = new int[9], Scale = new int[9], Personality = new int[9], P = new int[9];
            public float[] Delta = new float[9];
        }
        public VMAvatar Caller;
        public short[] Motives;
        public List<Candidate> Scored = new List<Candidate>();
        public List<VMPieMenuInteraction> Pool;
        public int N, ChosenRank;
        public bool LotType1, Deterministic;
    }

    public class VMFindBestActionOperand : VMPrimitiveOperand
    {
        #region VMPrimitiveOperand Members
        public void Read(byte[] bytes)
        {
            using (var io = IoBuffer.FromBytes(bytes, ByteOrder.LITTLE_ENDIAN))
            {
            }
        }

        public void Write(byte[] bytes) { }
        #endregion
    }
}

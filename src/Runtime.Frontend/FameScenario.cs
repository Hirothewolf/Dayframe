using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Model;
using FSO.SimAntics.Model.TS1Platform;
using FSO.SimAntics.Primitives;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// DF-FAME-01, in game. Runs the real Generic TS1 Call primitive (34 promote, 36 demote) on a Sim of
// the loaded lot. fame.iff is loaded by the game, and friends come from the live neighbourhood.
// Every person-data and neighbourhood value it touches is restored afterwards; nothing is saved.
internal sealed class FameScenario
{
    public FameScenarioReport Report { get; } = new();
    public bool Finished { get; private set; }
    private bool started;

    public void Update(TS1GameScreen screen, int readyFrames)
    {
        if (started || readyFrames < 150 || screen.vm?.Ready != true) return;
        started = true;
        GameThread.NextUpdate(_ =>
        {
            try { Run(screen.vm); }
            catch (Exception e) { Report.Error = e.ToString(); }
            finally
            {
                Report.Success = Report.Error == null && Report.RulesLoaded && Report.Checks.Count > 0 && Report.Checks.All(c => c.Passed);
                Finished = true;
            }
        });
    }

    private void Run(VM vm)
    {
        var avatars = vm.Context.ObjectQueries.Avatars.OfType<VMAvatar>().ToList();
        var sim = avatars.FirstOrDefault(a => a.GetPersonData(VMPersonDataVariable.NeighborId) > 0
            && a.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) > 0);
        if (sim == null) { Report.Error = "No family Sim with a neighbour ID on the lot."; return; }
        var rules = TS1Fame.Rules;
        Report.RulesLoaded = rules != null;
        if (rules == null) { Report.Error = "GameData/fame.iff was not loaded."; return; }

        var provider = Content.Get().Neighborhood;
        short simId = sim.GetPersonData(VMPersonDataVariable.NeighborId);
        short family = sim.GetPersonData(VMPersonDataVariable.TS1FamilyNumber);
        var simEntry = provider.GetNeighborByID(simId);
        var onLot = new HashSet<short>(avatars.Select(a => a.GetPersonData(VMPersonDataVariable.NeighborId)));
        var friend = provider.Neighbors.NeighbourByID.Values.FirstOrDefault(n => n.NeighbourID != simId && !onLot.Contains(n.NeighbourID)
            && n.PersonData != null && n.PersonData.Length > (int)VMPersonDataVariable.TS1FameStarPower && n.Relationships != null
            && n.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber] != 0 && n.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber] != family);
        Report.Sim = $"{sim.Name} (neighbour {simId}, family {family})";
        Report.Friend = friend == null ? null : $"{friend.Name} (neighbour {friend.NeighbourID}, family {friend.PersonData[(int)VMPersonDataVariable.TS1FamilyNumber]})";

        // Everything the cases change, so it can be put back.
        var touched = new[] { VMPersonDataVariable.TS1FameStarPower, VMPersonDataVariable.TS1FameScore, VMPersonDataVariable.TS1FameStarHighWatermark }
            .Concat(TS1FameRules.Skills).ToArray();
        var savedSim = touched.ToDictionary(v => v, v => sim.GetPersonData(v));
        var savedSimNeighbour = simEntry?.PersonData?.ToArray();
        short? savedFriendStars = friend?.PersonData[(int)VMPersonDataVariable.TS1FameStarPower];
        List<short>? savedSimToFriend = null, savedFriendToSim = null;
        if (friend != null && simEntry?.Relationships != null)
        {
            savedSimToFriend = simEntry.Relationships.TryGetValue(friend.NeighbourID, out var a) ? new List<short>(a) : null;
            savedFriendToSim = friend.Relationships.TryGetValue(simId, out var b) ? new List<short>(b) : null;
        }

        try
        {
            Report.BaselineFriendsStarPower = TS1Fame.FriendsStarPower(sim, vm);
            RunCases(sim, rules, simEntry, friend, simId);
        }
        finally
        {
            foreach (var pair in savedSim) sim.SetPersonData(pair.Key, pair.Value);
            if (savedSimNeighbour != null && simEntry != null) simEntry.PersonData = savedSimNeighbour;
            if (friend != null)
            {
                friend.PersonData[(int)VMPersonDataVariable.TS1FameStarPower] = savedFriendStars ?? 0;
                Restore(simEntry!.Relationships, friend.NeighbourID, savedSimToFriend);
                Restore(friend.Relationships, simId, savedFriendToSim);
            }
            Report.Restored = touched.All(v => sim.GetPersonData(v) == savedSim[v]);
        }
    }

    private void RunCases(VMAvatar sim, TS1FameRules rules, Neighbour? simEntry, Neighbour? friend, short simId)
    {
        void Set(short level, int score, short watermark, int skillLevel)
        {
            sim.SetPersonData(VMPersonDataVariable.TS1FameStarPower, level);
            sim.SetPersonData(VMPersonDataVariable.TS1FameScore, (short)score);
            sim.SetPersonData(VMPersonDataVariable.TS1FameStarHighWatermark, watermark);
            for (int i = 0; i < TS1FameRules.Skills.Length; i++)
                sim.SetPersonData(TS1FameRules.Skills[i], (short)(skillLevel < 0 ? 0 : rules.SkillLevelNeeded(i, skillLevel) * 100));
        }
        VMPrimitiveExitCode Call(VMGenericTS1CallMode mode) => new VMGenericTS1Call().Execute(
            new VMStackFrame { Thread = sim.Thread, Caller = sim, Callee = sim, StackObject = sim },
            new VMGenericTS1CallOperand { Call = mode });
        short Level() => sim.GetPersonData(VMPersonDataVariable.TS1FameStarPower);
        short Watermark() => sim.GetPersonData(VMPersonDataVariable.TS1FameStarHighWatermark);
        void Check(string name, VMPrimitiveExitCode result, VMPrimitiveExitCode expected, short expectedLevel, short? expectedWatermark = null)
        {
            var passed = result == expected && Level() == expectedLevel && (expectedWatermark == null || Watermark() == expectedWatermark);
            Report.Checks.Add(new FameCheck(name, passed, $"result={result}, level={Level()}, watermark={Watermark()}"));
        }

        // Use only the friends threshold of level 0..3 (0) unless the friend case below sets one up.
        Set(0, rules.ScoreNeeded(0), 0, 0);
        Check("34 promotes 0 -> 1 when the level-0 score is reached", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_TRUE, 1, 1);

        Set(1, rules.ScoreNeeded(1) - 1, 1, 1);
        Check("34 does not promote one point below the score", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 1);

        Set(1, rules.ScoreNeeded(1), 1, 1);
        sim.SetPersonData(VMPersonDataVariable.CharismaSkill, (short)(rules.SkillLevelNeeded(2, 1) * 100 - 1));
        Check("34 does not promote when one skill is a point short", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 1);

        Set(1, rules.ScoreNeeded(1), 1, 1);
        Check("34 promotes 1 -> 2 with score and skills (one level only)", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_TRUE, 2, 2);

        Set(3, rules.ScoreNeeded(2) - 1, 3, -1);
        Check("36 demotes 3 -> 2 below the level-2 score; the watermark stays", Call(VMGenericTS1CallMode.DemoteFameIfNeeded), VMPrimitiveExitCode.GOTO_TRUE, 2, 3);

        Set(3, rules.ScoreNeeded(2), 3, -1);
        Check("36 keeps level 3 at the level-2 score", Call(VMGenericTS1CallMode.DemoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 3);

        Set(10, short.MaxValue, 10, 9);
        Check("34 never promotes Superstar (10)", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 10);

        // Friends: level 4 is the first level that needs friends' star power.
        int needed = rules.FriendStarPowerNeeded(4);
        if (friend == null || simEntry?.Relationships == null || needed <= 0 || Report.BaselineFriendsStarPower * TS1FameRules.FriendStarPowerScale >= needed)
        {
            Report.FriendCasesSkipped = "no neighbour from another family, or existing friends already meet level 4";
            return;
        }
        var halfStars = (short)Math.Ceiling(needed / TS1FameRules.FriendStarPowerScale - Report.BaselineFriendsStarPower);
        void Relate(short simToFriend, short friendToSim)
        {
            SetDaily(simEntry.Relationships, friend.NeighbourID, simToFriend);
            SetDaily(friend.Relationships, simId, friendToSim);
        }

        Set(4, rules.ScoreNeeded(4), 4, 4);
        friend.PersonData[(int)VMPersonDataVariable.TS1FameStarPower] = 0;
        Relate(TS1FameRules.FriendDailyRelationshipMin, TS1FameRules.FriendDailyRelationshipMin);
        Check("34 does not promote 4 -> 5 without friends' star power", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 4);

        Set(4, rules.ScoreNeeded(4), 4, 4);
        friend.PersonData[(int)VMPersonDataVariable.TS1FameStarPower] = halfStars;
        Check($"34 promotes 4 -> 5 with a mutual friend of {halfStars} half stars", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_TRUE, 5, 5);

        Set(4, rules.ScoreNeeded(4), 4, 4);
        Relate(TS1FameRules.FriendDailyRelationshipMin, (short)(TS1FameRules.FriendDailyRelationshipMin - 1));
        Check("34 does not count a friend whose relationship back is 24", Call(VMGenericTS1CallMode.PromoteFameIfNeeded), VMPrimitiveExitCode.GOTO_FALSE, 4);
    }

    private static void SetDaily(Dictionary<int, List<short>> relationships, int target, short daily)
    {
        if (!relationships.TryGetValue(target, out var values)) relationships[target] = values = new List<short>();
        if (values.Count == 0) values.Add(daily);
        else values[0] = daily;
    }

    private static void Restore(Dictionary<int, List<short>> relationships, int target, List<short>? saved)
    {
        if (saved == null) relationships.Remove(target);
        else relationships[target] = saved;
    }
}

public sealed record FameCheck(string Name, bool Passed, string Detail);

public sealed class FameScenarioReport
{
    public bool Success { get; set; }
    public string? Error { get; set; }
    public bool RulesLoaded { get; set; }
    public string? Sim { get; set; }
    public string? Friend { get; set; }
    public int BaselineFriendsStarPower { get; set; }
    public string? FriendCasesSkipped { get; set; }
    public bool Restored { get; set; }
    public List<FameCheck> Checks { get; } = [];
}

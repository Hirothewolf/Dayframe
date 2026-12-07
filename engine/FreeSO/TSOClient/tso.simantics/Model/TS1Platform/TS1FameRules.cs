using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using System;
using System.Linq;

namespace FSO.SimAntics.Model.TS1Platform
{
    /// <summary>
    /// Superstar fame (Generic TS1 Calls 34 and 36) as the game implements it. See Dayframe
    /// docs/NATIVE_BEHAVIOUR_TS1.md section 1.
    ///
    /// Levels are half stars: 0 (Nobody) to 10 (Superstar). Entry k of each GameData/fame.iff table
    /// is what a Sim needs to rise from level k to k+1:
    /// - STR# 5: fame score;
    /// - STR# 4: friends' star power;
    /// - STR# 6: six skill levels.
    /// Pure: no VM or file access, so it can be tested with synthetic tables.
    /// </summary>
    public sealed class TS1FameRules
    {
        public const int MaxLevel = 10;
        public const int LevelCount = MaxLevel + 1;

        /// <summary>A Sim counts as a friend when the daily relationship is at least this in both directions.</summary>
        public const int FriendDailyRelationshipMin = 25;

        /// <summary>Friends' star power is summed in half stars and compared with the table in stars.</summary>
        public const float FriendStarPowerScale = 0.5f;

        /// <summary>The skills of STR# 6, in table order. Each one is read in points (100 per skill level).</summary>
        public static readonly VMPersonDataVariable[] Skills =
        {
            VMPersonDataVariable.CookingSkill,
            VMPersonDataVariable.MechanicalSkill,
            VMPersonDataVariable.CharismaSkill,
            VMPersonDataVariable.BodySkill,
            VMPersonDataVariable.LogicSkill,
            VMPersonDataVariable.CreativitySkill
        };

        private readonly int[] scoreNeeded;
        private readonly int[] friendStarPowerNeeded;
        private readonly int[][] skillLevelNeeded; // [skill][level]

        public TS1FameRules(int[] scoreNeeded, int[] friendStarPowerNeeded, int[][] skillLevelNeeded)
        {
            if (scoreNeeded?.Length != LevelCount || friendStarPowerNeeded?.Length != LevelCount
                || skillLevelNeeded?.Length != Skills.Length || skillLevelNeeded.Any(levels => levels?.Length != LevelCount))
                throw new ArgumentException("Fame rules need " + LevelCount + " levels and " + Skills.Length + " skills.");
            this.scoreNeeded = (int[])scoreNeeded.Clone();
            this.friendStarPowerNeeded = (int[])friendStarPowerNeeded.Clone();
            this.skillLevelNeeded = skillLevelNeeded.Select(levels => (int[])levels.Clone()).ToArray();
        }

        public int ScoreNeeded(int level) => scoreNeeded[level];
        public int FriendStarPowerNeeded(int level) => friendStarPowerNeeded[level];
        public int SkillLevelNeeded(int skill, int level) => skillLevelNeeded[skill][level];

        /// <summary>
        /// Generic call 34: true when a Sim at <paramref name="level"/> meets all three requirements
        /// of that level and rises one level.
        /// </summary>
        public bool CanPromote(int level, int score, Func<VMPersonDataVariable, int> skillPoints, int friendsStarPower)
        {
            if (level < 0 || level >= MaxLevel || skillPoints == null) return false;
            if (score < scoreNeeded[level]) return false;
            for (int skill = 0; skill < Skills.Length; skill++)
            {
                if (skillLevelNeeded[skill][level] * 100 > skillPoints(Skills[skill])) return false;
            }
            return friendStarPowerNeeded[level] <= friendsStarPower * FriendStarPowerScale;
        }

        /// <summary>Generic call 36: true when the score fell below what the current level needed, so the Sim drops one level.</summary>
        public bool ShouldDemote(int level, int score) => level > 0 && level <= MaxLevel && score < scoreNeeded[level - 1];

        public static bool AreFriends(int dailyAToB, int dailyBToA) =>
            dailyAToB >= FriendDailyRelationshipMin && dailyBToA >= FriendDailyRelationshipMin;

        /// <summary>
        /// Reads STR# 5, 4 and 6 from fame.iff, using the English set only: the numeric tables have
        /// no other language set. Returns null when a table is missing or malformed.
        /// </summary>
        public static TS1FameRules FromIff(IffFile fame)
        {
            var score = ReadNumbers(fame?.Get<STR>(5));
            var friends = ReadNumbers(fame?.Get<STR>(4));
            var skillRows = fame?.Get<STR>(6);
            if (score == null || friends == null || skillRows == null || skillRows.Length < LevelCount) return null;

            var skills = Enumerable.Range(0, Skills.Length).Select(_ => new int[LevelCount]).ToArray();
            for (int level = 0; level < LevelCount; level++)
            {
                var parts = (skillRows.GetString(level, STRLangCode.EnglishUS) ?? "").Split(',');
                if (parts.Length < Skills.Length) return null;
                for (int skill = 0; skill < Skills.Length; skill++)
                {
                    if (!int.TryParse(parts[skill].Trim(), out skills[skill][level])) return null;
                }
            }
            return new TS1FameRules(score, friends, skills);
        }

        private static int[] ReadNumbers(STR table)
        {
            if (table == null || table.Length < LevelCount) return null;
            var values = new int[LevelCount];
            for (int level = 0; level < LevelCount; level++)
            {
                if (!int.TryParse((table.GetString(level, STRLangCode.EnglishUS) ?? "").Trim(), out values[level])) return null;
            }
            return values;
        }
    }
}

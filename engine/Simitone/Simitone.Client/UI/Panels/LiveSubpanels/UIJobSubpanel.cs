using System;
using System.Collections.Generic;
using System.IO;
using Simitone.Client.UI.Screens;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Controls;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Client.GameContent;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FSO.Content;
using FSO.Content.Model;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics.Model;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Client;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIJobSubpanel : UISubpanel
    {
        private const int SchoolIconRow = 11; // JobIconMultiPopup.bmp row 11 = open book (TS1 School / Boletim)
        private const int PetIconRow = 19;    // JobIconMultiPopup.bmp row 19 = animal care silhouette

        private static readonly VMPersonDataVariable[] SkillInd = new VMPersonDataVariable[]
        {
            VMPersonDataVariable.CookingSkill,
            VMPersonDataVariable.MechanicalSkill,
            VMPersonDataVariable.CharismaSkill,
            VMPersonDataVariable.BodySkill,
            VMPersonDataVariable.LogicSkill,
            VMPersonDataVariable.CreativitySkill
        };

        // TS1 Unleashed pet skill mapping (OBSERVED in Behavior.iff STR# 200):
        // 10 = Housebreaking (Cooking), 11 = Obedience (Charisma), 12 = Tricks (Mechanical), 17 = Hunting/Body.
        private static readonly VMPersonDataVariable[] PetSkillInd = new VMPersonDataVariable[]
        {
            VMPersonDataVariable.CookingSkill,
            VMPersonDataVariable.CharismaSkill,
            VMPersonDataVariable.MechanicalSkill,
            VMPersonDataVariable.BodySkill
        };

        // Shared lazy cache of TS1 career/fame icon sheets and Live.iff.
        private static Texture2D CachedJobIconsSheet;
        private static Texture2D CachedFameIconTex;
        private static Texture2D CachedFallbackJobIcon;
        private static bool IconSheetsChecked;
        private static IffFile CachedLiveIff;
        private static bool LiveIffChecked;
        private static Texture2D CachedQueryTitleTex;

        /// <summary>
        /// Draws a translucent UIQueryPanel-style card (Dayframe df_query_title.png 45px rounded header + dark body + thin rule).
        /// Shared by Job, Inventory, Relationships and Personality details cards for 100% native visual cohesion without double-blending.
        /// </summary>
        public static void DrawQueryStyleCard(UIElement el, UISpriteBatch batch, int cardW, int cardH)
        {
            var gd = batch.GraphicsDevice;
            if (CachedQueryTitleTex == null || CachedQueryTitleTex.IsDisposed)
            {
                try { CachedQueryTitleTex = Content.Get()?.CustomUI?.Get("df_query_title.png")?.Get(gd); }
                catch { CachedQueryTitleTex = null; }
            }
            var px = FSO.Common.Utils.TextureGenerator.GetPxWhite(gd);
            const int hdrH = 45;
            if (CachedQueryTitleTex != null && !CachedQueryTitleTex.IsDisposed && cardW >= 90)
            {
                // DF-UI-08 (0056): df_query_title carries its final colour (NavyDeep 84%, gold edge on the caps): white tint.
                el.DrawLocalTexture(batch, CachedQueryTitleTex, new Rectangle(0, 0, 45, hdrH), Vector2.Zero, Vector2.One, Color.White);
                if (cardW > 90)
                {
                    el.DrawLocalTexture(batch, px, null, new Vector2(45, 0), new Vector2(cardW - 90, hdrH), UIStyle.Current.Bg);
                    el.DrawLocalTexture(batch, px, null, new Vector2(45, 0), new Vector2(cardW - 90, 1), UIStyle.Current.Accent);
                }
                el.DrawLocalTexture(batch, CachedQueryTitleTex, new Rectangle(45, 0, 45, hdrH), new Vector2(cardW - 45, 0), Vector2.One, Color.White);
            }
            else
            {
                el.DrawLocalTexture(batch, px, null, Vector2.Zero, new Vector2(cardW, hdrH), UIStyle.Current.Bg);
                el.DrawLocalTexture(batch, px, null, Vector2.Zero, new Vector2(cardW, 1), UIStyle.Current.Accent);
            }
            if (cardH > hdrH)
            {
                // Body NavyDeep ~98%, a 1 px dark gold separator under the title and around the body, no grid.
                var rule = UIStyle.Current.GoldDark;
                el.DrawLocalTexture(batch, px, null, new Vector2(0, hdrH), new Vector2(cardW, cardH - hdrH), UIStyle.Current.TitleBg);
                el.DrawLocalTexture(batch, px, null, new Vector2(14, hdrH), new Vector2(Math.Max(1, cardW - 28), 1), rule);
                if (cardH > hdrH + 1)
                {
                    el.DrawLocalTexture(batch, px, null, new Vector2(0, hdrH + 1), new Vector2(1, cardH - hdrH - 1), rule);
                    el.DrawLocalTexture(batch, px, null, new Vector2(cardW - 1, hdrH + 1), new Vector2(1, cardH - hdrH - 1), rule);
                    el.DrawLocalTexture(batch, px, null, new Vector2(0, cardH - 1), new Vector2(cardW, 1), rule);
                }
            }
        }

        public UILabel PerformanceTitle;
        public UIMotiveBar PerformanceBar;
        public UILabel JobTitle;
        public UILabel SalaryTitle;
        public UILabel FriendsReqLabel;
        public UILabel PromotionLabel;

        // Public read-only inspection state for automated checks.
        public string ActiveModeKind { get; private set; } = "";
        public string CurrentGradeText { get; private set; } = "";
        public string CurrentJobTitleText { get; private set; } = "";
        public string CurrentRequirementsText { get; private set; } = "";
        public string CurrentDetailsDescription { get; private set; } = "";
        public string CurrentDetailsMeta { get; private set; } = "";
        public string CurrentDetailsFooter { get; private set; } = "";
        public bool DetailsCardVisible => DetailsCard != null && DetailsCard.Visible;
        public int CareerIconWidth => CareerIcon?.TargetWidth ?? 0;
        public int CareerIconHeight => CareerIcon?.TargetHeight ?? 0;

        private UICareerIconDisplay CareerIcon;
        private UISkillDisplay[] Skills;
        private UILabel[] SkillLabels;
        private UISchoolGradeSummary SchoolSummary;
        private UIJobDetailsCard DetailsCard;
        private UIMouseEventRef HoverRegion;

        private bool HoverDetails;
        private bool PinnedDetails;
        private short LastAvatarObjId = -1;
        private string LastModeKind = "";
        private JobLevel LastJobLevel;
        private int LastJobType = int.MinValue;
        private int LastLevelIndex = int.MinValue;
        private int LastFriendsCount = -1;
        private int LastFameState = -1;
        private int LastGender = -1;
        private int[] LastSkillValues = new int[6] { -1, -1, -1, -1, -1, -1 };
        private int[] LastSkillNeeded = new int[6] { -1, -1, -1, -1, -1, -1 };
        private string RawJobTitle = "";
        private string RawSalaryText = "";
        private string RawPromotionText = "";
        private string RawPerformanceText = "";
        private string RawFriendsText = "";
        private readonly string[] RawSkillLabels = new string[6] { "", "", "", "", "", "" };

        public int LastPerformance = int.MinValue;

        public UIJobSubpanel(TS1GameScreen game) : base(game)
        {
            EnsureIconSheetsLoaded();

            CareerIcon = new UICareerIconDisplay();
            CareerIcon.Position = new Vector2(14, 8);
            Add(CareerIcon);

            JobTitle = new UILabel();
            JobTitle.Caption = Loc("Unemployed", "Desempregado/a");
            InitLabel(JobTitle, 14);

            SalaryTitle = new UILabel();
            SalaryTitle.Caption = "";
            InitLabel(SalaryTitle, 12);
            SalaryTitle.CaptionStyle.Color = UIStyle.Current.Accent;

            PerformanceTitle = new UILabel();
            PerformanceTitle.Caption = Loc("Performance", "Desempenho");
            InitLabel(PerformanceTitle, 11);
            PerformanceTitle.CaptionStyle.Color = UIStyle.Current.SecondaryText;

            PerformanceBar = new UIMotiveBar();
            PerformanceBar.GoldStyle = true; // DF-UI-08 (0056): gold pill on a navy track
            DynamicOverlay.Add(PerformanceBar);

            FriendsReqLabel = new UILabel();
            FriendsReqLabel.Caption = "";
            InitLabel(FriendsReqLabel, 12);

            PromotionLabel = new UILabel();
            PromotionLabel.Caption = "";
            PromotionLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
            InitLabel(PromotionLabel, 11);
            PromotionLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;

            Skills = new UISkillDisplay[6];
            SkillLabels = new UILabel[6];
            for (int i = 0; i < 6; i++)
            {
                Skills[i] = new UISkillDisplay();
                Add(Skills[i]);

                var name = new UILabel();
                name.Caption = GetSkillName(i);
                InitLabel(name, 12);
                SkillLabels[i] = name;
            }

            SchoolSummary = new UISchoolGradeSummary();
            SchoolSummary.Visible = false;
            Add(SchoolSummary);

            DetailsCard = new UIJobDetailsCard();
            DetailsCard.Visible = false;
            DynamicOverlay.Add(DetailsCard);

            HoverRegion = ListenForMouse(new Rectangle(0, 0, 320, 128), HandleHoverMouse);

            LayoutControls();
        }

        private void HandleHoverMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) HoverDetails = true;
            else if (type == UIMouseEventType.MouseOut) HoverDetails = false;
            else if (type == UIMouseEventType.MouseDown) PinnedDetails = !PinnedDetails;
        }

        /// <summary>Deterministically opens or hides the hover/tap details card (used by UI and automated checks).</summary>
        public void SetDetailsVisible(bool visible)
        {
            PinnedDetails = visible;
            HoverDetails = visible;
            UpdateDetailsVisibility();
        }

        private void UpdateDetailsVisibility()
        {
            if (DetailsCard == null) return;
            bool show = (HoverDetails || PinnedDetails) && Opacity >= 0.95f && !string.IsNullOrEmpty(DetailsCard.TitleText);
            DetailsCard.Visible = show;
        }

        private static string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);

        private static string GetSkillName(int idx)
        {
            return ContentStrings.Tr($"@skill.name.{idx}");
        }

        private static string GetSkillShort(int idx)
        {
            return ContentStrings.Tr($"@skill.short.{idx}");
        }

        private static string GetPetSkillName(int idx)
        {
            return ContentStrings.Tr($"@petskill.{idx}");
        }

        private static string GetFameTitle(int idx)
        {
            return ContentStrings.Tr($"@fame.title.{Math.Max(0, Math.Min(10, idx))}");
        }

        private static string SafeUIText(string table, string idx, string fallbackEn, string fallbackPt)
        {
            try
            {
                var s = GameFacade.Strings?.GetString(table, idx);
                if (!string.IsNullOrWhiteSpace(s) && !s.StartsWith("???")) return s.Trim();
            }
            catch { }
            return Loc(fallbackEn, fallbackPt);
        }

        private static string GetExactLangString(STR str, int idx, STRLangCode lang)
        {
            if (str == null || idx < 0) return null;
            try
            {
                var set = str.GetLanguageSet(lang);
                if (set?.Strings != null && idx < set.Strings.Length)
                {
                    var v = set.Strings[idx]?.Value;
                    if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
                }
            }
            catch { }
            return null;
        }

        private static string GetLocalizedWorkString(STR str, int idx)
        {
            if (str == null || idx < 0) return null;
            var s = GetExactLangString(str, idx, STR.DisplayLangCode);
            if (!string.IsNullOrEmpty(s)) return s;
            try
            {
                var fb = str.GetString(idx, STR.DisplayLangCode);
                if (!string.IsNullOrWhiteSpace(fb)) return fb.Trim();
            }
            catch { }
            return null;
        }

        private static IffFile EnsureLiveIffLoaded()
        {
            if (LiveIffChecked) return CachedLiveIff;
            LiveIffChecked = true;
            try
            {
                var content = Content.Get();
                CachedLiveIff = content?.TS1Global?.Get("Live.iff") as IffFile
                    ?? content?.TS1Global?.Get(@"GameData\Live.iff") as IffFile
                    ?? content?.TS1Global?.Get("GameData/Live.iff") as IffFile;
                if (CachedLiveIff == null)
                {
                    string basePath = content?.TS1BasePath;
                    if (string.IsNullOrEmpty(basePath)) basePath = Content.TS1HybridBasePath;
                    if (!string.IsNullOrEmpty(basePath))
                    {
                        var livePath = Path.Combine(basePath, "GameData", "Live.iff");
                        if (File.Exists(livePath)) CachedLiveIff = new IffFile(livePath);
                    }
                }
            }
            catch { CachedLiveIff = null; }
            return CachedLiveIff;
        }

        /// <summary>
        /// Reads aligned EN/PT localized UI strings from GameData/Live.iff (STR# 132 Relationships, 136/137 Job, 139 ReportCard).
        /// </summary>
        public static string GetLiveString(ushort tableId, int idx, string fallbackEn, string fallbackPt)
        {
            try
            {
                var live = EnsureLiveIffLoaded();
                var str = live?.Get<STR>(tableId);
                var val = GetLocalizedWorkString(str, idx);
                if (!string.IsNullOrWhiteSpace(val) && !val.StartsWith("???"))
                    return val.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
            }
            catch { }
            return Loc(fallbackEn, fallbackPt);
        }

        private static string GetPerformanceWord(int performance)
        {
            // Map JobPerformance (-100..100) to work.iff STR# 4096 [0..4] (Dismal..Excellent / Baixo..Excelente).
            int bucket = (int)Math.Floor((Math.Max(-100, Math.Min(100, performance)) + 100) * 5.0 / 201.0);
            bucket = Math.Max(0, Math.Min(4, bucket));
            var str = Content.Get().Jobs?.JobResource?.Get<STR>(4096);
            var word = GetLocalizedWorkString(str, bucket);
            if (!string.IsNullOrEmpty(word)) return word;
            return ContentStrings.Tr($"@job.perf.{bucket}");
        }

        private static string GetSchoolGradeString(int gradeIdx)
        {
            int idx = Math.Max(0, Math.Min(15, gradeIdx));
            var str = Content.Get().Jobs?.JobResource?.Get<STR>(4097);
            var text = GetLocalizedWorkString(str, idx);
            if (!string.IsNullOrEmpty(text)) return text;
            return ContentStrings.Tr($"@school.grade.{idx}");
        }

        private static string GetLocalizedJobTitle(STR trackStr, JobLevel lvl, int levelIdx, bool isFemale)
        {
            if (trackStr != null)
            {
                // Prefer exact-language female override only when present in the active language set,
                // so a gender-neutral Portuguese title never falls back to an English female string.
                if (isFemale)
                {
                    var fem = GetExactLangString(trackStr, 23 + levelIdx, STR.DisplayLangCode);
                    if (!string.IsNullOrEmpty(fem)) return fem;
                }
                var main = GetLocalizedWorkString(trackStr, 3 + levelIdx * 2);
                if (!string.IsNullOrEmpty(main)) return main;
            }
            return lvl?.JobName ?? "";
        }

        private static string GetLocalizedJobDescription(STR trackStr, int levelIdx)
        {
            return GetLocalizedWorkString(trackStr, 4 + levelIdx * 2) ?? "";
        }

        private static Texture2D StripNavyBackdrop(Texture2D src, GraphicsDevice gd)
        {
            if (src == null || src.IsDisposed || gd == null || src.Width <= 0 || src.Height <= 0) return src;
            try
            {
                int w = src.Width;
                int h = src.Height;
                var pixels = new Color[w * h];
                src.GetData(pixels);
                const int rowH = 63;
                for (int y0 = 0; y0 < h; y0 += rowH)
                {
                    int y1 = Math.Min(h, y0 + rowH);
                    Color corner = pixels[y0 * w];
                    bool cornerIsNavy = corner.B > corner.R + 20 && corner.B > corner.G + 20;
                    for (int y = y0; y < y1; y++)
                    {
                        int rowOffset = y * w;
                        for (int x = 0; x < w; x++)
                        {
                            var c = pixels[rowOffset + x];
                            bool fixedNavy = c.R < 32 && c.G < 32 && c.B >= 40 && c.B <= 115;
                            bool nearCorner = cornerIsNavy
                                && (Math.Abs(c.R - corner.R) + Math.Abs(c.G - corner.G) + Math.Abs(c.B - corner.B)) <= 32;
                            if (fixedNavy || nearCorner)
                            {
                                pixels[rowOffset + x] = Color.Transparent;
                            }
                        }
                    }
                }
                var clean = new Texture2D(gd, w, h);
                clean.SetData(pixels);
                return clean;
            }
            catch
            {
                return src;
            }
        }

        private static void EnsureIconSheetsLoaded()
        {
            if (IconSheetsChecked) return;
            IconSheetsChecked = true;
            var gd = GameFacade.GraphicsDevice;
            var content = Content.Get();
            if (gd == null || content == null) return;

            try
            {
                var rawJob = LoadTS1Texture(content, gd, @"cpanel\Backgrounds\JobIconMultiPopup.bmp", "jobiconmultipopup");
                CachedJobIconsSheet = StripNavyBackdrop(rawJob, gd);
            }
            catch { CachedJobIconsSheet = null; }

            try
            {
                var rawFame = LoadTS1Texture(content, gd, @"cpanel\Backgrounds\FameIconMultiPopup.bmp", "fameiconmultipopup");
                CachedFameIconTex = StripNavyBackdrop(rawFame, gd);
            }
            catch { CachedFameIconTex = null; }

            try { CachedFallbackJobIcon = content.CustomUI?.Get("df_live_job.png")?.Get(gd); }
            catch { CachedFallbackJobIcon = null; }
        }

        private static Texture2D LoadTS1Texture(Content content, GraphicsDevice gd, string farPath, string avatarKey)
        {
            ITextureRef texRef = content.TS1Global?.Get(farPath) as ITextureRef;
            if (texRef == null) texRef = content.TS1Global?.Get(farPath.Replace('\\', '/')) as ITextureRef;
            if (texRef == null) texRef = content.AvatarTextures?.Get(avatarKey);
            return texRef?.Get(gd);
        }

        public override void GameResized()
        {
            base.GameResized();
            LayoutControls();
            RefreshTruncatedLabels();
        }

        private int LeftColumnMaxWidth = 340;
        private int RightTitleMaxWidth = 260;
        private int FriendsMaxWidth = 170;
        private int SkillColMaxWidth = 126;
        private float FriendsWithBarX = 148f;
        private float HeaderX = 80f;
        private bool CompactMode;
        private bool UltraCompactMode;

        private void LayoutControls()
        {
            int rawW = Math.Max(300, (int)Size.X);
            int rightMargin = Game != null && Game.Desktop ? 84 : 64;
            var hideBtn = Game?.Frontend?.MainPanel?.HideButton;
            if (hideBtn != null)
            {
                float subOffsetX = X > 0 ? X : 263f;
                float hideLeftInSub = hideBtn.X - subOffsetX;
                if (hideLeftInSub > 0 && hideLeftInSub < rawW)
                {
                    int neededMargin = (int)Math.Ceiling(rawW - hideLeftInSub) + 24;
                    if (neededMargin > rightMargin) rightMargin = neededMargin;
                }
            }

            int w = Math.Max(300, rawW - rightMargin);
            UltraCompactMode = w < 460;
            CompactMode = !UltraCompactMode && w < 680;

            int leftX = UltraCompactMode ? 8 : (CompactMode ? 12 : 16);
            int iconSize = UltraCompactMode ? 44 : (CompactMode ? 52 : 58);

            CareerIcon.Position = new Vector2(leftX, 8);
            CareerIcon.TargetWidth = iconSize;
            CareerIcon.TargetHeight = iconSize;

            int skillsX;
            int cols;
            int colW;
            int rowH;

            if (UltraCompactMode)
            {
                cols = 2;
                colW = Math.Max(96, Math.Min(116, (w - 190) / 2));
                skillsX = Math.Max(188, w - cols * colW);
                rowH = 38;
            }
            else if (CompactMode)
            {
                cols = 3;
                colW = Math.Max(104, Math.Min(126, (w - 220) / 3));
                skillsX = Math.Max(214, w - cols * colW);
                rowH = 54;
            }
            else
            {
                cols = 3;
                colW = Math.Max(134, Math.Min(154, (w - 340) / 3));
                skillsX = Math.Max(320, w - cols * colW);
                rowH = 54;
            }

            LeftColumnMaxWidth = Math.Max(176, skillsX - leftX - 14);
            int headerX = leftX + iconSize + 10;
            HeaderX = headerX;
            RightTitleMaxWidth = Math.Max(110, skillsX - headerX - 10);
            SkillColMaxWidth = Math.Max(80, colW - 8);

            int titleFont = UltraCompactMode ? 12 : (CompactMode ? 13 : 14);
            int subFont = UltraCompactMode ? 10 : (CompactMode ? 11 : 12);
            int skillFont = UltraCompactMode ? 10 : (CompactMode ? 11 : 12);

            JobTitle.CaptionStyle.Size = titleFont;
            JobTitle.Position = new Vector2(headerX, 6);

            SalaryTitle.CaptionStyle.Size = subFont;
            SalaryTitle.Position = new Vector2(headerX, UltraCompactMode ? 22 : 25);

            PerformanceTitle.CaptionStyle.Size = Math.Max(10, subFont - 1);
            PerformanceTitle.Position = new Vector2(headerX, ActiveModeKind == "school" ? 28 : (UltraCompactMode ? 38 : 43));

            float barScale = UltraCompactMode ? 0.54f : (CompactMode ? 0.68f : 0.82f);
            PerformanceBar.Position = new Vector2(leftX, 74);
            PerformanceBar.ScaleX = barScale;
            PerformanceBar.ScaleY = 0.88f;

            int barVisualW = (int)Math.Round(150f * barScale);
            FriendsWithBarX = leftX + barVisualW + 10;
            FriendsMaxWidth = Math.Max(70, skillsX - (int)FriendsWithBarX - 8);
            FriendsReqLabel.CaptionStyle.Size = subFont;
            FriendsReqLabel.Position = new Vector2(PerformanceBar.Visible ? FriendsWithBarX : leftX, 72);

            PromotionLabel.CaptionStyle.Size = Math.Max(10, subFont - 1);
            PromotionLabel.Position = new Vector2(leftX, ActiveModeKind == "pet" ? 76 : 98);

            int skillTop = UltraCompactMode ? 8 : 14;
            int barOffsetY = UltraCompactMode ? 16 : 22;
            float skillScale = Math.Min(1f, (colW - 12f) / (float)UISkillDisplay.TotalWidth);
            for (int i = 0; i < 6; i++)
            {
                int col = i % cols;
                int row = i / cols;
                int sx = skillsX + col * colW;
                int sy = skillTop + row * rowH;

                SkillLabels[i].CaptionStyle.Size = skillFont;
                SkillLabels[i].Position = new Vector2(sx, sy);
                Skills[i].Position = new Vector2(sx, sy + barOffsetY);
                Skills[i].ScaleX = skillScale;
                Skills[i].ScaleY = skillScale;
            }

            SchoolSummary.Position = new Vector2(skillsX, 10);
            SchoolSummary.SetPanelSize(Math.Max(160, w - skillsX - 4), 108);

            if (HoverRegion != null)
            {
                HoverRegion.Region = new Rectangle(0, 0, Math.Max(200, skillsX - 4), 128);
            }

            DetailsCard.SetMaxWidth(Math.Min(560, Math.Max(340, rawW - 24)));
            DetailsCard.Position = new Vector2(Math.Max(8, leftX), -(DetailsCard.CardHeight + 10));
        }

        private string FitText(string text, TextStyle style, int maxPx)
        {
            if (string.IsNullOrEmpty(text) || maxPx <= 20) return text ?? "";
            try
            {
                if (style.MeasureString(text).X <= maxPx) return text;
                const string ellipsis = "...";
                int lo = 0, hi = text.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (style.MeasureString(text.Substring(0, mid) + ellipsis).X <= maxPx)
                        lo = mid;
                    else
                        hi = mid - 1;
                }
                return lo > 0 ? text.Substring(0, lo).TrimEnd() + ellipsis : ellipsis;
            }
            catch { return text; }
        }

        private void RefreshTruncatedLabels()
        {
            JobTitle.Caption = FitText(RawJobTitle, JobTitle.CaptionStyle, RightTitleMaxWidth);
            SalaryTitle.Caption = FitText(RawSalaryText, SalaryTitle.CaptionStyle, RightTitleMaxWidth);
            PerformanceTitle.Caption = FitText(RawPerformanceText, PerformanceTitle.CaptionStyle, RightTitleMaxWidth);
            int friendsLimit = PerformanceBar.Visible ? FriendsMaxWidth : LeftColumnMaxWidth;
            FriendsReqLabel.Caption = FitText(RawFriendsText, FriendsReqLabel.CaptionStyle, friendsLimit);
            PromotionLabel.Caption = FitText(RawPromotionText, PromotionLabel.CaptionStyle, LeftColumnMaxWidth);
            for (int i = 0; i < 6; i++)
            {
                if (!string.IsNullOrEmpty(RawSkillLabels[i]))
                    SkillLabels[i].Caption = FitText(RawSkillLabels[i], SkillLabels[i].CaptionStyle, SkillColMaxWidth);
            }
            DetailsCard.Position = new Vector2(Math.Max(8, CareerIcon.X), -(DetailsCard.CardHeight + 10));
        }

        private void SetSkillsVisible(int visibleCount)
        {
            for (int i = 0; i < 6; i++)
            {
                bool v = i < visibleCount;
                Skills[i].Visible = v;
                SkillLabels[i].Visible = v;
            }
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);

            if (Opacity < 1)
            {
                if (PerformanceBar.Parent == DynamicOverlay)
                {
                    DynamicOverlay.Remove(PerformanceBar);
                    Add(PerformanceBar);
                }
            }
            else
            {
                if (PerformanceBar.Parent != DynamicOverlay)
                {
                    Remove(PerformanceBar);
                    DynamicOverlay.Add(PerformanceBar);
                }
            }

            var sel = Game.SelectedAvatar;
            if (sel == null)
            {
                UpdateDetailsVisibility();
                return;
            }

            if (sel.ObjectID != LastAvatarObjId)
            {
                LastAvatarObjId = sel.ObjectID;
                PinnedDetails = false;
                LastModeKind = "";
                LastJobLevel = null;
                LastJobType = int.MinValue;
                LastLevelIndex = int.MinValue;
                LastPerformance = int.MinValue;
                LastFameState = -1;
                LastFriendsCount = -1;
                LastGender = -1;
                for (int i = 0; i < 6; i++) { LastSkillValues[i] = -1; LastSkillNeeded[i] = -1; }
            }

            var type = sel.GetPersonData(VMPersonDataVariable.JobType);
            var level = sel.GetPersonData(VMPersonDataVariable.JobPromotionLevel);
            var performance = sel.GetPersonData(VMPersonDataVariable.JobPerformance);
            var age = sel.GetPersonData(VMPersonDataVariable.PersonsAge);
            var gender = sel.GetPersonData(VMPersonDataVariable.Gender);
            var fameScore = sel.GetPersonData(VMPersonDataVariable.TS1FameScore);
            var starPower = sel.GetPersonData(VMPersonDataVariable.TS1FameStarPower);
            int curFriends = Game.ActiveFamily?.FamilyFriends ?? 0;

            bool isPet = sel.IsPet;
            bool isChild = !isPet && UISwitchAvatarPanel.IsSchoolAge(type, age);

            if (isPet)
            {
                UpdatePetMode(sel);
            }
            else if (isChild)
            {
                UpdateSchoolMode(level, performance);
            }
            else
            {
                var job = type > 0 ? Content.Get().Jobs?.GetJob((ushort)type) : null;
                if (job != null && job.JobLevels != null && job.JobLevels.Length > 0)
                {
                    UpdateCareerMode(sel, job, type, level, performance, gender == 1, curFriends);
                }
                else if (fameScore > 0 || starPower > 0)
                {
                    UpdateFameMode(sel, fameScore, starPower, curFriends);
                }
                else
                {
                    UpdateUnemployedMode(sel, curFriends);
                }
            }

            UpdateDetailsVisibility();
        }

        private void UpdatePetMode(FSO.SimAntics.VMAvatar sel)
        {
            ActiveModeKind = "pet";
            int skillCount = sel.IsDog ? 3 : 4;
            int[] curSkills = new int[6];
            bool skillsChanged = false;
            for (int i = 0; i < skillCount; i++)
            {
                curSkills[i] = Math.Max(0, Math.Min(10, sel.GetPersonData(PetSkillInd[i]) / 100));
                if (curSkills[i] != LastSkillValues[i]) skillsChanged = true;
            }

            if (LastModeKind != "pet" || skillsChanged)
            {
                SchoolSummary.Visible = false;
                SalaryTitle.Visible = true;
                PerformanceBar.Visible = false;
                PerformanceTitle.Visible = false;
                FriendsReqLabel.Visible = false;
                PromotionLabel.Y = 76;
                SetSkillsVisible(skillCount);

                var species = sel.IsDog
                    ? SafeUIText("158", "9", "Dog", "Cachorro")
                    : SafeUIText("158", "10", "Cat", "Gato");

                RawJobTitle = species;
                RawSalaryText = Loc("Pet Training", "Treinamento do Pet");
                RawPromotionText = Loc("Train with an adult Sim.", "Treine com um adulto da família.");
                PromotionLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;

                CurrentJobTitleText = RawJobTitle;
                CurrentGradeText = "";
                CurrentRequirementsText = RawPromotionText;
                CurrentDetailsDescription = sel.IsDog
                    ? Loc("Dogs can learn Housebreaking, Obedience and Tricks with adult family members.", "Cães podem aprender Higiene, Obediência e Truques com adultos da família.")
                    : Loc("Cats can learn Housebreaking, Obedience, Tricks and Hunting.", "Gatos podem aprender Higiene, Obediência, Truques e Caça.");
                CurrentDetailsMeta = "";
                CurrentDetailsFooter = "";

                CareerIcon.SetCareerIcon(PetIconRow, CachedJobIconsSheet, CachedFallbackJobIcon);
                DetailsCard.SetContent(
                    $"{species} — {Loc("Pet Training", "Treinamento do Pet")}",
                    "",
                    CurrentDetailsDescription,
                    "",
                    UIStyle.Current.SecondaryText);

                for (int i = 0; i < skillCount; i++)
                {
                    LastSkillValues[i] = curSkills[i];
                    LastSkillNeeded[i] = 0;
                    Skills[i].Value = curSkills[i];
                    Skills[i].Needed = 0;
                    RawSkillLabels[i] = $"{GetPetSkillName(i)} ({curSkills[i]})";
                    SkillLabels[i].Caption = RawSkillLabels[i];
                    SkillLabels[i].CaptionStyle.Color = UIStyle.Current.SkillNone;
                }
                RawPerformanceText = "";
                RawFriendsText = "";

                LastModeKind = "pet";
                RefreshTruncatedLabels();
                Invalidate();
            }
        }

        private void UpdateSchoolMode(short level, short performance)
        {
            ActiveModeKind = "school";
            int gradeIdx = Math.Max(0, Math.Min(15, (int)level));
            bool dirty = LastModeKind != "school" || LastLevelIndex != gradeIdx || LastPerformance != performance;
            if (!dirty) return;

            SetSkillsVisible(0);
            SchoolSummary.Visible = true;
            SalaryTitle.Visible = false;
            PerformanceTitle.Visible = true;
            PerformanceTitle.Position = new Vector2(HeaderX, 28);
            PerformanceBar.Visible = true;
            FriendsReqLabel.Visible = false;
            PromotionLabel.Y = 98;

            string gradeStr = GetSchoolGradeString(gradeIdx);
            string shortGrade = gradeStr;
            int paren = shortGrade.IndexOf('(');
            if (paren > 0) shortGrade = shortGrade.Substring(0, paren).Trim();

            string perfWord = GetPerformanceWord(performance);
            bool danger = gradeIdx >= 13;

            RawJobTitle = GetLiveString(139, 0, "Report Card", "Boletim");
            RawSalaryText = "";
            RawPerformanceText = ContentStrings.TrFormat("@job.progress", perfWord);
            RawFriendsText = "";
            PerformanceTitle.Caption = RawPerformanceText;
            PerformanceBar.MotiveValue = performance;
            RawPromotionText = danger
                ? Loc("Warning: low grades risk military school!", "Atenção: notas baixas levam ao internato!")
                : Loc("Hover or tap icon for Notes.", "Passe o mouse no ícone para ver Notas.");
            PromotionLabel.CaptionStyle.Color = danger ? new Color(235, 110, 96, 255) : UIStyle.Current.SecondaryText;

            CurrentJobTitleText = RawJobTitle;
            CurrentGradeText = gradeStr;
            CurrentRequirementsText = RawPromotionText;

            string helpTitle = GetLiveString(139, 1, "Grades", "Notas");
            string helpBody = GetLiveString(
                139,
                2,
                "Every young Sim needs to study and work hard in school. Go to school in a good mood and use bookcases or computers to raise grades, since failing grades lead to military school.",
                "Todos os jovens precisam estudar e dar duro na escola. Para se dedicar, vá à aula de bom humor. Estantes e computadores ajudam a melhorar as notas — crianças com notas baixas terminam em internatos.");
            CurrentDetailsDescription = helpBody;
            CurrentDetailsMeta = ContentStrings.TrFormat("@job.current_grade", gradeStr);
            CurrentDetailsFooter = Loc("Classes: 09:00–15:00  •  Bus: 08:00", "Aulas: 09:00–15:00  •  Ônibus: 08:00");

            CareerIcon.SetCareerIcon(SchoolIconRow, CachedJobIconsSheet, CachedFallbackJobIcon);
            SchoolSummary.SetGrade(shortGrade, danger);

            DetailsCard.SetContent(
                helpTitle,
                CurrentDetailsMeta,
                helpBody,
                CurrentDetailsFooter,
                danger ? new Color(235, 110, 96, 255) : UIStyle.Current.SecondaryText);

            LastModeKind = "school";
            LastLevelIndex = gradeIdx;
            LastPerformance = performance;
            RefreshTruncatedLabels();
            Invalidate();
        }

        private void UpdateCareerMode(FSO.SimAntics.VMAvatar sel, CARR job, short type, short level, short performance, bool isFemale, int curFriends)
        {
            ActiveModeKind = "career";
            int[] curSkills = ReadHumanSkills(sel, out bool skillsChanged);

            int maxLevel = job.JobLevels.Length;
            int clampedLevel = Math.Max(0, Math.Min(maxLevel - 1, (int)level));
            var myLevel = job.JobLevels[clampedLevel];
            bool isMaxLevel = clampedLevel >= maxLevel - 1;
            var nextLevel = !isMaxLevel ? job.JobLevels[clampedLevel + 1] : null;

            int[] neededSkills = new int[6];
            int reqFriends = 0;
            if (!isMaxLevel && myLevel.MinRequired != null)
            {
                reqFriends = myLevel.MinRequired.Length > 0 ? myLevel.MinRequired[0] : 0;
                for (int i = 0; i < 6; i++)
                {
                    neededSkills[i] = (myLevel.MinRequired.Length > i + 1) ? (myLevel.MinRequired[i + 1] / 100) : 0;
                }
            }

            bool dirty = LastModeKind != "career"
                || myLevel != LastJobLevel
                || LastJobType != type
                || LastLevelIndex != clampedLevel
                || LastFriendsCount != curFriends
                || LastGender != (isFemale ? 1 : 0)
                || LastPerformance != performance
                || skillsChanged;

            if (dirty)
            {
                SchoolSummary.Visible = false;
                SalaryTitle.Visible = true;
                SetSkillsVisible(6);
                PerformanceBar.Visible = true;
                PerformanceTitle.Visible = true;
                PerformanceTitle.Position = new Vector2(HeaderX, UltraCompactMode ? 38 : 43);
                FriendsReqLabel.Visible = true;
                FriendsReqLabel.X = FriendsWithBarX;
                PromotionLabel.Y = 98;

                var trackStr = Content.Get().Jobs?.JobStrings(type);
                string trackName = GetLocalizedWorkString(trackStr, 0) ?? job.Name ?? "";
                string locTitle = GetLocalizedJobTitle(trackStr, myLevel, clampedLevel, isFemale);
                string nextLocTitle = !isMaxLevel ? GetLocalizedJobTitle(trackStr, nextLevel, clampedLevel + 1, isFemale) : "";
                string desc = GetLocalizedJobDescription(trackStr, clampedLevel);
                string perfWord = GetPerformanceWord(performance);

                int carpoolHour = (myLevel.StartTime + 23) % 24;

                RawJobTitle = $"{locTitle} ({Loc("Lv.", "Nv.")} {clampedLevel + 1}/{maxLevel})";
                RawSalaryText = $"§{myLevel.Salary}  •  {ToTime(myLevel.StartTime)}–{ToTime(myLevel.EndTime)}";
                RawPerformanceText = ContentStrings.TrFormat("@job.performance", perfWord);
                PerformanceTitle.Caption = RawPerformanceText;
                PerformanceBar.MotiveValue = performance;

                if (reqFriends > 0)
                {
                    RawFriendsText = ContentStrings.TrFormat("@job.friends_req", curFriends, reqFriends);
                    FriendsReqLabel.Caption = RawFriendsText;
                    FriendsReqLabel.CaptionStyle.Color = curFriends >= reqFriends
                        ? UIStyle.Current.Ivory
                        : UIStyle.Current.SkillNeeded;
                }
                else
                {
                    RawFriendsText = ContentStrings.TrFormat("@job.friends_cur", curFriends);
                    FriendsReqLabel.Caption = RawFriendsText;
                    FriendsReqLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;
                }

                string footerReq;
                Color footerColor;
                if (isMaxLevel)
                {
                    RawPromotionText = Loc("Max career level reached!", "Nível máximo da carreira!");
                    PromotionLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                    footerReq = Loc("Max career level reached", "Nível máximo alcançado");
                    footerColor = UIStyle.Current.SecondaryText;
                }
                else
                {
                    var missingFull = new List<string>();
                    for (int i = 0; i < 6; i++)
                    {
                        if (neededSkills[i] > 0 && curSkills[i] < neededSkills[i])
                            missingFull.Add($"{GetSkillName(i)} {curSkills[i]}/{neededSkills[i]}");
                    }
                    if (reqFriends > 0 && curFriends < reqFriends)
                    {
                        missingFull.Add(ContentStrings.TrFormat("@job.friends_missing", curFriends, reqFriends));
                    }

                    if (missingFull.Count == 0)
                    {
                        RawPromotionText = !string.IsNullOrEmpty(nextLocTitle)
                            ? ContentStrings.TrFormat("@job.ready_for_title", nextLocTitle)
                            : ContentStrings.Tr("@job.ready_promotion_short");
                        PromotionLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                        footerReq = Loc("Ready for promotion!", "Pronto para promoção!");
                        footerColor = UIStyle.Current.SecondaryText;
                    }
                    else
                    {
                        // Bar shows only next rank name (never duplicating skill counts already shown on the pips).
                        RawPromotionText = !string.IsNullOrEmpty(nextLocTitle)
                            ? ContentStrings.TrFormat("@job.next_title", nextLocTitle)
                            : Loc("Hover icon for promotion details.", "Passe o mouse no ícone p/ detalhes.");
                        PromotionLabel.CaptionStyle.Color = UIStyle.Current.SkillNeeded;
                        footerReq = Loc("Missing: ", "Faltam: ") + string.Join(", ", missingFull);
                        footerColor = UIStyle.Current.SkillNeeded;
                    }
                }

                string bodyDesc = string.IsNullOrEmpty(desc)
                    ? GetLiveString(137, 25, "Keep your motives high before leaving for work.", "A melhor maneira de melhorar no trabalho é sair de casa de bom humor.")
                    : desc;

                CurrentJobTitleText = locTitle;
                CurrentGradeText = "";
                CurrentRequirementsText = footerReq;
                CurrentDetailsDescription = bodyDesc;
                CurrentDetailsMeta = ContentStrings.TrFormat("@job.carpool_at", ToTimeClock(carpoolHour));
                CurrentDetailsFooter = footerReq;

                CareerIcon.SetCareerIcon(type, CachedJobIconsSheet, CachedFallbackJobIcon);
                DetailsCard.SetContent(
                    string.IsNullOrEmpty(trackName)
                        ? $"{locTitle} ({Loc("Lv.", "Nv.")} {clampedLevel + 1}/{maxLevel})"
                        : $"{locTitle} — {trackName} ({Loc("Lv.", "Nv.")} {clampedLevel + 1}/{maxLevel})",
                    CurrentDetailsMeta,
                    bodyDesc,
                    footerReq,
                    footerColor);

                UpdateSkillDisplays(curSkills, neededSkills, true);

                LastModeKind = "career";
                LastJobLevel = myLevel;
                LastJobType = type;
                LastLevelIndex = clampedLevel;
                LastFriendsCount = curFriends;
                LastGender = isFemale ? 1 : 0;
                LastPerformance = performance;
                RefreshTruncatedLabels();
                Invalidate();
            }
        }

        private void UpdateFameMode(FSO.SimAntics.VMAvatar sel, short fameScore, short starPower, int curFriends)
        {
            ActiveModeKind = "fame";
            int[] curSkills = ReadHumanSkills(sel, out bool skillsChanged);
            var clampedStars = Math.Max((short)0, Math.Min((short)10, starPower));
            var fameState = (clampedStars << 16) | (ushort)fameScore;

            if (LastModeKind != "fame" || LastFameState != fameState || LastFriendsCount != curFriends || skillsChanged)
            {
                SchoolSummary.Visible = false;
                SalaryTitle.Visible = true;
                SetSkillsVisible(6);
                PerformanceTitle.Visible = true;
                PerformanceTitle.Position = new Vector2(HeaderX, UltraCompactMode ? 38 : 43);
                PerformanceBar.Visible = true;
                FriendsReqLabel.Visible = true;
                FriendsReqLabel.X = FriendsWithBarX;
                PromotionLabel.Y = 98;

                var starsText = $"{clampedStars / 2}.{(clampedStars % 2) * 5}";
                RawJobTitle = GetFameTitle(clampedStars);
                RawSalaryText = ContentStrings.TrFormat("@job.fame_stars", starsText);
                RawPerformanceText = Loc("Star Progress", "Progresso de Fama");
                PerformanceTitle.Caption = RawPerformanceText;
                PerformanceBar.MotiveValue = Math.Max(-100, Math.Min(100, (fameScore * 200 / 1000) - 100));

                RawFriendsText = ContentStrings.TrFormat("@job.friends_cur", curFriends);
                FriendsReqLabel.Caption = RawFriendsText;
                FriendsReqLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;

                RawPromotionText = clampedStars >= 10
                    ? Loc("Max Superstar rank reached!", "Nível máximo de Superstar!")
                    : Loc("Visit Studio Town to earn stars.", "Visite a Cidade dos Estúdios.");
                PromotionLabel.CaptionStyle.Color = clampedStars >= 10
                    ? UIStyle.Current.Ivory
                    : UIStyle.Current.SkillNeeded;

                CurrentJobTitleText = RawJobTitle;
                CurrentGradeText = "";
                CurrentRequirementsText = RawPromotionText;
                CurrentDetailsDescription = clampedStars >= 10
                    ? Loc("You have reached the peak of Superstar fame.", "Você atingiu o topo da carreira de Superstar.")
                    : Loc("Travel to Studio Town to perform, socialize with celebrities and earn more stars.", "Viaje para a Cidade dos Estúdios para gravar, fazer amigos famosos e ganhar mais estrelas.");
                CurrentDetailsMeta = ContentStrings.TrFormat("@job.fame_stars", starsText);
                CurrentDetailsFooter = ContentStrings.TrFormat("@job.fame_score", fameScore);

                CareerIcon.SetFameIcon(CachedFameIconTex, CachedFallbackJobIcon);
                DetailsCard.SetContent(
                    RawJobTitle,
                    CurrentDetailsMeta,
                    CurrentDetailsDescription,
                    CurrentDetailsFooter,
                    UIStyle.Current.SecondaryText);

                UpdateSkillDisplays(curSkills, new int[6], true);

                LastModeKind = "fame";
                LastFameState = fameState;
                LastFriendsCount = curFriends;
                LastPerformance = -201;
                RefreshTruncatedLabels();
                Invalidate();
            }
        }

        private void UpdateUnemployedMode(FSO.SimAntics.VMAvatar sel, int curFriends)
        {
            ActiveModeKind = "unemployed";
            int[] curSkills = ReadHumanSkills(sel, out bool skillsChanged);

            if (LastModeKind != "unemployed" || LastFriendsCount != curFriends || skillsChanged)
            {
                SchoolSummary.Visible = false;
                SalaryTitle.Visible = true;
                SetSkillsVisible(6);
                PerformanceBar.Visible = false;
                PerformanceTitle.Visible = false;
                FriendsReqLabel.Visible = true;
                PromotionLabel.Y = 98;

                RawJobTitle = SafeUIText("158", "0", "Unemployed", "Desempregado/a");
                RawSalaryText = Loc("No active career", "Sem carreira ativa");
                RawPerformanceText = "";
                RawFriendsText = ContentStrings.TrFormat("@job.family_friends", curFriends);
                FriendsReqLabel.Caption = RawFriendsText;
                FriendsReqLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;
                FriendsReqLabel.Position = new Vector2(CareerIcon.X, 72);
                RawPromotionText = Loc("Use newspaper or computer to find a job.", "Procure emprego no jornal ou computador.");
                PromotionLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;

                string desc = GetLiveString(
                    137,
                    13,
                    "Unemployment — use a computer with Internet access or the daily newspaper to search for a job.",
                    "Desemprego - uma situação desejada por poucos e temida por muitos. Um computador com acesso à Internet ou o jornal podem auxiliá-lo a encontrar trabalho.");

                CurrentJobTitleText = RawJobTitle;
                CurrentGradeText = "";
                CurrentRequirementsText = RawPromotionText;
                CurrentDetailsDescription = desc;
                CurrentDetailsMeta = "";
                CurrentDetailsFooter = "";

                CareerIcon.SetCareerIcon(0, CachedJobIconsSheet, CachedFallbackJobIcon);
                DetailsCard.SetContent(
                    RawJobTitle,
                    "",
                    desc,
                    "",
                    UIStyle.Current.SecondaryText);

                UpdateSkillDisplays(curSkills, new int[6], true);

                LastModeKind = "unemployed";
                LastJobLevel = null;
                LastJobType = 0;
                LastLevelIndex = -1;
                LastPerformance = -200;
                LastFameState = -1;
                LastFriendsCount = curFriends;
                RefreshTruncatedLabels();
                Invalidate();
            }
        }

        private int[] ReadHumanSkills(FSO.SimAntics.VMAvatar sel, out bool changed)
        {
            int[] cur = new int[6];
            changed = false;
            for (int i = 0; i < 6; i++)
            {
                cur[i] = Math.Max(0, Math.Min(10, sel.GetPersonData(SkillInd[i]) / 100));
                if (cur[i] != LastSkillValues[i]) changed = true;
            }
            return cur;
        }

        private void UpdateSkillDisplays(int[] curSkills, int[] neededSkills, bool forceLabelUpdate)
        {
            for (int i = 0; i < 6; i++)
            {
                bool changed = forceLabelUpdate || curSkills[i] != LastSkillValues[i] || neededSkills[i] != LastSkillNeeded[i];
                Skills[i].Value = curSkills[i];
                Skills[i].Needed = neededSkills[i];
                if (changed)
                {
                    LastSkillValues[i] = curSkills[i];
                    LastSkillNeeded[i] = neededSkills[i];
                    var baseName = UltraCompactMode ? GetSkillShort(i) : GetSkillName(i);
                    if (neededSkills[i] > 0)
                    {
                        RawSkillLabels[i] = $"{baseName} {curSkills[i]}/{neededSkills[i]}";
                        SkillLabels[i].Caption = RawSkillLabels[i];
                        SkillLabels[i].CaptionStyle.Color = curSkills[i] >= neededSkills[i]
                            ? UIStyle.Current.Ivory
                            : UIStyle.Current.SkillNeeded;
                    }
                    else
                    {
                        RawSkillLabels[i] = $"{baseName} ({curSkills[i]})";
                        SkillLabels[i].Caption = RawSkillLabels[i];
                        SkillLabels[i].CaptionStyle.Color = UIStyle.Current.SkillNone;
                    }
                }
            }
        }

        private static string ToTime(int time)
        {
            return ContentStrings.Locale.FormatShortHour(time);
        }

        private static string ToTimeClock(int time)
        {
            return ContentStrings.Locale.FormatClockHour(time);
        }

        private void InitLabel(UILabel label, int size)
        {
            label.CaptionStyle = label.CaptionStyle.Clone();
            label.CaptionStyle.Color = UIStyle.Current.Ivory;
            label.CaptionStyle.Size = size;
            Add(label);
        }

        public override void Kill()
        {
            PinnedDetails = false;
            HoverDetails = false;
            if (DetailsCard != null) DetailsCard.Visible = false;
            base.Kill();
        }

        private class UISchoolGradeSummary : UIContainer
        {
            private int PanelW = 240;
            private int PanelH = 108;
            private readonly UILabel HeaderLabel;
            private readonly UILabel GradeBigLabel;
            private readonly UILabel ScheduleLabel;
            private readonly UILabel TipLabel;

            public UISchoolGradeSummary()
            {
                HeaderLabel = new UILabel();
                HeaderLabel.CaptionStyle = HeaderLabel.CaptionStyle.Clone();
                HeaderLabel.CaptionStyle.Size = 12;
                HeaderLabel.CaptionStyle.Color = UIStyle.Current.Accent;
                HeaderLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                HeaderLabel.Caption = Loc("Current Grade", "Nota Atual");
                Add(HeaderLabel);

                GradeBigLabel = new UILabel();
                GradeBigLabel.CaptionStyle = GradeBigLabel.CaptionStyle.Clone();
                GradeBigLabel.CaptionStyle.Size = 28;
                GradeBigLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                GradeBigLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
                Add(GradeBigLabel);

                ScheduleLabel = new UILabel();
                ScheduleLabel.CaptionStyle = ScheduleLabel.CaptionStyle.Clone();
                ScheduleLabel.CaptionStyle.Size = 12;
                ScheduleLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                ScheduleLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                ScheduleLabel.Caption = Loc("Bus 08:00  •  Classes 09:00–15:00", "Ônibus 08:00  •  Aulas 09:00–15:00");
                Add(ScheduleLabel);

                TipLabel = new UILabel();
                TipLabel.CaptionStyle = TipLabel.CaptionStyle.Clone();
                TipLabel.CaptionStyle.Size = 11;
                TipLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;
                TipLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                TipLabel.Caption = Loc("Study at a bookcase or computer and go in a good mood.", "Estude na estante ou computador e vá de bom humor.");
                TipLabel.Wrapped = true;
                Add(TipLabel);
            }

            public void SetPanelSize(int w, int h)
            {
                PanelW = Math.Max(160, w);
                PanelH = Math.Max(84, h);
                int badgeW = 72;
                GradeBigLabel.Position = new Vector2(12, 16);
                GradeBigLabel.Size = new Vector2(badgeW, PanelH - 32);

                int textX = badgeW + 24;
                int textW = Math.Max(80, PanelW - textX - 14);
                HeaderLabel.Position = new Vector2(textX, 14);
                HeaderLabel.Size = new Vector2(textW, 18);
                ScheduleLabel.Position = new Vector2(textX, 36);
                ScheduleLabel.Size = new Vector2(textW, 18);
                TipLabel.Position = new Vector2(textX, 58);
                TipLabel.Size = new Vector2(textW, 40);
            }

            public void SetGrade(string shortGrade, bool danger)
            {
                GradeBigLabel.Caption = shortGrade;
                GradeBigLabel.CaptionStyle.Color = danger ? new Color(235, 110, 96, 255) : UIStyle.Current.Accent;
            }

            public override void Draw(UISpriteBatch batch)
            {
                if (!Visible) return;
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(0, 0, PanelW, PanelH), 10, Color.White * 0.22f);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(1, 1, PanelW - 2, PanelH - 2), 9, Color.Black * 0.55f);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(12, 16, 72, PanelH - 32), 10, Color.White * 0.22f);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(13, 17, 70, PanelH - 34), 9, new Color(22, 26, 32, 230));
                base.Draw(batch);
            }
        }

        /// <summary>
        /// Clean UIQueryPanel-style translucent details card anchored above UIJobSubpanel via DynamicOverlay.
        /// Rounded header (title left, short meta right), thin horizontal rule, full body description, right-aligned footer.
        /// </summary>
        private class UIJobDetailsCard : UIContainer
        {
            private const int HeaderHeight = 45;
            private int CardW = 500;
            public int CardHeight { get; private set; } = 132;
            public string TitleText { get; private set; } = "";

            private readonly UILabel TitleLabel;
            private readonly UILabel MetaLabel;
            private readonly UILabel BodyLabel;
            private readonly UILabel FooterLabel;

            public UIJobDetailsCard()
            {
                TitleLabel = new UILabel();
                TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
                TitleLabel.CaptionStyle.Size = 17;
                TitleLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                TitleLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
                Add(TitleLabel);

                MetaLabel = new UILabel();
                MetaLabel.CaptionStyle = MetaLabel.CaptionStyle.Clone();
                MetaLabel.CaptionStyle.Size = 11;
                MetaLabel.CaptionStyle.Color = UIStyle.Current.Accent;
                MetaLabel.Alignment = TextAlignment.Right | TextAlignment.Middle;
                Add(MetaLabel);

                BodyLabel = new UILabel();
                BodyLabel.CaptionStyle = BodyLabel.CaptionStyle.Clone();
                BodyLabel.CaptionStyle.Size = 14;
                BodyLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                BodyLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                BodyLabel.Wrapped = true;
                Add(BodyLabel);

                FooterLabel = new UILabel();
                FooterLabel.CaptionStyle = FooterLabel.CaptionStyle.Clone();
                FooterLabel.CaptionStyle.Size = 12;
                FooterLabel.CaptionStyle.Color = UIStyle.Current.SecondaryText;
                FooterLabel.Alignment = TextAlignment.Right | TextAlignment.Top;
                FooterLabel.Wrapped = true;
                Add(FooterLabel);
            }

            public void SetMaxWidth(int w)
            {
                CardW = Math.Max(320, w);
                Relayout();
            }

            public void SetContent(string title, string meta, string body, string footer, Color footerColor)
            {
                TitleText = title ?? "";
                TitleLabel.Caption = TitleText;
                MetaLabel.Caption = meta ?? "";
                MetaLabel.Visible = !string.IsNullOrWhiteSpace(meta);
                BodyLabel.Caption = body ?? "";
                FooterLabel.Caption = footer ?? "";
                FooterLabel.CaptionStyle.Color = footerColor;
                FooterLabel.Visible = !string.IsNullOrWhiteSpace(footer);
                Relayout();
            }

            private void Relayout()
            {
                const int headerPadX = 24;
                const int bodyPadX = 18;
                int headerW = Math.Max(200, CardW - headerPadX * 2);
                int contentW = Math.Max(200, CardW - bodyPadX * 2);

                int metaW = MetaLabel.Visible
                    ? Math.Min(headerW / 2, (int)Math.Ceiling(MetaLabel.CaptionStyle.MeasureString(MetaLabel.Caption).X) + 12)
                    : 0;
                int titleAvail = Math.Max(140, headerW - metaW - (metaW > 0 ? 10 : 0));

                TitleLabel.CaptionStyle.Size = 17;
                if (TitleLabel.CaptionStyle.MeasureString(TitleText).X > titleAvail)
                    TitleLabel.CaptionStyle.Size = 14;
                if (TitleLabel.CaptionStyle.MeasureString(TitleText).X > titleAvail)
                    TitleLabel.CaptionStyle.Size = 12;

                TitleLabel.Position = new Vector2(headerPadX, 0);
                TitleLabel.Size = new Vector2(titleAvail, HeaderHeight);

                MetaLabel.Position = new Vector2(headerPadX + headerW - metaW, 0);
                MetaLabel.Size = new Vector2(Math.Max(1, metaW), HeaderHeight);

                int bodyY = HeaderHeight + 10;
                BodyLabel.Position = new Vector2(bodyPadX, bodyY);
                BodyLabel.Size = new Vector2(contentW, 20);
                int bodyLines = string.IsNullOrWhiteSpace(BodyLabel.Caption) ? 0 : Math.Max(1, BodyLabel.NumLines);
                int bodyH = bodyLines * BodyLabel.CaptionStyle.LineHeight;

                int curY = bodyY + bodyH + 10;
                if (FooterLabel.Visible)
                {
                    FooterLabel.Position = new Vector2(bodyPadX, curY);
                    FooterLabel.Size = new Vector2(contentW, 18);
                    int footLines = Math.Max(1, FooterLabel.NumLines);
                    curY += footLines * FooterLabel.CaptionStyle.LineHeight + 8;
                }

                CardHeight = Math.Max(96, curY + 6);
            }

            public override void Draw(UISpriteBatch batch)
            {
                if (!Visible) return;
                DrawQueryStyleCard(this, batch, CardW, CardHeight);
                base.Draw(batch);
            }
        }

        private class UICareerIconDisplay : UIElement
        {
            public int TargetWidth = 58;
            public int TargetHeight = 58;

            private Texture2D IconTexture;
            private Rectangle? SourceRect;
            private float IconOpacity = 1f;

            public void SetCareerIcon(int jobType, Texture2D sheet, Texture2D fallback)
            {
                if (sheet != null && sheet.Width > 0 && sheet.Height >= 63)
                {
                    int frameH = 63;
                    int rows = Math.Max(1, sheet.Height / frameH);
                    int row = Math.Max(0, Math.Min(rows - 1, jobType));
                    IconTexture = sheet;
                    SourceRect = new Rectangle(0, row * frameH, sheet.Width, frameH);
                    IconOpacity = 1f;
                }
                else
                {
                    IconTexture = fallback;
                    SourceRect = null;
                    IconOpacity = 1f;
                }
                Invalidate();
            }

            public void SetFameIcon(Texture2D fameTex, Texture2D fallback)
            {
                IconTexture = fameTex ?? fallback;
                SourceRect = null;
                IconOpacity = 1f;
                Invalidate();
            }

            public override void Draw(UISpriteBatch batch)
            {
                // DF-UI-08 (0056): navy tile #1C326C with a 2 px flat gold ring.
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(0, 0, TargetWidth, TargetHeight), 8, UIStyle.Current.Accent);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(2, 2, TargetWidth - 4, TargetHeight - 4), 6, UIStyle.Current.NavyTile);

                if (IconTexture != null && !IconTexture.IsDisposed)
                {
                    int srcW = SourceRect?.Width ?? IconTexture.Width;
                    int srcH = SourceRect?.Height ?? IconTexture.Height;
                    if (srcW > 0 && srcH > 0)
                    {
                        float innerW = TargetWidth - 8f;
                        float innerH = TargetHeight - 8f;
                        float scale = Math.Min(innerW / srcW, innerH / srcH);
                        float drawW = srcW * scale;
                        float drawH = srcH * scale;
                        var pos = new Vector2((TargetWidth - drawW) / 2f, (TargetHeight - drawH) / 2f);
                        DrawLocalTexture(batch, IconTexture, SourceRect, pos, new Vector2(scale, scale), Color.White * IconOpacity);
                    }
                }
            }
        }
    }
}

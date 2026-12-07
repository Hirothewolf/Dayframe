using System;
using System.Collections.Generic;
using Simitone.Client.UI.Screens;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Controls;
using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Microsoft.Xna.Framework;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIPersonalitySubpanel : UISubpanel
    {
        private readonly string[] SkillNames = new string[]
        {
            ContentStrings.LocalizeUI("Neat", "Organizado"),
            ContentStrings.LocalizeUI("Outgoing", "Extrovertido"),
            ContentStrings.LocalizeUI("Active", "Ativo"),
            ContentStrings.LocalizeUI("Playful", "Brincalhão"),
            ContentStrings.LocalizeUI("Nice", "Gentil"),
        };

        private readonly VMPersonDataVariable[] SkillInd = new VMPersonDataVariable[]
        {
            VMPersonDataVariable.NeatPersonality,
            VMPersonDataVariable.OutgoingPersonality,
            VMPersonDataVariable.ActivePersonality,
            VMPersonDataVariable.PlayfulPersonality,
            VMPersonDataVariable.NicePersonality
        };

        private UISkillDisplay[] Skills;
        private UILabel[] SkillLabels;
        private UILabel ZodiacHeaderLabel;
        private UILabel ZodiacValueLabel;
        private UILabel CompactBioHintLabel;
        private UISimBioBox BioBox;
        private UIPersonalityDetailsCard DetailsCard;
        private UIMouseEventRef ZodiacHoverRef;
        private UIMouseEventRef BioHoverRef;

        private bool HoverZodiac;
        private bool HoverBioBox;
        private bool PinnedCard;
        private bool WideMode = true;
        private short LastAvatarObjId = -1;
        private int LastZodiac = -1;
        private string LastBio = null;
        private int[] LastTraitValues = new int[5] { -1, -1, -1, -1, -1 };
        private int TraitColMaxWidth = 104;
        private string RawZodiacHeader = "";
        private string RawZodiacValue = "";
        private string RawCompactBioHint = "";

        // Public read-only inspection API for automated checks.
        public string CurrentZodiacText { get; private set; } = "";
        public string CurrentBioText { get; private set; } = "";
        public bool BioCardVisible => DetailsCard != null && DetailsCard.Visible;

        public UIPersonalitySubpanel(TS1GameScreen game) : base(game)
        {
            Skills = new UISkillDisplay[5];
            SkillLabels = new UILabel[5];
            for (int i = 0; i < 5; i++)
            {
                Skills[i] = new UISkillDisplay();
                Add(Skills[i]);

                var name = new UILabel();
                name.Caption = SkillNames[i];
                InitLabel(name, 12, UIStyle.Current.Ivory);
                SkillLabels[i] = name;
            }

            ZodiacHeaderLabel = new UILabel();
            RawZodiacHeader = SafeUIText("130", "27", "Astrological Sign", "Signo");
            ZodiacHeaderLabel.Caption = RawZodiacHeader;
            InitLabel(ZodiacHeaderLabel, 11, UIStyle.Current.SecondaryText);

            ZodiacValueLabel = new UILabel();
            ZodiacValueLabel.Caption = "";
            InitLabel(ZodiacValueLabel, 14, UIStyle.Current.Ivory);

            CompactBioHintLabel = new UILabel();
            RawCompactBioHint = Loc("View bio", "Ver biografia");
            CompactBioHintLabel.Caption = RawCompactBioHint;
            InitLabel(CompactBioHintLabel, 10, UIStyle.Current.Accent);
            CompactBioHintLabel.Visible = false;

            BioBox = new UISimBioBox();
            Add(BioBox);

            DetailsCard = new UIPersonalityDetailsCard();
            DetailsCard.Visible = false;
            DynamicOverlay.Add(DetailsCard);

            ZodiacHoverRef = ListenForMouse(new Rectangle(0, 0, 120, 54), HandleZodiacMouse);
            BioHoverRef = ListenForMouse(new Rectangle(0, 0, 240, 108), HandleBioMouse);

            LayoutSkills();
        }

        private void HandleZodiacMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) HoverZodiac = true;
            else if (type == UIMouseEventType.MouseOut) HoverZodiac = false;
            else if (type == UIMouseEventType.MouseDown) PinnedCard = !PinnedCard;
        }

        private void HandleBioMouse(UIMouseEventType type, UpdateState state)
        {
            if (!WideMode) return;
            if (type == UIMouseEventType.MouseOver) HoverBioBox = true;
            else if (type == UIMouseEventType.MouseOut) HoverBioBox = false;
            else if (type == UIMouseEventType.MouseDown) PinnedCard = !PinnedCard;
        }

        public void SetBioCardVisible(bool visible)
        {
            PinnedCard = visible;
            HoverBioBox = visible;
            UpdateCardVisibility();
        }

        private void UpdateCardVisibility()
        {
            if (DetailsCard == null) return;
            bool show = (HoverZodiac || HoverBioBox || PinnedCard)
                && Opacity >= 0.95f
                && !string.IsNullOrEmpty(DetailsCard.TitleText);
            DetailsCard.Visible = show;
        }

        private static string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);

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

        private static string SafeUIText(string table, string idx, string fallbackKey)
        {
            try
            {
                var s = GameFacade.Strings?.GetString(table, idx);
                if (!string.IsNullOrWhiteSpace(s) && !s.StartsWith("???")) return s.Trim();
            }
            catch { }
            return ContentStrings.Tr(fallbackKey);
        }

        public static bool IsPetGender(short gender) => (gender & (8 | 16)) != 0;

        public static int ResolveZodiac(VMAvatar avatar)
        {
            if (avatar == null || avatar.IsPet) return 0;
            int pd70 = avatar.GetPersonData(VMPersonDataVariable.TS1Zodiac);
            // Only the stored sign (PD70) is trusted; outside 1..12 no sign is shown.
            return (pd70 >= 1 && pd70 <= 12) ? pd70 : 0;
        }

        public static int ResolveZodiac(Neighbour neighbour)
        {
            if (neighbour?.PersonData == null) return 0;
            var pd = neighbour.PersonData;
            short gender = (int)VMPersonDataVariable.Gender < pd.Length ? pd[(int)VMPersonDataVariable.Gender] : (short)0;
            if (IsPetGender(gender)) return 0;
            int pd70 = (int)VMPersonDataVariable.TS1Zodiac < pd.Length ? pd[(int)VMPersonDataVariable.TS1Zodiac] : 0;
            return (pd70 >= 1 && pd70 <= 12) ? pd70 : 0;
        }

        public static string GetZodiacName(int zodiac)
        {
            if (zodiac < 1 || zodiac > 12) return "";
            int idx = zodiac - 1;
            return SafeUIText("164", idx.ToString(), $"@zodiac.{idx}");
        }

        public static string GetZodiacDescription(int zodiac)
        {
            if (zodiac < 1 || zodiac > 12) return "";
            int idx = zodiac - 1;
            string title = "";
            string body = "";
            try
            {
                var t = GameFacade.Strings?.GetString("165", (idx * 2).ToString());
                if (!string.IsNullOrWhiteSpace(t) && !t.StartsWith("???")) title = t.Trim();
            }
            catch { }
            try
            {
                var b = GameFacade.Strings?.GetString("165", (idx * 2 + 1).ToString());
                if (!string.IsNullOrWhiteSpace(b) && !b.StartsWith("???")) body = b.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
            }
            catch { }

            if (string.IsNullOrEmpty(body)) return title;
            if (!string.IsNullOrEmpty(title) && !title.Equals(GetZodiacName(zodiac), StringComparison.OrdinalIgnoreCase))
                return $"{title}\n{body}";
            return body;
        }

        public static string GetSimBio(GameObject obj)
        {
            if (obj?.Resource == null || obj.OBJ == null) return "";
            try
            {
                var ctss = obj.Resource.Get<CTSS>(obj.OBJ.CatalogStringsID);
                string raw = ctss?.GetString(1);
                if (string.IsNullOrWhiteSpace(raw)) return "";
                string clean = raw.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                if (clean.Equals("No description entered.", StringComparison.OrdinalIgnoreCase)
                    || clean.Equals("no desc", StringComparison.OrdinalIgnoreCase)
                    || clean.Equals("No Description", StringComparison.OrdinalIgnoreCase)
                    || clean.Equals("Sem Descrição", StringComparison.OrdinalIgnoreCase))
                {
                    return "";
                }
                return clean;
            }
            catch
            {
                return "";
            }
        }

        public static string GetSimBio(VMAvatar avatar) => GetSimBio(avatar?.Object);

        public static string GetSimBio(Neighbour neighbour)
        {
            if (neighbour == null) return "";
            var obj = Content.Get()?.WorldObjects?.Get(neighbour.GUID);
            return GetSimBio(obj);
        }

        public static string GetSimDisplayName(Neighbour neighbour)
        {
            if (neighbour == null) return "";
            var obj = Content.Get()?.WorldObjects?.Get(neighbour.GUID);
            var ctss = obj?.Resource?.Get<CTSS>(obj.OBJ.CatalogStringsID);
            string n = ctss?.GetString(0);
            if (!string.IsNullOrWhiteSpace(n)) return n.Trim();
            if (!string.IsNullOrWhiteSpace(neighbour.Name)) return neighbour.Name.Trim();
            return obj?.OBJ?.ChunkLabel ?? "";
        }

        private void LayoutSkills()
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
            WideMode = w >= 580;

            int leftX = WideMode ? 16 : 12;
            int skillsAreaW = WideMode ? Math.Min(432, Math.Max(348, (int)(w * 0.56f))) : (w - leftX * 2);
            int colW = Math.Max(104, skillsAreaW / 3);
            TraitColMaxWidth = Math.Max(92, colW - 6);
            float skillScale = Math.Min(1f, (colW - 12f) / (float)UISkillDisplay.TotalWidth);
            int rowH = 54;
            int topY = 14;

            for (int i = 0; i < 5; i++)
            {
                int col = i % 3;
                int row = i / 3;
                float x = leftX + col * colW;
                float y = topY + row * rowH;
                SkillLabels[i].Position = new Vector2(x, y);
                Skills[i].Position = new Vector2(x, y + 22);
                Skills[i].ScaleX = skillScale;
                Skills[i].ScaleY = skillScale;
            }

            // 6th slot (col=2, row=1): Astrological Sign (or Pet species), interactive for Bio card in compact mode too.
            int zX = leftX + 2 * colW;
            int zY = topY + rowH;
            ZodiacHeaderLabel.Position = new Vector2(zX, zY - 2);
            ZodiacValueLabel.Position = new Vector2(zX, zY + 14);
            CompactBioHintLabel.Position = new Vector2(zX, zY + 34);
            CompactBioHintLabel.Visible = !WideMode;
            if (ZodiacHoverRef != null)
            {
                ZodiacHoverRef.Region = new Rectangle(zX - 4, zY - 4, colW, 54);
            }

            if (WideMode)
            {
                int profileX = leftX + colW * 3 + 12;
                int profileW = Math.Max(190, Math.Min(330, w - profileX - 6));
                BioBox.Visible = true;
                BioBox.Position = new Vector2(profileX, 10);
                BioBox.SetBoxSize(profileW, 108);
                if (BioHoverRef != null)
                    BioHoverRef.Region = new Rectangle(profileX, 10, profileW, 108);
            }
            else
            {
                BioBox.Visible = false;
                if (BioHoverRef != null)
                    BioHoverRef.Region = Rectangle.Empty;
            }

            DetailsCard.SetMaxWidth(Math.Min(560, Math.Max(340, rawW - 24)));
            DetailsCard.Position = new Vector2(Math.Max(8, leftX), -(DetailsCard.CardHeight + 10));
            RefreshFittedLabels();
        }

        private static string FitText(string text, TextStyle style, int maxPx)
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

        private void RefreshFittedLabels()
        {
            for (int i = 0; i < 5; i++)
                SkillLabels[i].Caption = FitText(SkillNames[i], SkillLabels[i].CaptionStyle, TraitColMaxWidth);
            ZodiacHeaderLabel.Caption = FitText(RawZodiacHeader, ZodiacHeaderLabel.CaptionStyle, TraitColMaxWidth);
            ZodiacValueLabel.Caption = FitText(RawZodiacValue, ZodiacValueLabel.CaptionStyle, TraitColMaxWidth);
            CompactBioHintLabel.Caption = FitText(RawCompactBioHint, CompactBioHintLabel.CaptionStyle, TraitColMaxWidth);
        }

        public override void GameResized()
        {
            base.GameResized();
            LayoutSkills();
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            var sel = Game.SelectedAvatar;
            if (sel == null)
            {
                UpdateCardVisibility();
                return;
            }

            bool traitsChanged = false;
            for (int i = 0; i < 5; i++)
            {
                int val = Math.Max(0, Math.Min(10, sel.GetPersonData(SkillInd[i]) / 100));
                Skills[i].Value = val;
                if (val != LastTraitValues[i])
                {
                    LastTraitValues[i] = val;
                    traitsChanged = true;
                }
            }

            int zodiac = ResolveZodiac(sel);
            bool avatarChanged = sel.ObjectID != LastAvatarObjId;
            if (avatarChanged)
            {
                LastAvatarObjId = sel.ObjectID;
                PinnedCard = false;
                HoverZodiac = false;
                HoverBioBox = false;
            }

            if (avatarChanged || traitsChanged || zodiac != LastZodiac || LastBio == null)
            {
                LastZodiac = zodiac;
                string simName = !string.IsNullOrWhiteSpace(sel.Name) ? sel.Name.Trim() : Loc("Sim", "Sim");
                string bio = GetSimBio(sel);
                LastBio = bio;
                CurrentBioText = bio;

                string bioDisplay = string.IsNullOrEmpty(bio)
                    ? Loc("No bio available.", "Sem descrição cadastrada.")
                    : bio;

                string bioMeta = SafeUIText("130", "24", "BIOGRAPHY", "BIOGRAFIA");
                string signHeading = SafeUIText("130", "27", "Astrological Sign", "Signo");

                if (sel.IsPet)
                {
                    string species = sel.IsDog
                        ? SafeUIText("158", "9", "Dog", "Cachorro")
                        : SafeUIText("158", "10", "Cat", "Gato");
                    CurrentZodiacText = species;
                    RawZodiacHeader = Loc("Pet", "Bicho");
                    RawZodiacValue = species;

                    BioBox.SetContent($"{simName}  •  {species}", bioDisplay);
                    DetailsCard.SetContent(simName, bioMeta, bioDisplay, species);
                }
                else
                {
                    string zodiacName = GetZodiacName(zodiac);
                    string zodiacDesc = GetZodiacDescription(zodiac);
                    CurrentZodiacText = zodiacName;
                    RawZodiacHeader = signHeading;
                    RawZodiacValue = string.IsNullOrEmpty(zodiacName) ? "-" : zodiacName;

                    BioBox.SetContent(
                        string.IsNullOrEmpty(zodiacName) ? simName : $"{simName}  •  {zodiacName}",
                        bioDisplay);

                    string fullBody = !string.IsNullOrEmpty(zodiacDesc)
                        ? $"{bioDisplay}\n\n{zodiacDesc}"
                        : bioDisplay;
                    string cardTitle = string.IsNullOrEmpty(zodiacName) ? simName : $"{simName} ({zodiacName})";
                    string footer = string.IsNullOrEmpty(zodiacName) ? "" : $"{signHeading}: {zodiacName}";
                    DetailsCard.SetContent(cardTitle, bioMeta, fullBody, footer);
                }

                RefreshFittedLabels();
                DetailsCard.Position = new Vector2(Math.Max(8, WideMode ? 16 : 12), -(DetailsCard.CardHeight + 10));
                Invalidate();
            }

            UpdateCardVisibility();
        }

        private void InitLabel(UILabel label, int size, Color color)
        {
            label.CaptionStyle = label.CaptionStyle.Clone();
            label.CaptionStyle.Color = color;
            label.CaptionStyle.Size = size;
            Add(label);
        }

        public override void Kill()
        {
            PinnedCard = false;
            HoverZodiac = false;
            HoverBioBox = false;
            if (DetailsCard != null) DetailsCard.Visible = false;
            base.Kill();
        }

        private class UISimBioBox : UIContainer
        {
            private int BoxW = 240;
            private int BoxH = 108;
            private readonly UILabel HeaderLabel;
            private readonly UILabel BodyLabel;

            public UISimBioBox()
            {
                HeaderLabel = new UILabel();
                HeaderLabel.CaptionStyle = HeaderLabel.CaptionStyle.Clone();
                HeaderLabel.CaptionStyle.Size = 12;
                HeaderLabel.CaptionStyle.Color = UIStyle.Current.Accent;
                HeaderLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                Add(HeaderLabel);

                BodyLabel = new UILabel();
                BodyLabel.CaptionStyle = BodyLabel.CaptionStyle.Clone();
                BodyLabel.CaptionStyle.Size = 11;
                BodyLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                BodyLabel.Alignment = TextAlignment.Left | TextAlignment.Top;
                BodyLabel.Wrapped = true;
                BodyLabel.MaxLines = 4;
                Add(BodyLabel);
            }

            public void SetBoxSize(int w, int h)
            {
                BoxW = Math.Max(160, w);
                BoxH = Math.Max(84, h);
                int textW = Math.Max(100, BoxW - 24);
                HeaderLabel.Position = new Vector2(12, 10);
                HeaderLabel.Size = new Vector2(textW, 18);
                BodyLabel.Position = new Vector2(12, 30);
                BodyLabel.Size = new Vector2(textW, BoxH - 38);
            }

            public void SetContent(string header, string body)
            {
                HeaderLabel.Caption = header ?? "";
                BodyLabel.Caption = body ?? "";
            }

            public override void Draw(UISpriteBatch batch)
            {
                if (!Visible) return;
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(0, 0, BoxW, BoxH), 10, Color.White * 0.20f);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(1, 1, BoxW - 2, BoxH - 2), 9, UIBlueprintStyle.Navy * 0.96f);
                base.Draw(batch);
            }
        }

        private class UIPersonalityDetailsCard : UIContainer
        {
            private const int HeaderHeight = 45;
            private int CardW = 500;
            public int CardHeight { get; private set; } = 132;
            public string TitleText { get; private set; } = "";

            private readonly UILabel TitleLabel;
            private readonly UILabel MetaLabel;
            private readonly UILabel BodyLabel;
            private readonly UILabel FooterLabel;

            public UIPersonalityDetailsCard()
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
                BodyLabel.CaptionStyle.Size = 13;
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

            public void SetContent(string title, string meta, string body, string footer)
            {
                TitleText = title ?? "";
                TitleLabel.Caption = TitleText;
                MetaLabel.Caption = meta ?? "";
                MetaLabel.Visible = !string.IsNullOrWhiteSpace(meta);
                BodyLabel.Caption = body ?? "";
                FooterLabel.Caption = footer ?? "";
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
                UIJobSubpanel.DrawQueryStyleCard(this, batch, CardW, CardHeight);
                base.Draw(batch);
            }
        }
    }
}

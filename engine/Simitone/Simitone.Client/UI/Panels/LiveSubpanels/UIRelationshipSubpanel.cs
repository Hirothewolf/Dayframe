using System;
using System.Collections.Generic;
using Simitone.Client.UI.Screens;
using FSO.Content;
using FSO.Content.Model;
using FSO.SimAntics.Model;
using FSO.Files;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Common.Rendering.Framework.Model;
using Simitone.Client.UI.Controls;
using Microsoft.Xna.Framework;
using FSO.SimAntics;
using Microsoft.Xna.Framework.Graphics;
using FSO.LotView.Model;
using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Framework;
using Simitone.Client.UI.Model;
using FSO.Client.UI.Controls;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIRelationshipSubpanel : UISubpanel
    {
        public List<Tuple<int, int>> Items = new List<Tuple<int, int>>();
        public UITouchScroll ScrollView;
        public int RelSort = -1;

        public UITwoStateButton FriendButton;
        public UITwoStateButton FamButton;
        public UITwoStateButton AllButton;
        public UITwoStateButton FameButton;

        internal static Texture2D SmileyIcon;
        internal static Texture2D HeartIcon;
        internal static Texture2D HeartDeepIcon;
        internal static Texture2D StarIcon;
        private static bool IconsChecked;

        private UIRelationshipDetailsCard DetailsCard;
        private int HoveredIndex = -1;
        private int PinnedIndex = -1;
        private int LastCardIndex = -1;
        private int LastCardFrom = -1;
        private int LastCardTo = -1;
        private int LastCardStr = int.MinValue;
        private int LastCardLtr = int.MinValue;
        private short LastAvatarObjId = -1;

        // Public read-only inspection API for automated checks.
        public bool DetailsCardVisible => DetailsCard != null && DetailsCard.Visible;
        public string ActiveCardBody { get; private set; } = "";
        public int VisibleRelationCount => Items?.Count ?? 0;

        public UIRelationshipSubpanel(TS1GameScreen game) : base(game)
        {
            EnsureRelIconsLoaded();

            var ui = Content.Get().CustomUI;
            ScrollView = new UITouchScroll(() => { return Items?.Count ?? 0; }, DisplayProvider);
            ScrollView.X = 148;
            ScrollView.ItemWidth = 96;
            ScrollView.Size = new Vector2(ComputeScrollWidth(), 128);
            Add(ScrollView);

            FriendButton = new UITwoStateButton(ui.Get("df_rel_friend.png").Get(GameFacade.GraphicsDevice));
            FriendButton.Position = new Vector2(21, 9);
            FriendButton.OnButtonClick += (b) => { ChangeCat(0); };
            Add(FriendButton);
            FamButton = new UITwoStateButton(ui.Get("df_rel_fam.png").Get(GameFacade.GraphicsDevice));
            FamButton.Position = new Vector2(81, 9);
            FamButton.OnButtonClick += (b) => { ChangeCat(1); };
            Add(FamButton);
            AllButton = new UITwoStateButton(ui.Get("df_rel_all.png").Get(GameFacade.GraphicsDevice));
            AllButton.Position = new Vector2(21, 69);
            AllButton.OnButtonClick += (b) => { ChangeCat(-1); };
            Add(AllButton);
            FameButton = new UITwoStateButton(ui.Get("df_rel_fame.png").Get(GameFacade.GraphicsDevice));
            FameButton.Position = new Vector2(81, 69);
            FameButton.OnButtonClick += (b) => { ChangeCat(2); };
            Add(FameButton);

            DetailsCard = new UIRelationshipDetailsCard();
            DetailsCard.Visible = false;
            DynamicOverlay.Add(DetailsCard);
            LayoutDetailsCard();

            ChangeCat(-1);
        }

        private static Texture2D LoadMaskedBmp(Content content, GraphicsDevice gd, string farPath)
        {
            try
            {
                ITextureRef texRef = content?.TS1Global?.Get(farPath) as ITextureRef;
                if (texRef == null) texRef = content?.TS1Global?.Get(farPath.Replace('\\', '/')) as ITextureRef;
                var raw = texRef?.Get(gd);
                if (raw == null || raw.IsDisposed || raw.Width <= 0 || raw.Height <= 0) return null;
                var copy = new Texture2D(gd, raw.Width, raw.Height);
                var bytes = new byte[raw.Width * raw.Height * 4];
                raw.GetData(bytes);
                copy.SetData(bytes);
                ImageLoader.ManualTextureMaskSingleThreaded(ref copy);
                return copy;
            }
            catch
            {
                return null;
            }
        }

        internal static void EnsureRelIconsLoaded()
        {
            if (IconsChecked) return;
            var gd = GameFacade.GraphicsDevice;
            var content = Content.Get();
            // DF-UI-08 (0056): only mark the glyphs as checked once they were really loaded, so an early call before content is
            // ready is retried. The glyphs keep the game's own colours (user choice, 2026-12-01).
            if (gd == null || content == null) return;
            IconsChecked = true;

            SmileyIcon = LoadMaskedBmp(content, gd, @"cpanel\Buttons\Smiley.bmp");
            HeartIcon = LoadMaskedBmp(content, gd, @"cpanel\Buttons\Heart.bmp");
            HeartDeepIcon = LoadMaskedBmp(content, gd, @"cpanel\Buttons\HeartDeep.bmp");
            StarIcon = LoadMaskedBmp(content, gd, @"cpanel\Buttons\littleStar.bmp");
        }

        private float ComputeScrollWidth()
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
            return Math.Max(180, rawW - rightMargin - 148);
        }

        private void LayoutDetailsCard()
        {
            if (DetailsCard == null) return;
            int cardW = Math.Min(560, Math.Max(340, (int)Size.X - 24));
            DetailsCard.SetMaxWidth(cardW);
            // Keep the card inside the panel on narrow (Mobile) widths.
            int cardX = Math.Max(8, Math.Min((int)ScrollView.X - 24, (int)Size.X - 8 - cardW));
            DetailsCard.Position = new Vector2(cardX, -(DetailsCard.CardHeight + 8));
        }

        private static string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);

        public void ChangeCat(int cat)
        {
            FriendButton.Selected = cat == 0;
            FamButton.Selected = cat == 1;
            AllButton.Selected = cat == -1;
            FameButton.Selected = cat == 2;
            if (RelSort != cat)
            {
                PinnedIndex = -1;
                HoveredIndex = -1;
                LastCardIndex = -1;
                if (DetailsCard != null) DetailsCard.Visible = false;
            }
            RelSort = cat;
        }

        public void OnRelationClicked(int index)
        {
            if (index < 0 || index >= Items.Count) PinnedIndex = -1;
            else PinnedIndex = (PinnedIndex == index) ? -1 : index;
            SyncDetailsCard();
        }

        /// <summary>Deterministically pins or clears a relationship preview card (used by automated checks).</summary>
        public void SelectRelationForPreview(int index)
        {
            UpdateRelView();
            HoveredIndex = -1;
            PinnedIndex = (index >= 0 && index < Items.Count) ? index : -1;
            SyncDetailsCard();
        }

        public UITSContainer DisplayProvider(int index)
        {
            return new UIRelationshipDisplay(Items[index].Item1, Items[index].Item2, Game.vm, OnRelationClicked);
        }

        public override void GameResized()
        {
            base.GameResized();
            ScrollView.Size = new Vector2(ComputeScrollWidth(), 128);
            ScrollView.Reset();
            LayoutDetailsCard();
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            UpdateRelView();

            HoveredIndex = -1;
            if (Opacity >= 0.95f && Items.Count > 0)
            {
                var lp = ScrollView.GlobalPoint(state.MouseState.Position.ToVector2());
                if (lp.X >= 0 && lp.X < ScrollView.Size.X && lp.Y >= 0 && lp.Y < ScrollView.Size.Y)
                {
                    foreach (var child in ScrollView.GetChildren())
                    {
                        if (child is UIRelationshipDisplay disp && disp.Visible
                            && lp.X >= disp.X && lp.X < disp.X + ScrollView.ItemWidth)
                        {
                            HoveredIndex = disp.ItemID;
                            break;
                        }
                    }
                }
            }

            SyncDetailsCard();
            Invalidate();
        }

        internal static void ReadRelationState(
            int selfId,
            int otherId,
            out int strVal,
            out int ltrVal,
            out bool isFriend,
            out bool isLove,
            out bool isCrush,
            out bool isFamily,
            out int starPower)
        {
            strVal = 0;
            ltrVal = 0;
            isFriend = false;
            isLove = false;
            isCrush = false;
            isFamily = false;
            starPower = 0;

            var neighbourhood = Content.Get()?.Neighborhood;
            if (neighbourhood == null) return;
            var self = neighbourhood.GetNeighborByID((short)selfId);
            var other = neighbourhood.GetNeighborByID((short)otherId);
            if (self?.Relationships == null) return;

            if (self.Relationships.TryGetValue(otherId, out var values) && values != null)
            {
                if (values.Count > 0) strVal = values[0];
                if (values.Count > 2) ltrVal = values[2];
                isLove = values.Count > 3 && values[3] > 0;
                isCrush = !isLove && values.Count > 1 && values[1] > 0;

                if (other?.Relationships != null && values.Count > 0 && values[0] >= 50
                    && other.Relationships.TryGetValue(selfId, out var back) && back != null && back.Count > 0 && back[0] >= 50)
                {
                    isFriend = true;
                }
            }

            if (other != null)
            {
                int selfFam = PersonValue(self, VMPersonDataVariable.TS1FamilyNumber);
                int otherFam = PersonValue(other, VMPersonDataVariable.TS1FamilyNumber);
                isFamily = selfFam > 0 && otherFam == selfFam && neighbourhood.GetFamily((ushort)selfFam) != null;
                int sp = PersonValue(other, VMPersonDataVariable.TS1FameStarPower);
                starPower = sp > 0 ? sp : 0;
            }
        }

        private void SyncDetailsCard()
        {
            int activeIdx = HoveredIndex >= 0 ? HoveredIndex : PinnedIndex;
            if (activeIdx >= Items.Count) activeIdx = -1;

            foreach (var child in ScrollView.GetChildren())
            {
                if (child is UIRelationshipDisplay disp)
                {
                    disp.IsHighlighted = (activeIdx >= 0 && disp.ItemID == activeIdx);
                }
            }

            if (activeIdx < 0 || Opacity < 0.95f)
            {
                DetailsCard.Visible = false;
                if (activeIdx < 0)
                {
                    ActiveCardBody = "";
                    LastCardIndex = -1;
                }
                return;
            }

            var pair = Items[activeIdx];
            ReadRelationState(pair.Item1, pair.Item2,
                out int strVal, out int ltrVal,
                out bool isFriend, out bool isLove, out bool isCrush, out bool isFamily, out int starPower);

            if (LastCardIndex != activeIdx || LastCardFrom != pair.Item1 || LastCardTo != pair.Item2
                || LastCardStr != strVal || LastCardLtr != ltrVal)
            {
                LastCardIndex = activeIdx;
                LastCardFrom = pair.Item1;
                LastCardTo = pair.Item2;
                LastCardStr = strVal;
                LastCardLtr = ltrVal;

                var neighbourhood = Content.Get()?.Neighborhood;
                var other = neighbourhood?.GetNeighborByID((short)pair.Item2);
                string otherName = UIPersonalitySubpanel.GetSimDisplayName(other);
                string otherBio = UIPersonalitySubpanel.GetSimBio(other);
                int otherGender = other != null ? PersonValue(other, VMPersonDataVariable.Gender) : 0;
                bool otherIsPet = UIPersonalitySubpanel.IsPetGender((short)Math.Max(0, otherGender));
                string zodiacName = otherIsPet ? "" : UIPersonalitySubpanel.GetZodiacName(UIPersonalitySubpanel.ResolveZodiac(other));

                string headerTitle = UIJobSubpanel.GetLiveString(132, 1, "Relationship", "Relacionamento");
                string headerMeta = ContentStrings.TrFormat("@rel.daily_lifetime", strVal, ltrVal);
                string explanation = UIJobSubpanel.GetLiveString(
                    132,
                    2,
                    "Your relationship with this Sim is shown by your daily (top bar) and lifetime (bottom bar) relationship meters. Your daily relationship changes quickly and reflects recent events. Your lifetime relationship changes slowly and shows long-term feelings. Remember, this Sim may not feel the same way about you.",
                    "Sua relação com este Sim é representada por indicadores de relacionamento diário (barra de cima) e vitalício (barra de baixo). Seu relacionamento diário muda rapidamente, e reflete acontecimentos recentes. Seu relacionamento vitalício é alterado lentamente e mostra os acontecimentos à longo prazo. Lembre-se, este Sim pode não sentir por você o mesmo que você sente por ele.");

                string simLine;
                if (!otherIsPet && !string.IsNullOrEmpty(zodiacName))
                {
                    simLine = !string.IsNullOrEmpty(otherBio)
                        ? $"{otherName} ({zodiacName}) -- {otherBio}"
                        : $"{otherName} ({zodiacName})";
                }
                else
                {
                    simLine = !string.IsNullOrEmpty(otherBio)
                        ? $"{otherName} -- {otherBio}"
                        : otherName;
                }

                string body = string.IsNullOrEmpty(simLine) ? explanation : $"{explanation}\n\n{simLine}";

                var flags = new List<string>();
                if (isFriend) flags.Add(Loc("Friend", "Amigo"));
                if (isFamily) flags.Add(Loc("Family", "Família"));
                if (isLove) flags.Add(Loc("In Love", "Amor"));
                else if (isCrush) flags.Add(Loc("Crush", "Paixão"));
                if (starPower > 0)
                {
                    string stars = $"{starPower / 2}.{(starPower % 2) * 5}";
                    flags.Add(ContentStrings.TrFormat("@rel.celebrity_stars", stars));
                }
                string footer = string.Join("  •  ", flags);

                ActiveCardBody = body;
                DetailsCard.SetContent(headerTitle, headerMeta, body, footer);
                LayoutDetailsCard();
            }

            DetailsCard.Visible = true;
        }

        // RelSort: -1 = All, 0 = Friends, 1 = Family, 2 = Fame.
        // Friends: relationship score (value 0) >= 50 in both directions, as in the engine's neighbor "friend count".
        // Family: same TS1FamilyNumber (PersonData 61) > 0 and that family exists in the neighborhood.
        // Fame: the related sim has a non-zero fame score, star power or historic maximum (PersonData 80..82).
        // Self-relations (x.Key == selfId) are always excluded; source order is preserved.
        public static List<Tuple<int, int>> SelectRelations(int selfId, Neighbour self, int category,
            Func<short, Neighbour> lookup, Func<ushort, bool> familyExists)
        {
            var rel = self?.Relationships;
            var result = new List<Tuple<int, int>>();
            if (rel == null) return result;

            var selfFamily = PersonValue(self, VMPersonDataVariable.TS1FamilyNumber);
            foreach (var x in rel)
            {
                if (x.Key == selfId) continue;
                if (category >= 0 && category <= 2)
                {
                    var other = (x.Key >= short.MinValue && x.Key <= short.MaxValue) ? lookup((short)x.Key) : null;
                    if (other == null) continue;
                    bool match;
                    switch (category)
                    {
                        case 0:
                            match = IsFriendScore(x.Value) && other.Relationships != null
                                && other.Relationships.TryGetValue(selfId, out var back) && IsFriendScore(back);
                            break;
                        case 1:
                            match = selfFamily > 0 && PersonValue(other, VMPersonDataVariable.TS1FamilyNumber) == selfFamily
                                && familyExists((ushort)selfFamily);
                            break;
                        default:
                            match = PersonValue(other, VMPersonDataVariable.TS1FameScore) > 0
                                || PersonValue(other, VMPersonDataVariable.TS1FameStarPower) > 0
                                || PersonValue(other, VMPersonDataVariable.TS1FameStarHighWatermark) > 0;
                            break;
                    }
                    if (!match) continue;
                }
                result.Add(new Tuple<int, int>(selfId, x.Key));
            }
            return result;
        }

        private static bool IsFriendScore(List<short> values)
        {
            return values != null && values.Count > 0 && values[0] >= 50;
        }

        internal static int PersonValue(Neighbour n, VMPersonDataVariable variable)
        {
            var data = n?.PersonData;
            return (data != null && (int)variable < data.Length) ? data[(int)variable] : -1;
        }

        public void UpdateRelView()
        {
            var sel = Game.SelectedAvatar;
            var neighbourhood = Content.Get().Neighborhood;
            if (sel == null) return;
            if (sel.ObjectID != LastAvatarObjId)
            {
                LastAvatarObjId = sel.ObjectID;
                PinnedIndex = -1;
                HoveredIndex = -1;
                LastCardIndex = -1;
            }

            var neighbour = sel.GetPersonData(VMPersonDataVariable.NeighborId);
            var n = neighbourhood.GetNeighborByID(neighbour);
            if (n == null) return;

            var rItems = SelectRelations(neighbour, n, RelSort, id => neighbourhood.GetNeighborByID(id), id => neighbourhood.GetFamily(id) != null);

            bool difference = false;
            if (rItems.Count == Items.Count)
            {
                for (int i = 0; i < rItems.Count; i++)
                {
                    if (!rItems[i].Equals(Items[i]))
                    {
                        difference = true; break;
                    }
                }
            }
            else
            {
                difference = true;
            }

            if (difference)
            {
                Items = rItems;
                if (PinnedIndex >= Items.Count) PinnedIndex = -1;
                LastCardIndex = -1;
                ScrollView.Reset();
            }
        }

        public override void Kill()
        {
            PinnedIndex = -1;
            HoveredIndex = -1;
            if (DetailsCard != null) DetailsCard.Visible = false;
            base.Kill();
        }

        private class UIRelationshipDetailsCard : UIContainer
        {
            private const int HeaderHeight = 45;
            private int CardW = 520;
            public int CardHeight { get; private set; } = 160;

            private readonly UILabel TitleLabel;
            private readonly UILabel ScoresLabel;
            private readonly UILabel BodyLabel;
            private readonly UILabel FooterLabel;

            public UIRelationshipDetailsCard()
            {
                TitleLabel = new UILabel();
                TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
                TitleLabel.CaptionStyle.Size = 17;
                TitleLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                TitleLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
                Add(TitleLabel);

                ScoresLabel = new UILabel();
                ScoresLabel.CaptionStyle = ScoresLabel.CaptionStyle.Clone();
                ScoresLabel.CaptionStyle.Size = 12;
                ScoresLabel.CaptionStyle.Color = UIStyle.Current.Accent;
                ScoresLabel.Alignment = TextAlignment.Right | TextAlignment.Middle;
                Add(ScoresLabel);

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
                CardW = Math.Max(340, w);
                Relayout();
            }

            public void SetContent(string title, string scores, string body, string footer)
            {
                TitleLabel.Caption = title ?? "";
                ScoresLabel.Caption = scores ?? "";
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

                int scoreW = Math.Min(headerW / 2, (int)Math.Ceiling(ScoresLabel.CaptionStyle.MeasureString(ScoresLabel.Caption).X) + 12);
                int titleAvail = Math.Max(120, headerW - scoreW - 10);

                TitleLabel.Position = new Vector2(headerPadX, 0);
                TitleLabel.Size = new Vector2(titleAvail, HeaderHeight);

                ScoresLabel.Position = new Vector2(headerPadX + headerW - scoreW, 0);
                ScoresLabel.Size = new Vector2(Math.Max(1, scoreW), HeaderHeight);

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

                CardHeight = Math.Max(110, curY + 6);
            }

            public override void Draw(UISpriteBatch batch)
            {
                if (!Visible) return;
                UIJobSubpanel.DrawQueryStyleCard(this, batch, CardW, CardHeight);
                base.Draw(batch);
            }
        }
    }

    public class UIRelationshipDisplay : UITSContainer
    {
        private UILabel NameLabel;
        private UILabel DailyLabel;
        private UILabel LifeLabel;
        private Texture2D ItemBg;
        private Texture2D Item;
        private UIMotiveBar Bar1;
        private UIMotiveBar Bar2;

        private readonly int NIDF;
        private readonly int NID;
        private readonly Action<int> OnSelectAction;

        private bool IsFriend;
        private bool IsLove;
        private bool IsCrush;
        private bool IsFamily;
        private bool IsFamous;

        public bool IsHighlighted;

        public UIRelationshipDisplay(int nidFrom, int nid, VM curVM) : this(nidFrom, nid, curVM, null)
        {
        }

        public UIRelationshipDisplay(int nidFrom, int nid, VM curVM, Action<int> onSelect) : base()
        {
            NIDF = nidFrom;
            NID = nid;
            OnSelectAction = onSelect;

            NameLabel = new UILabel();
            NameLabel.CaptionStyle = NameLabel.CaptionStyle.Clone();
            NameLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
            NameLabel.CaptionStyle.Size = 11;
            NameLabel.Size = new Vector2(90, 15);
            NameLabel.Position = new Vector2(3, 1);
            NameLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Add(NameLabel);

            DailyLabel = new UILabel();
            DailyLabel.CaptionStyle = DailyLabel.CaptionStyle.Clone();
            DailyLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
            DailyLabel.CaptionStyle.Size = 11;
            DailyLabel.Size = new Vector2(84, 14);
            DailyLabel.Position = new Vector2(6, 66);
            DailyLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Add(DailyLabel);

            Bar1 = new UIMotiveBar();
            Bar1.GoldStyle = true; // DF-UI-08 (0056): relationship bars are gold on a navy track
            Bar1.ScaleX = 0.48f;
            Bar1.ScaleY = 0.40f;
            Bar1.Position = new Vector2(12, 82);
            Add(Bar1);

            Bar2 = new UIMotiveBar();
            Bar2.GoldStyle = true;
            Bar2.ScaleX = 0.48f;
            Bar2.ScaleY = 0.40f;
            Bar2.Position = new Vector2(12, 93);
            Add(Bar2);

            LifeLabel = new UILabel();
            LifeLabel.CaptionStyle = LifeLabel.CaptionStyle.Clone();
            LifeLabel.CaptionStyle.Color = UIStyle.Current.Accent;
            LifeLabel.CaptionStyle.Size = 11;
            LifeLabel.Size = new Vector2(84, 14);
            LifeLabel.Position = new Vector2(6, 105);
            LifeLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Add(LifeLabel);

            ItemBg = Content.Get().CustomUI.Get("df_inv_item.png").Get(GameFacade.GraphicsDevice);

            var neighbourhood = Content.Get().Neighborhood;
            var n = neighbourhood.GetNeighborByID((short)nid);
            if (n != null)
            {
                var obj = Content.Get().WorldObjects.Get(n.GUID);
                if (obj != null)
                {
                    var aobj = curVM.Context.CreateObjectInstance(n.GUID, LotTilePos.OUT_OF_WORLD, Direction.NORTH, true);
                    if (aobj?.BaseObject != null)
                    {
                        Item = UIIconCache.GetObject(aobj.BaseObject);
                        aobj.Delete(curVM.Context);
                    }
                }
                string fullName = UIPersonalitySubpanel.GetSimDisplayName(n);
                NameLabel.Caption = NameLabel.CaptionStyle.TruncateToWidth(fullName, 88);
            }

            RefreshScores();
        }

        private void RefreshScores()
        {
            UIRelationshipSubpanel.ReadRelationState(
                NIDF, NID,
                out int strVal, out int ltrVal,
                out IsFriend, out IsLove, out IsCrush, out IsFamily, out int starPower);
            IsFamous = starPower > 0;

            Bar1.MotiveValue = strVal;
            Bar2.MotiveValue = ltrVal;

            DailyLabel.Caption = strVal.ToString();
            DailyLabel.CaptionStyle.Color = strVal >= 0 ? UIStyle.Current.Ivory : new Color(255, 130, 120, 255);

            LifeLabel.Caption = ltrVal.ToString();
            LifeLabel.CaptionStyle.Color = ltrVal >= 0 ? UIStyle.Current.Accent : new Color(255, 130, 120, 255);
        }

        public override void Selected()
        {
            OnSelectAction?.Invoke(ItemID);
        }

        /// <summary>Recreated by the scroller after being scrolled out of view: the pin is kept by the panel, so do not toggle it.</summary>
        public override void Restored()
        {
        }

        public override void Update(UpdateState state)
        {
            RefreshScores();
            base.Update(state);
        }

        // DF-UI-08 (0056): badge discs are NavyDeep with a 1 px gold ring; the glyphs keep the game's own colours.
        private void DrawBadgeDisc(UISpriteBatch batch, int x, int y, Texture2D iconTex)
        {
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(x, y, 15, 15), 7, UIStyle.Current.Accent);
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(x + 1, y + 1, 13, 13), 6, UIStyle.Current.NavyDeep);
            if (iconTex != null && !iconTex.IsDisposed && iconTex.Width > 0 && iconTex.Height > 0)
            {
                float sc = Math.Min(11f / iconTex.Width, 11f / iconTex.Height);
                float dw = iconTex.Width * sc;
                float dh = iconTex.Height * sc;
                DrawLocalTexture(batch, iconTex, null,
                    new Vector2(x + (15f - dw) / 2f, y + (15f - dh) / 2f),
                    new Vector2(sc, sc), Color.White);
            }
        }

        private void DrawFamilyBadgeDisc(UISpriteBatch batch, int x, int y)
        {
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(x, y, 15, 15), 7, UIStyle.Current.Accent);
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(x + 1, y + 1, 13, 13), 6, UIStyle.Current.NavyDeep);
            // Crisp mini house glyph inside 15x15 disc (clearly reads as Family/Household), in the light blue of the game's glyphs, door in NavyDeep.
            var col = new Color(190, 235, 255, 255);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 7, y + 3, 1, 1), col);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 6, y + 4, 3, 1), col);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 5, y + 5, 5, 1), col);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 4, y + 6, 7, 1), col);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 5, y + 7, 5, 4), col);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(x + 7, y + 9, 1, 2), UIStyle.Current.NavyDeep);
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (IsHighlighted)
            {
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(24, 16, 48, 48), 10, UIStyle.Current.Accent);
            }
            DrawLocalTexture(batch, ItemBg, null, new Vector2(27, 19), new Vector2(0.84f, 0.84f), Color.White);

            if (Item != null && !Item.IsDisposed && Item.Height > 0)
            {
                float sc = 35f / Item.Height;
                float dw = Item.Width * sc;
                DrawLocalTexture(batch, Item, null, new Vector2(48f - dw / 2f, 40f - 17.5f), new Vector2(sc, sc));
            }

            // Right-side stacked status indicators (Friend / Love or Crush / Family) + left Fame star.
            int badgeY = 17;
            if (IsFriend)
            {
                DrawBadgeDisc(batch, 74, badgeY, UIRelationshipSubpanel.SmileyIcon);
                badgeY += 16;
            }
            if (IsLove)
            {
                DrawBadgeDisc(batch, 74, badgeY, UIRelationshipSubpanel.HeartDeepIcon ?? UIRelationshipSubpanel.HeartIcon);
                badgeY += 16;
            }
            else if (IsCrush)
            {
                DrawBadgeDisc(batch, 74, badgeY, UIRelationshipSubpanel.HeartIcon);
                badgeY += 16;
            }
            if (IsFamily)
            {
                DrawFamilyBadgeDisc(batch, 74, badgeY);
            }
            if (IsFamous)
            {
                DrawBadgeDisc(batch, 7, 17, UIRelationshipSubpanel.StarIcon);
            }

            base.Draw(batch);
        }
    }
}

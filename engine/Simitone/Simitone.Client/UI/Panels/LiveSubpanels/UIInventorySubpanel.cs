using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Simitone.Client.UI.Screens;
using FSO.Content;
using FSO.SimAntics.Model;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Common.Rendering.Framework.Model;
using Simitone.Client.UI.Controls;
using Microsoft.Xna.Framework;
using FSO.SimAntics;
using Microsoft.Xna.Framework.Graphics;
using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Framework;
using FSO.Client.Utils;
using Simitone.Client.UI.Model;
using FSO.Client.UI.Controls;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIInventorySubpanel : UISubpanel
    {
        public List<InventoryItem> Items = new List<InventoryItem>();
        public UITouchScroll ScrollView;
        public int CatSort = -1;

        public UITwoStateButton MagicButton;
        public UITwoStateButton IngButton;
        public UITwoStateButton OtherButton;

        public HashSet<int> HiddenCats = new HashSet<int>()
        {
            //note: section 2 is hidden. guids 7 and 8 seem to contain downtown time in count.
            2, 6, 7, 8
        };

        private UIInventoryDetailsCard DetailsCard;
        private int HoveredIndex = -1;
        private int PinnedIndex = -1;
        private int LastCardIndex = -1;
        private uint LastCardGuid;
        private ushort LastCardCount;
        private short LastAvatarObjId = -1;

        // Public read-only inspection API for automated checks.
        public bool DetailsCardVisible => DetailsCard != null && DetailsCard.Visible;
        public string ActiveItemTitle { get; private set; } = "";
        public string ActiveItemDescription { get; private set; } = "";
        public string OtherButtonLabel => (OtherButton as UILocalizedTwoStateButton)?.LabelText ?? "";

        public UIInventorySubpanel(TS1GameScreen game) : base(game)
        {
            var ui = Content.Get().CustomUI;
            ScrollView = new UITouchScroll(() => { return Items?.Count ?? 0; }, DisplayProvider);
            ScrollView.X = 148;
            ScrollView.ItemWidth = 102;
            ScrollView.Size = new Vector2(ComputeScrollWidth(), 128);
            Add(ScrollView);

            MagicButton = new UITwoStateButton(ui.Get("df_inv_mag_btn.png").Get(GameFacade.GraphicsDevice));
            MagicButton.Position = new Vector2(21, 9);
            MagicButton.OnButtonClick += (b) => { ChangeCat(7); };
            Add(MagicButton);

            IngButton = new UITwoStateButton(ui.Get("df_inv_ing_btn.png").Get(GameFacade.GraphicsDevice));
            IngButton.Position = new Vector2(81, 9);
            IngButton.OnButtonClick += (b) => { ChangeCat(8); };
            Add(IngButton);

            string otherLabel = SafeUIText("210", "1", "Other", "Outros");
            OtherButton = new UILocalizedTwoStateButton(ui.Get("df_inv_other_btn.png").Get(GameFacade.GraphicsDevice), 110, otherLabel);
            OtherButton.Position = new Vector2(21, 69);
            OtherButton.OnButtonClick += (b) => { ChangeCat(-1); };
            Add(OtherButton);

            DetailsCard = new UIInventoryDetailsCard();
            DetailsCard.Visible = false;
            DynamicOverlay.Add(DetailsCard);
            LayoutDetailsCard();

            ChangeCat(-1);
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
            int cardW = Math.Min(540, Math.Max(340, (int)Size.X - 24));
            DetailsCard.SetMaxWidth(cardW);
            // Keep the card inside the panel on narrow (Mobile) widths.
            int cardX = Math.Max(8, Math.Min((int)ScrollView.X - 24, (int)Size.X - 8 - cardW));
            DetailsCard.Position = new Vector2(cardX, -(DetailsCard.CardHeight + 8));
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

        /// <summary>
        /// Normalizes inventory item titles (e.g. "MoedasMágicas" -> "Moedas Mágicas", "SapoPersonificar" -> "Sapo Personificar",
        /// "TurbinaRRelacionamento" -> "Turbina Relacionamento") so UIUtils.WordWrap breaks cleanly between words.
        /// </summary>
        public static string FormatItemDisplayName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "";
            string s = raw.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
            while (s.Contains("  ")) s = s.Replace("  ", " ");
            s = s.Replace("TurbinaRRelacionamento", "Turbina Relacionamento");

            var sb = new StringBuilder(s.Length + 4);
            for (int i = 0; i < s.Length; i++)
            {
                char cur = s[i];
                if (i > 0 && char.IsLower(s[i - 1]) && char.IsUpper(cur))
                {
                    sb.Append(' ');
                }
                sb.Append(cur);
            }
            return sb.ToString();
        }

        private static void ResolveItemInfo(InventoryItem item, out string name, out string desc, out string category)
        {
            var obj = Content.Get()?.WorldObjects?.Get(item.GUID);
            var ctss = obj?.Resource?.Get<CTSS>(obj.OBJ.CatalogStringsID);
            string rawName = ctss?.GetString(0);
            if (string.IsNullOrWhiteSpace(rawName)) rawName = obj?.OBJ?.ChunkLabel ?? $"0x{item.GUID:X8}";
            name = FormatItemDisplayName(rawName);

            string rawDesc = ctss?.GetString(1);
            if (!string.IsNullOrWhiteSpace(rawDesc))
            {
                string clean = rawDesc.Replace("\r\n", "\n").Replace("\r", "\n").Trim();
                if (clean.Equals("no desc", StringComparison.OrdinalIgnoreCase)
                    || clean.Equals("no description entered.", StringComparison.OrdinalIgnoreCase))
                {
                    desc = SafeUIText("154", "3", "No Description", "Sem Descrição");
                }
                else
                {
                    desc = clean;
                }
            }
            else
            {
                desc = SafeUIText("154", "3", "No Description", "Sem Descrição");
            }

            if (item.Type == 7) category = SafeUIText("241", "1", "Magic Items", "Objetos Mágicos");
            else if (item.Type == 8) category = SafeUIText("241", "2", "Ingredients", "Ingredientes");
            else category = SafeUIText("241", "0", "Other Items", "Outros Itens");
        }

        public void ChangeCat(int cat)
        {
            MagicButton.Selected = cat == 7;
            IngButton.Selected = cat == 8;
            OtherButton.Selected = cat == -1;
            if (CatSort != cat)
            {
                PinnedIndex = -1;
                HoveredIndex = -1;
                LastCardIndex = -1;
                if (DetailsCard != null) DetailsCard.Visible = false;
            }
            CatSort = cat;
        }

        public void OnItemClicked(int index)
        {
            if (index < 0 || index >= Items.Count)
            {
                PinnedIndex = -1;
            }
            else
            {
                PinnedIndex = (PinnedIndex == index) ? -1 : index;
            }
            SyncDetailsCard();
        }

        /// <summary>Deterministically pins or clears an inventory item preview card (used by automated checks).</summary>
        public void SelectItemForPreview(int index)
        {
            UpdateInventoryView();
            HoveredIndex = -1;
            PinnedIndex = (index >= 0 && index < Items.Count) ? index : -1;
            SyncDetailsCard();
        }

        public UITSContainer DisplayProvider(int index)
        {
            return new UIInventoryDisplay(Items[index], OnItemClicked);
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
            UpdateInventoryView();

            HoveredIndex = -1;
            if (Opacity >= 0.95f && Items.Count > 0)
            {
                var lp = ScrollView.GlobalPoint(state.MouseState.Position.ToVector2());
                if (lp.X >= 0 && lp.X < ScrollView.Size.X && lp.Y >= 0 && lp.Y < ScrollView.Size.Y)
                {
                    foreach (var child in ScrollView.GetChildren())
                    {
                        if (child is UIInventoryDisplay disp && disp.Visible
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

        private void SyncDetailsCard()
        {
            int activeIdx = HoveredIndex >= 0 ? HoveredIndex : PinnedIndex;
            if (activeIdx >= Items.Count) activeIdx = -1;

            foreach (var child in ScrollView.GetChildren())
            {
                if (child is UIInventoryDisplay disp)
                {
                    disp.IsHighlighted = (activeIdx >= 0 && disp.ItemID == activeIdx);
                }
            }

            if (activeIdx < 0 || Opacity < 0.95f)
            {
                DetailsCard.Visible = false;
                if (activeIdx < 0)
                {
                    ActiveItemTitle = "";
                    ActiveItemDescription = "";
                    LastCardIndex = -1;
                }
                return;
            }

            var item = Items[activeIdx];
            if (LastCardIndex != activeIdx || LastCardGuid != item.GUID || LastCardCount != item.Count)
            {
                LastCardIndex = activeIdx;
                LastCardGuid = item.GUID;
                LastCardCount = item.Count;
                ResolveItemInfo(item, out string name, out string desc, out string cat);
                ActiveItemTitle = name;
                ActiveItemDescription = desc;
                string qty = ContentStrings.TrFormat("@inv.qty", item.Count);
                DetailsCard.SetContent(name, qty, desc, cat);
                LayoutDetailsCard();
            }
            DetailsCard.Visible = true;
        }

        public void UpdateInventoryView()
        {
            var sel = Game.SelectedAvatar;
            if (sel == null) return;
            if (sel.ObjectID != LastAvatarObjId)
            {
                LastAvatarObjId = sel.ObjectID;
                PinnedIndex = -1;
                HoveredIndex = -1;
                LastCardIndex = -1;
            }

            var neighbourhood = Content.Get().Neighborhood;
            var neighbour = sel.GetPersonData(VMPersonDataVariable.NeighborId);
            var inventory = neighbourhood.GetInventoryByNID(neighbour)?.Where(x => (CatSort == -1 && !HiddenCats.Contains(x.Type)) || CatSort == x.Type)?.ToList() ?? new List<InventoryItem>();

            bool difference = false;
            if (inventory.Count == Items.Count)
            {
                for (int i = 0; i < inventory.Count; i++)
                {
                    var i1 = inventory[i]; var i2 = Items[i];
                    if (i1.Count != i2.Count || i1.GUID != i2.GUID || i1.Type != i2.Type)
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
                Items.Clear();
                foreach (var item in inventory)
                {
                    Items.Add(item.Clone());
                }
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

        private class UILocalizedTwoStateButton : UITwoStateButton
        {
            public readonly string LabelText;
            private readonly TextStyle LabelStyle;
            private readonly int ButtonWidth;

            // DF-UI-08 (0056): df_inv_other_btn is 2 frames of 110x50 with no text, so the button is no longer stretched.
            public UILocalizedTwoStateButton(Texture2D tex, int width, string label) : base(tex)
            {
                ButtonWidth = width;
                LabelText = label ?? "";

                LabelStyle = TextStyle.DefaultLabel.Clone();
                LabelStyle.Size = 16;
                LabelStyle.Color = UIStyle.Current.Ivory;
            }

            public override void Draw(UISpriteBatch SBatch)
            {
                base.Draw(SBatch);
                if (!Visible || string.IsNullOrEmpty(LabelText)) return;
                int h = (Texture != null && Texture.Height > 0) ? Texture.Height : 50;
                var box = new Rectangle(0, 0, ButtonWidth, h);
                // Ivory, flat gold when selected, no black shadow.
                LabelStyle.Color = Selected ? UIStyle.Current.Accent : UIStyle.Current.Ivory;
                DrawLocalString(SBatch, LabelText, Vector2.Zero, LabelStyle, box, TextAlignment.Center | TextAlignment.Middle);
            }
        }

        private class UIInventoryDetailsCard : UIContainer
        {
            private const int HeaderHeight = 45;
            private int CardW = 480;
            public int CardHeight { get; private set; } = 128;

            private readonly UILabel TitleLabel;
            private readonly UILabel QtyLabel;
            private readonly UILabel BodyLabel;
            private readonly UILabel FooterLabel;

            public UIInventoryDetailsCard()
            {
                TitleLabel = new UILabel();
                TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
                TitleLabel.CaptionStyle.Size = 17;
                TitleLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
                TitleLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
                Add(TitleLabel);

                QtyLabel = new UILabel();
                QtyLabel.CaptionStyle = QtyLabel.CaptionStyle.Clone();
                QtyLabel.CaptionStyle.Size = 13;
                QtyLabel.CaptionStyle.Color = UIStyle.Current.Accent;
                QtyLabel.Alignment = TextAlignment.Right | TextAlignment.Middle;
                Add(QtyLabel);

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

            public void SetContent(string title, string qty, string body, string footer)
            {
                TitleLabel.Caption = title ?? "";
                QtyLabel.Caption = qty ?? "";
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

                int qtyW = Math.Min(headerW / 3, (int)Math.Ceiling(QtyLabel.CaptionStyle.MeasureString(QtyLabel.Caption).X) + 12);
                int titleAvail = Math.Max(140, headerW - qtyW - 10);

                TitleLabel.CaptionStyle.Size = 17;
                if (TitleLabel.CaptionStyle.MeasureString(TitleLabel.Caption).X > titleAvail)
                    TitleLabel.CaptionStyle.Size = 14;
                TitleLabel.Position = new Vector2(headerPadX, 0);
                TitleLabel.Size = new Vector2(titleAvail, HeaderHeight);

                QtyLabel.Position = new Vector2(headerPadX + headerW - qtyW, 0);
                QtyLabel.Size = new Vector2(Math.Max(1, qtyW), HeaderHeight);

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

    public class UIInventoryDisplay : UITSContainer
    {
        private UILabel NameLabel;
        private UILabel CountLabel;
        private Texture2D ItemBg;
        private Texture2D Item;
        private readonly Action<int> OnSelectAction;
        public bool IsHighlighted;

        public UIInventoryDisplay(InventoryItem item) : this(item, null)
        {
        }

        public UIInventoryDisplay(InventoryItem item, Action<int> onSelect) : base()
        {
            OnSelectAction = onSelect;

            NameLabel = new UILabel();
            NameLabel.CaptionStyle = NameLabel.CaptionStyle.Clone();
            NameLabel.CaptionStyle.Color = UIStyle.Current.Ivory;
            NameLabel.CaptionStyle.Size = 11;
            NameLabel.Wrapped = true;
            NameLabel.MaxLines = 2;
            NameLabel.Size = new Vector2(96, 28);
            NameLabel.Position = new Vector2(3, 3);
            NameLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Add(NameLabel);

            CountLabel = new UILabel();
            CountLabel.CaptionStyle = NameLabel.CaptionStyle.Clone();
            CountLabel.CaptionStyle.Size = 14;
            CountLabel.Size = new Vector2(96, 24);
            CountLabel.Position = new Vector2(3, 95);
            CountLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Add(CountLabel);

            ItemBg = Content.Get().CustomUI.Get("df_inv_item.png").Get(GameFacade.GraphicsDevice);

            var obj = Content.Get().WorldObjects.Get(item.GUID);
            if (obj != null)
            {
                Item = UIIconCache.ResolveCatalogIcon(item.GUID, UIIconCache.InventoryIconSize); // DF-UI-08 (0058): rendered at the 42 px it is drawn at
                string rawName = obj.Resource.Get<CTSS>(obj.OBJ.CatalogStringsID)?.GetString(0) ?? obj.OBJ.ChunkLabel;
                string displayName = UIInventorySubpanel.FormatItemDisplayName(rawName);
                FitNameFont(displayName, 96);
                NameLabel.Caption = displayName;
                CountLabel.Caption = item.Count.ToString();
            }
        }

        private void FitNameFont(string text, int maxWidth)
        {
            if (string.IsNullOrEmpty(text)) return;
            var words = text.Split(' ');
            int chosen = 9;
            for (int sz = 11; sz >= 9; sz--)
            {
                NameLabel.CaptionStyle.Size = sz;
                bool anyWordTooWide = false;
                for (int i = 0; i < words.Length; i++)
                {
                    if (words[i].Length > 0 && NameLabel.CaptionStyle.MeasureString(words[i]).X > maxWidth)
                    {
                        anyWordTooWide = true;
                        break;
                    }
                }
                var wrap = UIUtils.WordWrap(text, maxWidth, NameLabel.CaptionStyle, 3);
                if (!anyWordTooWide && wrap.Lines.Count <= 2)
                {
                    chosen = sz;
                    break;
                }
            }
            NameLabel.CaptionStyle.Size = chosen;
        }

        public override void Selected()
        {
            OnSelectAction?.Invoke(ItemID);
        }

        /// <summary>Recreated by the scroller after being scrolled out of view: the pin is kept by the panel, so do not toggle it.</summary>
        public override void Restored()
        {
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (IsHighlighted)
            {
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(23, 36, 56, 56), 12, UIStyle.Current.Accent);
            }
            DrawLocalTexture(batch, ItemBg, null, new Vector2(26, 39), Vector2.One, Color.White);

            if (Item != null && !Item.IsDisposed && Item.Width > 0 && Item.Height > 0)
            {
                if (Item.Width / (float)Item.Height < 1.1f || Item.Width == 127 || Item.Width == 128)
                {
                    var scale = Math.Min(42f / Item.Width, 42f / Item.Height);
                    DrawLocalTexture(batch, Item, new Rectangle(0, 0, Item.Width, Item.Height), new Vector2(51 - (Item.Width * scale) / 2f, 64 - (Item.Height * scale) / 2f), new Vector2(scale));
                }
                else
                {
                    DrawLocalTexture(batch, Item, new Rectangle(0, 0, Item.Width / 2, Item.Height), new Vector2(51 - 21, 64 - 21), new Vector2(42f / Item.Height, 42f / Item.Height));
                }
            }

            base.Draw(batch);
        }
    }
}

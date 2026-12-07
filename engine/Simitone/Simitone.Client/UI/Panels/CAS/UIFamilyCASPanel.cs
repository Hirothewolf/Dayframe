using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using FSO.SimAntics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.CAS
{
    public class UIFamilyCASPanel : UIContainer
    {
        public UIDiagonalStripe NameStripe;
        public UIDiagonalStripe ListStripe;

        public UITextBox SecondName;
        public UILabel SurnameLabel;
        public UIAvatarListPanel AvatarList;
        public UICategorySwitcher AvatarOptions;

        public Action<bool, int> ModifySim;

        private const int TopBandHeight = 96;
        private const int BottomBandHeight = 148;
        private TextStyle PlaceholderStyle;
        private Rectangle SurnamePillRect;
        private float LastAppliedTextAlpha = -1f;

        private static float SmoothAlpha(float v)
        {
            float c = Math.Max(0f, Math.Min(1f, v));
            float a = c * c * (3f - 2f * c);
            if (a >= 0.99f) return 1f;
            if (a <= 0.005f) return 0f;
            return a;
        }

        private float _ShowI;
        public float ShowI
        {
            get
            {
                return _ShowI;
            }
            set
            {
                if (value < 1 && AvatarOptions.CategoryExpand > 0) AvatarOptions.Close();
                var sh = UIScreen.Current.ScreenHeight;
                float a = SmoothAlpha(value);
                float topShift = -(1f - a) * 14f;
                float botShift = (1f - a) * 14f;
                bool vis = a > 0.01f;

                ListStripe.Visible = false;
                NameStripe.Visible = false;

                AvatarList.X = 0;
                AvatarList.Y = sh - BottomBandHeight + botShift;
                AvatarList.SetOpacity(a);
                AvatarList.Visible = vis;

                SecondName.X = SurnamePillRect.X + 12;
                SecondName.Y = SurnamePillRect.Y + 3 + topShift;
                SecondName.Opacity = a;
                SecondName.BlendColor = Color.White * a;
                SecondName.Visible = vis;
                if (Math.Abs(a - LastAppliedTextAlpha) > 0.01f || (a == 1f && LastAppliedTextAlpha != 1f) || (a == 0f && LastAppliedTextAlpha != 0f))
                {
                    LastAppliedTextAlpha = a;
                    SecondName.TextStyle.Color = UIBlueprintStyle.NavyText * a;
                    SecondName.ForceDirty();
                }

                SurnameLabel.X = 0;
                SurnameLabel.Y = 8 + topShift;
                SurnameLabel.Opacity = a;
                SurnameLabel.BlendColor = Color.White * a;
                SurnameLabel.Visible = vis;
                _ShowI = value;
            }
        }

        private List<UICategory> AvatarCategories = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "df_cas_sim.png" }, //dummy
            new UICategory() { ID = 1, IconName = "df_cas_cat_edit.png" },
            new UICategory() { ID = 2, IconName = "df_cas_cat_del.png" },
        };

        private int ActiveSelection = -1;
        private List<VMAvatar> Avatars;

        public UIFamilyCASPanel(List<VMAvatar> avatar)
        {
            Avatars = avatar;

            AvatarOptions = new UICategorySwitcher();
            AvatarOptions.InitCategories(AvatarCategories);
            StyleAvatarOptions();
            AvatarOptions.MainButton.Visible = false;
            AvatarOptions.OnCategorySelect += AvatarOptions_OnCategorySelect;
            Add(AvatarOptions);

            NameStripe = new UIDiagonalStripe(new Point(0, TopBandHeight), UIDiagonalStripeSide.LEFT, UIBlueprintStyle.Navy);
            NameStripe.Visible = false;
            Add(NameStripe);

            SurnameLabel = new UILabel();
            SurnameLabel.CaptionStyle = SurnameLabel.CaptionStyle.Clone();
            SurnameLabel.CaptionStyle.Size = 13;
            SurnameLabel.CaptionStyle.Color = UIBlueprintStyle.Gold;
            SurnameLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            SurnameLabel.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Family Surname", "Sobrenome da Família");
            Add(SurnameLabel);

            PlaceholderStyle = TextStyle.DefaultLabel.Clone();
            PlaceholderStyle.Size = 19;
            PlaceholderStyle.Color = UIBlueprintStyle.NavySubText * 0.65f;

            SecondName = new UITextBox();
            SecondName.Alignment = TextAlignment.Center;
            SecondName.TextStyle = SecondName.TextStyle.Clone();
            SecondName.TextStyle.Size = 21;
            SecondName.TextStyle.Color = UIBlueprintStyle.NavyText;
            Add(SecondName);

            ListStripe = new UIDiagonalStripe(new Point(0, BottomBandHeight), UIDiagonalStripeSide.RIGHT, UIBlueprintStyle.Navy);
            ListStripe.Visible = false;
            Add(ListStripe);

            AvatarList = new UIAvatarListPanel(avatar);
            AvatarList.OnSelection += AvatarList_OnSelection;
            Add(AvatarList);

            LayoutControls();
            Reset();
            ShowI = ShowI;
        }

        private void LayoutControls()
        {
            var sw = UIScreen.Current.ScreenWidth;
            var sh = UIScreen.Current.ScreenHeight;
            int pillW = Math.Min(460, Math.Max(260, sw - 120));
            SurnamePillRect = new Rectangle((sw - pillW) / 2, 34, pillW, 44);

            SurnameLabel.Position = new Vector2(0, 8);
            SurnameLabel.Size = new Vector2(sw, 22);

            int innerH = SurnamePillRect.Height - 6;
            float lineH = SecondName.TextStyle.MeasureString("Ag").Y;
            int topPad = Math.Max(0, (int)Math.Round((innerH - lineH) * 0.5f) - 2);
            SecondName.TextMargin = new Rectangle(4, topPad, 4, 0);
            SecondName.SetSize(pillW - 24, innerH);
            SecondName.Position = new Vector2(SurnamePillRect.X + 12, SurnamePillRect.Y + 3);
            SecondName.ForceDirty();

            AvatarList.Y = sh - BottomBandHeight;
        }

        private void StyleAvatarOptions()
        {
            // DF-UI-07 C9: UICategorySwitcher keeps the active category button on >=720p screens; drop the ID=0 dummy button.
            if (AvatarOptions.CatSwitchButtons.Count > 2)
            {
                var dummy = AvatarOptions.CatSwitchButtons[0];
                AvatarOptions.Remove(dummy);
                AvatarOptions.CatSwitchButtons.RemoveAt(0);
            }
            AvatarOptions.Stripe.Color = UIBlueprintStyle.Navy;
            AvatarOptions.Remove(AvatarOptions.Grad);
            foreach (var btn in AvatarOptions.CatSwitchButtons)
            {
                btn.Color = UIBlueprintStyle.Ivory;
                btn.HoverColor = UIBlueprintStyle.Gold;
                btn.ActiveColor = UIBlueprintStyle.Gold;
            }
        }

        private void AvatarOptions_OnCategorySelect(int obj)
        {
            if (obj == 0) return;
            ModifySim?.Invoke((obj == 2), ActiveSelection);
            AvatarOptions.Select(0);
            StyleAvatarOptions();
        }

        public void Reset()
        {
            AvatarList.InitAvatarList();
            ActiveSelection = -1;
            if (AvatarOptions.CategoryExpand > 0) AvatarOptions.Close();
        }

        private void AvatarList_OnSelection(int obj)
        {
            if (obj >= Avatars.Count)
            {
                if (AvatarOptions.CategoryExpand > 0) AvatarOptions.Close();
                ModifySim?.Invoke(false, -1);
            } else
            {
                var count = Avatars.Count + (Avatars.Count < UIAvatarListPanel.MaxFamilySize ? 1 : 0);
                AvatarOptions.X = UIScreen.Current.ScreenWidth / 2 - (count - 1) * 50 + obj * 100 - 44;
                AvatarOptions.Y = UIScreen.Current.ScreenHeight - BottomBandHeight;
                if (AvatarOptions.CategoryExpand < 1 || ActiveSelection == -1 || ActiveSelection == obj)
                    AvatarOptions.Open();
            }
            ActiveSelection = obj;
        }

        public override void GameResized()
        {
            base.GameResized();
            LayoutControls();

            if (ActiveSelection > -1)
            {
                var count = Avatars.Count + (Avatars.Count < UIAvatarListPanel.MaxFamilySize ? 1 : 0);
                AvatarOptions.X = UIScreen.Current.ScreenWidth / 2 - (count - 1) * 50 + ActiveSelection * 100 - 44;
                AvatarOptions.Y = UIScreen.Current.ScreenHeight - BottomBandHeight;
            }

            AvatarList.InitAvatarList();
            ShowI = ShowI;
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = SmoothAlpha(ShowI);
            if (a <= 0.005f) return;
            var sw = UIScreen.Current.ScreenWidth;
            var sh = UIScreen.Current.ScreenHeight;
            int topY = (int)Math.Round(-(1f - a) * 14f);
            int botY = sh - BottomBandHeight + (int)Math.Round((1f - a) * 14f);

            // DF-UI-07: full-width navy blueprint bands that dissolve cleanly in opacity (no hard sideways cut edges).
            var topBand = new Rectangle(0, topY, sw, TopBandHeight);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, topBand.Bottom, sw, 5), UIBlueprintStyle.Shadow * a);
            UIBlueprintStyle.FillRect(this, batch, topBand, UIBlueprintStyle.Navy * a);
            UIBlueprintStyle.DrawGrid(this, batch, topBand, 40, UIBlueprintStyle.Grid * a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, topBand.Bottom - 3, sw, 3), UIBlueprintStyle.Gold * a);

            var pill = new Rectangle(SurnamePillRect.X, SurnamePillRect.Y + topY, SurnamePillRect.Width, SurnamePillRect.Height);
            UIBlueprintStyle.FillRingedRounded(this, batch, pill, 12, 3, UIBlueprintStyle.Ivory, a);

            // DF-UI-07: bottom navy blueprint band with gold top rule, symmetrically framing Back/Accept and avatar medallions.
            var botBand = new Rectangle(0, botY, sw, BottomBandHeight);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, botBand.Y - 5, sw, 5), UIBlueprintStyle.Shadow * a);
            UIBlueprintStyle.FillRect(this, batch, botBand, UIBlueprintStyle.Navy * a);
            UIBlueprintStyle.DrawGrid(this, batch, botBand, 40, UIBlueprintStyle.Grid * a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, botBand.Y, sw, 3), UIBlueprintStyle.Gold * a);

            base.Draw(batch);

            // Visual placeholder only when empty and unfocused — never written into SecondName.CurrentText.
            if (string.IsNullOrEmpty(SecondName.CurrentText) && GameFacade.Screens?.inputManager?.GetFocus() != SecondName)
            {
                var hint = FSO.Client.GameContent.ContentStrings.LocalizeUI("Enter family surname...", "Digite o sobrenome...");
                PlaceholderStyle.Color = UIBlueprintStyle.NavySubText * (0.65f * a);
                DrawLocalString(batch, hint, Vector2.Zero, PlaceholderStyle, pill, TextAlignment.Center | TextAlignment.Middle);
            }
        }
    }

    public class UIAvatarListPanel : UIContainer
    {
        public const int MaxFamilySize = 8;
        private List<VMAvatar> Avatars;
        private List<UIAvatarSelectButton> Btns = new List<UIAvatarSelectButton>();
        private Texture2D Bg;
        private float CurrentOpacity = 1f;
        public event Action<int> OnSelection;
        public UIAvatarListPanel(List<VMAvatar> avatar)
        {
            Avatars = avatar;

            InitAvatarList();
        }

        public void SetOpacity(float alpha)
        {
            CurrentOpacity = alpha;
            Opacity = 1f;
            BlendColor = Color.White;
            float btnOp = alpha >= 0.95f ? 1f : alpha;
            foreach (var btn in Btns)
            {
                btn.VisualAlpha = alpha;
                btn.Opacity = btnOp;
            }
        }

        public void InitAvatarList()
        {
            int i = 0;
            foreach (var btn in Btns)
            {
                Remove(btn);
            }
            Btns.Clear();

            i = 0;
            var canAdd = Avatars.Count < MaxFamilySize;
            var total = Avatars.Count + (canAdd ? 1 : 0);
            var baseX = UIScreen.Current.ScreenWidth / 2 - (total - 1) * 50;
            foreach (var fam in Avatars)
            {
                var btn = new UIAvatarSelectButton(UIIconCache.GetObject(fam));
                btn.BlueprintStyle = true;
                btn.VisualAlpha = CurrentOpacity;
                btn.Opacity = CurrentOpacity >= 0.95f ? 1f : CurrentOpacity;
                var id = i;
                btn.OnButtonClick += (b) => { Select(id); };
                btn.Name = fam.Name;
                btn.X = baseX + (i++) * 100;
                btn.Y = 65;
                Btns.Add(btn);
                Add(btn);
            }
            if (canAdd)
            {
                var btn2 = new UIAvatarSelectButton(Content.Get().CustomUI.Get("df_cas_new_plus.png").Get(GameFacade.GraphicsDevice));
                btn2.BlueprintStyle = true;
                btn2.VisualAlpha = CurrentOpacity;
                btn2.Opacity = CurrentOpacity >= 0.95f ? 1f : CurrentOpacity;
                var id2 = i;
                btn2.OnButtonClick += (b) => { Select(id2); };
                btn2.Name = FSO.Client.GameContent.ContentStrings.LocalizeUI("Add Sim", "Novo Sim");
                btn2.X = baseX + (i++) * 100;
                btn2.Y = 65;
                Btns.Add(btn2);
                Add(btn2);
            }
        }

        private void Select(int selected)
        {
            int i = 0;
            foreach (var btn in Btns)
            {
                btn.Outlined = (i++) == selected;
            }
            OnSelection?.Invoke(selected);
        }

        public override void Draw(UISpriteBatch batch)
        {
            base.Draw(batch);
        }
    }
}

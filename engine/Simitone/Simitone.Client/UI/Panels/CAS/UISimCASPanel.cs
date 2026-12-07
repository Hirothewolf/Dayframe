using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Model;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Content;
using FSO.HIT;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.CAS
{
    public class UISimCASPanel : UIContainer
    {
        public const int TotalWidth = 536;
        public const int TotalHeight = 286;

        public UILabel FirstNameTitle;
        public UITextBox FirstNameTextBox;
        public UIStencilButton SimTabButton;
        public UIStencilButton PersonalityTabButton;
        public UIStencilButton BioTabButton;

        public UILabel SimGenderTitle;
        public UILabel SimAgeTitle;
        public UILabel SimSkinTitle;
        public UILabel SimRandomTitle;
        public UIStencilButton SimMaleBtn;
        public UIStencilButton SimFemaleBtn;
        public UIStencilButton SimAdultBtn;
        public UIStencilButton SimChildBtn;
        public UIStencilButton SimSkinLgtBtn;
        public UIStencilButton SimSkinMedBtn;
        public UIStencilButton SimSkinDrkBtn;
        public UIStencilButton SimRandomBtn;

        public UILabel PerNeatTitle;
        public UILabel PerOutgoingTitle;
        public UILabel PerActiveTitle;
        public UILabel PerPlayfulTitle;
        public UILabel PerNiceTitle;
        private Texture2D PersonalityTex;
        public UICASPersonalityBar[] Personalities = new UICASPersonalityBar[5];

        public UILabel BioTitle;
        public UIImage BioBG;
        public UITextEdit BioEdit;

        public string AType = "ma";
        public string SkinType = "lgt";

        public event Action OnCollectionChange;
        public event Action OnRandom;

        public int ActiveTab;
        public float FadeAlpha = 1f;
        private float LastAppliedAlpha = -1f;

        private readonly TextStyle PlaceholderStyle;
        private readonly TextStyle PointsBadgeStyle;
        private readonly Rectangle NameFieldRect = new Rectangle(116, 32, 400, 40);
        private readonly Rectangle BioFieldRect = new Rectangle(116, 118, 400, 148);
        private readonly Rectangle CardRect = new Rectangle(96, 0, 440, TotalHeight);

        private static readonly Color SkinLight = new Color(242, 206, 178);
        private static readonly Color SkinMed = new Color(202, 152, 114);
        private static readonly Color SkinDark = new Color(122, 78, 52);

        public UISimCASPanel()
        {
            var ui = Content.Get().CustomUI;
            var gd = GameFacade.GraphicsDevice;

            // DF-UI-07: left category buttons spaced generously (76x76 buttons with 20px vertical gap and 20px horizontal gap to card).
            SimTabButton = CreateTabButton(ui.Get("df_cas_sim.png").Get(gd), new Vector2(0, 10), () => SetTab(0));
            PersonalityTabButton = CreateTabButton(ui.Get("df_cas_per.png").Get(gd), new Vector2(0, 106), () => SetTab(1));
            BioTabButton = CreateTabButton(ui.Get("df_cas_bio.png").Get(gd), new Vector2(0, 202), () => SetTab(2));

            FirstNameTitle = new UILabel();
            FirstNameTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("First Name", "Nome");
            FirstNameTitle.Position = new Vector2(116, 10);
            InitLabel(FirstNameTitle, 13, UIBlueprintStyle.Gold);

            PlaceholderStyle = TextStyle.DefaultLabel.Clone();
            PlaceholderStyle.Size = 18;
            PlaceholderStyle.Color = UIBlueprintStyle.NavySubText * 0.65f;

            PointsBadgeStyle = TextStyle.DefaultLabel.Clone();
            PointsBadgeStyle.Size = 14;
            PointsBadgeStyle.Color = UIBlueprintStyle.Gold;

            FirstNameTextBox = new UITextBox();
            FirstNameTextBox.Alignment = TextAlignment.Center;
            FirstNameTextBox.TextStyle = FirstNameTextBox.TextStyle.Clone();
            FirstNameTextBox.TextStyle.Color = UIBlueprintStyle.NavyText;
            FirstNameTextBox.TextStyle.Size = 20;
            int nameInnerH = NameFieldRect.Height - 6;
            float nameLineH = FirstNameTextBox.TextStyle.MeasureString("Ag").Y;
            int nameTopPad = Math.Max(0, (int)Math.Round((nameInnerH - nameLineH) * 0.5f) - 2);
            FirstNameTextBox.TextMargin = new Rectangle(4, nameTopPad, 4, 0);
            FirstNameTextBox.Position = new Vector2(NameFieldRect.X + 10, NameFieldRect.Y + 3);
            FirstNameTextBox.SetSize(NameFieldRect.Width - 20, nameInnerH);
            FirstNameTextBox.ForceDirty();
            Add(FirstNameTextBox);

            // SIM TAB
            SimGenderTitle = new UILabel();
            SimGenderTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Gender", "Gênero");
            SimGenderTitle.Size = Vector2.One;
            SimGenderTitle.Position = new Vector2(148, 104);
            SimGenderTitle.Alignment = TextAlignment.Middle | TextAlignment.Center;
            InitLabel(SimGenderTitle, 13, UIBlueprintStyle.Ivory);

            SimAgeTitle = new UILabel();
            SimAgeTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Age", "Idade");
            SimAgeTitle.Size = Vector2.One;
            SimAgeTitle.Position = new Vector2(232, 104);
            SimAgeTitle.Alignment = TextAlignment.Middle | TextAlignment.Center;
            InitLabel(SimAgeTitle, 13, UIBlueprintStyle.Ivory);

            SimSkinTitle = new UILabel();
            SimSkinTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Skin Color", "Tom de Pele");
            SimSkinTitle.Size = Vector2.One;
            SimSkinTitle.Position = new Vector2(334, 104);
            SimSkinTitle.Alignment = TextAlignment.Middle | TextAlignment.Center;
            InitLabel(SimSkinTitle, 13, UIBlueprintStyle.Ivory);

            SimRandomTitle = new UILabel();
            SimRandomTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Random", "Aleatório");
            SimRandomTitle.Size = Vector2.One;
            SimRandomTitle.Position = new Vector2(452, 104);
            SimRandomTitle.Alignment = TextAlignment.Middle | TextAlignment.Center;
            InitLabel(SimRandomTitle, 13, UIBlueprintStyle.Ivory);

            SimMaleBtn = CreateChoiceButton(ui.Get("df_cas_male.png").Get(gd), new Vector2(118, 122), () => ChangeType(0, 'm'));
            SimFemaleBtn = CreateChoiceButton(ui.Get("df_cas_female.png").Get(gd), new Vector2(118, 198), () => ChangeType(0, 'f'));

            SimAdultBtn = CreateChoiceButton(ui.Get("df_cas_adult.png").Get(gd), new Vector2(202, 122), () => ChangeType(1, 'a'));
            SimChildBtn = CreateChoiceButton(ui.Get("df_cas_child.png").Get(gd), new Vector2(202, 198), () => ChangeType(1, 'c'));

            var skinPill = ui.Get("df_cas_skin_pill.png").Get(gd);
            SimSkinLgtBtn = CreateSkinButton(skinPill, new Vector2(290, 122), SkinLight, () => ChangeSkin("lgt"));
            SimSkinMedBtn = CreateSkinButton(skinPill, new Vector2(290, 171), SkinMed, () => ChangeSkin("med"));
            SimSkinDrkBtn = CreateSkinButton(skinPill, new Vector2(290, 220), SkinDark, () => ChangeSkin("drk"));

            SimRandomBtn = new UIStencilButton(ui.Get("df_cas_rand.png").Get(gd));
            SimRandomBtn.Position = new Vector2(416, 150);
            SimRandomBtn.Color = UIBlueprintStyle.NavyText;
            SimRandomBtn.HoverColor = UIBlueprintStyle.Navy;
            SimRandomBtn.ActiveColor = UIBlueprintStyle.NavyText;
            SimRandomBtn.OnButtonClick += SimRandomBtn_OnButtonClick;
            Add(SimRandomBtn);

            // PERSONALITY TAB
            PerNeatTitle = CreatePersonalityLabel(FSO.Client.GameContent.ContentStrings.LocalizeUI("Neat:", "Organizado:"), 100);
            PerOutgoingTitle = CreatePersonalityLabel(FSO.Client.GameContent.ContentStrings.LocalizeUI("Outgoing:", "Extrovertido:"), 134);
            PerActiveTitle = CreatePersonalityLabel(FSO.Client.GameContent.ContentStrings.LocalizeUI("Active:", "Ativo:"), 168);
            PerPlayfulTitle = CreatePersonalityLabel(FSO.Client.GameContent.ContentStrings.LocalizeUI("Playful:", "Brincalhão:"), 202);
            PerNiceTitle = CreatePersonalityLabel(FSO.Client.GameContent.ContentStrings.LocalizeUI("Nice:", "Gentil:"), 236);

            PersonalityTex = TextureGenerator.GetPxWhite(gd);

            for (int i = 0; i < 5; i++)
            {
                Personalities[i] = new UICASPersonalityBar(this);
                Personalities[i].Position = new Vector2(236, 100 + i * 34);
                Add(Personalities[i]);
            }

            // BIO TAB
            BioTitle = new UILabel();
            BioTitle.Position = new Vector2(116, 94);
            BioTitle.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Bio:", "Biografia:");
            InitLabel(BioTitle, 14, UIBlueprintStyle.Gold);

            // Kept for field compatibility, hidden in favour of UIBlueprintStyle matte ivory field.
            BioBG = new UIImage(TextureGenerator.GetPxWhite(gd));
            BioBG.Visible = false;
            Add(BioBG);

            BioEdit = new UITextEdit();
            BioEdit.Position = new Vector2(BioFieldRect.X + 10, BioFieldRect.Y + 8);
            BioEdit.SetSize(BioFieldRect.Width - 20, BioFieldRect.Height - 16);
            BioEdit.TextStyle = BioEdit.TextStyle.Clone();
            BioEdit.TextStyle.Color = UIBlueprintStyle.NavyText;
            BioEdit.TextStyle.Size = 13;
            BioEdit.MaxLines = 7;
            Add(BioEdit);

            UpdateType();
            SetTab(0);
        }

        private UIStencilButton CreateTabButton(Texture2D tex, Vector2 pos, Action onClick)
        {
            var btn = new UIStencilButton(tex);
            btn.Position = pos;
            btn.Color = UIBlueprintStyle.Ivory;
            btn.HoverColor = UIBlueprintStyle.Gold;
            btn.ActiveColor = UIBlueprintStyle.NavyText;
            btn.OnButtonClick += (b) => onClick();
            Add(btn);
            return btn;
        }

        private UIStencilButton CreateChoiceButton(Texture2D tex, Vector2 pos, Action onClick)
        {
            var btn = new UIStencilButton(tex);
            btn.Position = pos;
            btn.Color = UIBlueprintStyle.Ivory;
            btn.HoverColor = UIBlueprintStyle.Gold;
            btn.ActiveColor = UIBlueprintStyle.NavyText;
            btn.OnButtonClick += (b) => onClick();
            Add(btn);
            return btn;
        }

        private UIStencilButton CreateSkinButton(Texture2D tex, Vector2 pos, Color tone, Action onClick)
        {
            var btn = new UIStencilButton(tex);
            btn.Position = pos;
            btn.Color = tone;
            btn.HoverColor = Color.Lerp(tone, Color.White, 0.12f);
            btn.ActiveColor = tone;
            btn.OnButtonClick += (b) => onClick();
            Add(btn);
            return btn;
        }

        private UILabel CreatePersonalityLabel(string caption, int y)
        {
            var lbl = new UILabel();
            lbl.Position = new Vector2(110, y);
            lbl.Size = new Vector2(118, 20);
            lbl.Alignment = TextAlignment.Right | TextAlignment.Middle;
            lbl.Caption = caption;
            InitLabel(lbl, 13, UIBlueprintStyle.Ivory);
            return lbl;
        }

        public void SetTab(int tab)
        {
            var sim = tab == 0;
            var per = tab == 1;
            var bio = tab == 2;

            SimGenderTitle.Visible = sim;
            SimAgeTitle.Visible = sim;
            SimSkinTitle.Visible = sim;
            SimRandomTitle.Visible = sim;
            SimMaleBtn.Visible = sim;
            SimFemaleBtn.Visible = sim;
            SimAdultBtn.Visible = sim;
            SimChildBtn.Visible = sim;
            SimSkinLgtBtn.Visible = sim;
            SimSkinMedBtn.Visible = sim;
            SimSkinDrkBtn.Visible = sim;
            SimRandomBtn.Visible = sim;

            PerNeatTitle.Visible = per;
            PerOutgoingTitle.Visible = per;
            PerActiveTitle.Visible = per;
            PerPlayfulTitle.Visible = per;
            PerNiceTitle.Visible = per;
            for (int i = 0; i < 5; i++)
            {
                Personalities[i].Visible = per;
            }

            BioTitle.Visible = bio;
            BioBG.Visible = false;
            BioEdit.Visible = bio;

            SimTabButton.Selected = sim;
            PersonalityTabButton.Selected = per;
            BioTabButton.Selected = bio;

            ActiveTab = tab;
        }

        private void SimRandomBtn_OnButtonClick(UIElement button)
        {
            OnRandom?.Invoke();
        }

        public int AllowedPoints = 25;
        public int TotalPoints = 0;

        public void UpdateTotalPoints()
        {
            TotalPoints = 0;
            for (int i = 0; i < 5; i++)
            {
                TotalPoints += Personalities[i].Points;
            }
        }

        private void DrawTabBacking(UISpriteBatch batch, UIStencilButton btn, bool active, float a)
        {
            var r = new Rectangle((int)btn.X, (int)btn.Y, 76, 76);
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(r.X + 3, r.Y + 4, r.Width, r.Height), 14, UIBlueprintStyle.Shadow * a);
            if (active)
            {
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 14, 3, UIBlueprintStyle.Ivory, a);
            }
            else
            {
                UIBlueprintStyle.FillRounded(this, batch, r, 14, UIBlueprintStyle.Gold * (0.72f * a));
                var inner = new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
                UIBlueprintStyle.FillRounded(this, batch, inner, 12, UIBlueprintStyle.Navy * a);
                UIBlueprintStyle.DrawGrid(this, batch, inner, 24, UIBlueprintStyle.Grid * a);
            }
        }

        private void DrawChoiceBacking(UISpriteBatch batch, UIStencilButton btn, bool selected, float a)
        {
            var r = new Rectangle((int)btn.X, (int)btn.Y, 60, 60);
            if (selected)
            {
                UIBlueprintStyle.FillRingedRounded(this, batch, r, 14, 3, UIBlueprintStyle.Ivory, a);
            }
            else
            {
                UIBlueprintStyle.FillRounded(this, batch, r, 14, UIBlueprintStyle.Gold * (0.6f * a));
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4), 12, UIBlueprintStyle.NavyDeep * a);
            }
        }

        private void DrawSkinBacking(UISpriteBatch batch, UIStencilButton btn, bool selected, float a)
        {
            var r = new Rectangle((int)btn.X - 2, (int)btn.Y - 2, 92, 46);
            if (selected)
            {
                UIBlueprintStyle.FillRounded(this, batch, r, 12, UIBlueprintStyle.Gold * a);
            }
            else
            {
                UIBlueprintStyle.FillRounded(this, batch, r, 12, UIBlueprintStyle.SoftIvory * (0.35f * a));
            }
        }

        public void SetFadeAlpha(float alpha)
        {
            float a = Math.Max(0f, Math.Min(1f, alpha));
            if (a >= 0.99f) a = 1f;
            else if (a <= 0.005f) a = 0f;
            FadeAlpha = a;
            SyncChildAlpha(a);
        }

        private void SyncChildAlpha(float a)
        {
            if (Math.Abs(a - LastAppliedAlpha) <= 0.01f && !(a == 1f && LastAppliedAlpha != 1f) && !(a == 0f && LastAppliedAlpha != 0f))
                return;
            LastAppliedAlpha = a;
            // UIButton.OnMouseEvent rejects clicks whenever Opacity < 1f; drive UIStencilButton.Alpha for visual fade and snap Opacity to 1f once visible.
            float btnOp = a >= 0.95f ? 1f : a;
            foreach (var child in Children)
            {
                if (child is UIStencilButton stencil)
                {
                    stencil.Alpha = a;
                    stencil.Opacity = btnOp;
                    if (btnOp >= 1f) stencil.BlendColor = Color.White;
                }
                else
                {
                    child.Opacity = a;
                }
            }
            FirstNameTextBox.TextStyle.Color = UIBlueprintStyle.NavyText * a;
            FirstNameTextBox.ForceDirty();
            BioEdit.TextStyle.Color = UIBlueprintStyle.NavyText * a;
            BioEdit.ForceDirty();
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Math.Max(0f, Math.Min(1f, FadeAlpha));
            if (a <= 0.005f) return;
            SyncChildAlpha(a);

            // DF-UI-07: main satin navy blueprint panel + spaced left category tabs, dissolving cleanly in opacity.
            UIBlueprintStyle.DrawPanel(this, batch, CardRect, a);

            DrawTabBacking(batch, SimTabButton, ActiveTab == 0, a);
            DrawTabBacking(batch, PersonalityTabButton, ActiveTab == 1, a);
            DrawTabBacking(batch, BioTabButton, ActiveTab == 2, a);

            // Matte ivory name field with gold frame + divider below header
            UIBlueprintStyle.FillRingedRounded(this, batch, NameFieldRect, 10, 3, UIBlueprintStyle.Ivory, a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(116, 84, 400, 2), UIBlueprintStyle.Gold * (0.75f * a));

            if (ActiveTab == 0)
            {
                DrawChoiceBacking(batch, SimMaleBtn, SimMaleBtn.Selected, a);
                DrawChoiceBacking(batch, SimFemaleBtn, SimFemaleBtn.Selected, a);
                DrawChoiceBacking(batch, SimAdultBtn, SimAdultBtn.Selected, a);
                DrawChoiceBacking(batch, SimChildBtn, SimChildBtn.Selected, a);

                DrawSkinBacking(batch, SimSkinLgtBtn, SimSkinLgtBtn.Selected, a);
                DrawSkinBacking(batch, SimSkinMedBtn, SimSkinMedBtn.Selected, a);
                DrawSkinBacking(batch, SimSkinDrkBtn, SimSkinDrkBtn.Selected, a);

                var randRect = new Rectangle((int)SimRandomBtn.X, (int)SimRandomBtn.Y, 72, 72);
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(randRect.X + 2, randRect.Y + 4, randRect.Width, randRect.Height), 16, UIBlueprintStyle.Shadow * a);
                UIBlueprintStyle.FillRingedRounded(this, batch, randRect, 16, 3, UIBlueprintStyle.Ivory, a);
            }
            else if (ActiveTab == 2)
            {
                UIBlueprintStyle.FillRingedRounded(this, batch, BioFieldRect, 10, 3, UIBlueprintStyle.Ivory, a);
            }

            base.Draw(batch);

            // Visual placeholder for FirstNameTextBox only when empty and unfocused (never written into CurrentText).
            if (string.IsNullOrEmpty(FirstNameTextBox.CurrentText) && GameFacade.Screens?.inputManager?.GetFocus() != FirstNameTextBox)
            {
                var hint = FSO.Client.GameContent.ContentStrings.LocalizeUI("Enter Sim's name...", "Digite o nome do Sim...");
                PlaceholderStyle.Color = UIBlueprintStyle.NavySubText * (0.65f * a);
                DrawLocalString(batch, hint, Vector2.Zero, PlaceholderStyle, NameFieldRect, TextAlignment.Center | TextAlignment.Middle);
            }

            if (ActiveTab == 1)
            {
                // Remaining personality points meter + numeric readout in flat gold.
                int remaining = Math.Max(0, AllowedPoints - TotalPoints);
                var meterRect = new Rectangle(482, 122, 22, 134);
                UIBlueprintStyle.FillRounded(this, batch, meterRect, 6, UIBlueprintStyle.Gold * (0.55f * a));
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle(meterRect.X + 1, meterRect.Y + 1, meterRect.Width - 2, meterRect.Height - 2), 5, UIBlueprintStyle.NavyDeep * a);
                int fillH = (int)Math.Round((meterRect.Height - 6) * (remaining / (float)Math.Max(1, AllowedPoints)));
                if (fillH > 0)
                {
                    UIBlueprintStyle.FillRounded(this, batch, new Rectangle(meterRect.X + 3, meterRect.Bottom - 3 - fillH, meterRect.Width - 6, fillH), 4, UIBlueprintStyle.Gold * a);
                }
                PointsBadgeStyle.Color = UIBlueprintStyle.Gold * a;
                DrawLocalString(batch, remaining.ToString(), Vector2.Zero, PointsBadgeStyle, new Rectangle(466, 98, 54, 22), TextAlignment.Center | TextAlignment.Middle);
            }
        }

        private void InitLabel(UILabel label, int fontSize, Color color)
        {
            label.CaptionStyle = label.CaptionStyle.Clone();
            label.CaptionStyle.Size = fontSize;
            label.CaptionStyle.Color = color;
            Add(label);
        }

        private void ChangeType(int i, char targ)
        {
            var temp = AType.ToCharArray();
            temp[i] = targ;
            AType = new string(temp);
            UpdateType();
        }

        private void ChangeSkin(string skin)
        {
            SkinType = skin;
            UpdateType();
        }

        public void UpdateType()
        {
            SimAdultBtn.Selected = AType[1] == 'a';
            SimChildBtn.Selected = AType[1] == 'c';

            SimMaleBtn.Selected = AType[0] == 'm';
            SimFemaleBtn.Selected = AType[0] == 'f';

            SimSkinLgtBtn.Selected = SkinType == "lgt";
            SimSkinMedBtn.Selected = SkinType == "med";
            SimSkinDrkBtn.Selected = SkinType == "drk";

            OnCollectionChange?.Invoke();
        }
    }

    public class UICASPersonalityBar : UIElement
    {
        public int Points;
        private UIMouseEventRef ClickHandler;
        private bool MouseOn;
        private UISimCASPanel CAS;

        private const int PipSize = 18;
        private const int PipStep = 22;

        public UICASPersonalityBar(UISimCASPanel cas)
        {
            ClickHandler = ListenForMouse(new Rectangle(-16, -6, 240, 30), new UIMouseEvent(MouseEvt));
            CAS = cas;
        }

        public void MouseEvt(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseDown) MouseOn = true;
            else if (type == UIMouseEventType.MouseUp) MouseOn = false;
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            if (!Visible)
            {
                MouseOn = false;
                return;
            }
            if (MouseOn && state.MouseState.LeftButton == Microsoft.Xna.Framework.Input.ButtonState.Released)
            {
                MouseOn = false;
            }
            if (MouseOn)
            {
                var allowance = Math.Min(10, CAS.AllowedPoints - (CAS.TotalPoints - Points));
                var newPTs = Math.Max(0, Math.Min(allowance, (int)Math.Ceiling(GlobalPoint(state.MouseState.Position.ToVector2()).X / PipStep)));
                if (newPTs != Points)
                {
                    HITVM.Get().PlaySoundEvent(UISounds.CreateCharacterPersonality);
                    Points = newPTs;
                    CAS.UpdateTotalPoints();
                }
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            float a = Math.Max(0f, Math.Min(1f, Opacity));
            for (int i = 0; i < 10; i++)
            {
                var r = new Rectangle(i * PipStep, 1, PipSize, PipSize);
                if (i < Points)
                {
                    UIBlueprintStyle.FillRounded(this, batch, r, 4, UIBlueprintStyle.Gold * a);
                }
                else
                {
                    UIBlueprintStyle.FillRounded(this, batch, r, 4, UIBlueprintStyle.Gold * (0.35f * a));
                    UIBlueprintStyle.FillRounded(this, batch, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 3, UIBlueprintStyle.NavyDeep * a);
                }
            }
        }
    }
}

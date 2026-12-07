using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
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
    /// <summary>
    /// Lists all of the families that can be moved in or deleted.
    /// </summary>
    public class UIFamiliesCASPanel : UIContainer
    {
        public UITouchScroll FamilyList;
        public UILabel Title;
        public UITwoStateButton DeleteButton;
        public UITwoStateButton NewButton;

        public event Action OnNewFamily;
        public event Action<FAMI> OnDeleteFamily;

        public List<FAMI> Families = new List<FAMI>();
        private VM vm;
        private Texture2D WhitePx;

        public int Selection;
        private float _TitleI;
        public float TitleI
        {
            get { return _TitleI; }
            set
            {
                _TitleI = value;
                SyncTitleFade();
            }
        }

        private float SmoothTitleAlpha()
        {
            float c = Math.Max(0f, Math.Min(1f, _TitleI));
            float a = c * c * (3f - 2f * c);
            if (a >= 0.99f) return 1f;
            if (a <= 0.005f) return 0f;
            return a;
        }

        private void SyncTitleFade()
        {
            if (NewButton == null || DeleteButton == null || FamilyList == null || Title == null) return;
            var sw = UIScreen.Current.ScreenWidth;
            float a = SmoothTitleAlpha();
            var y = -(1f - a) * 14f;
            Title.Y = y;
            NewButton.X = sw - 140 + (1f - a) * 20f;
            DeleteButton.X = NewButton.X;
            // UIButton ignores clicks whenever Opacity < 1f; snap cleanly to 1f once visible.
            // Also update BlendColor directly: setting Opacity to the same value in Draw() clears _OpacityDirty before Update().
            float btnOp = a >= 0.95f ? 1f : a;
            NewButton.Opacity = btnOp;
            NewButton.BlendColor = Color.White * btnOp;
            DeleteButton.Opacity = btnOp;
            DeleteButton.BlendColor = Color.White * btnOp;
            NewButton.Visible = a > 0.01f;
            DeleteButton.Visible = a > 0.01f;
            FamilyList.Opacity = a;
            FamilyList.BlendColor = Color.White * a;
            FamilyList.Visible = a > 0.01f;
        }
        
        public UIFamiliesCASPanel()
        {
            var gd = GameFacade.GraphicsDevice;
            var ui = Content.Get().CustomUI;
            var sh = UIScreen.Current.ScreenHeight;
            var sw = UIScreen.Current.ScreenWidth;
            var listW = Math.Min(840, Math.Max(420, sw - 280));
            FamilyList = new UITouchScroll(FamilyLength, FamilyProvider);
            FamilyList.VerticalMode = true;
            FamilyList.Size = new Vector2(listW, sh);
            FamilyList.X = (sw - listW) / 2;
            FamilyList.ItemWidth = 186;
            FamilyList.Margin = 92;
            FamilyList.DrawBounds = false;
            Add(FamilyList);
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);

            Title = new UILabel();
            Title.NewStyle(UIBlueprintStyle.Ivory, 30);
            Title.Caption = FSO.Client.GameContent.ContentStrings.LocalizeUI("Select a Family", "Selecionar Família");
            Title.Size = new Vector2(sw, 64);
            Title.Alignment = TextAlignment.Middle | TextAlignment.Center;
            Title.Y = -72;
            Add(Title);

            DeleteButton = new UITwoStateButton(ui.Get("df_cas_btn_deletefam.png").Get(gd));
            DeleteButton.Position = new Vector2(sw - 140, sh - 250);
            DeleteButton.OnButtonClick += (btn) =>
            {
                if (Selection >= 0 && Selection < Families.Count) OnDeleteFamily?.Invoke(Families[Selection]);
            };
            Add(DeleteButton);

            NewButton = new UITwoStateButton(ui.Get("df_cas_btn_createfam.png").Get(gd));
            NewButton.Position = new Vector2(sw - 140, sh - 370);
            Add(NewButton);
            NewButton.OnButtonClick += (btn) => OnNewFamily?.Invoke();

            TitleI = TitleI;
            SetSelection(-1);
        }

        public void SetSelection(int i)
        {
            Selection = i;
            DeleteButton.Disabled = Selection == -1;
            NewButton.Disabled = false;
        }

        public override void GameResized()
        {
            var sh = UIScreen.Current.ScreenHeight;
            var sw = UIScreen.Current.ScreenWidth;
            var listW = Math.Min(840, Math.Max(420, sw - 280));
            FamilyList.Size = new Vector2(listW, sh);
            FamilyList.X = (sw - listW) / 2;
            FamilyList.Reset();
            Title.Size = new Vector2(sw, 64);
            DeleteButton.Position = new Vector2(sw - 140, sh - 250);
            NewButton.Position = new Vector2(sw - 140, sh - 370);
            base.GameResized();
        }

        public int FamilyLength()
        {
            return Families.Count;
        }

        public UITSContainer FamilyProvider(int id)
        {
            var item = new UIFamilyCASItem(this, Families[id], vm, (int)FamilyList.Size.X);
            return item;
        }

        public void UpdateFamilies(List<FAMI> families, VM vm)
        {
            this.vm = vm;
            Families = families;
            FamilyList.Reset();
        }

        public override void Draw(UISpriteBatch batch)
        {
            var sw = UIScreen.Current.ScreenWidth;
            SyncTitleFade();
            float a = SmoothTitleAlpha();
            var y = -(1f - a) * 14f;
            Title.Visible = false;
            base.Draw(batch);
            if (a > 0.005f)
            {
                // DF-UI-07: Dayframe satin navy blueprint header band dissolving cleanly in opacity.
                var band = new Rectangle(0, (int)Math.Round(y), sw, 68);
                UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, band.Bottom, sw, 5), UIBlueprintStyle.Shadow * a);
                UIBlueprintStyle.FillRect(this, batch, band, UIBlueprintStyle.Navy * a);
                UIBlueprintStyle.DrawGrid(this, batch, band, 40, UIBlueprintStyle.Grid * a);
                UIBlueprintStyle.FillRect(this, batch, new Rectangle(0, band.Bottom - 3, sw, 3), UIBlueprintStyle.Gold * a);
                Title.Opacity = a;
                Title.BlendColor = Color.White * a;
                Title.Visible = true;
                Title.Draw(batch);
            }
        }
    }
}

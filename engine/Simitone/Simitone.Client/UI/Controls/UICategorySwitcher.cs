using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;

namespace Simitone.Client.UI.Controls
{
    public class UICategorySwitcher : UIContainer
    {
        public UICatButton MainButton;
        public UIDiagonalStripe Stripe;
        public UIVertGrad Grad;
        public event Action<int> OnCategorySelect;
        public event Action OnOpen;
        public int ActiveCategory;
        public List<UICategory> Categories;
        public List<UIStencilButton> CatSwitchButtons = new List<UIStencilButton>();

        private float _ce;
        public float CategoryExpand
        {
            get
            {
                return _ce;
            }
            set
            {
                var scrHeight = (Parent is Panels.UIMainPanel mp && mp.Game != null)
                    ? mp.Game.UiHeight
                    : GameFacade.Screens.CurrentUIScreen.ScreenHeight;
                var size = (scrHeight - (128 + 15));
                Stripe.Y = (-value) * size;
                Stripe.BodySize = new Point(85, (int)(value*size));

                var i = 0;
                float step = 70f;
                int count = CatSwitchButtons.Count;
                // Dayframe ADR-018: keep 70px spacing when it fits, shrink step only if 9+ categories would clip past the top on 720p/mobile.
                if (count > 1 && (count - 1) * step + 75f > size)
                {
                    step = Math.Max(48f, (size - 75f) / (count - 1));
                }
                foreach (var btn in CatSwitchButtons)
                {
                    btn.Y = i++ * -step * value - 75;
                    btn.Opacity = value;
                    btn.Visible = value > 0;
                }

                Grad.Visible = value > 0;
                Grad.GSize = new Vector2(size, 75*value);
                Stripe.Visible = value > 0;
                _ce = value;
            }
        }

        public UICategorySwitcher()
        {
            Stripe = new UIDiagonalStripe(new Point(), UIDiagonalStripeSide.UP, UIStyle.Current.StripBg);
            Add(Stripe);

            Grad = new UIVertGrad();
            Grad.Position = new Vector2(43, 0);
            Grad.Visible = false;
            Add(Grad);

            MainButton = new UICatButton(TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice));
            MainButton.Position = new Microsoft.Xna.Framework.Vector2(10, 31);
            MainButton.OnButtonClick += (b) => { Open(); };
            MainButton.Selected = true;
            Add(MainButton);

            CategoryExpand = CategoryExpand;
        }

        public void Select(int cat)
        {
            foreach (var item in CatSwitchButtons)
            {
                Remove(item);
            }
            CatSwitchButtons.Clear();
            foreach (var catG in Categories)
            {
                var id = catG.ID;
                if (catG.ID == cat)
                {
                    MainButton.Texture = Content.Get().CustomUI.Get(catG.IconName).Get(GameFacade.GraphicsDevice);
                }
                var curHeight = (Parent is Panels.UIMainPanel mp2 && mp2.Game != null)
                    ? mp2.Game.UiHeight
                    : UIScreen.Current.ScreenHeight;
                if (catG.ID != cat || curHeight >= 720)
                {
                    var btn = new UIStencilButton(Content.Get().CustomUI.Get(catG.IconName).Get(GameFacade.GraphicsDevice));
                    btn.Shadow = true;
                    btn.Color = UIBlueprintStyle.Ivory;
                    btn.ActiveColor = UIStyle.Current.Accent;
                    btn.HoverColor = Color.Lerp(UIBlueprintStyle.Ivory, UIStyle.Current.Accent, 0.5f);
                    btn.X = 10;
                    btn.Visible = false;
                    btn.OnButtonClick += (b) => { Select(id); };
                    Add(btn);
                    CatSwitchButtons.Add(btn);
                }
            }
            if (CategoryExpand > 0)
            {
                CategoryExpand = CategoryExpand;
                Close();
            }
            OnCategorySelect?.Invoke(cat);
            ActiveCategory = cat;
        }

        public void InitCategories(List<UICategory> cats)
        {
            Categories = cats;
            Select(Categories[0].ID);
        }

        public void Open()
        {
            if (CategoryExpand > 0)
            {
                Close(); return;
            }
            OnOpen?.Invoke();
            GameFacade.Screens.Tween.To(this, 0.3f, new Dictionary<string, float>() { { "CategoryExpand", 1f } }, TweenQuad.EaseOut);
        }

        public void Close()
        {
            GameFacade.Screens.Tween.To(this, 0.3f, new Dictionary<string, float>() { { "CategoryExpand", 0f } }, TweenQuad.EaseOut);
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
        }
    }

    public class UICategory
    {
        public int ID;
        public string IconName;
    }

    public class UIVertGrad : UIElement
    {
        public Vector2 GSize;

        public UIVertGrad() : base()
        {
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            // DF-UI-08 slice 3: the open category strip uses the bar's translucent navy, its blueprint grid and gold side rules
            // instead of Simitone's green gradient. Same footprint as the old texture: GSize.Y wide, centred, GSize.X tall upwards.
            int w = (int)Math.Round(GSize.Y), h = (int)Math.Round(GSize.X);
            if (w <= 0 || h <= 0) return;
            var r = new Rectangle(-w / 2, -h, w, h);
            UIBlueprintStyle.FillRect(this, batch, r, UIStyle.Current.StripBg);
            UIBlueprintStyle.DrawGrid(this, batch, r, 24, new Color(104, 140, 206) * 0.08f);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(r.X, r.Y, 1, h), UIStyle.Current.Accent * 0.92f);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(r.Right - 1, r.Y, 1, h), UIStyle.Current.Accent * 0.92f);
        }
    }
}

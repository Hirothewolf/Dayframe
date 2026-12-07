using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;

namespace Simitone.Client.UI.Controls
{
    public class UIMobileDialog : UIContainer
    {
        public UIDiagonalStripe BackStripe;
        public UIDiagonalStripe FrontStripe;

        private UILabel TitleLabel;
        private UIImage TitleBg;
        private Texture2D WhitePx;

        protected const int HeaderHeight = 64;
        private int PreferredCardWidth = 660;
        protected int CardW;
        protected int CardX;

        protected bool HasTitle => !string.IsNullOrWhiteSpace(TitleLabel?.Caption);
        protected int EffectiveHeaderHeight => HasTitle ? HeaderHeight : 0;

        public string Caption
        {
            set
            {
                TitleLabel.Caption = value ?? "";
                AdjustTitleSize();
            }
        }

        private void AdjustTitleSize()
        {
            if (TitleLabel == null || string.IsNullOrEmpty(TitleLabel.Caption)) return;
            TitleLabel.CaptionStyle.Size = 23;
            var maxW = Math.Max(180, CardW - 48);
            if (TitleLabel.CaptionStyle.MeasureString(TitleLabel.Caption).X > maxW)
            {
                TitleLabel.CaptionStyle.Size = 19;
            }
            if (TitleLabel.CaptionStyle.MeasureString(TitleLabel.Caption).X > maxW)
            {
                TitleLabel.CaptionStyle.Size = 16;
            }
        }

        public int Width;
        public int Height;
        public int ScrHeight;

        protected bool Closing;

        private float _i;
        public float InterpolatedAnimation
        {
            set
            {
                float a = Math.Max(0f, Math.Min(1f, value));
                if (a >= 0.99f) a = 1f;
                else if (a <= 0.005f) a = 0f;
                float baseY = (float)Math.Round((ScrHeight - Height) * 0.5f);

                // DF-UI-07: keep 1:1 scale and stable position during opacity dissolve so TextRenderer never re-wraps or jitters mid-transition.
                if (ScaleX != 1f) ScaleX = 1f;
                if (ScaleY != 1f) ScaleY = 1f;
                if (Position.X != 0f || Position.Y != baseY) Position = new Vector2(0f, baseY);
                // Alpha is applied explicitly in Draw and on children; keep container BlendColor neutral to avoid FreeSO _OpacityDirty stalls.
                Opacity = 1f;
                BlendColor = Color.White;

                BackStripe.Visible = false;
                FrontStripe.Visible = false;
                TitleBg.Visible = false;

                bool showTitle = HasTitle;
                TitleLabel.Visible = showTitle && a > 0.01f;
                TitleLabel.Position = new Vector2(CardX + 24, 14);
                TitleLabel.Size = new Vector2(Math.Max(120, CardW - 48), 38);
                TitleLabel.Opacity = a;
                TitleLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;

                _i = value;
                OnAnimationChanged(a);
                if (value == 0f && Closing) UIScreen.RemoveDialog(this);
            }

            get
            {
                return _i;
            }
        }

        public UIMobileDialog() : base()
        {
            Width = GameFacade.Screens.CurrentUIScreen.ScreenWidth;
            ScrHeight = GameFacade.Screens.CurrentUIScreen.ScreenHeight;
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
            UpdateCardMetrics();

            // Kept for field compatibility, hidden in favour of Dayframe UIBlueprintStyle card.
            BackStripe = new UIDiagonalStripe(new Point(), UIDiagonalStripeSide.LEFT, Color.Transparent);
            BackStripe.Visible = false;
            Add(BackStripe);
            FrontStripe = new UIDiagonalStripe(new Point(), UIDiagonalStripeSide.RIGHT, Color.Transparent);
            FrontStripe.Visible = false;
            Add(FrontStripe);

            TitleBg = new UIImage(WhitePx);
            TitleBg.Visible = false;
            Add(TitleBg);

            TitleLabel = new UILabel();
            TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
            TitleLabel.CaptionStyle.Size = 23;
            TitleLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            TitleLabel.Alignment = TextAlignment.Middle | TextAlignment.Left;
            Add(TitleLabel);

            InterpolatedAnimation = 0f;
            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "InterpolatedAnimation", 1f } }, TweenQuad.EaseOut);
        }

        protected void UpdateCardMetrics()
        {
            CardW = Math.Min(PreferredCardWidth, Math.Max(340, Width - 48));
            CardX = (Width - CardW) / 2;
        }

        public void SetCardWidth(int preferredWidth)
        {
            PreferredCardWidth = Math.Max(360, preferredWidth);
            UpdateCardMetrics();
            AdjustTitleSize();
            InterpolatedAnimation = _i;
        }

        public override void GameResized()
        {
            base.GameResized();
            Width = GameFacade.Screens.CurrentUIScreen.ScreenWidth;
            ScrHeight = GameFacade.Screens.CurrentUIScreen.ScreenHeight;
            UpdateCardMetrics();
            AdjustTitleSize();
            InterpolatedAnimation = InterpolatedAnimation;
        }

        public void Close()
        {
            if (!Closing)
            {
                Closing = true;
                GameFacade.Screens.Tween.To(this, 0.3f, new Dictionary<string, float>() { { "InterpolatedAnimation", 0f } }, TweenQuad.EaseIn);
            }
        }

        public void SetHeight(int height)
        {
            Height = height;
            InterpolatedAnimation = _i;
        }

        protected virtual void OnAnimationChanged(float alpha)
        {
        }

        protected virtual void DrawCardDecorations(UISpriteBatch batch, float alpha)
        {
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Math.Max(0f, Math.Min(1f, _i));
            if (a <= 0.005f) return;

            // Overscanned dim backdrop so subtle card scale keeps full viewport coverage without straight cut edges.
            DrawLocalTexture(batch, WhitePx, null, new Vector2(-Width, -ScrHeight), new Vector2(Width * 3, ScrHeight * 3), new Color(6, 16, 28, 175) * a);

            // DF-UI-07: Dayframe satin navy blueprint card with flat gold frame (header divider drawn only when a title is present).
            var cardRect = new Rectangle(CardX, 0, CardW, Height);
            UIBlueprintStyle.DrawPanel(this, batch, cardRect, a);
            if (HasTitle)
            {
                UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardX + 24, HeaderHeight - 4, CardW - 48, 2), UIBlueprintStyle.Gold * a);
            }

            DrawCardDecorations(batch, a);
            base.Draw(batch);
        }
    }
}

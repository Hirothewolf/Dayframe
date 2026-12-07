using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using Microsoft.Xna.Framework;
using System;

namespace Simitone.Client.UI.Controls
{
    /// <summary>
    /// Dayframe (DF-UI-07): matte ivory / deep navy rounded pill button with flat gold ring,
    /// replacing Simitone's glowing white/green pill bitmaps across confirmations and lot menus.
    /// </summary>
    public class UIBigButton : UIButton
    {
        public bool Primary;
        public int ButtonHeight = 50;
        /// <summary>DF-UI-07: visual fade multiplier independent of UIElement.Opacity so panels can fade in without swallowing clicks.</summary>
        public float VisualAlpha = 1f;

        public UIBigButton(bool green) : base()
        {
            Primary = green;
            CaptionStyle = CaptionStyle.Clone();
            CaptionStyle.Size = 19;
            CaptionStyle.Color = Primary ? UIBlueprintStyle.NavyText : UIBlueprintStyle.Ivory;
            CaptionStyle.DisabledColor = UIBlueprintStyle.SoftIvory * 0.5f;
            Texture = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
            AutoMargins = 28;
            if (ClickHandler != null)
            {
                ClickHandler.Region.Height = ButtonHeight;
            }
        }

        private int ResolveWidth()
        {
            if (Width > 0) return (int)Width;
            int measured = Caption != null && CaptionStyle != null
                ? (int)Math.Ceiling(CaptionStyle.MeasureString(Caption).X) + 56
                : 120;
            return Math.Max(110, measured);
        }

        public override Rectangle GetBounds()
        {
            int w = ResolveWidth();
            if (ClickHandler != null)
            {
                ClickHandler.Region.Width = w;
                ClickHandler.Region.Height = ButtonHeight;
            }
            return new Rectangle(0, 0, w, ButtonHeight);
        }

        public override void Draw(UISpriteBatch SBatch)
        {
            float a = Math.Max(0f, Math.Min(1f, Opacity * VisualAlpha));
            if (!Visible || a <= 0.005f) return;
            // UIBlueprintStyle applies alpha explicitly; keep _BlendColor neutral so FreeSO's Opacity dirty-flag cannot double-multiply or stall alpha.
            BlendColor = Color.White;
            int w = ResolveWidth();
            int h = ButtonHeight;
            if (ClickHandler != null)
            {
                ClickHandler.Region.Width = w;
                ClickHandler.Region.Height = h;
            }

            var r = new Rectangle(0, 0, w, h);
            int rad = h / 2;

            UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(2, 4, w, h), rad, UIBlueprintStyle.Shadow * a);

            Color textColor;
            if (Disabled)
            {
                UIBlueprintStyle.FillRounded(this, SBatch, r, rad, UIBlueprintStyle.Gold * (0.35f * a));
                UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(2, 2, w - 4, h - 4), Math.Max(1, rad - 2), UIBlueprintStyle.NavyDeep * (0.85f * a));
                textColor = UIBlueprintStyle.SoftIvory * 0.50f;
            }
            else if (Primary)
            {
                var fill = (IsDown || Selected) ? UIBlueprintStyle.Gold : (Hovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory);
                UIBlueprintStyle.FillRingedRounded(this, SBatch, r, rad, 3, fill, a);
                textColor = UIBlueprintStyle.NavyText;
            }
            else
            {
                if (IsDown || Selected)
                {
                    UIBlueprintStyle.FillRingedRounded(this, SBatch, r, rad, 3, UIBlueprintStyle.Gold, a);
                    textColor = UIBlueprintStyle.NavyText;
                }
                else
                {
                    var fill = Hovered ? UIBlueprintStyle.Navy : UIBlueprintStyle.NavyDeep;
                    UIBlueprintStyle.FillRounded(this, SBatch, r, rad, UIBlueprintStyle.Gold * ((Hovered ? 1f : 0.85f) * a));
                    UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(2, 2, w - 4, h - 4), Math.Max(1, rad - 2), fill * a);
                    textColor = Hovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory;
                }
            }

            if (!string.IsNullOrEmpty(Caption) && CaptionStyle != null)
            {
                // DrawLocalString already multiplies by UIElement.Opacity; apply VisualAlpha explicitly.
                CaptionStyle.Color = textColor * Math.Max(0f, Math.Min(1f, VisualAlpha));
                DrawLocalString(SBatch, Caption, Vector2.Zero, CaptionStyle, new Rectangle(0, -1, w, h), TextAlignment.Center | TextAlignment.Middle);
            }
        }
    }
}

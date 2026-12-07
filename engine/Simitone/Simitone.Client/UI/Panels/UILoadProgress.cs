using FSO.Client.UI.Framework;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Client;
using FSO.Content;

namespace Simitone.Client.UI.Panels
{
    public class UILoadProgress : UIElement
    {
        private const int FrameW = 1012;
        private const int FrameH = 128;
        private const int BarW = 540;
        private const int BarH = 14;

        private static readonly Color TrackNavy = new Color(14, 34, 82, 235);
        private static readonly Color FlatGold = new Color(216, 163, 68);

        public float OverallPercent;

        private float DisplayPercent;
        private readonly Texture2D WhitePx;

        public UILoadProgress()
        {
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
        }

        public override void Update(UpdateState state)
        {
            float target = Math.Max(0f, Math.Min(1f, OverallPercent));
            float diff = target - DisplayPercent;
            if (Math.Abs(diff) < 0.002f)
            {
                DisplayPercent = target;
            }
            else
            {
                DisplayPercent += diff * 0.18f;
            }
            base.Update(state);
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Opacity;
            if (a <= 0.001f) return;

            int barX = (FrameW - BarW) / 2;
            int barY = (FrameH - BarH) / 2;

            // Dark navy track
            DrawLocalTexture(batch, WhitePx, null, new Vector2(barX, barY), new Vector2(BarW, BarH), TrackNavy * a);

            // 1px flat matte gold border
            var gold = FlatGold * a;
            DrawLocalTexture(batch, WhitePx, null, new Vector2(barX, barY), new Vector2(BarW, 1), gold);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(barX, barY + BarH - 1), new Vector2(BarW, 1), gold);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(barX, barY), new Vector2(1, BarH), gold);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(barX + BarW - 1, barY), new Vector2(1, BarH), gold);

            // Continuous interpolated fill in flat matte gold
            int maxFillW = BarW - 4;
            int fillW = (int)Math.Round(maxFillW * DisplayPercent);
            if (fillW > 0)
            {
                DrawLocalTexture(batch, WhitePx, null, new Vector2(barX + 2, barY + 2), new Vector2(fillW, BarH - 4), gold);
            }
        }
    }
}

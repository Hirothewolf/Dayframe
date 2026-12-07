using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Controls
{
    public class UIDiagonalStripe : UIElement
    {
        public UIDiagonalStripeSide DiagSide;
        public Point BodySize { get; set; }
        public Color Color { get; set; }
        public int StartOff;
        private Texture2D Diag;

        public UIDiagonalStripe(Point size, UIDiagonalStripeSide diagSide, Color color)
        {
            BodySize = size;
            Color = color;
            DiagSide = diagSide;
            Diag = Content.Get().CustomUI.Get("df_diag.png").Get(GameFacade.GraphicsDevice);
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            var whitepx = TextureGenerator.GetPxWhite(batch.GraphicsDevice);

            // DF-UI-08 (0048): snap body endpoints in screen space so UIDiagonalStripe meets UIMainPanel seamlessly at 85% scale.
            var bp0 = LocalPoint(new Vector2(0, StartOff));
            var bp1 = LocalPoint(new Vector2(BodySize.X, BodySize.Y));
            int bx0 = (int)Math.Round(bp0.X);
            int by0 = (int)Math.Round(bp0.Y);
            int bx1 = (int)Math.Round(bp1.X);
            int by1 = (int)Math.Round(bp1.Y);
            if (bx1 > bx0 && by1 > by0)
            {
                batch.Draw(whitepx, new Rectangle(bx0, by0, bx1 - bx0, by1 - by0), Color * Opacity);
            }

            Rectangle lastRect;
            Point start;
            Point inc;
            int total;
            float rotate = 0;

            switch (DiagSide)
            {
                case UIDiagonalStripeSide.RIGHT:
                    start = new Point(BodySize.X, 0);
                    inc = new Point(0, 64);
                    total = (int)Math.Ceiling(BodySize.Y / 64f);
                    lastRect = new Rectangle(0, 0, 32, BodySize.Y % 64);
                    break;
                case UIDiagonalStripeSide.BOTTOM:
                    start = new Point(BodySize.X, BodySize.Y);
                    inc = new Point(-64, 0);
                    total = (int)Math.Ceiling(BodySize.X / 64f);
                    lastRect = new Rectangle(0, 0, 32, BodySize.X % 64);
                    rotate = (float)(Math.PI / 2);
                    break;
                case UIDiagonalStripeSide.LEFT:
                    start = new Point(0, BodySize.Y);
                    inc = new Point(0, -64);
                    total = (BodySize.Y + 63) / 64;
                    lastRect = new Rectangle(0, 0, 32, BodySize.Y % 64);
                    rotate = (float)(Math.PI);
                    break;
                default:
                    start = new Point(0, 0);
                    inc = new Point(64, 0);
                    total = (int)Math.Ceiling(BodySize.X / 64f);
                    lastRect = new Rectangle(0, 0, 32, BodySize.X % 64);
                    rotate = (float)(Math.PI*3 / 2);
                    break;
            }
            if (lastRect.Width == 0) lastRect.Width = 64;
            if (lastRect.Height == 0) lastRect.Height = 64;
            // DF-UI-08 (0057): every diagonal piece is placed in integer screen coordinates. Each piece starts at the rounded screen
            // point of its local start (the first one is the body's rounded edge) and ends at the rounded point of the next start,
            // with a per-piece scale so it ends exactly there. At fractional UI scales (0.85) no row or column is then drawn twice
            // or skipped, and the pieces tile without lines.
            bool perpIsX = DiagSide == UIDiagonalStripeSide.RIGHT || DiagSide == UIDiagonalStripeSide.LEFT;
            bool alongIsY = perpIsX;
            var origin = LocalPoint(Vector2.Zero);
            float unitPerp = perpIsX ? LocalPoint(new Vector2(1, 0)).X - origin.X : LocalPoint(new Vector2(0, 1)).Y - origin.Y;
            int perp = (int)Math.Round(32 * unitPerp);
            if (perp < 1) return;
            var startPt = LocalPoint(start.ToVector2());
            int perpStart = (int)Math.Round(perpIsX ? startPt.X : startPt.Y);
            var dir = new Vector2(Math.Sign(inc.X), Math.Sign(inc.Y));
            Func<Vector2, int> along = pt =>
            {
                var s = LocalPoint(pt);
                return (int)Math.Round(alongIsY ? s.Y : s.X);
            };
            for (int i = 0; i < total; i++)
            {
                Vector2 s0 = (start + new Point(inc.X * i, inc.Y * i)).ToVector2();
                Rectangle? src;
                int len;
                if (i == 0 && StartOff != 0)
                {
                    s0 += new Vector2(0, StartOff);
                    src = new Rectangle(0, StartOff, 32, 64 - StartOff);
                    len = 64 - StartOff;
                }
                else if (i == total - 1)
                {
                    src = lastRect;
                    len = lastRect.Height;
                }
                else
                {
                    src = null;
                    len = 64;
                }
                int a0 = along(s0), a1 = along(s0 + dir * len);
                int span = Math.Abs(a1 - a0);
                if (span < 1) continue;
                float sx = perp / 32f, sy = span / (float)len;
                Vector2 pos;
                switch (DiagSide)
                {
                    case UIDiagonalStripeSide.RIGHT: pos = new Vector2(perpStart, Math.Min(a0, a1)); break;
                    case UIDiagonalStripeSide.BOTTOM: pos = new Vector2(Math.Max(a0, a1), perpStart); break;
                    case UIDiagonalStripeSide.LEFT: pos = new Vector2(perpStart, Math.Max(a0, a1)); break;
                    default: pos = new Vector2(Math.Min(a0, a1), perpStart); break;
                }
                batch.Draw(Diag, pos, src, Color, rotate, Vector2.Zero, new Vector2(sx, sy), SpriteEffect, 0.0f);
            }
        }

        public override Rectangle GetBounds()
        {
            return new Rectangle(0, 0, BodySize.X, BodySize.Y);
        }
    }

    public enum UIDiagonalStripeSide
    {
        RIGHT,
        BOTTOM,
        LEFT,
        UP
    }
}

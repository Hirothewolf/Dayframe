using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace Simitone.Client.UI.Controls
{
    /// <summary>
    /// Dayframe (DF-UI-05): the navy and gold style the user approved on 2026-11-25 for Dayframe's own screens (loading plate,
    /// neighbourhood chooser, cheat menu): satin navy with a subtle blueprint grid, one flat gold, matte ivory buttons with navy
    /// text. Rounded shapes come from one generated texture drawn in nine pieces, so they stay crisp at any size. Translucent
    /// colours are premultiplied, as the UI sprite batch blends.
    /// </summary>
    public static class UIBlueprintStyle
    {
        public static readonly Color Navy = new Color(28, 50, 108);
        public static readonly Color NavyDeep = new Color(14, 27, 64);
        public static readonly Color CardDark = new Color(13, 27, 56);
        public static readonly Color BannerDark = new Color(10, 21, 46);
        public static readonly Color Grid = new Color(104, 140, 206) * 0.22f;
        public static readonly Color FrameLine = new Color(116, 152, 216) * 0.45f;
        public static readonly Color Gold = new Color(214, 160, 66);
        public static readonly Color GoldDim = new Color(214, 160, 66) * 0.48f;
        public static readonly Color Ivory = new Color(246, 240, 226);
        public static readonly Color IvoryHover = new Color(255, 251, 241);
        public static readonly Color NavyText = new Color(20, 36, 82);
        public static readonly Color NavySubText = new Color(70, 86, 128);
        public static readonly Color SoftIvory = new Color(222, 225, 235);
        public static readonly Color Mint = new Color(110, 212, 166);
        public static readonly Color ErrorRed = new Color(228, 108, 108);
        public static readonly Color Shadow = Color.Black * 0.45f;

        private const int TexSize = 64;
        private const int TexRadius = 24;
        private const int DiscSize = 128;
        private static Texture2D Round;
        private static Texture2D Disc;
        private static Texture2D Px;
        private static Texture2D Line;
        private static Texture2D Radial;
        private const int RadialSize = 128;

        private static void Ensure()
        {
            if (Round != null && !Round.IsDisposed && Disc != null && !Disc.IsDisposed) return;
            var gd = GameFacade.GraphicsDevice;
            Px = TextureGenerator.GetPxWhite(gd);

            // DF-UI-06: a 1x8 line profile with feathered edges (the UI batch samples linearly, so rotated lines stay smooth)
            // and a soft disc, solid to 55% of its radius and fading out to the edge.
            float[] profile = { 0f, 0.45f, 1f, 1f, 1f, 1f, 0.45f, 0f };
            var line = new Color[profile.Length];
            for (int i = 0; i < profile.Length; i++) line[i] = Color.White * profile[i];
            Line = new Texture2D(gd, 1, profile.Length);
            Line.SetData(line);
            var disc = new Color[RadialSize * RadialSize];
            float rh = RadialSize / 2f;
            for (int y = 0; y < RadialSize; y++)
            {
                for (int x = 0; x < RadialSize; x++)
                {
                    float d = (float)Math.Sqrt((x + 0.5f - rh) * (x + 0.5f - rh) + (y + 0.5f - rh) * (y + 0.5f - rh)) / rh;
                    float t = Math.Max(0f, Math.Min(1f, (d - 0.55f) / 0.45f));
                    disc[y * RadialSize + x] = Color.White * (1f - t * t * (3f - 2f * t));
                }
            }
            Radial = new Texture2D(gd, RadialSize, RadialSize);
            Radial.SetData(disc);

            // DF-UI-07: single seamless antialiased solid disc for circles and pill end-caps (avoids 4-quadrant seam lines).
            var solidDisc = new Color[DiscSize * DiscSize];
            float dh = DiscSize / 2f;
            for (int y = 0; y < DiscSize; y++)
            {
                for (int x = 0; x < DiscSize; x++)
                {
                    float d = (float)Math.Sqrt((x + 0.5f - dh) * (x + 0.5f - dh) + (y + 0.5f - dh) * (y + 0.5f - dh));
                    float a = Math.Max(0f, Math.Min(1f, dh - 0.5f - d));
                    solidDisc[y * DiscSize + x] = Color.White * a;
                }
            }
            Disc = new Texture2D(gd, DiscSize, DiscSize);
            Disc.SetData(solidDisc);

            var data = new Color[TexSize * TexSize];
            float half = TexSize / 2f;
            for (int y = 0; y < TexSize; y++)
            {
                for (int x = 0; x < TexSize; x++)
                {
                    // Distance to the rounded square's edge, antialiased over one pixel.
                    float dx = Math.Max(0f, Math.Abs(x + 0.5f - half) - (half - TexRadius));
                    float dy = Math.Max(0f, Math.Abs(y + 0.5f - half) - (half - TexRadius));
                    float a = Math.Max(0f, Math.Min(1f, TexRadius + 0.5f - (float)Math.Sqrt(dx * dx + dy * dy)));
                    data[y * TexSize + x] = Color.White * a;
                }
            }
            Round = new Texture2D(gd, TexSize, TexSize);
            Round.SetData(data);
        }

        // DF-UI-08 (0057): the batch samples bilinearly without mipmaps, so one 64x64 corner texture or 128x128 disc scaled down
        // lost the anti-aliasing of small shapes (badge discs, pips, pills). The coverage is now generated at the on-screen size,
        // cached by pixel size, and drawn 1:1 into integer screen rectangles (no seams at fractional UI scales). Above
        // MaxExactDiameter, or when the cache is full, the old scaled-texture path is used.
        private const int MaxExactDiameter = 512;
        private const int MaxExactEntries = 96;
        private const long MaxExactBytes = 16L * 1024 * 1024;
        private static readonly Dictionary<int, Texture2D> ExactDiscs = new Dictionary<int, Texture2D>();
        private static long ExactBytes;

        /// <summary>A disc of the given pixel diameter: alpha = clamp(R + 0.5 - d, 0, 1), d from the pixel centre to the disc centre.
        /// Its four quadrants are the corners of rounded rectangles of radius d/2. Recreated if disposed (device reset).
        /// Returns null when the cache cap (entries or pixel bytes) is reached for a new size. Cached textures are never
        /// disposed here, so a texture handed out during a frame stays valid for the rest of that frame.</summary>
        private static Texture2D GetExactDisc(int diameter)
        {
            bool known = ExactDiscs.TryGetValue(diameter, out var tex);
            if (known && tex != null && !tex.IsDisposed) return tex;
            long bytes = (long)diameter * diameter * 4;
            if (!known && (ExactDiscs.Count >= MaxExactEntries || ExactBytes + bytes > MaxExactBytes)) return null;
            var data = new Color[diameter * diameter];
            float rad = diameter / 2f;
            for (int y = 0; y < diameter; y++)
            {
                for (int x = 0; x < diameter; x++)
                {
                    float dx = x + 0.5f - rad, dy = y + 0.5f - rad;
                    float a = Math.Max(0f, Math.Min(1f, rad + 0.5f - (float)Math.Sqrt(dx * dx + dy * dy)));
                    data[y * diameter + x] = Color.White * a;
                }
            }
            tex = new Texture2D(GameFacade.GraphicsDevice, diameter, diameter);
            tex.SetData(data);
            if (!known) ExactBytes += bytes;
            ExactDiscs[diameter] = tex;
            return tex;
        }

        private static void ExactPiece(SpriteBatch batch, Texture2D tex, int x, int y, int w, int h, Rectangle? src, Color color)
        {
            if (w > 0 && h > 0) batch.Draw(tex, new Rectangle(x, y, w, h), src, color);
        }

        /// <summary>Draws a rounded rectangle, circle or pill with coverage at the on-screen pixel size. The screen rectangle is
        /// computed once in integers (X0, Y0, W, H, R) and every piece is derived from those edges, so no pixel column or row is
        /// drawn twice or left out at fractional UI scales. Returns false, before drawing anything, when the shape is too large,
        /// the cache is full or the element has no usable scale; the caller then uses the scaled-texture path.</summary>
        private static bool FillRoundedExact(UIElement el, SpriteBatch batch, Rectangle r, int radius, Color color)
        {
            float unit = (el.LocalPoint(new Vector2(1, 0)) - el.LocalPoint(Vector2.Zero)).Length();
            if (!(unit > 0.01f) || unit > 64f) return false;
            int W = (int)Math.Round(r.Width * unit), H = (int)Math.Round(r.Height * unit);
            if (W < 1 || H < 1) return false;
            var p0 = el.LocalPoint(new Vector2(r.X, r.Y));
            int X0 = (int)Math.Floor(p0.X), Y0 = (int)Math.Floor(p0.Y);
            int R = Math.Min((int)Math.Round(radius * unit), Math.Min(W / 2, H / 2));
            int minPx = Math.Min(W, H);
            // DrawLocalTexture multiplies the element's blend colour (which includes Opacity) into the colour.
            var col = new Color(el.BlendColor.ToVector4() * color.ToVector4());

            if (R < 1)
            {
                // A one pixel wide or high shape has no room for a curve.
                ExactPiece(batch, Px, X0, Y0, W, H, null, col);
                return true;
            }

            if (R * 2 >= minPx - 1)
            {
                // Circle or pill: the diameter is the shorter side in whole pixels.
                int d = minPx;
                if (d > MaxExactDiameter) return false;
                var disc = GetExactDisc(d);
                if (disc == null) return false;
                if (W == H)
                {
                    ExactPiece(batch, disc, X0, Y0, d, d, null, col);
                }
                else if (W > H)
                {
                    int hw = d / 2;
                    ExactPiece(batch, disc, X0, Y0, hw, d, new Rectangle(0, 0, hw, d), col);
                    ExactPiece(batch, disc, X0 + W - hw, Y0, hw, d, new Rectangle(d - hw, 0, hw, d), col);
                    ExactPiece(batch, Px, X0 + hw, Y0, W - 2 * hw, d, null, col);
                }
                else
                {
                    int hh = d / 2;
                    ExactPiece(batch, disc, X0, Y0, d, hh, new Rectangle(0, 0, d, hh), col);
                    ExactPiece(batch, disc, X0, Y0 + H - hh, d, hh, new Rectangle(0, d - hh, d, hh), col);
                    ExactPiece(batch, Px, X0, Y0 + hh, d, H - 2 * hh, null, col);
                }
                return true;
            }

            // Seven pieces, no overlaps: four R x R corners from the quadrants of the exact disc, the top and bottom bands between
            // the corners and one full-width middle band.
            if (R * 2 > MaxExactDiameter) return false;
            var tex = GetExactDisc(R * 2);
            if (tex == null) return false;
            ExactPiece(batch, tex, X0, Y0, R, R, new Rectangle(0, 0, R, R), col);
            ExactPiece(batch, tex, X0 + W - R, Y0, R, R, new Rectangle(R, 0, R, R), col);
            ExactPiece(batch, tex, X0, Y0 + H - R, R, R, new Rectangle(0, R, R, R), col);
            ExactPiece(batch, tex, X0 + W - R, Y0 + H - R, R, R, new Rectangle(R, R, R, R), col);
            ExactPiece(batch, Px, X0 + R, Y0, W - 2 * R, R, null, col);
            ExactPiece(batch, Px, X0 + R, Y0 + H - R, W - 2 * R, R, null, col);
            ExactPiece(batch, Px, X0, Y0 + R, W, H - 2 * R, null, col);
            return true;
        }

        /// <summary>Fills a rounded rectangle; the corner radius is in UI units and at most half the shorter side.</summary>
        public static void FillRounded(UIElement el, SpriteBatch batch, Rectangle r, int radius, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0) return;
            Ensure();
            radius = Math.Max(1, Math.Min(radius, Math.Min(r.Width, r.Height) / 2));
            if (FillRoundedExact(el, batch, r, radius, color)) return;

            // Seamless circle (1 draw call, no quadrant seams).
            if (r.Width == r.Height && radius * 2 >= r.Width)
            {
                el.DrawLocalTexture(batch, Disc, null, new Vector2(r.X, r.Y),
                    new Vector2(r.Width / (float)DiscSize, r.Height / (float)DiscSize), color);
                return;
            }
            // Seamless horizontal pill (2 semicircle caps + solid centre, no horizontal seam).
            if (radius * 2 >= r.Height && r.Width > r.Height)
            {
                int halfDisc = DiscSize / 2;
                float cap = r.Height * 0.5f;
                float body = r.Width - r.Height;
                float scale = r.Height / (float)DiscSize;
                el.DrawLocalTexture(batch, Disc, new Rectangle(0, 0, halfDisc, DiscSize), new Vector2(r.X, r.Y), new Vector2(scale, scale), color);
                el.DrawLocalTexture(batch, Disc, new Rectangle(halfDisc, 0, halfDisc, DiscSize), new Vector2(r.Right - cap, r.Y), new Vector2(scale, scale), color);
                if (body > 0f)
                    el.DrawLocalTexture(batch, Px, null, new Vector2(r.X + cap, r.Y), new Vector2(body, r.Height), color);
                return;
            }
            // Seamless vertical pill.
            if (radius * 2 >= r.Width && r.Height > r.Width)
            {
                int halfDisc = DiscSize / 2;
                float cap = r.Width * 0.5f;
                float body = r.Height - r.Width;
                float scale = r.Width / (float)DiscSize;
                el.DrawLocalTexture(batch, Disc, new Rectangle(0, 0, DiscSize, halfDisc), new Vector2(r.X, r.Y), new Vector2(scale, scale), color);
                el.DrawLocalTexture(batch, Disc, new Rectangle(0, halfDisc, DiscSize, halfDisc), new Vector2(r.X, r.Bottom - cap), new Vector2(scale, scale), color);
                if (body > 0f)
                    el.DrawLocalTexture(batch, Px, null, new Vector2(r.X, r.Y + cap), new Vector2(r.Width, body), color);
                return;
            }

            float s = radius / (float)TexRadius;
            int c = TexRadius, mid = TexSize - 2 * TexRadius;
            int iw = r.Width - 2 * radius, ih = r.Height - 2 * radius;
            var corner = new Vector2(s, s);
            el.DrawLocalTexture(batch, Round, new Rectangle(0, 0, c, c), new Vector2(r.X, r.Y), corner, color);
            el.DrawLocalTexture(batch, Round, new Rectangle(TexSize - c, 0, c, c), new Vector2(r.Right - radius, r.Y), corner, color);
            el.DrawLocalTexture(batch, Round, new Rectangle(0, TexSize - c, c, c), new Vector2(r.X, r.Bottom - radius), corner, color);
            el.DrawLocalTexture(batch, Round, new Rectangle(TexSize - c, TexSize - c, c, c), new Vector2(r.Right - radius, r.Bottom - radius), corner, color);
            if (iw > 0)
            {
                el.DrawLocalTexture(batch, Round, new Rectangle(c, 0, mid, c), new Vector2(r.X + radius, r.Y), new Vector2(iw / (float)mid, s), color);
                el.DrawLocalTexture(batch, Round, new Rectangle(c, TexSize - c, mid, c), new Vector2(r.X + radius, r.Bottom - radius), new Vector2(iw / (float)mid, s), color);
            }
            if (ih > 0)
            {
                el.DrawLocalTexture(batch, Round, new Rectangle(0, c, c, mid), new Vector2(r.X, r.Y + radius), new Vector2(s, ih / (float)mid), color);
                el.DrawLocalTexture(batch, Round, new Rectangle(TexSize - c, c, c, mid), new Vector2(r.Right - radius, r.Y + radius), new Vector2(s, ih / (float)mid), color);
            }
            if (iw > 0 && ih > 0)
                el.DrawLocalTexture(batch, Px, null, new Vector2(r.X + radius, r.Y + radius), new Vector2(iw, ih), color);
        }

        /// <summary>A rounded shape with a flat gold ring of the given thickness around the fill colour.</summary>
        public static void FillRingedRounded(UIElement el, SpriteBatch batch, Rectangle r, int radius, int ring, Color fill, float alpha = 1f)
        {
            FillRounded(el, batch, r, radius, Gold * alpha);
            FillRounded(el, batch, new Rectangle(r.X + ring, r.Y + ring, r.Width - 2 * ring, r.Height - 2 * ring), Math.Max(1, radius - ring), fill * alpha);
        }

        /// <summary>A rounded shape with a custom border colour and thickness around the fill colour.</summary>
        public static void FillBorderedRounded(UIElement el, SpriteBatch batch, Rectangle r, int radius, int border, Color borderColor, Color fill, float alpha = 1f)
        {
            FillRounded(el, batch, r, radius, borderColor * alpha);
            FillRounded(el, batch, new Rectangle(r.X + border, r.Y + border, r.Width - 2 * border, r.Height - 2 * border), Math.Max(1, radius - border), fill * alpha);
        }

        /// <summary>The navy panel of Dayframe's dialogs: a soft shadow, a flat gold frame and the blueprint grid on navy.</summary>
        public static void DrawPanel(UIElement el, SpriteBatch batch, Rectangle r, float alpha = 1f)
        {
            FillRounded(el, batch, new Rectangle(r.X + 4, r.Y + 6, r.Width, r.Height), 16, Shadow * alpha);
            FillRounded(el, batch, r, 16, Gold * alpha);
            var inner = new Rectangle(r.X + 4, r.Y + 4, r.Width - 8, r.Height - 8);
            FillRounded(el, batch, inner, 13, Navy * alpha);
            DrawGrid(el, batch, inner, 24, Grid * alpha);
        }

        /// <summary>DF-INST-02: single shared blueprint backdrop (deep navy + aligned 40px grid + thin outer blueprint frame).</summary>
        public static void DrawBlueprintBackdrop(UIElement el, SpriteBatch batch, int width, int height, float alpha = 1f)
        {
            var full = new Rectangle(0, 0, width, height);
            FillRect(el, batch, full, Navy * alpha);
            DrawGrid(el, batch, full, 40, Grid * alpha);
            int m = Math.Max(12, Math.Min(22, Math.Min(width, height) / 36));
            DrawRectOutline(el, batch, new Rectangle(m, m, width - 2 * m, height - 2 * m), 1, FrameLine * alpha);
        }

        /// <summary>DF-INST-02: single shared deep-navy central card with subtle grid and flat gold frame.</summary>
        public static void DrawBlueprintCard(UIElement el, SpriteBatch batch, Rectangle r, float alpha = 1f)
        {
            FillRounded(el, batch, new Rectangle(r.X + 4, r.Y + 7, r.Width, r.Height), 15, Shadow * alpha);
            FillRounded(el, batch, r, 15, Gold * alpha);
            var inner = new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4);
            FillRounded(el, batch, inner, 13, CardDark * alpha);
            DrawGrid(el, batch, inner, 24, Grid * (0.55f * alpha));
        }

        /// <summary>DF-INST-02: crisp 1-N px axis-aligned outline around a rectangle.</summary>
        public static void DrawRectOutline(UIElement el, SpriteBatch batch, Rectangle r, int thickness, Color color)
        {
            if (r.Width <= 0 || r.Height <= 0 || thickness <= 0) return;
            FillRect(el, batch, new Rectangle(r.X, r.Y, r.Width, thickness), color);
            FillRect(el, batch, new Rectangle(r.X, r.Bottom - thickness, r.Width, thickness), color);
            FillRect(el, batch, new Rectangle(r.X, r.Y + thickness, thickness, Math.Max(0, r.Height - 2 * thickness)), color);
            FillRect(el, batch, new Rectangle(r.Right - thickness, r.Y + thickness, thickness, Math.Max(0, r.Height - 2 * thickness)), color);
        }

        /// <summary>
        /// DF-INST-02: single shared minimalist 2D house icon (pitched roof with subtle eaves, rectangular body, centered doorway).
        /// Drawn vectorially via DrawLine so it stays identical across the logo plaque and progress screens with zero texture assets.
        /// </summary>
        public static void DrawSimpleHouseIcon(UIElement el, SpriteBatch batch, Rectangle r, float stroke, Color color)
        {
            float left = r.X;
            float right = r.Right;
            float top = r.Y;
            float bottom = r.Bottom;
            float w = r.Width;
            float h = r.Height;
            float cx = left + w * 0.5f;

            var apex = new Vector2(cx, top + h * 0.06f);
            var leftEave = new Vector2(left + w * 0.04f, top + h * 0.48f);
            var rightEave = new Vector2(right - w * 0.04f, top + h * 0.48f);
            float wallLeftX = left + w * 0.17f;
            float wallRightX = right - w * 0.17f;
            float wallTopY = top + h * 0.40f;
            float baseY = bottom - h * 0.06f;

            // Roof gable
            DrawLine(el, batch, leftEave, apex, stroke, color);
            DrawLine(el, batch, apex, rightEave, stroke, color);
            // Outer walls and baseline
            DrawLine(el, batch, new Vector2(wallLeftX, wallTopY), new Vector2(wallLeftX, baseY), stroke, color);
            DrawLine(el, batch, new Vector2(wallRightX, wallTopY), new Vector2(wallRightX, baseY), stroke, color);
            DrawLine(el, batch, new Vector2(wallLeftX, baseY), new Vector2(wallRightX, baseY), stroke, color);
            // Centered doorway
            float doorHalfW = w * 0.12f;
            float doorTopY = top + h * 0.62f;
            DrawLine(el, batch, new Vector2(cx - doorHalfW, baseY), new Vector2(cx - doorHalfW, doorTopY), stroke, color);
            DrawLine(el, batch, new Vector2(cx - doorHalfW, doorTopY), new Vector2(cx + doorHalfW, doorTopY), stroke, color);
            DrawLine(el, batch, new Vector2(cx + doorHalfW, doorTopY), new Vector2(cx + doorHalfW, baseY), stroke, color);
        }

        /// <summary>DF-INST-02: single shared ivory "Dayframe" top brand plaque with the simple gold house icon.</summary>
        public static void DrawDayframePlaque(UIElement el, UISpriteBatch batch, Rectangle r, TextStyle titleStyle, float alpha = 1f)
        {
            FillRounded(el, batch, new Rectangle(r.X + 3, r.Y + 5, r.Width, r.Height), 12, Shadow * alpha);
            FillRingedRounded(el, batch, r, 12, 3, Ivory, alpha);

            const string brand = "Dayframe";
            var style = titleStyle.Clone();
            style.Color = NavyText * alpha;

            int iconH = Math.Max(26, (int)Math.Round(r.Height * 0.54f));
            int iconW = (int)Math.Round(iconH * 1.12f);
            float gap = Math.Max(12f, r.Height * 0.18f);
            float maxContentW = Math.Max(120f, r.Width - 48f);

            var measured = style.MeasureString(brand);
            while (iconW + gap + measured.X > maxContentW && style.Size > 18)
            {
                style.Size--;
                iconH = Math.Max(24, iconH - 1);
                iconW = (int)Math.Round(iconH * 1.12f);
                measured = style.MeasureString(brand);
            }

            float totalW = iconW + gap + measured.X;
            float startX = r.X + (r.Width - totalW) * 0.5f;
            int iconY = r.Y + (r.Height - iconH) / 2;

            DrawSimpleHouseIcon(el, batch, new Rectangle((int)Math.Round(startX), iconY, iconW, iconH), Math.Max(2.5f, iconH / 14f), Gold * alpha);
            el.DrawLocalString(batch, brand, new Vector2(startX + iconW + gap, r.Y + (r.Height - measured.Y) * 0.5f - 1f), style);
        }

        /// <summary>Crisp geometric checkmark drawn via antialiased segments (mobile.xnb has no U+2713 glyph).</summary>
        public static void DrawCheckmark(UIElement el, SpriteBatch batch, Rectangle r, float stroke, Color color)
        {
            var p1 = new Vector2(r.X + r.Width * 0.20f, r.Y + r.Height * 0.54f);
            var p2 = new Vector2(r.X + r.Width * 0.42f, r.Y + r.Height * 0.76f);
            var p3 = new Vector2(r.X + r.Width * 0.82f, r.Y + r.Height * 0.26f);
            DrawLine(el, batch, p1, p2, stroke, color);
            DrawLine(el, batch, p2, p3, stroke, color);
        }

        /// <summary>Crisp geometric cross (X) drawn via antialiased segments.</summary>
        public static void DrawCross(UIElement el, SpriteBatch batch, Rectangle r, float stroke, Color color)
        {
            float padX = r.Width * 0.28f;
            float padY = r.Height * 0.28f;
            DrawLine(el, batch, new Vector2(r.X + padX, r.Y + padY), new Vector2(r.Right - padX, r.Bottom - padY), stroke, color);
            DrawLine(el, batch, new Vector2(r.Right - padX, r.Y + padY), new Vector2(r.X + padX, r.Bottom - padY), stroke, color);
        }

        /// <summary>The blueprint grid inside a rectangle. With a step larger than the corner radius it stays inside rounded corners.</summary>
        public static void DrawGrid(UIElement el, SpriteBatch batch, Rectangle r, int step, Color color)
        {
            Ensure();
            for (int x = r.X + step; x < r.Right - 1; x += step)
                el.DrawLocalTexture(batch, Px, null, new Vector2(x, r.Y), new Vector2(1, r.Height), color);
            for (int y = r.Y + step; y < r.Bottom - 1; y += step)
                el.DrawLocalTexture(batch, Px, null, new Vector2(r.X, y), new Vector2(r.Width, 1), color);
        }

        /// <summary>A flat rectangle (rules, bars).</summary>
        public static void FillRect(UIElement el, SpriteBatch batch, Rectangle r, Color color)
        {
            Ensure();
            el.DrawLocalTexture(batch, Px, null, new Vector2(r.X, r.Y), new Vector2(r.Width, r.Height), color);
        }

        /// <summary>DF-UI-06: an antialiased line between two local points, width in UI units. The ends reach half the width
        /// past the points, so joined segments close.</summary>
        public static void DrawLine(UIElement el, SpriteBatch batch, Vector2 a, Vector2 b, float width, Color color)
        {
            Ensure();
            var p0 = el.LocalPoint(a);
            var d = el.LocalPoint(b) - p0;
            float len = d.Length();
            if (len < 0.01f) return;
            float unit = (el.LocalPoint(new Vector2(0, 1)) - el.LocalPoint(Vector2.Zero)).Length();
            float w = Math.Max(1f, width * unit);
            p0 -= d / len * (w / 2f);
            batch.Draw(Line, p0, null, color, (float)Math.Atan2(d.Y, d.X), new Vector2(0f, Line.Height / 2f),
                new Vector2(len + w, w / 5f), SpriteEffects.None, 0f);
        }

        /// <summary>DF-UI-06: a dashed line (dash and gap in UI units).</summary>
        public static void DrawDashedLine(UIElement el, SpriteBatch batch, Vector2 a, Vector2 b, float width, float dash, float gap, Color color)
        {
            var d = b - a;
            float len = d.Length();
            if (len < 0.01f) return;
            var dir = d / len;
            for (float s = 0; s < len; s += dash + gap)
                DrawLine(el, batch, a + dir * s, a + dir * Math.Min(len, s + dash), width, color);
        }

        /// <summary>DF-UI-06: a soft disc of the given radius around a local point (solid to 55% of the radius).</summary>
        public static void FillRadial(UIElement el, SpriteBatch batch, Vector2 centre, float radius, Color color)
        {
            Ensure();
            float s = radius / (RadialSize / 2f);
            el.DrawLocalTexture(batch, Radial, null, centre - new Vector2(radius, radius), new Vector2(s, s), color);
        }

        /// <summary>DF-UI-06: the grid of DrawGrid cut into cell edges, each shown by its distance to a centre: full within
        /// front, fading out over soft beyond it.</summary>
        public static void DrawGridReveal(UIElement el, SpriteBatch batch, Rectangle r, int step, Color color, Vector2 centre, float front, float soft)
        {
            Ensure();
            for (int x = r.X + step; x < r.Right - 1; x += step)
            {
                for (int y = r.Y; y < r.Bottom; y += step)
                {
                    int len = Math.Min(step, r.Bottom - y);
                    float k = Math.Max(0f, Math.Min(1f, (front - Vector2.Distance(new Vector2(x, y + len / 2f), centre)) / soft));
                    if (k > 0) el.DrawLocalTexture(batch, Px, null, new Vector2(x, y), new Vector2(1, len), color * k);
                }
            }
            for (int y = r.Y + step; y < r.Bottom - 1; y += step)
            {
                for (int x = r.X; x < r.Right; x += step)
                {
                    int len = Math.Min(step, r.Right - x);
                    float k = Math.Max(0f, Math.Min(1f, (front - Vector2.Distance(new Vector2(x + len / 2f, y), centre)) / soft));
                    if (k > 0) el.DrawLocalTexture(batch, Px, null, new Vector2(x, y), new Vector2(len, 1), color * k);
                }
            }
        }
    }
}

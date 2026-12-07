using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace FSO.LotView.Model
{
    public class ScrollBuffer
    {
        public static int BUFFER_PADDING = 512;

        public Vector2 GetScrollIncrement(Vector2 pxOffset, WorldState state)
        {
            var scrollSize = BUFFER_PADDING / state.PreciseZoom;
            return new Vector2((float)Math.Floor(pxOffset.X / scrollSize) * scrollSize, (float)Math.Floor(pxOffset.Y / scrollSize) * scrollSize);
        }

        public static Vector2 GetCenteredScrollOffset(Vector2 pxOffset, WorldState state)
        {
            var scrollSize = BUFFER_PADDING / state.PreciseZoom;
            return new Vector2(
                (float)Math.Floor(pxOffset.X - scrollSize * 0.5f),
                (float)Math.Floor(pxOffset.Y - scrollSize * 0.5f));
        }

        /// <summary>
        /// Places the scroll buffer with an 85% directional bias ahead of pan edges and 15% trailing hysteresis
        /// to prevent rebuild churn during continuous drags and finger jitter.
        /// </summary>
        public static Vector2 GetBiasedScrollOffset(Vector2 pxOffset, WorldState state, ScrollBuffer previous, Vector2? lastPxOffset)
        {
            if (previous == null) return GetCenteredScrollOffset(pxOffset, state);

            var scrollSize = BUFFER_PADDING / state.PreciseZoom;
            float margin = 2f / state.PreciseZoom;
            if (scrollSize <= margin * 4f) return GetCenteredScrollOffset(pxOffset, state);

            float dx = pxOffset.X - previous.PxOffset.X;
            float dy = pxOffset.Y - previous.PxOffset.Y;
            if (Math.Abs(dx - scrollSize * 0.5f) > scrollSize * 2f || Math.Abs(dy - scrollSize * 0.5f) > scrollSize * 2f)
                return GetCenteredScrollOffset(pxOffset, state);

            const float TrailingBias = 0.15f;
            const float LeadingBias = 0.85f;
            float biasX = 0.5f;
            float biasY = 0.5f;

            if (dx > scrollSize - margin * 2f)
                biasX = TrailingBias;
            else if (dx < margin)
                biasX = LeadingBias;
            else if (lastPxOffset.HasValue && Math.Abs(pxOffset.X - lastPxOffset.Value.X) > 4f)
                biasX = (pxOffset.X > lastPxOffset.Value.X) ? 0.25f : 0.75f;

            if (dy > scrollSize - margin * 2f)
                biasY = TrailingBias;
            else if (dy < margin)
                biasY = LeadingBias;
            else if (lastPxOffset.HasValue && Math.Abs(pxOffset.Y - lastPxOffset.Value.Y) > 4f)
                biasY = (pxOffset.Y > lastPxOffset.Value.Y) ? 0.25f : 0.75f;

            return new Vector2(
                (float)Math.Floor(pxOffset.X - scrollSize * biasX),
                (float)Math.Floor(pxOffset.Y - scrollSize * biasY));
        }

        public bool ContainsViewport(Vector2 pxOffset, WorldState state)
        {
            var scrollSize = BUFFER_PADDING / state.PreciseZoom;
            float margin = 2f / state.PreciseZoom;
            float dx = pxOffset.X - PxOffset.X;
            float dy = pxOffset.Y - PxOffset.Y;
            // Account for the -2 px draw offset in _2DWorldBatch.DrawScrollBuffer and keep >= 2 px margin on all sides.
            return dx >= margin && dx <= scrollSize - margin * 2f && dy >= margin && dy <= scrollSize - margin * 2f;
        }

        public Texture2D Pixel;
        public Texture2D Depth;
        public Vector2 PxOffset;
        public Vector3 WorldPosition;

        public ScrollBuffer(Texture2D pixel, Texture2D depth, Vector2 px, Vector3 world)
        {
            Pixel = pixel;
            Depth = depth;
            PxOffset = px;
            WorldPosition = world;
        }
    }
}

using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;

namespace FSO.Common.Utils
{
    public class PPXDepthEngine
    {
        private static GraphicsDevice GD;
        private static RenderTarget2D BackbufferDepth;
        private static RenderTarget2D Backbuffer;
        private static SpriteBatch SB;
        public static int SSAA = 1;
        public static int MSAA = 0;
        public static float RenderScale = 1f;
        public static bool UseDiscardBackbuffer = false;

        public static void InitGD(GraphicsDevice gd)
        {
            GD = gd;
            SB = new SpriteBatch(gd);
        }
        public static void InitScreenTargets()
        {
            if (GD == null) return;
            if (BackbufferDepth != null) BackbufferDepth.Dispose();
            BackbufferDepth = null;
            if (Backbuffer != null) Backbuffer.Dispose();
            float rScale = Math.Clamp(RenderScale, 0.25f, 1f);
            int tw = Math.Max(1, (int)Math.Round(SSAA * GD.Viewport.Width * rScale));
            int th = Math.Max(1, (int)Math.Round(SSAA * GD.Viewport.Height * rScale));
            if (!FSOEnvironment.Enable3D && (FSOEnvironment.SoftwareDepth || FSOEnvironment.UseMRT))
                // SPEC-BETA2: in the SoftwareDepth path this target is only a depth/stencil carrier — the Android
                // shared-depth sharer aliases the backbuffer's GL names into it — so it is created with
                // DiscardContents. The MRT path keeps the real depth attachment and its preserve semantics.
                BackbufferDepth = CreateRenderTarget(GD, 1, MSAA, SurfaceFormat.Color, tw, th, DepthFormat.None,
                    FSOEnvironment.UseMRT ? RenderTargetUsage.PreserveContents : RenderTargetUsage.DiscardContents);
            var bbUsage = (UseDiscardBackbuffer && !FSOEnvironment.SoftwareDepth && !FSOEnvironment.UseMRT)
                ? RenderTargetUsage.DiscardContents
                : RenderTargetUsage.PreserveContents;
            Backbuffer = CreateRenderTarget(GD, 1, MSAA, SurfaceFormat.Color, tw, th, DepthFormat.Depth24Stencil8, bbUsage);
        }

        private static RenderTarget2D ActiveColor;
        private static RenderTarget2D ActiveDepth;
        private static int StencilValue;
        private static readonly DepthStencilState[,] CachedStencilReplace = new DepthStencilState[256, 2];
        private static readonly DepthStencilState[,] CachedStencilEqual = new DepthStencilState[256, 2];

        private static DepthStencilState GetStencilReplaceState(int stencil, bool forceDepth)
        {
            int idx = stencil & 0xFF;
            int fd = forceDepth ? 1 : 0;
            var state = CachedStencilReplace[idx, fd];
            if (state == null)
            {
                state = new DepthStencilState
                {
                    StencilEnable = true,
                    StencilFunction = CompareFunction.Always,
                    StencilFail = StencilOperation.Keep,
                    StencilPass = StencilOperation.Replace,
                    CounterClockwiseStencilPass = StencilOperation.Replace,
                    StencilDepthBufferFail = StencilOperation.Keep,
                    DepthBufferEnable = forceDepth,
                    DepthBufferWriteEnable = forceDepth,
                    ReferenceStencil = idx,
                    TwoSidedStencilMode = true
                };
                CachedStencilReplace[idx, fd] = state;
            }
            return state;
        }

        private static DepthStencilState GetStencilEqualState(int stencil, bool forceDepth)
        {
            int idx = stencil & 0xFF;
            int fd = forceDepth ? 1 : 0;
            var state = CachedStencilEqual[idx, fd];
            if (state == null)
            {
                state = new DepthStencilState
                {
                    StencilEnable = true,
                    StencilFunction = CompareFunction.Equal,
                    DepthBufferEnable = forceDepth,
                    DepthBufferWriteEnable = forceDepth,
                    ReferenceStencil = idx,
                };
                CachedStencilEqual[idx, fd] = state;
            }
            return state;
        }

        public static void SetPPXTarget(RenderTarget2D color, RenderTarget2D depth, bool clear)
        {
            SetPPXTarget(color, depth, clear, ColorExtensions.TransparentBlack);
        }

        public static void SetPPXTarget(RenderTarget2D color, RenderTarget2D depth, bool clear, Color clearColor)
        {
            if (color == null && depth == null && Backbuffer != null) color = Backbuffer;
            ActiveColor = color;
            if (color == Backbuffer && depth == null && BackbufferDepth != null) depth = BackbufferDepth;
            ActiveDepth = depth;

            var gd = GD;
            if (clear)
            {
                StencilValue = 1;

                if (depth != null)
                {
                    gd.SetRenderTarget(depth);
                    gd.Clear(ClearOptions.Target, Color.White, 1f, 0);
                }
                gd.SetRenderTarget(color);
                gd.Clear(clearColor);
                if (FSOEnvironment.UseMRT && depth != null)
                {
                    gd.SetRenderTargets(color, depth);
                }
            }
            else
            {
                if (FSOEnvironment.UseMRT && depth != null)
                    gd.SetRenderTargets(color, depth);
                else
                    gd.SetRenderTarget(color);
            }
        }

        public static RenderTarget2D GetBackbuffer()
        {
            return Backbuffer;
        }

        public delegate void RenderPPXProcedureDelegate(bool depthPass);
        public static void RenderPPXDepth(Effect effect, bool forceDepth,
            RenderPPXProcedureDelegate proc)
        {
            var color = ActiveColor;
            var depth = ActiveDepth;
            var gd = GD;
            if (FSOEnvironment.SoftwareDepth && depth != null && !LotViewDebugHooks.DisableSoftwareDepthPass)
            {
                var oldDS = gd.DepthStencilState;
                gd.SetRenderTarget(color);
                gd.DepthStencilState = GetStencilReplaceState(StencilValue, forceDepth);
                effect.Parameters["depthMap"].SetValue(depth);
                effect.Parameters["depthOutMode"].SetValue(false);
                proc(false);

                //now draw the depth using the depth test information we got previously.
                //unbind depth map since we are writing to it
                effect.Parameters["depthMap"].SetValue((Texture2D)null);
                effect.Parameters["depthOutMode"].SetValue(true);
                gd.SetRenderTarget(depth);
                gd.DepthStencilState = GetStencilEqualState(StencilValue, forceDepth);
                proc(true);

                gd.DepthStencilState = oldDS;
                StencilValue++;
                if (StencilValue > 255) StencilValue = 1;
                gd.SetRenderTarget(color);
                effect.Parameters["depthOutMode"].SetValue(false);
            }
            else if (!FSOEnvironment.UseMRT && depth != null)
            {
                //draw color then draw depth
                gd.SetRenderTarget(color);
                proc(false);
                effect.Parameters["depthOutMode"].SetValue(true);
                gd.SetRenderTarget(depth);
                proc(true);
                effect.Parameters["depthOutMode"].SetValue(false);
            }
            else
            {
                //mrt already bound. draw in both.
                proc(false);
            }
        }

        public static Action<GraphicsDevice, RenderTarget2D> SSAAFunc;
        public static bool WithOpacity = true;

        public static void DrawBackbuffer(float opacity, float scale)
        {
            if (Backbuffer == null) return;
            if (SSAA > 1)
            {
                SSAAFunc(GD, Backbuffer);
            }
            else
            {
                float resUpscale = Backbuffer.Width > 0 ? (float)GD.Viewport.Width / Backbuffer.Width : 1f;
                float totalScale = scale * resUpscale;
                bool unitScale = Math.Abs(totalScale - 1f) < 0.0001f;
                var sampler = unitScale ? SamplerState.PointClamp : SamplerState.LinearClamp;
                if (!WithOpacity)
                {
                    SB.Begin(blendState: BlendState.Opaque, samplerState: sampler);
                    opacity = 1;
                }
                else
                    SB.Begin(blendState: BlendState.AlphaBlend, samplerState: sampler);
                var drawPos = Math.Abs(scale - 1f) < 0.0001f
                    ? Vector2.Zero
                    : new Vector2((float)Math.Round(GD.Viewport.Width * (1 - scale) / 2f), (float)Math.Round(GD.Viewport.Height * (1 - scale) / 2f));
                SB.Draw(Backbuffer, drawPos, null, Color.White * opacity, 0f, new Vector2(), unitScale ? 1f : totalScale,
                    SpriteEffects.None, 0);
                SB.End();
            }
        }

        public static Point GetWidthHeight()
        {
            return new Point(Backbuffer.Width, Backbuffer.Height);
        }

        public static RenderTarget2D CreateRenderTarget(GraphicsDevice device, int numberLevels, int multisample, SurfaceFormat surface, int width, int height, DepthFormat dformat, RenderTargetUsage usage = RenderTargetUsage.PreserveContents)
        {
            return new RenderTarget2D(device,
                width, height, (numberLevels > 1), surface,
                dformat, multisample, usage);
        }
    }
}

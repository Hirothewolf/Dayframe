using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Framework;
using FSO.Common;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Screens;
using Simitone.Client.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels
{
    public enum DebugOverlayMode
    {
        Off = 0,
        Compact = 1,
        Full = 2
    }

    /// <summary>
    /// Platform-neutral hardware summary supplied once by the host (Runtime.Frontend / Runtime.Android)
    /// and cached by UIDebugOverlay. Simitone.Client never probes OS or OpenGL directly.
    /// </summary>
    public sealed class DebugHardwareInfo
    {
        public string CpuName { get; set; }
        public string GpuName { get; set; }
        public string DriverVersion { get; set; }
    }

    /// <summary>
    /// Read-only MangoHud-style telemetry overlay cycled via Ctrl+Shift+D (Off -> Compact -> Full -> Off).
    /// Captures no mouse or keyboard input other than the toggle shortcut; clicks pass through to the game.
    /// </summary>
    public class UIDebugOverlay : UIContainer
    {
        /// <summary>
        /// Optional host-provided reader called once (cached) when Full mode first renders.
        /// Must never throw; any exception or blank field degrades cleanly to "—".
        /// </summary>
        public static Func<DebugHardwareInfo> HardwareInfoProvider;

        private static DebugHardwareInfo CachedHardwareInfo;
        private static bool HardwareInfoResolved;

        private const int MarginRight = 12;
        private const int MarginTop = 12;
        private const int CornerRadius = 6;
        private const int CompactHeight = 24;
        private const int CompactPadX = 8;
        private const int CompactSepWidth = 14;
        private const int FullMinWidth = 276;
        private const int FullHeight = 213;

        // Approved palette (#0E2252 @ 184/255, #D8A344, #F5F0E3, #B0B8CC, baseline @ 90/255)
        // Premultiplied alpha for BlendState.AlphaBlend used by UISpriteBatch.
        private static readonly Color ColorPanelBg = new Color(14, 34, 82) * (184f / 255f);
        private static readonly Color ColorGold = new Color(216, 163, 68, 255);
        private static readonly Color ColorIvory = new Color(245, 240, 227);
        private static readonly Color ColorSoftIvory = new Color(224, 229, 238);
        private static readonly Color ColorMuted = new Color(176, 184, 204);
        private static readonly Color ColorBaseline = new Color(176, 184, 204) * (90f / 255f);

        private readonly TS1GameScreen Game;
        private readonly Texture2D WhitePx;
        private readonly Texture2D RoundedBgTex;
        private readonly TextStyle LabelStyle;
        private readonly TextStyle ValueStyle;
        private readonly TextStyle HwLabelStyle;
        private readonly TextStyle HwValueStyle;
        private readonly TextStyle MutedStyle;
        private readonly TextStyle FooterStyle;
        private readonly string SepGlyph;
        private readonly string MissingGlyph;
        private readonly int FullValueColOffset;

        public DebugOverlayMode Mode { get; private set; } = DebugOverlayMode.Off;

        // DF-UI-07: subtle short fade when toggling Off <-> Compact/Full.
        private const float FadeDuration = 0.15f;
        private float FadeAlpha;
        private DebugOverlayMode DrawMode = DebugOverlayMode.Compact;

        // Telemetry state: frame timing is measured per Draw() (ignoring pauses/loads) so IsFixedTimeStep catch-up
        // Updates never produce artificial FPS spikes.
        private const int FrameHistoryCapacity = 120;
        private const int GraphSamples = 60;
        private static readonly Stopwatch DrawFrameWatch = Stopwatch.StartNew();
        private static readonly float[] DrawHistory = new float[FrameHistoryCapacity];
        private static int DrawHistoryIndex;
        private static int DrawHistoryCount;
        private static float InstantFps;
        private static float InstantFrameTimeMs;
        private static long DrawFrameStamp;
        private long LastSeenDrawStamp = -1;

        private readonly Stopwatch SampleWatch = Stopwatch.StartNew();
        private long LastVmTick;
        private float MeasuredTicksPerSec;
        private double LastSlowSampleSec;
        private double LastProcessSampleSec = -1.0;
        private volatile float ManagedHeapMb;
        private volatile float CpuPercent;
        private volatile float WorkingSetMb;
        private int ProcessSampleInFlight;
        private TimeSpan BgLastCpuTime;
        private double BgLastCpuSampleSec = -1.0;

        // DF-PERF-01: cache overlay panel into a RenderTarget2D refreshed at 4 Hz to collapse ~30 MSDF/sprite draws into 1 blit.
        private const double CacheRefreshIntervalSec = 0.25;
        private RenderTarget2D CacheTarget;
        private Rectangle CachedSrcRect;
        private int CachedPanelWidth = FullMinWidth;
        private int CachedPanelHeight = FullHeight;
        private double LastCacheRenderSec = -1.0;
        private bool CacheDirty = true;
        private DebugOverlayMode CachedDrawMode = DebugOverlayMode.Off;
        private float CachedDpiScale = -1f;

        private static long LastGpuDrawCount;
        private static long LastGpuTargetCount;
        private static long LastStaticRebuildSample;
        private static float StaticRebuildsPerSec;
        private static readonly Stopwatch GpuRateWatch = Stopwatch.StartNew();

        public static void RecordGpuMetrics(long drawCount, long targetCount, long totalStaticRebuilds)
        {
            LastGpuDrawCount = drawCount;
            LastGpuTargetCount = targetCount;
            double sec = GpuRateWatch.Elapsed.TotalSeconds;
            if (sec >= 0.5)
            {
                long delta = Math.Max(0, totalStaticRebuilds - LastStaticRebuildSample);
                StaticRebuildsPerSec = (float)(delta / sec);
                LastStaticRebuildSample = totalStaticRebuilds;
                GpuRateWatch.Restart();
            }
        }

        public UIDebugOverlay(TS1GameScreen game) : base()
        {
            Game = game;
            DebugLogBuffer.EnsureInstalled();

            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
            RoundedBgTex = CreateRoundedCornerTexture(GameFacade.GraphicsDevice, CornerRadius);

            LabelStyle = TextStyle.DefaultLabel.Clone();
            LabelStyle.Size = 13;
            LabelStyle.Color = ColorGold;

            ValueStyle = TextStyle.DefaultLabel.Clone();
            ValueStyle.Size = 13;
            ValueStyle.Color = ColorIvory;

            HwLabelStyle = TextStyle.DefaultLabel.Clone();
            HwLabelStyle.Size = 11;
            HwLabelStyle.Color = ColorGold;

            HwValueStyle = TextStyle.DefaultLabel.Clone();
            HwValueStyle.Size = 11;
            HwValueStyle.Color = ColorSoftIvory;

            MutedStyle = TextStyle.DefaultLabel.Clone();
            MutedStyle.Size = 13;
            MutedStyle.Color = ColorMuted;

            FooterStyle = TextStyle.DefaultLabel.Clone();
            FooterStyle.Size = 11;
            FooterStyle.Color = ColorMuted;

            SepGlyph = ValueStyle.MeasureString("·").X > 0.5f ? "·" : "|";
            MissingGlyph = HwValueStyle.MeasureString("—").X > 0.5f ? "—" : "-";

            float maxLabelW = 0f;
            foreach (var lab in new[] { "FPS", "CPU", "GPU", "DRV", "RAM", "VM", "REN" })
            {
                float lw = LabelStyle.MeasureString(lab).X;
                if (lw > maxLabelW) maxLabelW = lw;
            }
            FullValueColOffset = Math.Max(54, 10 + (int)Math.Ceiling(maxLabelW) + 10);

            Position = Vector2.Zero;
            Visible = false;

            LastSlowSampleSec = SampleWatch.Elapsed.TotalSeconds;
            QueueProcessSample();
        }

        private static Texture2D CreateRoundedCornerTexture(GraphicsDevice gd, int radius)
        {
            // 2px opaque interior between the corners prevents linear-filter bleed across slice seams.
            int size = radius * 2 + 2;
            var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
            var pixels = new Color[size * size];
            float r = radius;
            float rSq = r * r;

            for (int py = 0; py < size; py++)
            {
                for (int px = 0; px < size; px++)
                {
                    int inside = 0;
                    for (int sy = 0; sy < 4; sy++)
                    {
                        float fy = py + (sy + 0.5f) * 0.25f;
                        float dy = fy < r ? (r - fy) : (fy > size - r ? (fy - (size - r)) : 0f);
                        for (int sx = 0; sx < 4; sx++)
                        {
                            float fx = px + (sx + 0.5f) * 0.25f;
                            float dx = fx < r ? (r - fx) : (fx > size - r ? (fx - (size - r)) : 0f);
                            if (dx * dx + dy * dy <= rSq) inside++;
                        }
                    }

                    byte a = (byte)Math.Round(inside * (255.0 / 16.0));
                    pixels[py * size + px] = new Color(a, a, a, a);
                }
            }

            tex.SetData(pixels);
            return tex;
        }

        public void Toggle()
        {
            SetMode((DebugOverlayMode)(((int)Mode + 1) % 3));
        }

        public void SetMode(DebugOverlayMode mode)
        {
            Mode = mode;
            if (Mode != DebugOverlayMode.Off)
            {
                DrawMode = Mode;
                Visible = true;
                CacheDirty = true;
                RefreshSlowTelemetry(true);
            }
        }

        private void DisposeCacheTarget()
        {
            if (CacheTarget != null)
            {
                if (!CacheTarget.IsDisposed) CacheTarget.Dispose();
                CacheTarget = null;
            }
        }

        public override void GameResized()
        {
            base.GameResized();
            CacheDirty = true;
        }

        public override void Removed()
        {
            DisposeCacheTarget();
            base.Removed();
        }

        public static DebugHardwareInfo GetCachedHardwareInfo()
        {
            if (!HardwareInfoResolved)
            {
                HardwareInfoResolved = true;
                try
                {
                    CachedHardwareInfo = HardwareInfoProvider?.Invoke();
                }
                catch
                {
                    CachedHardwareInfo = null;
                }
            }
            return CachedHardwareInfo;
        }

        public static void ResetCachedHardwareInfo()
        {
            HardwareInfoResolved = false;
            CachedHardwareInfo = null;
        }

        public static void NotifyFrameDrawn()
        {
            DrawFrameStamp++;
            float dtMs = (float)DrawFrameWatch.Elapsed.TotalMilliseconds;
            DrawFrameWatch.Restart();
            if (dtMs >= 1.0f && dtMs <= 500.0f)
            {
                InstantFrameTimeMs = dtMs;
                InstantFps = 1000f / dtMs;
                DrawHistory[DrawHistoryIndex] = dtMs;
                DrawHistoryIndex = (DrawHistoryIndex + 1) % DrawHistory.Length;
                if (DrawHistoryCount < DrawHistory.Length) DrawHistoryCount++;
            }
        }

        public static void ResetFrameTiming()
        {
            DrawFrameWatch.Restart();
            DrawHistoryIndex = 0;
            DrawHistoryCount = 0;
            InstantFps = 0f;
            InstantFrameTimeMs = 0f;
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);

            var ks = state.KeyboardState;
            if ((ks.IsKeyDown(Keys.LeftControl) || ks.IsKeyDown(Keys.RightControl))
                && (ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift))
                && state.NewKeys.Contains(Keys.D))
            {
                Toggle();
            }

            float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            if (Mode != DebugOverlayMode.Off)
            {
                FadeAlpha = Math.Min(1f, FadeAlpha + dt / FadeDuration);
                Opacity = FadeAlpha;
                CalculateOpacity();
            }
            else if (FadeAlpha > 0f)
            {
                FadeAlpha = Math.Max(0f, FadeAlpha - dt / FadeDuration);
                Opacity = FadeAlpha;
                CalculateOpacity();
                if (FadeAlpha <= 0f)
                {
                    Visible = false;
                    DisposeCacheTarget();
                }
            }

            if (!Visible)
            {
                DisposeCacheTarget();
                return;
            }

            RefreshSlowTelemetry(false);
        }

        private void RefreshSlowTelemetry(bool force)
        {
            double now = SampleWatch.Elapsed.TotalSeconds;
            double dt = now - LastSlowSampleSec;
            if (!force && dt < 0.5) return;

            long curTick = Game?.vm?.Scheduler?.CurrentTickID ?? 0;
            if (dt > 0.05 && LastVmTick > 0 && curTick >= LastVmTick)
            {
                MeasuredTicksPerSec = (float)((curTick - LastVmTick) / dt);
            }
            else if (Game?.vm == null)
            {
                MeasuredTicksPerSec = 0f;
            }
            LastVmTick = curTick;
            LastSlowSampleSec = now;

            if (force || LastProcessSampleSec < 0.0 || (now - LastProcessSampleSec) >= 1.0)
            {
                LastProcessSampleSec = now;
                QueueProcessSample();
            }
        }

        private void QueueProcessSample()
        {
            if (Interlocked.CompareExchange(ref ProcessSampleInFlight, 1, 0) != 0)
                return;

            Task.Run(() =>
            {
                try
                {
                    ManagedHeapMb = GC.GetTotalMemory(false) / (1024f * 1024f);
                    using (var proc = Process.GetCurrentProcess())
                    {
                        WorkingSetMb = proc.WorkingSet64 / (1024f * 1024f);
                        var cpuNow = proc.TotalProcessorTime;
                        double nowSec = SampleWatch.Elapsed.TotalSeconds;
                        if (BgLastCpuSampleSec >= 0.0)
                        {
                            double dt = nowSec - BgLastCpuSampleSec;
                            if (dt > 0.05)
                            {
                                double cpuMs = (cpuNow - BgLastCpuTime).TotalMilliseconds;
                                double totalMs = dt * 1000.0 * Math.Max(1, Environment.ProcessorCount);
                                CpuPercent = (float)Math.Max(0.0, Math.Min(100.0, (cpuMs / totalMs) * 100.0));
                                BgLastCpuTime = cpuNow;
                                BgLastCpuSampleSec = nowSec;
                            }
                        }
                        else
                        {
                            BgLastCpuTime = cpuNow;
                            BgLastCpuSampleSec = nowSec;
                        }
                    }
                }
                catch
                {
                    CpuPercent = 0f;
                }
                finally
                {
                    Volatile.Write(ref ProcessSampleInFlight, 0);
                }
            });
        }

        private static string FormatCompactSpeed(int speed)
        {
            switch (speed)
            {
                case -1: return ContentStrings.LocalizeUI("Build", "Constr.");
                case 0: return ContentStrings.LocalizeUI("Pause", "Pausa");
                case 1: return "1x";
                case 3: return "2x";
                case 10: return "3x";
                default: return speed + "x";
            }
        }

        public override void PreDraw(UISpriteBatch batch)
        {
            if (_MtxDirty) CalculateMatrix();
            base.PreDraw(batch);

            if (!Visible || FadeAlpha <= 0.001f)
            {
                if (Mode == DebugOverlayMode.Off) DisposeCacheTarget();
                return;
            }

            float uiScale = _Scale.X > 0.01f ? _Scale.X : Math.Max(0.5f, FSOEnvironment.DPIScaleFactor);
            double nowSec = SampleWatch.Elapsed.TotalSeconds;
            bool needRefresh = CacheTarget == null
                || CacheTarget.IsDisposed
                || CacheDirty
                || CachedDrawMode != DrawMode
                || Math.Abs(CachedDpiScale - uiScale) > 0.001f
                || (nowSec - LastCacheRenderSec) >= CacheRefreshIntervalSec;

            if (!needRefresh) return;

            var fmt = ContentStrings.Locale.NumberCulture;
            if (DrawMode == DebugOverlayMode.Compact)
            {
                RefreshCompactCache(batch, uiScale, fmt);
            }
            else
            {
                RefreshFullCache(batch, uiScale, fmt);
            }

            CachedDrawMode = DrawMode;
            CachedDpiScale = uiScale;
            LastCacheRenderSec = nowSec;
            CacheDirty = false;
        }

        private void EnsureCacheTargetCapacity(GraphicsDevice gd, int rtW, int rtH)
        {
            int capW = Math.Max(64, ((rtW + 63) / 64) * 64);
            int capH = Math.Max(32, ((rtH + 31) / 32) * 32);
            if (CacheTarget == null
                || CacheTarget.IsDisposed
                || CacheTarget.Width < rtW
                || CacheTarget.Height < rtH
                || CacheTarget.Width > capW * 2
                || CacheTarget.Height > capH * 2)
            {
                DisposeCacheTarget();
                CacheTarget = new RenderTarget2D(gd, capW, capH, false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
            }
        }

        private void RenderCachedPanel(UISpriteBatch batch, int panelW, int panelH, float uiScale, Action<UISpriteBatch> drawContent)
        {
            var gd = batch.GraphicsDevice;
            int rtW = Math.Max(1, (int)Math.Ceiling(panelW * uiScale));
            int rtH = Math.Max(1, (int)Math.Ceiling(panelH * uiScale));
            EnsureCacheTargetCapacity(gd, rtW, rtH);

            CachedPanelWidth = panelW;
            CachedPanelHeight = panelH;
            CachedSrcRect = new Rectangle(0, 0, rtW, rtH);

            float savedOpacity = Opacity;
            float savedFade = FadeAlpha;
            Color savedBlend = BlendColor;
            Opacity = 1f;
            FadeAlpha = 1f;
            BlendColor = Color.White;

            batch.End();
            gd.SetRenderTarget(CacheTarget);
            gd.Clear(Color.Transparent);
            batch.BatchMatrixStack.Push(Microsoft.Xna.Framework.Matrix.Identity);
            batch.Begin(transformMatrix: Microsoft.Xna.Framework.Matrix.Identity, blendState: BlendState.AlphaBlend, sortMode: SpriteSortMode.Deferred, rasterizerState: RasterizerState.CullNone);
            gd.RasterizerState = RasterizerState.CullNone;

            try
            {
                drawContent(batch);
            }
            finally
            {
                batch.BatchMatrixStack.Pop();
                batch.End();
                gd.SetRenderTarget(null);
                Opacity = savedOpacity;
                FadeAlpha = savedFade;
                BlendColor = savedBlend;
                batch.Resume();
            }
        }

        private int ResolvePanelX(int screenWidth, int panelWidth)
        {
            if (Game == null || Game.Desktop)
            {
                return Math.Max(MarginRight, screenWidth - MarginRight - panelWidth);
            }
            if (Game.InLot)
            {
                return 15;
            }
            // Neighbourhood view: UINeighbourhoodSwitcher occupies ~17..113 on left and ~sw-113..sw-17 on right.
            int centered = (screenWidth - panelWidth) / 2;
            return (126 + panelWidth <= screenWidth - 126) ? 126 : Math.Max(MarginRight, centered);
        }

        public override void Draw(UISpriteBatch batch)
        {
            // Fallback for non-SimitoneGame test hosts that do not invoke NotifyFrameDrawn directly.
            if (DrawFrameStamp == LastSeenDrawStamp)
            {
                NotifyFrameDrawn();
            }
            LastSeenDrawStamp = DrawFrameStamp;

            if (!Visible || FadeAlpha <= 0.001f || CacheTarget == null || CacheTarget.IsDisposed)
            {
                base.Draw(batch);
                return;
            }

            if (_OpacityDirty) CalculateOpacity();

            int sw = Game?.ScreenWidth ?? 1280;
            int x0 = ResolvePanelX(sw, CachedPanelWidth);
            int y0 = MarginTop;
            float invScaleX = 1f / Math.Max(0.5f, _Scale.X);
            float invScaleY = 1f / Math.Max(0.5f, _Scale.Y);

            DrawLocalTexture(batch, CacheTarget, CachedSrcRect, new Vector2(x0, y0), new Vector2(invScaleX, invScaleY), Color.White);

            base.Draw(batch);
        }

        private void RefreshCompactCache(UISpriteBatch batch, float uiScale, CultureInfo fmt)
        {
            var labels = new[] { "FPS", "", "CPU", "RAM", "VM" };
            var values = new[]
            {
                InstantFps.ToString("0", fmt),
                InstantFrameTimeMs.ToString("0.0", fmt) + " ms",
                CpuPercent.ToString("0.0", fmt) + "%",
                WorkingSetMb.ToString("0", fmt) + " MB",
                MeasuredTicksPerSec.ToString("0.0", fmt) + " Hz"
            };

            float sumW = 0f;
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i].Length > 0) sumW += LabelStyle.MeasureString(labels[i] + " ").X;
                sumW += ValueStyle.MeasureString(values[i]).X;
            }

            int totalW = (int)Math.Ceiling(sumW + CompactSepWidth * (labels.Length - 1) + CompactPadX * 2);

            RenderCachedPanel(batch, totalW, CompactHeight, uiScale, b =>
            {
                DrawRoundedPanel(b, 0, 0, totalW, CompactHeight, ColorPanelBg);

                float glyphH = ValueStyle.MeasureString("0").Y;
                float textY = Math.Max(2f, (CompactHeight - glyphH) * 0.5f);
                float sepW = MutedStyle.MeasureString(SepGlyph).X;

                float x = CompactPadX;
                for (int i = 0; i < labels.Length; i++)
                {
                    if (labels[i].Length > 0)
                    {
                        DrawLocalString(b, labels[i], new Vector2(x, textY), LabelStyle);
                        x += LabelStyle.MeasureString(labels[i] + " ").X;
                    }
                    DrawLocalString(b, values[i], new Vector2(x, textY), ValueStyle);
                    x += ValueStyle.MeasureString(values[i]).X;
                    if (i < labels.Length - 1)
                    {
                        float sepX = x + Math.Max(2f, (CompactSepWidth - sepW) * 0.5f);
                        DrawLocalString(b, SepGlyph, new Vector2(sepX, textY), MutedStyle);
                        x += CompactSepWidth;
                    }
                }
            });
        }

        private static string ResolveDebugLabel(string key, string fallback)
        {
            var tr = ContentStrings.Tr(key);
            return string.IsNullOrWhiteSpace(tr) || tr.StartsWith("@", StringComparison.Ordinal) ? fallback : tr;
        }

        private void RefreshFullCache(UISpriteBatch batch, float uiScale, CultureInfo fmt)
        {
            var vm = Game?.vm;
            var ngbh = Content.Get()?.Neighborhood;
            int ngbhId = (ngbh?.CurrentNeighborhoodID ?? 0) + 1;
            short lotId = vm != null ? vm.GetGlobalValue(10) : (short)0;
            string lotStr = lotId > 0 ? lotId.ToString(fmt) : "-";
            int entities = vm?.Entities?.Count ?? 0;
            int avatars = vm?.Context?.ObjectQueries?.Avatars?.Count ?? 0;
            long curTick = vm?.Scheduler?.CurrentTickID ?? 0;
            string compactSpeed = vm != null
                ? FormatCompactSpeed(vm.SpeedMultiplier)
                : ContentStrings.LocalizeUI("NBH", "VIZ");

            string fpsVal = InstantFps.ToString("0", fmt);
            string fpsSub = "  " + InstantFrameTimeMs.ToString("0.0", fmt) + " ms";
            string minValStr = MissingGlyph;
            string maxValStr = MissingGlyph;
            if (DrawHistoryCount > 0)
            {
                float minDt = float.MaxValue;
                float maxDt = float.MinValue;
                for (int i = 0; i < DrawHistoryCount; i++)
                {
                    float v = DrawHistory[i];
                    if (v < minDt) minDt = v;
                    if (v > maxDt) maxDt = v;
                }
                if (minDt > 0f && maxDt > 0f)
                {
                    minValStr = (1000f / maxDt).ToString("0", fmt);
                    maxValStr = (1000f / minDt).ToString("0", fmt);
                }
            }
            string minLbl = ResolveDebugLabel("@debug.min", "min") + " ";
            string maxLbl = ResolveDebugLabel("@debug.max", "max") + " ";
            string minMaxSep = " " + SepGlyph + " ";
            float minLblW = FooterStyle.MeasureString(minLbl).X;
            float minValW = HwValueStyle.MeasureString(minValStr).X;
            float sepMinMaxW = FooterStyle.MeasureString(minMaxSep).X;
            float maxLblW = FooterStyle.MeasureString(maxLbl).X;
            float maxValW = HwValueStyle.MeasureString(maxValStr).X;
            float minMaxW = minLblW + minValW + sepMinMaxW + maxLblW + maxValW;

            string cpuVal = CpuPercent.ToString("0.0", fmt) + " %";
            string ramVal = WorkingSetMb.ToString("0", fmt) + " MB";
            string ramSub = "  GC " + ManagedHeapMb.ToString("0", fmt) + " MB";
            string vmVal = MeasuredTicksPerSec.ToString("0.0", fmt) + " Hz";
            string vmSub = $"  {compactSpeed}  tick {curTick.ToString("N0", fmt)}";
            string renVal = LastGpuDrawCount.ToString("N0", fmt) + " drw";
            string renSub = $"  {LastGpuTargetCount.ToString("N0", fmt)} RT  {StaticRebuildsPerSec.ToString("0.0", fmt)} reb/s";
            string footer = ContentStrings.TrFormat("@debug.footer", lotStr, SepGlyph, ngbhId, avatars, entities);

            float colW = FullValueColOffset - 10;
            float maxRowW = 0f;
            maxRowW = Math.Max(maxRowW, colW + ValueStyle.MeasureString(fpsVal).X + MutedStyle.MeasureString(fpsSub).X + 12f + minMaxW);
            maxRowW = Math.Max(maxRowW, colW + ValueStyle.MeasureString(cpuVal).X);
            maxRowW = Math.Max(maxRowW, colW + ValueStyle.MeasureString(ramVal).X + MutedStyle.MeasureString(ramSub).X);
            maxRowW = Math.Max(maxRowW, colW + ValueStyle.MeasureString(vmVal).X + MutedStyle.MeasureString(vmSub).X);
            maxRowW = Math.Max(maxRowW, colW + ValueStyle.MeasureString(renVal).X + MutedStyle.MeasureString(renSub).X);
            maxRowW = Math.Max(maxRowW, FooterStyle.MeasureString(footer).X);

            int w = Math.Max(FullMinWidth, (int)Math.Ceiling(maxRowW) + 20);

            RenderCachedPanel(batch, w, FullHeight, uiScale, b =>
            {
                DrawRoundedPanel(b, 0, 0, w, FullHeight, ColorPanelBg);

                int y = 8;

                // DF-DBG-01: MangoHud-style cached hardware block at the top of Full mode (never widens the panel).
                var hw = GetCachedHardwareInfo();
                int maxHwW = Math.Max(60, w - FullValueColOffset - 10);
                DrawHardwareRow(b, 0, y, "CPU", hw?.CpuName, maxHwW);
                y += 17;
                DrawHardwareRow(b, 0, y, "GPU", hw?.GpuName, maxHwW);
                y += 17;
                DrawHardwareRow(b, 0, y, "DRV", hw?.DriverVersion, maxHwW);
                y += 17;

                y += 4;
                DrawLocalTexture(b, WhitePx, null, new Vector2(10, y), new Vector2(w - 20, 1), ColorBaseline);
                y += 7;

                // Row 1: FPS + right-aligned min/max FPS
                DrawMetricRow(b, 0, y, "FPS", fpsVal, fpsSub);
                float mx = w - 10 - minMaxW;
                float my = y + 2;
                DrawLocalString(b, minLbl, new Vector2(mx, my), FooterStyle);
                mx += minLblW;
                DrawLocalString(b, minValStr, new Vector2(mx, my), HwValueStyle);
                mx += minValW;
                DrawLocalString(b, minMaxSep, new Vector2(mx, my), FooterStyle);
                mx += sepMinMaxW;
                DrawLocalString(b, maxLbl, new Vector2(mx, my), FooterStyle);
                mx += maxLblW;
                DrawLocalString(b, maxValStr, new Vector2(mx, my), HwValueStyle);
                y += 19;

                // Row 2: Frametime graph
                DrawFrameGraph(b, 10, w - 10, y + 1, y + 19);
                y += 24;

                // Row 3: CPU
                DrawMetricRow(b, 0, y, "CPU", cpuVal, null);
                y += 19;

                // Row 4: RAM
                DrawMetricRow(b, 0, y, "RAM", ramVal, ramSub);
                y += 19;

                // Row 5: VM
                DrawMetricRow(b, 0, y, "VM", vmVal, vmSub);
                y += 19;

                // Row 6: Render / GPU counters
                DrawMetricRow(b, 0, y, "REN", renVal, renSub);
                y += 19;

                // Footer
                DrawLocalString(b, footer, new Vector2(10, y + 2), FooterStyle);
            });
        }

        private void DrawHardwareRow(UISpriteBatch batch, int x0, int y, string label, string rawValue, int maxValueWidth)
        {
            string value = string.IsNullOrWhiteSpace(rawValue) ? MissingGlyph : rawValue.Trim();
            string fitted = HwValueStyle.TruncateToWidth(value, maxValueWidth);
            DrawLocalString(batch, label, new Vector2(x0 + 10, y), HwLabelStyle);
            DrawLocalString(batch, fitted, new Vector2(x0 + FullValueColOffset, y), HwValueStyle);
        }

        private void DrawMetricRow(UISpriteBatch batch, int x0, int y, string label, string primary, string secondary)
        {
            DrawLocalString(batch, label, new Vector2(x0 + 10, y), LabelStyle);
            float vx = x0 + FullValueColOffset;
            DrawLocalString(batch, primary, new Vector2(vx, y), ValueStyle);
            if (!string.IsNullOrEmpty(secondary))
            {
                vx += ValueStyle.MeasureString(primary).X;
                DrawLocalString(batch, secondary, new Vector2(vx, y), MutedStyle);
            }
        }

        private void DrawFrameGraph(UISpriteBatch batch, int gx0, int gx1, int gy0, int gy1)
        {
            int graphW = gx1 - gx0;
            int graphH = gy1 - gy0;
            if (graphW <= 2 || graphH <= 2) return;

            // Baseline (1 px, muted @ 90/255)
            DrawLocalTexture(batch, WhitePx, null, new Vector2(gx0, gy1), new Vector2(graphW, 1), ColorBaseline * FadeAlpha);

            int count = Math.Min(GraphSamples, DrawHistoryCount);
            if (count <= 0) return;

            float minV = float.MaxValue;
            float maxV = float.MinValue;
            for (int i = 0; i < count; i++)
            {
                int idx = (DrawHistoryIndex - count + i + DrawHistory.Length) % DrawHistory.Length;
                float v = DrawHistory[idx];
                if (v < minV) minV = v;
                if (v > maxV) maxV = v;
            }

            float maxDev = maxV - minV;
            float spanMs = Math.Max(2.5f, maxDev * 1.2f);
            float centerMs = (minV + maxV) * 0.5f;
            float minMs = centerMs - spanMs * 0.5f;
            float plotBottom = gy1 - 2f;
            float plotH = Math.Max(1f, plotBottom - gy0);
            float midY = (gy0 + plotBottom) * 0.5f;

            if (count == 1)
            {
                DrawLineSegment(batch, new Vector2(gx0, midY), new Vector2(gx1, midY), ColorGold * FadeAlpha);
                return;
            }

            Vector2 prev = Vector2.Zero;
            for (int i = 0; i < count; i++)
            {
                int idx = (DrawHistoryIndex - count + i + DrawHistory.Length) % DrawHistory.Length;
                float v = DrawHistory[idx];
                float px = gx0 + graphW * (i / (float)(count - 1));
                float py = maxDev <= 0f
                    ? midY
                    : Clamp(plotBottom - ((v - minMs) / spanMs) * plotH, gy0, plotBottom);
                var pt = new Vector2(px, py);
                if (i > 0)
                {
                    DrawLineSegment(batch, prev, pt, ColorGold * FadeAlpha);
                }
                prev = pt;
            }
        }

        private void DrawLineSegment(UISpriteBatch batch, Vector2 a, Vector2 b, Color color)
        {
            float dx = b.X - a.X;
            float dy = b.Y - a.Y;
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 0.01f)
            {
                batch.Draw(WhitePx, LocalPoint(a), null, color, 0f, new Vector2(0.5f, 0.5f), _Scale * new Vector2(1.5f, 1.5f), SpriteEffects.None, 0f);
                return;
            }
            float angle = (float)Math.Atan2(dy, dx);
            batch.Draw(WhitePx, LocalPoint(a), null, color, angle, new Vector2(0f, 0.5f), _Scale * new Vector2(len + 0.75f, 1.5f), SpriteEffects.None, 0f);
        }

        private void DrawRoundedPanel(UISpriteBatch batch, int x, int y, int w, int h, Color color)
        {
            int r = CornerRadius;
            if (w < r * 2 || h < r * 2)
            {
                DrawLocalTexture(batch, WhitePx, null, new Vector2(x, y), new Vector2(w, h), color);
                return;
            }

            int texSize = RoundedBgTex.Width;
            int rightSrc = texSize - r;
            int innerW = w - r * 2;
            int innerH = h - r * 2;

            // 4 anti-aliased corners
            DrawLocalTexture(batch, RoundedBgTex, new Rectangle(0, 0, r, r), new Vector2(x, y), Vector2.One, color);
            DrawLocalTexture(batch, RoundedBgTex, new Rectangle(rightSrc, 0, r, r), new Vector2(x + w - r, y), Vector2.One, color);
            DrawLocalTexture(batch, RoundedBgTex, new Rectangle(0, rightSrc, r, r), new Vector2(x, y + h - r), Vector2.One, color);
            DrawLocalTexture(batch, RoundedBgTex, new Rectangle(rightSrc, rightSrc, r, r), new Vector2(x + w - r, y + h - r), Vector2.One, color);

            // 3 non-overlapping interior fills (no double-blended seams)
            if (innerW > 0)
            {
                DrawLocalTexture(batch, WhitePx, null, new Vector2(x + r, y), new Vector2(innerW, r), color);
                DrawLocalTexture(batch, WhitePx, null, new Vector2(x + r, y + h - r), new Vector2(innerW, r), color);
            }
            if (innerH > 0)
            {
                DrawLocalTexture(batch, WhitePx, null, new Vector2(x, y + r), new Vector2(w, innerH), color);
            }
        }

        private static float Clamp(float value, float min, float max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }
    }

    /// <summary>
    /// Standalone scrollable debug logs window opened/closed with Ctrl+Shift+L (or Esc / X).
    /// Preserves the existing logs panel visual style without restyling.
    /// </summary>
    public class UIDebugLogsWindow : UIContainer
    {
        private readonly TS1GameScreen Game;
        private readonly Texture2D WhitePx;
        private readonly TextStyle HeaderStyle;
        private readonly TextStyle TabStyle;
        private readonly TextStyle SmallStyle;

        private readonly UIMouseEventRef PanelMouse;

        private int LogFilterMode; // 0 = All, 1 = Errors, 2 = Warnings
        private int LogScrollOffset;
        private int LastScrollWheel;

        private int PanelW = 460;
        private int PanelH = 340;
        private Rectangle CloseBtnRect;
        private Rectangle FilterBtnRect;
        private Rectangle ClearBtnRect;
        private Rectangle ScrollUpRect;
        private Rectangle ScrollDownRect;
        private Rectangle LogAreaRect;

        private List<DebugLogEntry> CachedLogs = new List<DebugLogEntry>();
        private long CachedLogVersion = -1;
        private int CachedFilterMode = -1;

        // DF-UI-07: short open/close fade + subtle scale animation (0.22s ease-out open, 0.18s ease-in close).
        private const float OpenDuration = 0.22f;
        private const float CloseDuration = 0.18f;
        private const float MinScale = 0.94f;
        private bool IsOpen;
        private float AnimProgress;
        private float AnimAlpha;

        public UIDebugLogsWindow(TS1GameScreen game) : base()
        {
            Game = game;
            DebugLogBuffer.EnsureInstalled();

            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);

            HeaderStyle = TextStyle.DefaultLabel.Clone();
            HeaderStyle.Size = 14;
            HeaderStyle.Color = Color.White;

            TabStyle = TextStyle.DefaultLabel.Clone();
            TabStyle.Size = 12;
            TabStyle.Color = Color.White;

            SmallStyle = TextStyle.DefaultLabel.Clone();
            SmallStyle.Size = 11;
            SmallStyle.Color = new Color(190, 214, 232);

            Position = new Vector2(12, 12);
            Visible = false;

            PanelMouse = ListenForMouse(new Rectangle(0, 0, PanelW, PanelH), OnMouseEvent);
            UpdateLayout();
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        private void Open()
        {
            IsOpen = true;
            Visible = true;
            LogScrollOffset = 0;
            UpdateLayout();
            ApplyAnimation(AnimProgress);
        }

        private void Close()
        {
            IsOpen = false;
            PanelMouse.Region = Rectangle.Empty;
        }

        private void ApplyAnimation(float linear)
        {
            AnimProgress = Math.Max(0f, Math.Min(1f, linear));
            AnimAlpha = IsOpen
                ? 1f - (1f - AnimProgress) * (1f - AnimProgress)
                : AnimProgress * AnimProgress;
            float s = MinScale + (1f - MinScale) * AnimAlpha;
            ScaleX = s;
            ScaleY = s;
            X = 12f + PanelW * 0.5f * (1f - s);
            Y = 12f + PanelH * 0.5f * (1f - s);
            Opacity = AnimAlpha;
        }

        private void UpdateLayout()
        {
            var sw = Game?.ScreenWidth ?? 1280;
            var sh = Game?.ScreenHeight ?? 720;

            PanelW = Math.Min(560, Math.Max(340, sw - 24));
            PanelH = Math.Min(380, Math.Max(260, sh - 170));

            CloseBtnRect = new Rectangle(PanelW - 32, 4, 24, 22);
            FilterBtnRect = new Rectangle(8, 36, 118, 22);
            ClearBtnRect = new Rectangle(132, 36, 72, 22);
            ScrollUpRect = new Rectangle(PanelW - 60, 36, 24, 22);
            ScrollDownRect = new Rectangle(PanelW - 32, 36, 24, 22);
            LogAreaRect = new Rectangle(8, 64, PanelW - 16, Math.Max(80, PanelH - 72));

            PanelMouse.Region = IsOpen ? new Rectangle(0, 0, PanelW, PanelH) : Rectangle.Empty;
        }

        public override void GameResized()
        {
            base.GameResized();
            UpdateLayout();
            ApplyAnimation(AnimProgress);
        }

        private void OnMouseEvent(UIMouseEventType type, UpdateState state)
        {
            if (!IsOpen || type != UIMouseEventType.MouseDown) return;
            var local = new Point((int)(state.MouseState.X - X), (int)(state.MouseState.Y - Y));

            if (CloseBtnRect.Contains(local))
            {
                Close();
                return;
            }
            if (FilterBtnRect.Contains(local))
            {
                LogFilterMode = (LogFilterMode + 1) % 3;
                LogScrollOffset = 0;
            }
            else if (ClearBtnRect.Contains(local))
            {
                DebugLogBuffer.Clear();
                LogScrollOffset = 0;
            }
            else if (ScrollUpRect.Contains(local))
            {
                LogScrollOffset += 3;
            }
            else if (ScrollDownRect.Contains(local))
            {
                LogScrollOffset = Math.Max(0, LogScrollOffset - 3);
            }
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);

            var ks = state.KeyboardState;
            if ((ks.IsKeyDown(Keys.LeftControl) || ks.IsKeyDown(Keys.RightControl))
                && (ks.IsKeyDown(Keys.LeftShift) || ks.IsKeyDown(Keys.RightShift))
                && state.NewKeys.Contains(Keys.L))
            {
                Toggle();
            }
            else if (IsOpen && state.NewKeys.Contains(Keys.Escape))
            {
                Close();
                return;
            }

            if (!Visible) return;

            float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            if (IsOpen && AnimProgress < 1f)
            {
                ApplyAnimation(AnimProgress + dt / OpenDuration);
            }
            else if (!IsOpen)
            {
                ApplyAnimation(AnimProgress - dt / CloseDuration);
                if (AnimProgress <= 0f) Visible = false;
                return;
            }

            PanelMouse.Region = IsOpen ? new Rectangle(0, 0, PanelW, PanelH) : Rectangle.Empty;

            int wheel = state.MouseState.ScrollWheelValue;
            var local = new Point((int)(state.MouseState.X - X), (int)(state.MouseState.Y - Y));
            if (LastScrollWheel != 0 && wheel != LastScrollWheel && LogAreaRect.Contains(local))
            {
                LogScrollOffset = Math.Max(0, LogScrollOffset + (wheel > LastScrollWheel ? 2 : -2));
            }
            LastScrollWheel = wheel;
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = AnimAlpha;
            if (!Visible || a <= 0.001f) return;

            // Main translucent dark panel
            DrawLocalTexture(batch, WhitePx, null, Vector2.Zero, new Vector2(PanelW, PanelH), new Color(12, 22, 34, 224) * a);
            // Header strip
            DrawLocalTexture(batch, WhitePx, null, Vector2.Zero, new Vector2(PanelW, 28), new Color(24, 58, 86, 245) * a);
            DrawBorder(batch, new Rectangle(0, 0, PanelW, PanelH), new Color(84, 152, 196, 220) * a);

            DrawLocalString(batch, ContentStrings.LocalizeUI("Debug Logs (Ctrl+Shift+L)", "Logs de Debug (Ctrl+Shift+L)"), new Vector2(10, 6), HeaderStyle);

            // Close X
            DrawLocalTexture(batch, WhitePx, null, new Vector2(CloseBtnRect.X, CloseBtnRect.Y), new Vector2(CloseBtnRect.Width, CloseBtnRect.Height), new Color(160, 56, 56, 230) * a);
            DrawLocalString(batch, "X", new Vector2(CloseBtnRect.X + 8, CloseBtnRect.Y + 4), TabStyle);

            string filterText = LogFilterMode == 0
                ? ContentStrings.LocalizeUI("Filter: All", "Filtro: Todos")
                : (LogFilterMode == 1
                    ? ContentStrings.LocalizeUI("Filter: Errors", "Filtro: Erros")
                    : ContentStrings.LocalizeUI("Filter: Warnings", "Filtro: Avisos"));

            DrawButton(batch, FilterBtnRect, filterText, false);
            DrawButton(batch, ClearBtnRect, ContentStrings.LocalizeUI("Clear", "Limpar"), false, new Color(116, 62, 62, 220));
            DrawButton(batch, ScrollUpRect, "^", false);
            DrawButton(batch, ScrollDownRect, "v", false);

            DrawLocalTexture(batch, WhitePx, null, new Vector2(LogAreaRect.X, LogAreaRect.Y), new Vector2(LogAreaRect.Width, LogAreaRect.Height), new Color(8, 14, 22, 235) * a);
            DrawBorder(batch, LogAreaRect, new Color(56, 98, 130, 190) * a);

            long ver = DebugLogBuffer.Version;
            if (ver != CachedLogVersion || LogFilterMode != CachedFilterMode)
            {
                DebugLogLevel? f = LogFilterMode == 1 ? DebugLogLevel.Error : (LogFilterMode == 2 ? DebugLogLevel.Warning : (DebugLogLevel?)null);
                CachedLogs = DebugLogBuffer.Snapshot(f);
                CachedLogVersion = ver;
                CachedFilterMode = LogFilterMode;
            }

            int lineH = 16;
            int maxLines = Math.Max(1, (LogAreaRect.Height - 8) / lineH);
            int maxOffset = Math.Max(0, CachedLogs.Count - maxLines);
            if (LogScrollOffset > maxOffset) LogScrollOffset = maxOffset;

            int endIdx = CachedLogs.Count - LogScrollOffset;
            int startIdx = Math.Max(0, endIdx - maxLines);

            if (CachedLogs.Count == 0)
            {
                DrawLocalString(batch, ContentStrings.LocalizeUI("No log entries.", "Nenhum registro de log."), new Vector2(LogAreaRect.X + 8, LogAreaRect.Y + 8), SmallStyle);
                base.Draw(batch);
                return;
            }

            float y = LogAreaRect.Y + 4;
            int maxW = LogAreaRect.Width - 12;
            var style = SmallStyle.Clone();
            for (int i = startIdx; i < endIdx; i++)
            {
                var entry = CachedLogs[i];
                switch (entry.Level)
                {
                    case DebugLogLevel.Error: style.Color = new Color(255, 136, 136); break;
                    case DebugLogLevel.Warning: style.Color = new Color(255, 220, 128); break;
                    default: style.Color = new Color(205, 226, 240); break;
                }
                string line = $"[{entry.Timestamp:HH:mm:ss}] {entry.Message}";
                DrawLocalString(batch, style.TruncateToWidth(line, maxW), new Vector2(LogAreaRect.X + 6, y), style);
                y += lineH;
            }

            base.Draw(batch);
        }

        private void DrawButton(UISpriteBatch batch, Rectangle r, string text, bool active, Color? customBg = null)
        {
            float a = AnimAlpha;
            Color bg = (customBg ?? (active ? new Color(56, 132, 184, 250) : new Color(30, 62, 90, 230))) * a;
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Y), new Vector2(r.Width, r.Height), bg);
            DrawBorder(batch, r, (active ? new Color(150, 218, 255, 255) : new Color(76, 124, 160, 190)) * a);
            var measured = TabStyle.MeasureString(text);
            float tx = r.X + Math.Max(4f, (r.Width - measured.X) / 2f);
            float ty = r.Y + Math.Max(2f, (r.Height - measured.Y) / 2f);
            DrawLocalString(batch, TabStyle.TruncateToWidth(text, r.Width - 6), new Vector2(tx, ty), TabStyle);
        }

        private void DrawBorder(UISpriteBatch batch, Rectangle r, Color color)
        {
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Y), new Vector2(r.Width, 1), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Bottom - 1), new Vector2(r.Width, 1), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Y), new Vector2(1, r.Height), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.Right - 1, r.Y), new Vector2(1, r.Height), color);
        }
    }
}

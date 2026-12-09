using FSO.Client;
using FSO.Common;
using FSO.Common.Rendering.Framework;
using FSO.Common.Rendering.Framework.Camera;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.Vitaboy;
using Simitone.Client.UI.Screens;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Model
{
    /// <summary>
    /// Caches icons for objects missing them, eg. heads, some catalog objects..
    /// DF-UI-08 (0058): object icons are the objects themselves, rendered like the big query-panel preview (World.GetObjectThumb,
    /// transparent background, every part of a multi-tile object) and area-downsampled to the size each consumer draws.
    /// </summary>
    public static class UIIconCache
    {
        private const int FallbackThumbSize = 72;

        // Sizes (UI pixels, longest side) the consumers draw their icons at; the renders are made at exactly these sizes.
        public const int CatalogIconSize = 55;   // UICatalogItem
        public const int InventoryIconSize = 42; // UIInventoryDisplay
        public const int QueueBigIconSize = 74;  // UIInteraction, active (big) disc
        public const int QueueSmallIconSize = 37; // UIInteraction, queued (small) disc

        // Corner radius of the rounded cards (fallback BMPs, build-mode icons and thumbnails), as a fraction of the shorter side.
        private const float CardCornerRadius = 0.12f;

        /// <summary>
        /// True while the UI is drawing (set by SimitoneGame.Draw). A world thumbnail cannot be rendered inside a sprite batch
        /// draw, so during it only cached renders are returned; the render itself happens on the next call outside a draw.
        /// </summary>
        public static bool DrawActive;

        //indexed as mesh:texture
        private static Dictionary<string, Texture2D> AvatarHeadCache = new Dictionary<string, Texture2D>();
        // Rendered object icons per (GUID, texture side in pixels); a null value is a genuinely empty render (nothing visible, or
        // no such object). A render that threw is not cached, so it is retried.
        private static Dictionary<(uint, int), Texture2D> RenderedGuidCache = new Dictionary<(uint, int), Texture2D>();
        // Rounded copies of an entity's own catalog BMP (VMEntity.GetIcon decodes a new texture on every call), per (master GUID, size).
        private static Dictionary<(uint, int), Texture2D> EntityFallbackIconCache = new Dictionary<(uint, int), Texture2D>();
        // Live-entity renders per (GUID, graphic, dynamic sprite flags 1/2, texture side).
        private static Dictionary<(uint, int, ulong, ulong, int), Texture2D> RenderedEntityCache = new Dictionary<(uint, int, ulong, ulong, int), Texture2D>();
        // Rounded-card fallback icons per GUID (catalog BMP, DGRP composite or sprite frame).
        private static Dictionary<uint, Texture2D> FallbackIconCache = new Dictionary<uint, Texture2D>();
        // Rounded copies of shared source icons (entity icons, build-mode icons), indexed by the source texture. The copies belong
        // to this cache; the sources never do.
        private static Dictionary<Texture2D, Texture2D> RoundedSourceIcons = new Dictionary<Texture2D, Texture2D>();

        public static int CachedAvatarHeadCount => AvatarHeadCache.Count;
        public static int CachedCatalogIconCount => RenderedGuidCache.Count + FallbackIconCache.Count;
        public static int CachedEntityFallbackIconCount => EntityFallbackIconCache.Count;

        public static Texture2D GetFallbackInteractionIcon()
        {
            var ui = Content.Get()?.CustomUI;
            if (ui == null || GameFacade.GraphicsDevice == null) return null;
            return ui.Get("df_int_gohere.png")?.Get(GameFacade.GraphicsDevice)
                ?? ui.Get("cat_other.png")?.Get(GameFacade.GraphicsDevice);
        }

        public static void ClearCatalogIconCache()
        {
            foreach (var item in RenderedGuidCache) DisposeTexture(item.Value);
            RenderedGuidCache.Clear();
            foreach (var item in RenderedEntityCache) DisposeTexture(item.Value);
            RenderedEntityCache.Clear();
            foreach (var item in FallbackIconCache) DisposeTexture(item.Value);
            FallbackIconCache.Clear();
            foreach (var item in EntityFallbackIconCache) DisposeTexture(item.Value);
            EntityFallbackIconCache.Clear();
            foreach (var item in RoundedSourceIcons)
            {
                // Only the rounded copies belong to this cache; the source icons belong to their objects.
                if (item.Value != item.Key) DisposeTexture(item.Value);
            }
            RoundedSourceIcons.Clear();
        }

        private static void DisposeTexture(Texture2D tex)
        {
            if (tex != null && !tex.IsDisposed) tex.Dispose();
        }

        /// <summary>Pixels per UI pixel of the icon textures: the draw code scales by size / texture size, so a high-DPI UI
        /// gets a denser texture instead of a magnified one.</summary>
        private static int PixelScale => Math.Max(1, Math.Min(2, (int)Math.Ceiling(FSOEnvironment.DPIScaleFactor)));

        /// <summary>
        /// Resolves a catalog/object thumbnail for a GUID at the catalog tile size (see the overload).
        /// </summary>
        public static Texture2D ResolveCatalogIcon(uint guid)
        {
            return ResolveCatalogIcon(guid, CatalogIconSize);
        }

        /// <summary>
        /// Resolves a catalog/object thumbnail for a GUID with fallbacks:
        /// 0) the object itself rendered like the query-panel preview (whole multi-tile group, transparent background) into a
        ///    square texture of the given UI size
        /// 1) BMP at CatalogStringsID, unkeyed, with a rounded-card alpha mask
        /// 2) BMP at BaseGraphicID or sole BMP in single-OBJD IFF (rounded the same way)
        /// 3) 2D DGRP sprite composite rendered into a square 72x72 thumbnail
        /// 4) First non-empty SPR2/SPR frame rendered into a square 72x72 thumbnail
        /// </summary>
        public static Texture2D ResolveCatalogIcon(uint guid, int size)
        {
            if (guid == 0) return null;
            if (GameFacade.GraphicsDevice == null) return null;

            var rendered = GetRenderedGuidIcon(guid, size);
            if (rendered != null) return rendered;
            return GetFallbackCatalogIcon(guid);
        }

        private static Texture2D GetFallbackCatalogIcon(uint guid)
        {
            if (FallbackIconCache.TryGetValue(guid, out var cached))
            {
                if (cached == null || !cached.IsDisposed) return cached;
                FallbackIconCache.Remove(guid);
            }

            var gd = GameFacade.GraphicsDevice;
            if (gd == null) return null;

            Texture2D resolved = null;
            try
            {
                var obj = Content.Get().WorldObjects.Get(guid);
                if (obj?.Resource != null && obj.OBJ != null)
                {
                    // 1) Primary catalog BMP
                    var bmp = obj.Resource.Get<BMP>(obj.OBJ.CatalogStringsID);
                    if (bmp != null)
                    {
                        resolved = RoundedCardOf(bmp.GetTexture(gd), true);
                    }

                    // 2) Secondary BMP lookup (BaseGraphicID or sole BMP when the IFF holds a single object)
                    if (resolved == null && obj.OBJ.BaseGraphicID != 0 && obj.OBJ.BaseGraphicID != obj.OBJ.CatalogStringsID)
                    {
                        var altBmp = obj.Resource.Get<BMP>(obj.OBJ.BaseGraphicID);
                        if (altBmp != null) resolved = RoundedCardOf(altBmp.GetTexture(gd), true);
                    }
                    if (resolved == null)
                    {
                        var bmps = obj.Resource.List<BMP>();
                        if (bmps != null && bmps.Count > 0)
                        {
                            var objds = obj.Resource.List<OBJD>();
                            if (bmps.Count == 1 || objds == null || objds.Count <= 1)
                            {
                                resolved = RoundedCardOf(bmps[0]?.GetTexture(gd), true);
                            }
                        }
                    }

                    // 3) 2D DGRP composite thumbnail
                    if (resolved == null)
                    {
                        resolved = TryRenderDgrpThumb(obj, gd);
                    }

                    // 4) First valid SPR2 / SPR frame
                    if (resolved == null)
                    {
                        resolved = TryRenderSpriteFallback(obj, gd);
                    }
                }
            }
            catch
            {
                resolved = null;
            }

            FallbackIconCache[guid] = resolved;
            return resolved;
        }

        #region Object renders

        /// <summary>The active lot's world, or null when no lot is loaded, the lot is still loading (the context has no blueprint
        /// yet) or the world is 3D, which has its own preview.</summary>
        private static FSO.LotView.World GetLotWorld(out FSO.LotView.Model.Blueprint blueprint)
        {
            blueprint = null;
            if (FSOEnvironment.Enable3D) return null;
            var ctx = (GameFacade.Screens?.CurrentUIScreen as TS1GameScreen)?.vm?.Context;
            if (ctx == null || ctx.Blueprint == null) return null;
            blueprint = ctx.Blueprint;
            return ctx.World;
        }

        /// <summary>
        /// The object itself, rendered standalone: a group of ObjectComponents built like VMContext.CreateObjectInstance builds the
        /// VM objects (a master OBJD with MasterID != 0 and SubIndex == -1 expands to the OBJDs with the same MasterID and a
        /// SubIndex; anything else is a group of one), drawn by the active lot's world. Null when it cannot be rendered right now
        /// (no lot, or inside a draw: the render is retried on the next call outside a draw).
        /// </summary>
        internal static Texture2D GetRenderedGuidIcon(uint guid, int size, bool allowRender = true)
        {
            int side = size * PixelScale;
            var key = (guid, side);
            if (RenderedGuidCache.TryGetValue(key, out var cached))
            {
                if (cached == null || !cached.IsDisposed) return cached;
                RenderedGuidCache.Remove(key);
            }
            if (DrawActive || !allowRender) return null;

            var world = GetLotWorld(out var blueprint);
            var gd = GameFacade.GraphicsDevice;
            if (world == null || gd == null) return null; // not cached: a lot may load later

            Texture2D result = null;
            try
            {
                var group = BuildStandaloneGroup(world, blueprint, guid);
                if (group.comps != null)
                {
                    try { result = RenderGroupIcon(world, group.comps, group.positions, side, gd, false); }
                    finally { foreach (var comp in group.comps) comp.Dispose(); }
                }
            }
            catch
            {
                // A failed render is not cached (a transient failure must not stick); the next call retries it.
                return null;
            }
            RenderedGuidCache[key] = result; // null here is a genuinely empty render (or no such object)
            return result;
        }

        /// <summary>The live entity's own group (its world components), rendered exactly like the query panel does.</summary>
        private static Texture2D GetRenderedEntityIcon(VMGameObject entity, int size, bool allowRender = true)
        {
            int side = size * PixelScale;
            var master = entity.MasterDefinition?.GUID ?? entity.Object?.OBJ?.GUID ?? 0;
            var comp0 = entity.WorldUI as FSO.LotView.Components.ObjectComponent;
            if (master == 0 || comp0 == null) return null;
            var key = (master, (int)entity.GetValue(VMStackObjectVariable.Graphic), comp0.DynamicSpriteFlags, comp0.DynamicSpriteFlags2, side);
            if (RenderedEntityCache.TryGetValue(key, out var cached))
            {
                if (cached == null || !cached.IsDisposed) return cached;
                RenderedEntityCache.Remove(key);
            }
            if (DrawActive || !allowRender) return null;

            var world = GetLotWorld(out _);
            var gd = GameFacade.GraphicsDevice;
            var group = entity.MultitileGroup;
            if (world == null || gd == null || group?.Objects == null || group.Objects.Count == 0) return null;

            Texture2D result = null;
            try
            {
                var comps = new FSO.LotView.Components.ObjectComponent[group.Objects.Count];
                for (int i = 0; i < comps.Length; i++)
                {
                    comps[i] = group.Objects[i].WorldUI as FSO.LotView.Components.ObjectComponent;
                    if (comps[i] == null) return null;
                }
                result = RenderGroupIcon(world, comps, group.GetBasePositions(), side, gd, true);
            }
            catch
            {
                // A failed render is not cached (a transient failure must not stick); the next call retries it.
                return null;
            }
            RenderedEntityCache[key] = result; // null here is a genuinely empty render
            return result;
        }

        private static (FSO.LotView.Components.ObjectComponent[] comps, Vector3[] positions) BuildStandaloneGroup(
            FSO.LotView.World world, FSO.LotView.Model.Blueprint blueprint, uint guid)
        {
            var content = Content.Get();
            var def = content.WorldObjects.Get(guid);
            if (def?.OBJ == null || def.Resource == null) return (null, null);

            var parts = new List<(GameObject def, Vector3 pos)>();
            if (def.OBJ.MasterID != 0 && def.OBJ.SubIndex == -1)
            {
                // Same selection as VMContext.CreateObjectInstance; the offsets are the ones VMMultitileGroup.AddObject stores
                // (tile x/y from the SubIndex bytes, one level = 2.95) divided down as VMMultitileGroup.GetBasePositions does.
                foreach (var objd in def.Resource.List<OBJD>())
                {
                    if (objd.MasterID != def.OBJ.MasterID || objd.SubIndex == -1) continue;
                    var sub = content.WorldObjects.Get(objd.GUID);
                    if (sub == null) continue;
                    var sx = (sbyte)(((ushort)objd.SubIndex) >> 8);
                    var sy = (sbyte)(((ushort)objd.SubIndex) & 0xFF);
                    parts.Add((sub, new Vector3(sx, sy, (sbyte)objd.LevelOffset * 2.95f)));
                }
            }
            if (parts.Count == 0) parts.Add((def, Vector3.Zero));

            var comps = new FSO.LotView.Components.ObjectComponent[parts.Count];
            var positions = new Vector3[parts.Count];
            for (int i = 0; i < parts.Count; i++)
            {
                var part = parts[i].def;
                var comp = world.MakeObjectComponent(part);
                // Like VMGameObject.RefreshGraphic: the base graphic of the definition.
                var dgrp = part.Resource.Get<DGRP>(part.OBJ.BaseGraphicID);
                if (dgrp != null && comp.DGRP != dgrp) comp.DGRP = dgrp;
                // Room 65535 is the thumbnail's own lighting; the setter only stores it while the component has a blueprint,
                // and the component is never added to it (nothing registers in the lot's change lists).
                comp.blueprint = blueprint;
                try { comp.Room = 65535; }
                finally { comp.blueprint = null; }
                comps[i] = comp;
                positions[i] = parts[i].pos;
            }
            return (comps, positions);
        }

        /// <summary>
        /// World.GetObjectThumb with the state it changes saved and restored. GetObjectThumb puts the world into thumbnail mode
        /// (zoom, rotation, precise zoom, DrawOOB, RenderingThumbnail, depth state, the render target, each component's Direction
        /// and Room) and undoes it only on a normal exit, so an exception inside it would leave the live world in that mode.
        /// RenderingThumbnail also writes CameraControllers.DisableTransitions, which the runtime keeps disabled on purpose;
        /// that flag is restored after every render, successful or not.
        /// </summary>
        private static Texture2D GetObjectThumbGuarded(FSO.LotView.World world, FSO.LotView.Components.ObjectComponent[] comps,
            Vector3[] positions, GraphicsDevice gd, bool liveComponents)
        {
            var state = world.State;
            var oldZoom = state.Zoom;
            var oldRotation = state.Rotation;
            var oldPreciseZoom = state.PreciseZoom;
            var oldRendering = state.RenderingThumbnail;
            var oldDrawOOB = state.DrawOOB;
            var oldTransitions = state.Cameras.DisableTransitions;
            var oldDepth = gd.DepthStencilState;
            var oldTargets = gd.GetRenderTargets();
            FSO.LotView.Model.Direction[] oldDirections = null;
            ushort[] oldRooms = null;
            if (liveComponents)
            {
                oldDirections = new FSO.LotView.Model.Direction[comps.Length];
                oldRooms = new ushort[comps.Length];
                for (int i = 0; i < comps.Length; i++)
                {
                    oldDirections[i] = comps[i].Direction;
                    oldRooms[i] = comps[i].Room;
                }
            }

            bool completed = false;
            try
            {
                var thumb = world.GetObjectThumb(comps, positions, gd);
                completed = true;
                return thumb;
            }
            finally
            {
                if (!completed) RestoreAfterFailedThumb(world, comps, gd, oldZoom, oldRotation, oldPreciseZoom, oldDrawOOB,
                    oldDepth, oldTargets, oldDirections, oldRooms);
                // After every render: RenderingThumbnail's setter wrote DisableTransitions = value.
                state.RenderingThumbnail = oldRendering;
                state.Cameras.DisableTransitions = oldTransitions;
            }
        }

        private static void RestoreAfterFailedThumb(FSO.LotView.World world, FSO.LotView.Components.ObjectComponent[] comps,
            GraphicsDevice gd, FSO.LotView.WorldZoom zoom, FSO.LotView.WorldRotation rotation, float preciseZoom, bool drawOOB, DepthStencilState depth,
            RenderTargetBinding[] targets, FSO.LotView.Model.Direction[] directions, ushort[] rooms)
        {
            var state = world.State;
            try { state._2D.EndImmediate(); } catch { } // clears the pixel/world offsets of the thumbnail pass
            try { gd.DepthStencilState = depth; } catch { }
            try
            {
                var now = gd.GetRenderTargets();
                bool same = now.Length == targets.Length;
                for (int i = 0; same && i < now.Length; i++) same = now[i].RenderTarget == targets[i].RenderTarget;
                if (!same) gd.SetRenderTargets(targets);
            }
            catch { }
            state.DrawOOB = drawOOB;
            state.SilentZoom = zoom;
            state.SilentRotation = rotation;
            state.SilentPreciseZoom = preciseZoom; // invalidates the camera
            state.WorldSpace.Invalidate();
            state.InvalidateCamera();
            try { state.PrepareCamera(); } catch { }
            if (directions == null) return;
            for (int i = 0; i < comps.Length; i++)
            {
                try
                {
                    comps[i].Direction = directions[i];
                    comps[i].Room = rooms[i];
                    comps[i].OnRotationChanged(state);
                    comps[i].OnZoomChanged(state);
                }
                catch { }
            }
        }

        /// <summary>World.GetObjectThumb of the group, then downsampled to a square icon texture of the given side.</summary>
        private static Texture2D RenderGroupIcon(FSO.LotView.World world, FSO.LotView.Components.ObjectComponent[] comps,
            Vector3[] positions, int side, GraphicsDevice gd, bool liveComponents)
        {
            Texture2D thumb = null;
            try
            {
                thumb = GetObjectThumbGuarded(world, comps, positions, gd, liveComponents);
                if (thumb == null || thumb.Width < 4 || thumb.Height < 4) return null;
                var px = new Color[thumb.Width * thumb.Height];
                thumb.GetData(px);
                return DownsampleToSquare(px, thumb.Width, thumb.Height, side, gd);
            }
            finally
            {
                thumb?.Dispose();
            }
        }

        /// <summary>
        /// Premultiplied-space resample of the opaque part of a render into a square icon of the given side: the tight alpha
        /// bounds are fitted (one pixel of margin per pixel scale) and centred. Area (box) averaging when shrinking, bilinear
        /// when a small object has to grow (by at most 2x).
        /// </summary>
        private static Texture2D DownsampleToSquare(Color[] px, int w, int h, int side, GraphicsDevice gd)
        {
            int minX = w, minY = h, maxX = -1, maxY = -1;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (px[y * w + x].A < 8) continue;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
            if (maxX < minX || maxY < minY) return null; // empty render

            int bw = maxX - minX + 1, bh = maxY - minY + 1;
            int margin = PixelScale; // one UI pixel
            float inner = side - 2 * margin;
            float scale = Math.Min(Math.Min(inner / bw, inner / bh), 2f);
            int ow = Math.Max(1, Math.Min(side, (int)Math.Round(bw * scale)));
            int oh = Math.Max(1, Math.Min(side, (int)Math.Round(bh * scale)));
            float sx = bw / (float)ow, sy = bh / (float)oh; // source pixels per output pixel
            int offX = (side - ow) / 2, offY = (side - oh) / 2;

            var dst = new Color[side * side];
            for (int dy = 0; dy < oh; dy++)
            {
                for (int dx = 0; dx < ow; dx++)
                {
                    float r, g, b, a;
                    if (sx >= 1f && sy >= 1f)
                    {
                        // Box filter: exact coverage-weighted mean of the source pixels under this output pixel.
                        float x0 = minX + dx * sx, x1 = x0 + sx, y0 = minY + dy * sy, y1 = y0 + sy;
                        float sr = 0, sg = 0, sb = 0, sa = 0, sw = 0;
                        for (int iy = (int)Math.Floor(y0); iy < Math.Ceiling(y1) && iy < h; iy++)
                        {
                            float wy = Math.Min(iy + 1, y1) - Math.Max(iy, y0);
                            if (wy <= 0) continue;
                            for (int ix = (int)Math.Floor(x0); ix < Math.Ceiling(x1) && ix < w; ix++)
                            {
                                float wx = Math.Min(ix + 1, x1) - Math.Max(ix, x0);
                                if (wx <= 0) continue;
                                var p = px[iy * w + ix];
                                float wgt = wx * wy;
                                sr += p.R * wgt; sg += p.G * wgt; sb += p.B * wgt; sa += p.A * wgt; sw += wgt;
                            }
                        }
                        if (sw <= 0) continue;
                        r = sr / sw; g = sg / sw; b = sb / sw; a = sa / sw;
                    }
                    else
                    {
                        float fx = Math.Max(minX, Math.Min(maxX, minX + (dx + 0.5f) * sx - 0.5f));
                        float fy = Math.Max(minY, Math.Min(maxY, minY + (dy + 0.5f) * sy - 0.5f));
                        int ix0 = (int)Math.Floor(fx), iy0 = (int)Math.Floor(fy);
                        int ix1 = Math.Min(maxX, ix0 + 1), iy1 = Math.Min(maxY, iy0 + 1);
                        float tx = fx - ix0, ty = fy - iy0;
                        var p00 = px[iy0 * w + ix0]; var p10 = px[iy0 * w + ix1];
                        var p01 = px[iy1 * w + ix0]; var p11 = px[iy1 * w + ix1];
                        float Mix(byte c00, byte c10, byte c01, byte c11) =>
                            (c00 * (1 - tx) + c10 * tx) * (1 - ty) + (c01 * (1 - tx) + c11 * tx) * ty;
                        r = Mix(p00.R, p10.R, p01.R, p11.R); g = Mix(p00.G, p10.G, p01.G, p11.G);
                        b = Mix(p00.B, p10.B, p01.B, p11.B); a = Mix(p00.A, p10.A, p01.A, p11.A);
                    }
                    byte A = (byte)Math.Round(Math.Min(255f, a));
                    // Premultiplied colour never exceeds its alpha.
                    dst[(offY + dy) * side + offX + dx] = new Color(
                        (byte)Math.Min((int)A, (int)Math.Round(r)), (byte)Math.Min((int)A, (int)Math.Round(g)),
                        (byte)Math.Min((int)A, (int)Math.Round(b)), A);
                }
            }

            var tex = new Texture2D(gd, side, side);
            tex.SetData(dst);
            return tex;
        }

        #endregion

        #region Rounded cards

        /// <summary>The catalog draw code shows only the left half of a wide image (a double-width strip of two images).</summary>
        internal static bool IsStrip(int w, int h)
        {
            return !(w / (float)h < 1.1f || w == 127 || w == 128);
        }

        /// <summary>
        /// A rounded-card copy of a source image: opaque pixels keep their colour, the corners are cut by an anti-aliased
        /// rounded-rectangle alpha mask (radius 12% of the shorter side). A double-width strip gets one card per image.
        /// Returns null when the copy cannot be made. The source is left untouched.
        /// </summary>
        private static Texture2D CreateRoundedCard(Texture2D src, bool allowStrip)
        {
            if (src == null || src.IsDisposed || src.Width < 2 || src.Height < 2) return null;
            int w = src.Width, h = src.Height;
            var px = ReadPixelsForCardMask(src);
            if (px == null) return null;
            try
            {
                int cells = (allowStrip && IsStrip(w, h)) ? 2 : 1;
                int cw = w / cells;
                for (int c = 0; c < cells; c++) MaskCell(px, w, h, c * cw, cw);
                var copy = new Texture2D(GameFacade.GraphicsDevice, w, h);
                copy.SetData(px);
                return copy;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// SPEC-BETA2: pixel read-back for the rounded-card mask. On hardware-depth devices the source is first copied by
        /// the GPU into a SurfaceFormat.Color render target, so the mask reads a format GetData is guaranteed to support
        /// (a compressed source format cannot always be read back directly). The rounded-rectangle mask itself stays on
        /// the CPU (MaskCell): the repository ships no shader pipeline to express a fragment-discard mask. On the software
        /// path the source is read directly. Returns null when no read-back is possible; the failure is reported as a
        /// warning instead of being swallowed silently.
        /// </summary>
        private static Color[] ReadPixelsForCardMask(Texture2D src)
        {
            if (!FSOEnvironment.SoftwareDepth)
            {
                var fromTarget = ReadViaColorTarget(src);
                if (fromTarget != null) return fromTarget;
            }
            var px = new Color[src.Width * src.Height];
            try
            {
                src.GetData(px);
                return px;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[WARN] UIIconCache: rounded-card read-back failed ({src.Width}x{src.Height}, {src.Format}): {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// SPEC-BETA2: GPU-copies the source into a SurfaceFormat.Color render target and reads the target back; the
        /// Color format is the one GetData is guaranteed to support on every platform, including Android. Returns null
        /// when the GPU copy cannot be made, so the caller can fall back to a direct read.
        /// </summary>
        private static Color[] ReadViaColorTarget(Texture2D src)
        {
            var gd = GameFacade.GraphicsDevice;
            if (gd == null) return null;
            var old = gd.GetRenderTargets();
            RenderTarget2D target = null;
            SpriteBatch batch = null;
            try
            {
                target = new RenderTarget2D(gd, src.Width, src.Height, false, SurfaceFormat.Color, DepthFormat.None);
                gd.SetRenderTarget(target);
                gd.Clear(ColorExtensions.TransparentBlack);
                batch = new SpriteBatch(gd);
                batch.Begin(SpriteSortMode.Immediate, BlendState.Opaque);
                batch.Draw(src, Vector2.Zero, Color.White);
                batch.End();
                var px = new Color[target.Width * target.Height];
                target.GetData(px);
                return px;
            }
            catch
            {
                return null;
            }
            finally
            {
                batch?.Dispose();
                target?.Dispose();
                gd.SetRenderTargets(old);
            }
        }

        /// <summary>Applies the rounded-rectangle coverage to the cell (x0, 0, cw, h) of a premultiplied pixel array.</summary>
        private static void MaskCell(Color[] px, int w, int h, int x0, int cw)
        {
            float radius = CardCornerRadius * Math.Min(cw, h);
            float hx = cw / 2f, hy = h / 2f;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < cw; x++)
                {
                    // Signed distance of the pixel centre to the rounded rectangle (negative inside).
                    float qx = Math.Abs(x + 0.5f - hx) - (hx - radius);
                    float qy = Math.Abs(y + 0.5f - hy) - (hy - radius);
                    float outside = (float)Math.Sqrt(Math.Max(qx, 0f) * Math.Max(qx, 0f) + Math.Max(qy, 0f) * Math.Max(qy, 0f));
                    float d = outside + Math.Min(Math.Max(qx, qy), 0f) - radius;
                    float cover = Math.Max(0f, Math.Min(1f, 0.5f - d));
                    if (cover >= 1f) continue;
                    int i = y * w + x0 + x;
                    var p = px[i];
                    px[i] = new Color((byte)Math.Round(p.R * cover), (byte)Math.Round(p.G * cover),
                        (byte)Math.Round(p.B * cover), (byte)Math.Round(p.A * cover));
                }
            }
        }

        /// <summary>Rounded card made from a texture this cache owns (it is disposed once the card exists). When the card cannot
        /// be made the source is returned as it was.</summary>
        private static Texture2D RoundedCardOf(Texture2D owned, bool allowStrip)
        {
            if (owned == null) return null;
            var card = CreateRoundedCard(owned, allowStrip);
            if (card == null) return owned;
            owned.Dispose();
            return card;
        }

        /// <summary>
        /// Rounded-card copy of a shared icon (build-mode walls, floors, wallpapers, entity icons), cached per source texture.
        /// The copy belongs to this cache (ClearCatalogIconCache disposes it); the source is never disposed here. When no copy can
        /// be made the source itself is returned.
        /// </summary>
        internal static Texture2D GetRoundedCatalogIcon(Texture2D src)
        {
            if (src == null || src.IsDisposed) return src;
            if (!RoundedSourceIcons.TryGetValue(src, out var card) || card == null || card.IsDisposed)
            {
                card = CreateRoundedCard(src, true) ?? src;
                RoundedSourceIcons[src] = card;
            }
            return card;
        }

        /// <summary>
        /// Rounded-card thumbnail handed to a panel that may dispose it. A copy is private to the caller, so doDispose becomes
        /// true; the source is disposed only if the provider handed over its ownership (doDispose was true), exactly once.
        /// When no copy can be made the source and doDispose are returned unchanged.
        /// </summary>
        internal static Texture2D RoundCatalogThumb(Texture2D src, ref bool doDispose)
        {
            if (src == null || src.IsDisposed) return src;
            var card = CreateRoundedCard(src, true); // a double-width thumbnail (two images) gets one card per image
            if (card == null) return src;
            if (doDispose) src.Dispose();
            doDispose = true;
            return card;
        }

        #endregion

        private static Texture2D TryRenderDgrpThumb(GameObject obj, GraphicsDevice gd)
        {
            var res = obj.Resource;
            DGRP dgrp = null;
            if (obj.OBJ.BaseGraphicID != 0)
            {
                dgrp = res.Get<DGRP>(obj.OBJ.BaseGraphicID);
            }
            if (dgrp == null)
            {
                var dgrps = res.List<DGRP>();
                if (dgrps != null && dgrps.Count > 0)
                {
                    dgrp = dgrps[0];
                }
            }
            if (dgrp?.Images == null || dgrp.Images.Length == 0) return null;

            var image = SelectBestDgrpImage(dgrp);
            if (image?.Sprites == null || image.Sprites.Length == 0) return null;

            var layers = new List<(Texture2D tex, Vector2 offset, bool flip)>();
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;

            foreach (var spr in image.Sprites)
            {
                if (spr == null) continue;
                var tex = SafeGetDgrpSpriteTexture(res, spr, gd);
                if (tex == null || tex.IsDisposed || tex.Width <= 0 || tex.Height <= 0) continue;

                var ox = spr.SpriteOffset.X;
                var oy = spr.SpriteOffset.Y;
                layers.Add((tex, new Vector2(ox, oy), spr.Flip));

                if (ox < minX) minX = ox;
                if (oy < minY) minY = oy;
                if (ox + tex.Width > maxX) maxX = ox + tex.Width;
                if (oy + tex.Height > maxY) maxY = oy + tex.Height;
            }

            if (layers.Count == 0) return null;
            float totalW = Math.Max(1f, maxX - minX);
            float totalH = Math.Max(1f, maxY - minY);

            return RenderLayersToSquareThumb(gd, layers, minX, minY, totalW, totalH);
        }

        private static DGRPImage SelectBestDgrpImage(DGRP dgrp)
        {
            uint[] preferredZooms = { 3, 2, 1 };
            uint[] preferredDirs = { 0x10, 0x04, 0x40, 0x01 };

            foreach (var zoom in preferredZooms)
            {
                foreach (var dir in preferredDirs)
                {
                    foreach (var img in dgrp.Images)
                    {
                        if (img != null && img.Zoom == zoom && img.Direction == dir && img.Sprites != null && img.Sprites.Length > 0)
                            return img;
                    }
                }
                foreach (var img in dgrp.Images)
                {
                    if (img != null && img.Zoom == zoom && img.Sprites != null && img.Sprites.Length > 0)
                        return img;
                }
            }

            foreach (var img in dgrp.Images)
            {
                if (img != null && img.Sprites != null && img.Sprites.Length > 0)
                    return img;
            }
            return null;
        }

        private static Texture2D SafeGetDgrpSpriteTexture(GameObjectResource res, DGRPSprite spr, GraphicsDevice gd)
        {
            try
            {
                var spr2 = res.Get<SPR2>((ushort)spr.SpriteID);
                if (spr2?.Frames != null && spr.SpriteFrameIndex < spr2.Frames.Length)
                {
                    var frame = spr2.Frames[spr.SpriteFrameIndex];
                    if (frame != null && frame.Width > 0 && frame.Height > 0)
                        return frame.GetTexture(gd);
                }
                var spr1 = res.Get<SPR>((ushort)spr.SpriteID);
                if (spr1?.Frames != null && (int)spr.SpriteFrameIndex < spr1.Frames.Count)
                {
                    var frame = spr1.Frames[(int)spr.SpriteFrameIndex];
                    if (frame != null && frame.Width > 0 && frame.Height > 0)
                        return frame.GetTexture(gd);
                }
            }
            catch
            {
                // Ignore corrupt sprite frames and let caller try next fallback.
            }
            return null;
        }

        private static Texture2D TryRenderSpriteFallback(GameObject obj, GraphicsDevice gd)
        {
            var res = obj.Resource;
            var spr2List = res.List<SPR2>();
            if (spr2List != null)
            {
                foreach (var spr2 in spr2List)
                {
                    if (spr2?.Frames == null) continue;
                    foreach (var frame in spr2.Frames)
                    {
                        if (frame != null && frame.Width > 1 && frame.Height > 1)
                        {
                            var tex = frame.GetTexture(gd);
                            if (tex != null && !tex.IsDisposed && tex.Width > 1 && tex.Height > 1)
                                return RenderLayersToSquareThumb(gd, new List<(Texture2D, Vector2, bool)> { (tex, Vector2.Zero, false) }, 0, 0, tex.Width, tex.Height);
                        }
                    }
                }
            }

            var sprList = res.List<SPR>();
            if (sprList != null)
            {
                foreach (var spr1 in sprList)
                {
                    if (spr1?.Frames == null) continue;
                    foreach (var frame in spr1.Frames)
                    {
                        if (frame != null && frame.Width > 1 && frame.Height > 1)
                        {
                            var tex = frame.GetTexture(gd);
                            if (tex != null && !tex.IsDisposed && tex.Width > 1 && tex.Height > 1)
                                return RenderLayersToSquareThumb(gd, new List<(Texture2D, Vector2, bool)> { (tex, Vector2.Zero, false) }, 0, 0, tex.Width, tex.Height);
                        }
                    }
                }
            }
            return null;
        }

        private static Texture2D RenderLayersToSquareThumb(GraphicsDevice gd, List<(Texture2D tex, Vector2 offset, bool flip)> layers, float minX, float minY, float totalW, float totalH)
        {
            var prevTargets = gd.GetRenderTargets();
            RenderTarget2D rt = null;
            try
            {
                rt = new RenderTarget2D(gd, FallbackThumbSize, FallbackThumbSize);
                gd.SetRenderTarget(rt);
                gd.Clear(Color.Transparent);

                float pad = 4f;
                float usable = FallbackThumbSize - pad * 2f;
                float scale = Math.Min(usable / totalW, usable / totalH);
                float drawW = totalW * scale;
                float drawH = totalH * scale;
                float baseX = (FallbackThumbSize - drawW) / 2f;
                float baseY = (FallbackThumbSize - drawH) / 2f;

                using (var sb = new SpriteBatch(gd))
                {
                    sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp, DepthStencilState.None, RasterizerState.CullNone);
                    foreach (var layer in layers)
                    {
                        var pos = new Vector2(
                            baseX + (layer.offset.X - minX) * scale,
                            baseY + (layer.offset.Y - minY) * scale);
                        var effects = layer.flip ? SpriteEffects.FlipHorizontally : SpriteEffects.None;
                        sb.Draw(layer.tex, pos, null, Color.White, 0f, Vector2.Zero, scale, effects, 0f);
                    }
                    sb.End();
                }

                gd.SetRenderTargets(prevTargets);
                var copy = TextureUtils.CopyAccelerated(gd, rt);
                return copy;
            }
            catch
            {
                try { gd.SetRenderTargets(prevTargets); } catch { }
                return null;
            }
            finally
            {
                rt?.Dispose();
            }
        }

        public static Texture2D GetObject(VMEntity obj)
        {
            return GetObject(obj, QueueBigIconSize);
        }

        /// <summary>The icon of an entity: an avatar's head, or for an object the object itself rendered at the given UI size.</summary>
        public static Texture2D GetObject(VMEntity obj, int size)
        {
            return GetObjectCore(obj, size, true);
        }

        /// <summary>
        /// Like GetObject, but never renders a world thumbnail: an object gives its cached render, or else its rounded catalog
        /// card. For callers that run inside the world draw (headlines), where no host may render a thumbnail.
        /// </summary>
        public static Texture2D GetObjectNoRender(VMEntity obj)
        {
            return GetObjectCore(obj, QueueBigIconSize, false);
        }

        private static Texture2D GetObjectCore(VMEntity obj, int size, bool allowRender)
        {
            if (obj == null) return null;
            if (obj is VMAvatar)
            {
                var ava = (VMAvatar)obj;
                var headname = ava.HeadOutfit.Name;
                if (headname == "") headname = ava.BodyOutfit.OftData.TS1TextureID;
                var id = headname +":"+ ava.HeadOutfit.OftData.TS1TextureID;

                Texture2D result = null;
                if (!AvatarHeadCache.TryGetValue(id, out result))
                {
                    result = GenHeadTex(ava);
                    AvatarHeadCache[id] = result;
                }
                return result;
            }
            else if (obj is VMGameObject)
            {
                var objGuid = obj.Object?.OBJ?.GUID ?? 0;
                if (objGuid == 0x000007C4) return Content.Get().CustomUI.Get("df_int_gohere.png").Get(GameFacade.GraphicsDevice);

                // The entity's own world components (its whole multi-tile group), like the query panel preview.
                var live = GetRenderedEntityIcon((VMGameObject)obj, size, allowRender);
                if (live != null) return live;

                var masterGuid = obj.MasterDefinition?.GUID ?? objGuid;
                var rendered = GetRenderedGuidIcon(masterGuid, size, allowRender);
                if (rendered == null && objGuid != 0 && objGuid != masterGuid) rendered = GetRenderedGuidIcon(objGuid, size, allowRender);
                if (rendered != null) return rendered;

                // No world or no sprites: the entity's own icon BMP as a rounded card, cached per (master GUID, size). GetIcon
                // decodes a new texture on every call, so it is only called on a cache miss and the source is disposed once the
                // card exists (RoundedCardOf), instead of caching a card per call keyed by a texture that never repeats.
                int fallbackSide = size * PixelScale;
                if (EntityFallbackIconCache.TryGetValue((masterGuid, fallbackSide), out var entityCard))
                {
                    if (entityCard != null && !entityCard.IsDisposed) return entityCard;
                    EntityFallbackIconCache.Remove((masterGuid, fallbackSide));
                }
                var icon = obj.GetIcon(GameFacade.GraphicsDevice, 0);
                if (icon != null && !icon.IsDisposed)
                {
                    entityCard = RoundedCardOf(icon, true);
                    EntityFallbackIconCache[(masterGuid, fallbackSide)] = entityCard;
                    return entityCard;
                }

                icon = GetFallbackCatalogIcon(masterGuid);
                if (icon == null && objGuid != 0 && objGuid != masterGuid)
                {
                    icon = GetFallbackCatalogIcon(objGuid);
                }
                return icon;
            }
            return null;
        }

        public static Texture2D GenHeadTex(VMAvatar ava)
        {
            var m_Head = new SimAvatar(ava.Avatar); //talk about confusing...
            m_Head.StripAllButHead();


            var HeadCamera = new BasicCamera(GameFacade.GraphicsDevice, new Vector3(0.0f, 7.0f, -17.0f), Vector3.Zero, Vector3.Up);

            var pos2 = m_Head.Skeleton.GetBone("HEAD").AbsolutePosition;
            pos2.Y += 0.1f;
            HeadCamera.Position = new Vector3(0, pos2.Y, 12.5f);
            HeadCamera.FOV = (float)Math.PI / 3f;
            HeadCamera.Target = pos2;
            HeadCamera.ProjectionOrigin = new Vector2(74/2, 74/2);

            var HeadScene = new _3DTargetScene(GameFacade.GraphicsDevice, HeadCamera, new Point(74, 74), (GlobalSettings.Default.AntiAlias > 0) ? 8 : 0);
            HeadScene.ID = "UIPieMenuHead";

            m_Head.Scene = HeadScene;
            m_Head.Scale = new Vector3(1f);

            HeadCamera.Zoom = 13f;

            //rotate camera, similar to pie menu

            double xdir = Math.Atan(50 / 100.0);
            double ydir = Math.Atan(-50 / 100.0);

            Vector3 off = new Vector3(0, 0, 13.5f);
            Matrix mat = Microsoft.Xna.Framework.Matrix.CreateRotationY((float)xdir) * Microsoft.Xna.Framework.Matrix.CreateRotationX((float)ydir);

            HeadCamera.Position = new Vector3(0, pos2.Y, 0) + Vector3.Transform(off, mat);

            if (ava.IsPet)
            {
                HeadCamera.Zoom *= 1.5f;
            }
            //end rotate camera

            HeadScene.Initialize(GameFacade.Scenes);
            HeadScene.Add(m_Head);

            HeadScene.Draw(GameFacade.GraphicsDevice);
            var copy = TextureUtils.CopyAccelerated(GameFacade.GraphicsDevice, HeadScene.Target);
            HeadScene.Dispose();
            return copy;
        }
    }
}

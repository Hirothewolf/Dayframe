using FSO.Common;
using FSO.Common.Utils;
using FSO.LotView.Components;
using FSO.LotView.Model;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace FSO.LotView
{
    public class BlueprintChanges
    {
        public bool Subworld = false;
        public TimedDynamicStaticLayers Layers = new TimedDynamicStaticLayers(3);

        public HashSet<ObjectComponent> DynamicObjects => Layers.DynamicObjects;
        public HashSet<ObjectComponent> StaticObjects => Layers.StaticObjects;

        public HashSet<ObjectComponent> ObjectMoved = new HashSet<ObjectComponent>();
        public Dictionary<short, bool> RoomLightInvalid = new Dictionary<short, bool>();

        public object FloorChanges;
        public object WallChanges;
        public BlueprintGlobalChanges Dirty;
        public int TicksSinceLight;
        public int LastSubLightUpdate = -1;

        public ScrollBuffer StaticSurface; //copied in from parent - reference is for checking pxOffset

        private bool ObjectSetDirty;
        public bool StaticSurfaceDirty;
        public bool StaticObjectDirty;

        public bool DrawImmediate;

        public bool Arch2D;

        private Blueprint Blueprint;

        public BlueprintChanges(Blueprint blueprint)
        {
            Blueprint = blueprint;
        }

        public double LastTimeOfDay = -99999;
        private Color LastOutsideRoomColor = Color.Transparent;
        private static readonly byte[] LinearToSrgbByteLut = BuildLinearToSrgbByteLut();
        private Color[] RoomColorsSrgb;

        /// <summary>Invalidates cached outdoors and sRGB ambient light arrays so the next PreDraw re-uploads textures.</summary>
        public void ResetAmbientLightCache()
        {
            LastOutsideRoomColor = Color.Transparent;
            RoomColorsSrgb = null;
        }

        private static byte[] BuildLinearToSrgbByteLut()
        {
            var lut = new byte[256];
            for (int i = 0; i < 256; i++)
            {
                double s = Math.Pow(i / 255.0, 1.0 / 2.2) * 255.0;
                lut[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(s)));
            }
            return lut;
        }

        public void PreDraw(GraphicsDevice gd, WorldState state)
        {
            DrawImmediate = state.ForceImmediate;
            if (state.CameraMode < CameraRenderMode._3D)
            {
                state.CameraMode = (state.Cameras.Safe2D) ? CameraRenderMode._2D : CameraRenderMode._2DRotate;
            }
            if (state.CameraMode > CameraRenderMode._2D) DrawImmediate = true;

            if (Math.Abs(Blueprint.OutsideTime - LastTimeOfDay) > 0.005f)
            {
                Dirty |= BlueprintGlobalChanges.OUTDOORS_LIGHTING_CHANGED;
                LastTimeOfDay = Blueprint.OutsideTime;
            }

            if ((Dirty & BlueprintGlobalChanges.ALL) > 0)
            {
                LotViewDebugHooks.RecordDirtyFlags((int)Dirty);
                if ((Dirty & BlueprintGlobalChanges.VIEW_CHANGE_2D) > 0)
                {
                    StaticSurfaceDirty = true;
                    Dirty |= BlueprintGlobalChanges.WALL_CHANGED;
                    Dirty |= BlueprintGlobalChanges.FLOOR_CHANGED;
                    if ((Dirty & BlueprintGlobalChanges.ROTATE) > 0)
                    {
                        foreach (var obj in Blueprint.Objects) obj.UpdateDrawOrder(state);
                    }
                }
                if ((Dirty & BlueprintGlobalChanges.SCROLL) > 0)
                {
                    // SPEC-BETA2 (FIX-B): during an active one-finger pan (state.SuppressStaticRebuild) the
                    // drag must not rebuild the static surface mid-gesture — drawing keeps using the current
                    // StaticSurface (the ScrollBuffer padding covers the gesture) and the touch layer requests
                    // exactly one rebuild when the drag ends, via WorldState.RequestStaticRebuildOnRelease.
                    // SPEC-BETA2 (FIX-B ajuste, "piso quebra"): the deferral is LIMITED to the padded range —
                    // once the pan leaves ContainsViewport the scroll buffer can no longer supply the floor
                    // (the lot showed a hole past ~BUFFER_PADDING px of drag), so the out-of-range scroll
                    // dirties the surface exactly once even while suppressed, and WorldStatic.PreDraw lets
                    // that single rebuild through. Short/in-range pans keep the original defer-once-on-release
                    // behavior.
                    var pxOffset = -state.WorldSpace.GetScreenOffset();
                    if (StaticSurface == null || !StaticSurface.ContainsViewport(pxOffset, state))
                    {
                        StaticSurfaceDirty = true;
                    }
                }
                if ((Dirty & BlueprintGlobalChanges.PRECISE_ZOOM) > 0)
                {
                    DrawImmediate = true;
                }

                if ((Dirty & BlueprintGlobalChanges.LIGHTING_UNIMPORTANT) > 0)
                {
                    StaticSurfaceDirty = true;
                }

                if ((Dirty & BlueprintGlobalChanges.LIGHTING_ANY) > 0 && !LotViewDebugHooks.DisableLighting)
                {
                    LotViewDebugHooks.LightUpdates++;
                    Blueprint.GenerateRoomLights();
                    state.OutsideColor = Blueprint.RoomColors[1];
                    bool onlyOutdoors = (Dirty & BlueprintGlobalChanges.LIGHTING_ANY) == BlueprintGlobalChanges.OUTDOORS_LIGHTING_CHANGED
                        && (Dirty & BlueprintGlobalChanges.ROOM_CHANGED) == 0
                        && LastSubLightUpdate != -1;
                    bool outsideColorChanged = Blueprint.RoomColors[1] != LastOutsideRoomColor;

                    if (!onlyOutdoors || outsideColorChanged)
                    {
                        LastOutsideRoomColor = Blueprint.RoomColors[1];
                        state.OutsidePx.SetData(new Color[] { new Color(Blueprint.OutsideColor, (Blueprint.OutsideColor.R + Blueprint.OutsideColor.G + Blueprint.OutsideColor.B) / (255 * 3f)) });
                        if (state.AmbientLight != null)
                        {
                            state.AmbientLight.SetData(Blueprint.RoomColors);
                        }
                        if (FSOEnvironment.SoftwareDepth && state.AmbientLightSRGB != null)
                        {
                            var src = Blueprint.RoomColors;
                            if (RoomColorsSrgb == null || RoomColorsSrgb.Length != src.Length)
                            {
                                RoomColorsSrgb = new Color[src.Length];
                                for (int i = 0; i < src.Length; i++)
                                {
                                    var c = src[i];
                                    RoomColorsSrgb[i] = new Color(LinearToSrgbByteLut[c.R], LinearToSrgbByteLut[c.G], LinearToSrgbByteLut[c.B], c.A);
                                }
                            }
                            else
                            {
                                int count = Math.Min(Blueprint.Light.Length, src.Length);
                                for (int i = 0; i < count; i++)
                                {
                                    var c = src[i];
                                    RoomColorsSrgb[i] = new Color(LinearToSrgbByteLut[c.R], LinearToSrgbByteLut[c.G], LinearToSrgbByteLut[c.B], c.A);
                                }
                                if (src.Length > 65535)
                                {
                                    var c = src[65535];
                                    RoomColorsSrgb[65535] = new Color(LinearToSrgbByteLut[c.R], LinearToSrgbByteLut[c.G], LinearToSrgbByteLut[c.B], c.A);
                                }
                            }
                            state.AmbientLightSRGB.SetData(RoomColorsSrgb);
                        }
                        if ((Dirty & BlueprintGlobalChanges.ROOM_CHANGED) == 0)
                        {
                            if ((Dirty & BlueprintGlobalChanges.LIGHTING_CHANGED) > 0 && state.Light != null)
                            {
                                foreach (var room in RoomLightInvalid)
                                {
                                    state.Light?.InvalidateRoom((ushort)room.Key, room.Value);
                                }

                                RoomLightInvalid.Clear();
                            }
                            if ((Dirty & BlueprintGlobalChanges.OUTDOORS_LIGHTING_CHANGED) > 0)
                            {
                                state.Light?.InvalidateOutdoors();

                                if (Blueprint.SubWorlds.Count > 0)
                                {
                                    Blueprint.SubWorlds[LastSubLightUpdate].RefreshLighting();
                                    LastSubLightUpdate = (LastSubLightUpdate + 1) % Blueprint.SubWorlds.Count;
                                }
                            }
                        }

                        if (LastSubLightUpdate == -1)
                        {
                            foreach (var sub in Blueprint.SubWorlds) sub.RefreshLighting();
                            LastSubLightUpdate = 0;
                        }

                        TicksSinceLight = 0;
                        StaticSurfaceDirty = true;
                    }
                }

                var wallFlags = (Dirty & (BlueprintGlobalChanges.WALL_CHANGED | BlueprintGlobalChanges.WALL_CUT_CHANGED));
                if (wallFlags > 0)
                {
                    LotViewDebugHooks.WallRecaches++;
                    state.Platform.RecacheWalls(gd, state, wallFlags == BlueprintGlobalChanges.WALL_CUT_CHANGED);
                    StaticSurfaceDirty = true;
                }

                if ((Dirty & BlueprintGlobalChanges.ROOF_STYLE_CHANGED) > 0)
                {
                    Blueprint.RoofComp.StyleDirty = true;
                }

                if ((Dirty & BlueprintGlobalChanges.ARCH_CHANGED) > 0)
                {
                    if ((Dirty & BlueprintGlobalChanges.FLOOR_CHANGED) > 0)
                    {
                        LotViewDebugHooks.FloorResets++;
                        Blueprint.FloorGeom.FullReset(gd, state.BuildMode > 1);
                    }
                    if ((Dirty & BlueprintGlobalChanges.ROOM_CHANGED) > 0)
                    {
                        for (sbyte i = 0; i < Blueprint.RoomMap.Length; i++)
                        {
                            state.Rooms.SetRoomMap(i, Blueprint.RoomMap[i]);
                        }
                        if (state.Light != null)
                        {
                            state.Light.InvalidateAll();
                        }
                        Blueprint.Indoors = null;
                        Blueprint.RoofComp.ShapeDirty = true;
                    }

                    StaticSurfaceDirty = true;
                }

                if ((Dirty & (BlueprintGlobalChanges.OPENGL_SECOND_DRAW)) > 0)
                {
                    StaticSurfaceDirty = true;
                }
            }
            Dirty = 0;

            if (!LotViewDebugHooks.DisableShadows && !LotViewDebugHooks.DisableLighting
                && state.Light?.ParseInvalidated((sbyte)(state.Level + ((state.DrawRoofs) ? 1 : 0)), state) == true)
            {
                Dirty |= BlueprintGlobalChanges.LIGHTING_UNIMPORTANT;
            }

            foreach (var obj in ObjectMoved)
            {
                if (obj.Dead) continue;
                obj.UpdateDrawOrder(state);
                Layers.EnsureDynamic(obj);
            }
            StaticObjectDirty = ObjectSetDirty;
            ObjectSetDirty = false;
            if (StaticObjectDirty) StaticSurfaceDirty = true;
            ObjectMoved.Clear();

            if (Layers.Update())
            {
                StaticSurfaceDirty = true;
            }
        }

        public void LightChange(short roomID, bool important)
        {
            Dirty |= BlueprintGlobalChanges.LIGHTING_CHANGED;
            if (!RoomLightInvalid.TryGetValue(roomID, out var existingImportant) || (!existingImportant && important))
            {
                RoomLightInvalid[roomID] = important;
            }
        }

        public void RegisterObject(ObjectComponent item)
        {
            ObjectSetDirty = true;
            Layers.RegisterObject(item);
        }

        public void UnregisterObject(ObjectComponent item)
        {
            ObjectSetDirty = true;
            Layers.UnregisterObject(item);
        }

        public void RegisterObjectChange(ObjectComponent item)
        {
            ObjectMoved.Add(item);
        }

        public void SetFlag(BlueprintGlobalChanges flag)
        {
            Dirty |= flag;
        }

        public void Preload(GraphicsDevice gd, WorldState state)
        {
            if ((Dirty & BlueprintGlobalChanges.FLOOR_CHANGED) > 0)
            {
                Blueprint.FloorGeom.FullReset(gd, state.BuildMode > 1);
                Dirty &= ~BlueprintGlobalChanges.FLOOR_CHANGED;
            }

            if ((Dirty & BlueprintGlobalChanges.WALL_CHANGED) > 0)
            {
                state.Platform.RecacheWalls(gd, state, false);
                StaticSurfaceDirty = true;
                Dirty &= ~BlueprintGlobalChanges.WALL_CHANGED;
            }
        }
    }

    [Flags]
    public enum BlueprintGlobalChanges : int
    {
        SCROLL = 1,
        ROTATE = 1 << 1,
        ZOOM = 1 << 2,
        PRECISE_ZOOM = 1 << 3,
        LEVEL_CHANGED = 1 << 4,
        LIGHTING_CHANGED = 1 << 5,
        OUTDOORS_LIGHTING_CHANGED = 1 << 6,
        ROOF_STYLE_CHANGED = 1 << 7,
        OPENGL_SECOND_DRAW = 1 << 8,
        FLOOR_CHANGED = 1 << 9,
        WALL_CHANGED = 1 << 10,
        WALL_CUT_CHANGED = 1 << 11,
        ROOM_CHANGED = 1 << 12,
        LIGHTING_UNIMPORTANT = 1 << 13,

        VIEW_CHANGE_2D = ROTATE | ZOOM | LEVEL_CHANGED,
        ARCH_CHANGED = WALL_CHANGED | FLOOR_CHANGED | ROOM_CHANGED,
        LIGHTING_ANY = LIGHTING_CHANGED | OUTDOORS_LIGHTING_CHANGED,
        ALL = 0x0FFF
    }
}

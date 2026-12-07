#if DEBUG
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.LotView;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Entities;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.DebugBridge;

internal sealed class DebugActionDispatcher(
    DebugUiInspector uiInspector,
    Func<bool?, bool?, int?, (bool Vsync, bool FixedTimeStep, double TargetElapsedMs)>? applyLoopSettings = null,
    Action<World?, GraphicsDevice>? onResScaleChanged = null)
{
    private const int SyntheticTouchId = 9999;

    private static readonly MethodInfo? ButtonMouseEventMethod =
        typeof(UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly FieldInfo? ButtonClickField =
        typeof(UIButton).GetField("OnButtonClick", BindingFlags.Instance | BindingFlags.NonPublic);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false
    };

    private bool syntheticGestureActive;

    public bool IsGestureActive => syntheticGestureActive;

    public void Tick()
    {
        // Reserved for future multi-frame polling if needed; gestures self-schedule via GameThread.NextUpdate.
    }

    public void ResetInputLock()
    {
        syntheticGestureActive = false;
        FSO.Common.Rendering.Framework.GameScreen.IgnoreDeviceInput = false;
    }

    public (int Status, string Json) Execute(byte[] body, GraphicsDevice? gd)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return Error(400, "JSON payload must be an object.");

        if (!root.TryGetProperty("action", out var actionProp) || actionProp.ValueKind != JsonValueKind.String)
            return Error(400, "Missing string 'action' property.");

        string action = actionProp.GetString()!.Trim().ToLowerInvariant();
        return action switch
        {
            "tap" => HandleTap(root),
            "drag" => HandleDrag(root),
            "click_ui" => HandleClickUi(root),
            "load_lot" => HandleLoadLot(root),
            "return_neighborhood" => HandleReturnNeighborhood(root),
            "set_mode" => HandleSetMode(root),
            "set_speed" => HandleSetSpeed(root),
            "set_zoom" => HandleSetZoom(root),
            "set_debug" => HandleSetDebug(root, gd),
            "pick" => HandlePick(root, gd),
            "list_objects" => HandleListObjects(root, gd),
            "res_scale" => HandleResScale(root, gd),
            "toggle_pass" => HandleTogglePass(root),
            "toggle_vsync" => HandleToggleVsync(root),
            "gc_collect" => HandleGcCollect(),
            _ => Error(400, $"Unknown action '{action}'.")
        };
    }

    private (int, string) HandleTap(JsonElement root)
    {
        if (!TryGetFloat(root, "x", out float rx) || !TryGetFloat(root, "y", out float ry))
            return Error(400, "tap requires numeric 'x' and 'y'.");

        string coords = GetString(root, "coords") ?? "physical";
        int holdFrames = Math.Clamp(GetInt(root, "holdFrames", 3), 2, 30);
        var (px, py) = ToPhysicalPoint(rx, ry, coords);

        ScheduleSyntheticTap(px, py, holdFrames);
        return Ok(new { ok = true, action = "tap", physicalX = px, physicalY = py, holdFrames, scheduled = true });
    }

    private (int, string) HandleDrag(JsonElement root)
    {
        if (!TryGetFloat(root, "x1", out float x1)
            || !TryGetFloat(root, "y1", out float y1)
            || !TryGetFloat(root, "x2", out float x2)
            || !TryGetFloat(root, "y2", out float y2))
        {
            return Error(400, "drag requires numeric 'x1', 'y1', 'x2', 'y2'.");
        }

        string coords = GetString(root, "coords") ?? "physical";
        int steps = Math.Clamp(GetInt(root, "steps", 8), 2, 60);
        var (px1, py1) = ToPhysicalPoint(x1, y1, coords);
        var (px2, py2) = ToPhysicalPoint(x2, y2, coords);

        ScheduleSyntheticDrag(px1, py1, px2, py2, steps);
        return Ok(new { ok = true, action = "drag", start = new { x = px1, y = py1 }, end = new { x = px2, y = py2 }, steps, scheduled = true });
    }

    private (int, string) HandleClickUi(JsonElement root)
    {
        string? id = GetString(root, "id");
        string? path = GetString(root, "path");
        string? text = GetString(root, "text");
        if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(text))
            return Error(400, "click_ui requires at least one of 'id', 'path', or 'text'.");

        int index = Math.Max(0, GetInt(root, "index", 0));
        string mode = (GetString(root, "mode") ?? "invoke").Trim().ToLowerInvariant();

        var matches = uiInspector.CollectElements().Where(e =>
        {
            if (!e.EffectiveVisible) return false;
            if (!string.IsNullOrWhiteSpace(id) && !string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(path) && !e.Path.Contains(path, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(text)
                && !e.Text.Contains(text, StringComparison.OrdinalIgnoreCase)
                && !e.Tooltip.Contains(text, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
        }).ToList();

        if (matches.Count == 0)
            return Error(404, "No visible UI element matched click_ui filter.");

        if (index >= matches.Count)
            return Error(400, $"Match index {index} out of range ({matches.Count} matches).");

        var target = matches[index];
        if (target.Element is UIButton btn && mode != "tap")
        {
            if (ButtonMouseEventMethod != null)
            {
                GameThread.NextUpdate(state =>
                {
                    ButtonMouseEventMethod.Invoke(btn, [UIMouseEventType.MouseDown, state]);
                    ButtonMouseEventMethod.Invoke(btn, [UIMouseEventType.MouseUp, state]);
                });
                return Ok(new
                {
                    ok = true,
                    action = "click_ui",
                    dispatch = "UIButton.OnMouseEvent",
                    matched = new { target.Id, target.Path, target.Type, target.Text, target.PhysicalRect }
                });
            }

            if (ButtonClickField?.GetValue(btn) is ButtonClickDelegate del)
            {
                GameThread.NextUpdate(_ => del(btn));
                return Ok(new
                {
                    ok = true,
                    action = "click_ui",
                    dispatch = "UIButton.OnButtonClick",
                    matched = new { target.Id, target.Path, target.Type, target.Text, target.PhysicalRect }
                });
            }
        }

        int cx = target.PhysicalRect.X + Math.Max(1, target.PhysicalRect.W) / 2;
        int cy = target.PhysicalRect.Y + Math.Max(1, target.PhysicalRect.H) / 2;
        ScheduleSyntheticTap(cx, cy, holdFrames: 3);
        return Ok(new
        {
            ok = true,
            action = "click_ui",
            dispatch = "synthetic_tap",
            physicalX = cx,
            physicalY = cy,
            matched = new { target.Id, target.Path, target.Type, target.Text, target.PhysicalRect }
        });
    }

    private static (int, string) HandleLoadLot(JsonElement root)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1)
            return Error(400, "Active screen is not TS1GameScreen.");

        if (!TryGetInt(root, "lotId", out int lotId) || lotId <= 0 || lotId > short.MaxValue)
            return Error(400, "load_lot requires positive short 'lotId'.");

        if (ts1.vm != null)
            return Error(400, "A lot is already loaded; call return_neighborhood first.");

        short lot = (short)lotId;
        var switcher = ts1.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault();
        GameThread.NextUpdate(_ => ts1.PlayHouse(lot, switcher));
        return Ok(new { ok = true, action = "load_lot", lotId = lot, scheduled = true });
    }

    private static (int, string) HandleReturnNeighborhood(JsonElement root)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1)
            return Error(400, "Active screen is not TS1GameScreen.");

        if (ts1.vm == null)
            return Error(400, "Already in neighborhood view.");

        string? confirm = GetString(root, "confirm")?.Trim().ToLowerInvariant();
        GameThread.NextUpdate(state =>
        {
            ts1.ReturnToNeighbourhood();
            if (confirm is "yes" or "no")
            {
                var alert = ts1.GetChildren().OfType<UIMobileAlert>().LastOrDefault();
                var key = confirm == "yes" ? UIAlertButtonType.Yes : UIAlertButtonType.No;
                if (alert != null && alert.ButtonMap.TryGetValue(key, out var btn))
                {
                    if (ButtonMouseEventMethod != null)
                    {
                        ButtonMouseEventMethod.Invoke(btn, [UIMouseEventType.MouseDown, state]);
                        ButtonMouseEventMethod.Invoke(btn, [UIMouseEventType.MouseUp, state]);
                    }
                    else if (ButtonClickField?.GetValue(btn) is ButtonClickDelegate del)
                    {
                        del(btn);
                    }
                }
            }
        });

        return Ok(new { ok = true, action = "return_neighborhood", confirm = confirm ?? "prompt", scheduled = true });
    }

    private static (int, string) HandleSetMode(JsonElement root)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1)
            return Error(400, "Active screen is not TS1GameScreen.");
        var mainPanel = ts1.Frontend?.MainPanel;
        if (mainPanel == null)
            return Error(400, "Frontend MainPanel is not available (likely not in a lot).");

        string? rawMode = GetString(root, "mode")?.Trim().ToLowerInvariant();
        if (!TryParseMainMode(rawMode, out var panelMode))
            return Error(400, "set_mode requires 'mode': live | buy | build | options.");

        bool? open = root.TryGetProperty("open", out var openProp) && openProp.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? openProp.GetBoolean()
            : null;

        mainPanel.SetMode(panelMode);
        if (open == true && !mainPanel.PanelActive) mainPanel.Open();
        else if (open == false && mainPanel.PanelActive) mainPanel.Close();

        return Ok(new { ok = true, action = "set_mode", mode = mainPanel.Mode.ToString(), open = mainPanel.PanelActive });
    }

    private static (int, string) HandleSetSpeed(JsonElement root)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1)
            return Error(400, "Active screen is not TS1GameScreen.");
        if (ts1.vm == null)
            return Error(400, "Cannot set speed outside a loaded lot.");

        if (!TryGetInt(root, "speed", out int speed) || speed < 0 || speed > 3)
            return Error(400, "set_speed requires integer 'speed' in 0..3.");

        ts1.ChangeSpeedTo(speed);
        return Ok(new { ok = true, action = "set_speed", speed = ts1.vm.SpeedMultiplier });
    }

    private static (int, string) HandleSetZoom(JsonElement root)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1)
            return Error(400, "Active screen is not TS1GameScreen.");
        if (ts1.vm == null || ts1.LotControl == null)
            return Error(400, "Cannot set zoom outside a loaded lot.");

        int zoomLevel;
        if (root.TryGetProperty("zoom", out var zp))
        {
            if (zp.ValueKind == JsonValueKind.Number && zp.TryGetInt32(out int num))
            {
                zoomLevel = Math.Clamp(num, 1, 3);
            }
            else if (zp.ValueKind == JsonValueKind.String)
            {
                zoomLevel = zp.GetString()!.Trim().ToLowerInvariant() switch
                {
                    "far" => 1,
                    "medium" or "med" => 2,
                    "near" => 3,
                    _ => -1
                };
            }
            else zoomLevel = -1;
        }
        else zoomLevel = -1;

        if (zoomLevel < 1)
            return Error(400, "set_zoom requires 'zoom': near|medium|far or 1|2|3.");

        ts1.ZoomLevel = zoomLevel;
        float targetZoom = zoomLevel switch { 1 => 0.25f, 2 => 0.5f, _ => 1.0f };
        ts1.LotControl.TargetZoom = targetZoom;

        return Ok(new
        {
            ok = true,
            action = "set_zoom",
            zoomLevel = ts1.ZoomLevel,
            targetZoom = Math.Round(ts1.LotControl.TargetZoom, 2),
            worldZoom = ts1.LotControl.World?.State?.Zoom.ToString()
        });
    }

    private static (int, string) HandleSetDebug(JsonElement root, GraphicsDevice? gd)
    {
        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        var applied = new Dictionary<string, object?>();

        if (root.TryGetProperty("overlay", out var overlayProp) && overlayProp.ValueKind == JsonValueKind.String)
        {
            if (ts1?.DebugOverlay == null)
                return Error(400, "DebugOverlay is only available on TS1GameScreen.");

            if (!Enum.TryParse<DebugOverlayMode>(overlayProp.GetString(), ignoreCase: true, out var mode))
                return Error(400, "overlay must be Off, Compact, or Full.");

            ts1.DebugOverlay.SetMode(mode);
            applied["overlay"] = ts1.DebugOverlay.Mode.ToString();
        }

        if (TryGetFloat(root, "dpiScale", out float dpiScale))
        {
            FSOEnvironment.DPIScaleFactor = Math.Clamp(dpiScale, 0.5f, 4.0f);
            GameFacade.Screens?.CurrentUIScreen?.GameResized();
            applied["dpiScale"] = Math.Round(FSOEnvironment.DPIScaleFactor, 3);
        }

        if (TryGetInt(root, "mobileUiScale", out int mobileUiScale))
        {
            if (ts1 == null)
                return Error(400, "mobileUiScale requires TS1GameScreen.");
            if (Array.IndexOf(TS1GameScreen.MobileUIScales, mobileUiScale) < 0)
                return Error(400, $"mobileUiScale must be one of: {string.Join(", ", TS1GameScreen.MobileUIScales)}.");
            ts1.ApplyMobileUIScale(mobileUiScale);
            applied["mobileUiScale"] = GlobalSettings.Default.MobileUIScale;
        }

        if (TryGetInt(root, "lightingMode", out int lightingMode))
        {
            int clamped = lightingMode > 0 ? 1 : 0;
            GlobalSettings.Default.LightingMode = clamped;
            WorldConfig.Current.LightingMode = clamped;
            if (gd != null)
            {
                var world = ts1?.LotControl?.World ?? ts1?.vm?.Context?.World;
                world?.ChangedWorldConfig(gd);
            }
            applied["lightingMode"] = WorldConfig.Current.LightingMode;
        }

        if (TryGetInt(root, "targetFps", out int targetFps))
        {
            if (ts1 == null)
                return Error(400, "targetFps requires TS1GameScreen.");
            if (Array.IndexOf(TS1GameScreen.FrameRates, targetFps) < 0)
                return Error(400, $"targetFps must be one of: {string.Join(", ", TS1GameScreen.FrameRates)}.");
            ts1.ApplyFrameRate(targetFps);
            applied["targetFps"] = GlobalSettings.Default.TargetRefreshRate;
        }

        if (applied.Count == 0)
            return Error(400, "set_debug received no recognized flags.");

        return Ok(new { ok = true, action = "set_debug", applied });
    }

    private static (int, string) HandlePick(JsonElement root, GraphicsDevice? gd)
    {
        if (gd == null)
            return Error(503, "GraphicsDevice is not ready.");
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1 || ts1.vm == null)
            return Error(400, "pick requires TS1GameScreen with an active VM.");
        var world = ts1.LotControl?.World ?? ts1.vm.Context?.World;
        if (world == null)
            return Error(400, "World is not available.");

        if (!TryGetFloat(root, "x", out float rx) || !TryGetFloat(root, "y", out float ry))
            return Error(400, "pick requires numeric 'x' and 'y'.");

        string coords = GetString(root, "coords") ?? "physical";
        var (px, py) = ToPhysicalPoint(rx, ry, coords);

        // UILotControlTouchHelper.ComputeShowPiePoint passes physical pixels adjusted by World.BackbufferScale around screen center.
        var pp = gd.PresentationParameters;
        float midX = pp.BackBufferWidth * 0.5f;
        float midY = pp.BackBufferHeight * 0.5f;
        float bbs = Math.Abs(world.BackbufferScale) > 0.0001f ? world.BackbufferScale : 1f;
        int worldX = (int)Math.Round((px - midX) / bbs + midX);
        int worldY = (int)Math.Round((py - midY) / bbs + midY);

        short objectId = world.GetObjectIDAtScreenPos(worldX, worldY, gd);
        var tile = world.EstTileAtPosWithScroll(new Vector2(worldX, worldY));
        var entity = objectId > 0 ? ts1.vm.GetObjectById(objectId) : null;

        return Ok(new
        {
            ok = true,
            action = "pick",
            physicalX = px,
            physicalY = py,
            worldX,
            worldY,
            objectId,
            objectName = entity?.ToString(),
            guid = entity?.Object?.OBJ?.GUID is uint g ? $"0x{g:X8}" : null,
            tileX = Math.Round(tile.X, 2),
            tileY = Math.Round(tile.Y, 2)
        });
    }

    private static (int, string) HandleListObjects(JsonElement root, GraphicsDevice? gd)
    {
        if (GameFacade.Screens?.CurrentUIScreen is not TS1GameScreen ts1 || ts1.vm == null)
            return Error(400, "list_objects requires TS1GameScreen with an active VM.");
        var world = ts1.LotControl?.World ?? ts1.vm.Context?.World;
        if (world == null)
            return Error(400, "World is not available.");

        string? q = GetString(root, "q");
        int limit = Math.Clamp(GetInt(root, "limit", 60), 1, 300);
        bool onScreenOnly = root.TryGetProperty("onScreenOnly", out var oso) && oso.ValueKind == JsonValueKind.True;

        var ws = world.State.WorldSpace;
        int bbW = gd?.PresentationParameters?.BackBufferWidth ?? GameFacade.GraphicsDevice?.PresentationParameters?.BackBufferWidth ?? 0;
        int bbH = gd?.PresentationParameters?.BackBufferHeight ?? GameFacade.GraphicsDevice?.PresentationParameters?.BackBufferHeight ?? 0;
        float bbs = Math.Abs(world.BackbufferScale) > 0.0001f ? world.BackbufferScale : 1f;

        var offset = ws.GetPointScreenOffset();
        var items = new List<object>();
        var seenGroups = new HashSet<VMMultitileGroup>();

        foreach (var ent in ts1.vm.Entities)
        {
            if (ent == null || ent.Dead || ent.Position == LotTilePos.OUT_OF_WORLD)
                continue;

            var leader = ent.MultitileGroup?.GetInteractionGroupLeader(ent) ?? ent;
            if (leader.MultitileGroup != null && !seenGroups.Add(leader.MultitileGroup))
                continue;

            string name = leader.ToString() ?? "";
            if (!string.IsNullOrWhiteSpace(q) && !name.Contains(q, StringComparison.OrdinalIgnoreCase))
                continue;

            var vp = leader.VisualPosition;
            // Lift slightly above tile base (~1.1 world levels = half torso/counter height) so picking hits the sprite body.
            var screenPt = ws.GetScreenFromTile(new Vector3(vp.X + 0.5f, vp.Y + 0.5f, vp.Z + 1.1f)) + offset;
            int px = (int)Math.Round((screenPt.X - ws.WorldPxWidth * 0.5f) * bbs + bbW * 0.5f);
            int py = (int)Math.Round((screenPt.Y - ws.WorldPxHeight * 0.5f) * bbs + bbH * 0.5f);
            bool onScreen = bbW > 0 && bbH > 0 && px >= 8 && px < bbW - 8 && py >= 8 && py < bbH - 8;

            if (onScreenOnly && !onScreen)
                continue;

            items.Add(new
            {
                id = leader.ObjectID,
                name,
                guid = leader.Object?.OBJ?.GUID is uint g ? $"0x{g:X8}" : null,
                isAvatar = leader is VMAvatar,
                tileX = Math.Round(vp.X, 2),
                tileY = Math.Round(vp.Y, 2),
                level = leader.Position.Level,
                physicalX = px,
                physicalY = py,
                onScreen
            });

            if (items.Count >= limit)
                break;
        }

        return Ok(new
        {
            ok = true,
            action = "list_objects",
            count = items.Count,
            backbuffer = new { w = bbW, h = bbH },
            objects = items
        });
    }

    private (int, string) HandleResScale(JsonElement root, GraphicsDevice? gd)
    {
        if (gd == null)
            return Error(503, "GraphicsDevice is not ready.");
        if (!TryGetFloat(root, "scale", out float scale))
            return Error(400, "res_scale requires numeric 'scale' (0.25..1.0).");

        float clamped = Math.Clamp(scale, 0.25f, 1.0f);
        PPXDepthEngine.RenderScale = clamped;

        var ts1 = GameFacade.Screens?.CurrentUIScreen as TS1GameScreen;
        var world = ts1?.LotControl?.World
            ?? ts1?.vm?.Context?.World
            ?? GameFacade.Scenes?.Scenes.OfType<World>().FirstOrDefault();

        if (world != null)
        {
            world.GameResized();
            onResScaleChanged?.Invoke(world, gd);
        }
        else
        {
            PPXDepthEngine.InitScreenTargets();
            onResScaleChanged?.Invoke(null, gd);
        }

        var bb = PPXDepthEngine.GetBackbuffer();
        return Ok(new
        {
            ok = true,
            action = "res_scale",
            renderScale = Math.Round(PPXDepthEngine.RenderScale, 3),
            backbuffer = bb != null ? new { width = bb.Width, height = bb.Height } : null
        });
    }

    private static (int, string) HandleTogglePass(JsonElement root)
    {
        string? pass = GetString(root, "pass")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(pass))
            return Error(400, "toggle_pass requires 'pass' string.");

        bool? enabled = root.TryGetProperty("enabled", out var ep) && ep.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? ep.GetBoolean()
            : null;

        bool Toggle(ref bool disabledFlag)
        {
            if (enabled.HasValue)
                disabledFlag = !enabled.Value;
            else
                disabledFlag = !disabledFlag;
            return !disabledFlag;
        }

        switch (pass)
        {
            case "reset":
                LotViewDebugHooks.ResetToggles();
                break;
            case "lighting":
                Toggle(ref LotViewDebugHooks.DisableLighting);
                break;
            case "shadows":
                Toggle(ref LotViewDebugHooks.DisableShadows);
                break;
            case "heads3d":
                Toggle(ref LotViewDebugHooks.Disable3DHeads);
                break;
            case "static":
                Toggle(ref LotViewDebugHooks.DisableStaticLayer);
                break;
            case "dynamic":
                Toggle(ref LotViewDebugHooks.DisableDynamicObjects);
                break;
            case "avatars":
                Toggle(ref LotViewDebugHooks.DisableAvatars);
                break;
            case "architecture":
                Toggle(ref LotViewDebugHooks.DisableArchitecture);
                break;
            case "world_backbuffer":
                Toggle(ref LotViewDebugHooks.DisableWorldBackbuffer);
                break;
            case "software_depth_pass":
                Toggle(ref LotViewDebugHooks.DisableSoftwareDepthPass);
                break;
            default:
                return Error(400, $"Unknown pass '{pass}'. Supported: lighting, shadows, heads3d, static, dynamic, avatars, architecture, world_backbuffer, software_depth_pass, reset.");
        }

        return Ok(new
        {
            ok = true,
            action = "toggle_pass",
            toggles = new
            {
                lightingDisabled = LotViewDebugHooks.DisableLighting,
                shadowsDisabled = LotViewDebugHooks.DisableShadows,
                heads3dDisabled = LotViewDebugHooks.Disable3DHeads,
                staticDisabled = LotViewDebugHooks.DisableStaticLayer,
                dynamicDisabled = LotViewDebugHooks.DisableDynamicObjects,
                avatarsDisabled = LotViewDebugHooks.DisableAvatars,
                architectureDisabled = LotViewDebugHooks.DisableArchitecture,
                worldBackbufferDisabled = LotViewDebugHooks.DisableWorldBackbuffer,
                softwareDepthPassDisabled = LotViewDebugHooks.DisableSoftwareDepthPass
            }
        });
    }

    private (int, string) HandleToggleVsync(JsonElement root)
    {
        if (applyLoopSettings == null)
            return Error(501, "Host loop settings callback is not configured.");

        bool? vsync = root.TryGetProperty("vsync", out var vp) && vp.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? vp.GetBoolean()
            : null;
        bool? fixedTimeStep = root.TryGetProperty("fixedTimeStep", out var fp) && fp.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? fp.GetBoolean()
            : null;
        int? targetFps = TryGetInt(root, "targetFps", out int fps) ? fps : null;

        var res = applyLoopSettings(vsync, fixedTimeStep, targetFps);
        return Ok(new
        {
            ok = true,
            action = "toggle_vsync",
            vsync = res.Vsync,
            isFixedTimeStep = res.FixedTimeStep,
            targetElapsedMs = Math.Round(res.TargetElapsedMs, 2)
        });
    }

    private static (int, string) HandleGcCollect()
    {
        double beforeMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 2);
        int g0Before = GC.CollectionCount(0);
        int g1Before = GC.CollectionCount(1);
        int g2Before = GC.CollectionCount(2);

        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

        double afterMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 2);
        return Ok(new
        {
            ok = true,
            action = "gc_collect",
            beforeMb,
            afterMb,
            freedMb = Math.Round(beforeMb - afterMb, 2),
            gcBefore = new { gen0 = g0Before, gen1 = g1Before, gen2 = g2Before },
            gcAfter = new { gen0 = GC.CollectionCount(0), gen1 = GC.CollectionCount(1), gen2 = GC.CollectionCount(2) }
        });
    }

    private void ScheduleSyntheticTap(int px, int py, int holdFrames)
    {
        var points = new List<(int X, int Y, bool Down)>(holdFrames + 2);
        if (!FSOEnvironment.SoftwareKeyboard)
            points.Add((px, py, false)); // desktop hover frame
        for (int i = 0; i < holdFrames; i++)
            points.Add((px, py, true));
        points.Add((px, py, false)); // release frame
        SchedulePointerSequence(points);
    }

    private void ScheduleSyntheticDrag(int x1, int y1, int x2, int y2, int steps)
    {
        var points = new List<(int X, int Y, bool Down)>(steps + 5);
        if (!FSOEnvironment.SoftwareKeyboard)
            points.Add((x1, y1, false));
        points.Add((x1, y1, true));
        points.Add((x1, y1, true)); // ensure press registers cleanly before moving
        for (int s = 1; s <= steps; s++)
        {
            float t = s / (float)steps;
            int x = (int)Math.Round(x1 + (x2 - x1) * t);
            int y = (int)Math.Round(y1 + (y2 - y1) * t);
            points.Add((x, y, true));
        }
        points.Add((x2, y2, false));
        SchedulePointerSequence(points);
    }

    private void SchedulePointerSequence(IReadOnlyList<(int X, int Y, bool Down)> sequence)
    {
        int index = 0;
        void Step(UpdateState state)
        {
            if (index >= sequence.Count)
            {
                CleanupPointer(state);
                syntheticGestureActive = false;
                FSO.Common.Rendering.Framework.GameScreen.IgnoreDeviceInput = false;
                return;
            }

            syntheticGestureActive = true;
            FSO.Common.Rendering.Framework.GameScreen.IgnoreDeviceInput = true;
            var (x, y, down) = sequence[index++];
            ApplyPointerFrame(state, x, y, down, isLast: index >= sequence.Count);
            GameThread.NextUpdate(Step);
        }

        GameThread.NextUpdate(Step);
    }

    private static void ApplyPointerFrame(UpdateState state, int px, int py, bool down, bool isLast)
    {
        var ms = new MouseState(
            px,
            py,
            0,
            down ? ButtonState.Pressed : ButtonState.Released,
            ButtonState.Released,
            ButtonState.Released,
            ButtonState.Released,
            ButtonState.Released);

        if (FSOEnvironment.SoftwareKeyboard)
        {
            var mm = state.MouseStates.FirstOrDefault(m => m.ID == SyntheticTouchId);
            if (mm == null)
            {
                mm = new MultiMouse { ID = SyntheticTouchId, NewMultiMouse = true };
                state.MouseStates.Add(mm);
            }
            mm.MouseState = ms;
            mm.Dead = !down && isLast;
        }
        else
        {
            state.MouseState = ms;
            if (state.MouseStates.Count == 0)
                state.MouseStates.Add(new MultiMouse { ID = 1 });
            state.MouseStates[0].MouseState = ms;
            state.MouseStates[0].Dead = false;
        }
    }

    private static void CleanupPointer(UpdateState state)
    {
        if (FSOEnvironment.SoftwareKeyboard)
            state.MouseStates.RemoveAll(m => m.ID == SyntheticTouchId);
    }

    private static (int X, int Y) ToPhysicalPoint(float rawX, float rawY, string coords)
    {
        float scale = string.Equals(coords, "logical", StringComparison.OrdinalIgnoreCase)
            ? Math.Max(0.01f, FSOEnvironment.DPIScaleFactor)
            : 1.0f;
        return ((int)Math.Round(rawX * scale), (int)Math.Round(rawY * scale));
    }

    private static bool TryParseMainMode(string? mode, out UIMainPanelMode parsed)
    {
        switch (mode)
        {
            case "live": parsed = UIMainPanelMode.LIVE; return true;
            case "buy": parsed = UIMainPanelMode.BUY; return true;
            case "build": parsed = UIMainPanelMode.BUILD; return true;
            case "options": parsed = UIMainPanelMode.OPTIONS; return true;
            default: parsed = UIMainPanelMode.LIVE; return false;
        }
    }

    private static string? GetString(JsonElement obj, string prop) =>
        obj.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int GetInt(JsonElement obj, string prop, int fallback) =>
        TryGetInt(obj, prop, out int v) ? v : fallback;

    private static bool TryGetInt(JsonElement obj, string prop, out int value)
    {
        if (obj.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out value))
            return true;
        value = 0;
        return false;
    }

    private static bool TryGetFloat(JsonElement obj, string prop, out float value)
    {
        if (obj.TryGetProperty(prop, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetSingle(out value))
            return true;
        value = 0f;
        return false;
    }

    private static (int, string) Ok(object payload) => (200, JsonSerializer.Serialize(payload, JsonOptions));

    private static (int, string) Error(int status, string message) =>
        (status, JsonSerializer.Serialize(new { ok = false, error = message }, JsonOptions));
}
#endif

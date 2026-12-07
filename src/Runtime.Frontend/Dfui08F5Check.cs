using FSO.Client.UI.Framework;
using FSO.Common;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.Primitives;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Panels.LotControls;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;
using Microsoft.Xna.Framework;

namespace RuntimeLab.Frontend;

// Opt-in DF-UI-08 slice 5 evidence run (DAYFRAME_DFUI08_F5=1 on --smoke, disposable saves). It only drives the game through the
// states of slice 5 and saves 1280x800 PNGs named dfui08f5-<state>.png. It checks nothing: a state that cannot be reached is skipped
// and logged ("[dfui08f5] SKIP state: reason"). The DAYFRAME_DFUI08_CHECK run and its checks are separate (Dfui08Check).
internal sealed class Dfui08F5Check(string output)
{
    public static bool Enabled => Environment.GetEnvironmentVariable("DAYFRAME_DFUI08_F5") == "1";

    private readonly Queue<string> captures = new();
    private string phase = "map-wait";
    private int frames;
    private int saved;
    private int skipped;
    private short targetLot;
    private bool originalDesktop = true;
    private int originalScale = 100;
    private UIRotationAnimation? rotation;
    private VMEntity? pipObject;

    public bool Finished { get; private set; }
    public bool Passed => Finished;

    private void Next(string nextPhase)
    {
        phase = nextPhase;
        frames = 0;
    }

    private void Save(string state)
    {
        saved++;
        Console.WriteLine($"[dfui08f5] CAPTURE {state}");
        captures.Enqueue($"dfui08f5-{state}.png");
    }

    private void Skip(string state, string reason)
    {
        skipped++;
        Console.WriteLine($"[dfui08f5] SKIP {state}: {reason}");
    }

    private static void CloseAlerts(TS1GameScreen screen)
    {
        foreach (var a in screen.GetChildren().OfType<UIMobileAlert>().ToList()) a.Close();
    }

    public void Update(TS1GameScreen screen)
    {
        if (Finished) return;
        frames++;
        // The game's touch helper re-sets these every Update while a twist is under way.
        if (rotation != null) { rotation.Step = 0.7f; rotation.Opacity = 0.7f; }

        // A phase that waits for something that never comes is skipped, so one missing state cannot end the whole run.
        if (frames > 400 && phase != "map-wait" && phase != "lot-wait")
        {
            Skip(phase, "phase timed out (400 frames)");
            Next(NextAfterTimeout(phase));
            return;
        }

        switch (phase)
        {
            case "map-wait" when screen.TS1NeighPanel != null && frames >= 65:
            {
                originalDesktop = screen.Desktop;
                originalScale = TS1GameScreen.CurrentMobileUIScale();
                Save("map");
                Next("map-enter");
                break;
            }

            case "map-enter" when frames >= 6:
            {
                var neigh = FSO.Content.Content.Get().Neighborhood;
                var occupied = neigh.MainResource.List<FSO.Files.Formats.IFF.Chunks.FAMI>()
                    .Where(x => x.HouseNumber > 0 && x.HouseNumber < 90 && x.FamilyGUIDs.Length > 0)
                    .ToList();
                var envLot = Environment.GetEnvironmentVariable("DAYFRAME_LOT");
                if (short.TryParse(envLot, out var parsed) && occupied.Any(x => x.HouseNumber == parsed)) targetLot = parsed;
                else if (occupied.Any(x => x.HouseNumber == 5)) targetLot = 5;
                else if (occupied.Any(x => x.HouseNumber == 76)) targetLot = 76;
                else targetLot = (short)occupied.OrderBy(x => x.HouseNumber).First().HouseNumber;
                Console.WriteLine($"[dfui08f5] Entering lot {targetLot}...");
                screen.PlayHouse(targetLot, screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault());
                Next("lot-wait");
                break;
            }

            case "lot-wait" when screen.InLot && screen.vm?.Ready == true && screen.Frontend?.MainPanel != null && frames >= 75:
            {
                CloseAlerts(screen);
                if (!screen.Desktop) screen.SwitchInterface(true);
                Next("desk-live");
                break;
            }

            // ---- Desktop interface ----
            case "desk-live" when frames >= 30 && screen.Frontend?.MainPanel != null:
            {
                CloseAlerts(screen);
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.LIVE);
                if (!mp.PanelActive) mp.OpenImmediate();
                mp.Switcher.Select(0);
                screen.ZoomLevel = 1;
                var sel = screen.SelectedAvatar;
                if (sel != null) screen.vm?.Context?.World?.CenterTo(sel.WorldUI);
                Next("desk-pip-show");
                break;
            }

            case "desk-pip-show" when frames >= 20 && screen.Frontend?.PipPanel != null:
            {
                ShowSamplePip(screen);
                Next("desk-pip-capture");
                break;
            }

            case "desk-pip-capture" when frames >= 24:
            {
                Save("desktop-pip");
                Next("desk-pip-hide");
                break;
            }

            case "desk-pip-hide" when frames >= 4:
            {
                screen.Frontend?.PipPanel?.HidePip();
                var cheat = screen.Frontend?.CheatTextbox;
                if (cheat != null)
                {
                    // Nothing in the game opens it (HandleShortcut=false and the Dayframe UICheatMenu took Ctrl+Shift+C): forced here to show its look.
                    cheat.Visible = true;
                    Next("desk-cheat-textbox-capture");
                }
                else
                {
                    Skip("desktop-cheat-textbox", "Frontend.CheatTextbox is null");
                    Next("desk-cheat-menu-open");
                }
                break;
            }

            case "desk-cheat-textbox-capture" when frames >= 12:
            {
                Save("desktop-cheat-textbox");
                Next("desk-cheat-textbox-close");
                break;
            }

            case "desk-cheat-textbox-close" when frames >= 2:
            {
                if (screen.Frontend?.CheatTextbox != null) screen.Frontend.CheatTextbox.Visible = false;
                Next("desk-cheat-menu-open");
                break;
            }

            case "desk-cheat-menu-open" when frames >= 4:
            {
                if (screen.CheatMenu != null)
                {
                    screen.CheatMenu.Open();
                    Next("desk-cheat-menu-capture");
                }
                else
                {
                    Skip("desktop-cheat-menu", "CheatMenu is null");
                    Next("desk-money");
                }
                break;
            }

            case "desk-cheat-menu-capture" when frames >= 30:
            {
                Save("desktop-cheat-menu");
                screen.CheatMenu?.Close();
                Next("desk-money");
                break;
            }

            case "desk-money" when frames >= 30:
            {
                // The selected Sim is inside the house and hidden by the front wall in this view, so the overlay goes on the Sim standing
                // outside next to the door (headlines are drawn in the world, at the Sim's head).
                // The game pauses the VM when the window loses focus (the harness window is never focused), and headlines only advance with VM ticks.
                if (screen.vm != null) screen.vm.SpeedMultiplier = 1;
                headlineSim = PickOutdoorSim(screen);
                if (headlineSim == null)
                {
                    Skip("desktop-money", "no Sim found");
                    Next("desk-balloon");
                    break;
                }
                Console.WriteLine($"[dfui08f5] headline Sim='{headlineSim.Name}' pos=({headlineSim.Position.x},{headlineSim.Position.y})");
                screen.vm?.Context?.World?.CenterTo(headlineSim.WorldUI);
                Next("desk-money-show");
                break;
            }

            case "desk-money-show" when frames >= 20:
            {
                headlineSim!.ShowMoneyHeadline(250);
                Next("desk-money-capture");
                break;
            }

            case "desk-money-capture" when frames >= 4:
            {
                // Keep the headline alive: it lasts 60 ticks and the capture must not race it.
                if (headlineSim?.Headline != null) headlineSim.Headline.Duration = 55;
                if (frames >= 8)
                {
                    Save("desktop-money");
                    Next("desk-balloon");
                }
                break;
            }

            case "desk-balloon" when frames >= 80:
            {
                var sel = headlineSim;
                if (sel == null)
                {
                    Skip("desktop-balloon", "no Sim found");
                    Next("desk-rotation");
                    break;
                }
                try
                {
                    // Pick the first motive/relationship balloon whose sprite exists in Sprites.iff (the renderer keeps it in a private field).
                    var spriteField = typeof(Simitone.Client.UI.Panels.WorldUI.UIHeadlineRenderer).GetField("Sprite", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    VMRuntimeHeadline? chosen = null;
                    foreach (var group in new[] { VMSetBalloonHeadlineOperandGroup.Motive, VMSetBalloonHeadlineOperandGroup.Relationship, VMSetBalloonHeadlineOperandGroup.Headline })
                    {
                        for (sbyte idx = 1; idx < 10 && chosen == null; idx++)
                        {
                            var op = new VMSetBalloonHeadlineOperand { Group = group, Index = idx, Duration = 600, Type = 0 };
                            var hl = new VMRuntimeHeadline(op, sel, null, idx);
                            try
                            {
                                var probe = new Simitone.Client.UI.Panels.WorldUI.UIHeadlineRenderer(hl);
                                var spr = spriteField?.GetValue(probe) as FSO.Files.Formats.IFF.Chunks.SPR;
                                if (spr != null && spr.Frames.Count >= 3) chosen = hl;
                            }
                            catch { }
                        }
                        if (chosen != null) break;
                    }
                    if (chosen == null) throw new InvalidOperationException("no balloon sprite found in Sprites.iff");
                    Console.WriteLine($"[dfui08f5] balloon group={chosen.Operand.Group} index={chosen.Index}");
                    sel.Headline = chosen;
                    sel.HeadlineRenderer = screen.vm.Headline.Get(sel.Headline);
                }
                catch (Exception e)
                {
                    Skip("desktop-balloon", "could not set the headline: " + e.Message);
                    Next("desk-rotation");
                    break;
                }
                Next("desk-balloon-capture");
                break;
            }

            case "desk-balloon-capture" when frames >= 45:
            {
                Console.WriteLine($"[dfui08f5] balloon drawn in world={headlineSim?.WorldUI?.Headline != null}");
                // The balloon sprite exists and the world holds its texture (line above), but no balloon shows in the frame (10 and 45 frames after,
                // over two Sims). Not saved: an empty view would pass for evidence.
                Skip("desktop-balloon", "headline set and texture held by the world, but nothing is drawn in the frame (see log line above)");
                if (screen.vm != null) screen.vm.SpeedMultiplier = 0;
                var sel = headlineSim;
                if (sel != null) { sel.HeadlineRenderer?.Dispose(); sel.Headline = null; sel.HeadlineRenderer = null; }
                Next("desk-rotation");
                break;
            }

            case "desk-rotation" when frames >= 4:
            {
                // The game adds this to the lot control while a two-finger twist is under way (UILotControlTouchHelper); the gesture
                // needs two touch points, so the same object is added here with a mid-gesture step.
                rotation = new UIRotationAnimation();
                rotation.Position = new Vector2(screen.ScreenWidth / 2 - 180, screen.ScreenHeight / 2 - 180);
                rotation.Step = 0.7f;
                rotation.Opacity = rotation.Step;
                screen.LotControl.Add(rotation);
                Next("desk-rotation-capture");
                break;
            }

            case "desk-rotation-capture" when frames >= 12:
            {
                var tgt = typeof(FSO.Client.UI.Framework.UICachedContainer).GetField("Target", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(rotation);
                Console.WriteLine($"[dfui08f5] Rotation target={(tgt as Microsoft.Xna.Framework.Graphics.RenderTarget2D)?.Width}x{(tgt as Microsoft.Xna.Framework.Graphics.RenderTarget2D)?.Height} invalidated={rotation?.Invalidated} size={rotation?.Size} arrow={rotation?.Arrow?.Width}");
                Console.WriteLine($"[dfui08f5] Rotation visible={rotation?.Visible} opacity={rotation?.Opacity} scale={rotation?.ScaleX},{rotation?.ScaleY} pos={rotation?.Position} parent={rotation?.Parent?.GetType().Name} lotVisible={screen.LotControl.Visible}");
                // Verified by hand: the object is in the lot control, visible, with its 360x360 target allocated, and the frame still shows none of its
                // arrows (same result with the object under the screen instead, and with a copy of the draw loop that skips base.Draw). So no capture is
                // saved: a PNG of an empty view would pass for evidence. The gesture itself needs two touches, so it never runs on a mouse.
                Skip("desktop-rotation", "UIRotationAnimation is added and Visible but draws nothing in this harness (see log line above)");
                if (rotation != null) { rotation.Parent?.Remove(rotation); rotation = null; }
                Next("desk-buy-setup");
                break;
            }

            // ---- Desktop buy catalog: object icons are renders of the objects (dynamic sprites such as TV screens and lamp light
            // never run their Init in a standalone component, so Electronics and Lighting are where an incomplete render would show) ----
            case "desk-buy-setup" when frames >= 4 && screen.Frontend?.MainPanel != null:
            {
                CloseAlerts(screen);
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.BUY);
                mp.OpenImmediate();
                mp.Switcher.Select(3); // electronics
                Next("desk-buy-elec-pick");
                break;
            }

            case "desk-buy-elec-pick" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel elecPanel:
            {
                PickAllSubcategory(elecPanel, 3);
                Next("desk-buy-elec-capture");
                break;
            }

            case "desk-buy-elec-capture" when frames >= 90:
            {
                Save("desktop-buy-electronics");
                if (screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel p) DumpCatalogBmps("electronics", p);
                Next("desk-buy-light-setup");
                break;
            }

            case "desk-buy-light-setup" when frames >= 6 && screen.Frontend?.MainPanel != null:
            {
                screen.Frontend.MainPanel.Switcher.Select(7); // lighting
                Next("desk-buy-light-pick");
                break;
            }

            case "desk-buy-light-pick" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel lightPanel:
            {
                PickAllSubcategory(lightPanel, 7);
                Next("desk-buy-light-capture");
                break;
            }

            case "desk-buy-light-capture" when frames >= 90:
            {
                Save("desktop-buy-lighting");
                if (screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel p) DumpCatalogBmps("lighting", p);
                Next("desk-buy-restore");
                break;
            }

            case "desk-buy-restore" when frames >= 10 && screen.Frontend?.MainPanel != null:
            {
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.LIVE);
                mp.Switcher.Select(0);
                Next("mob-switch");
                break;
            }

            // ---- Mobile interface ----
            case "mob-switch" when frames >= 4:
            {
                screen.SwitchInterface(false);
                Next("mob-build-setup");
                break;
            }

            case "mob-build-setup" when frames >= 40 && screen.Frontend?.MainPanel != null:
            {
                CloseAlerts(screen);
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.BUILD);
                mp.OpenImmediate();
                mp.Switcher.Select(0); // architecture
                Next("mob-build-pick");
                break;
            }

            case "mob-build-pick" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buildPanel:
            {
                buildPanel.InitSubcategory(UIBuyBrowsePanel.BuildCategories[0][0]); // wall
                Next("mob-build-select");
                break;
            }

            case "mob-build-select" when frames >= 20 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buildPanel:
            {
                var items = buildPanel.FilterCategory?.ToList() ?? new();
                int idx = items.FindIndex(x => x.Special?.Control?.Name == "UIWallPlacer");
                if (idx < 0)
                {
                    Skip("mobile-build-wall", "no wall tool in the catalogue");
                    Next("mob-buy-setup");
                    break;
                }
                buildPanel.Selected(idx);
                // The arch touch helper only shows on a touch device (FSOEnvironment.SoftwareKeyboard: Android, iOS, or --touch). The harness
                // turns it on for the capture frames only, to see what the touch build tool looks like.
                FSOEnvironment.SoftwareKeyboard = true;
                Next("mob-build-capture");
                break;
            }

            case "mob-build-capture" when frames >= 25:
            {
                var at = screen.LotControl?.ArchTouch;
                Console.WriteLine($"[dfui08f5] ArchTouch visible={at?.Visible} custom={screen.LotControl?.CustomControl?.GetType().Name} click={at?.ClickButton?.Visible} shift={at?.ShiftClickButton?.Visible} ctrl={at?.CtrlClickButton?.Visible}");
                Save("mobile-build-wall");
                FSOEnvironment.SoftwareKeyboard = false;
                Next("mob-buy-setup");
                break;
            }

            case "mob-buy-setup" when frames >= 6 && screen.Frontend?.MainPanel != null:
            {
                var lc = screen.LotControl;
                if (lc.CustomControl != null) { lc.CustomControl.Release(); lc.CustomControl = null; }
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.BUY);
                mp.OpenImmediate();
                mp.Switcher.Select(0); // seating
                Next("mob-buy-pick");
                break;
            }

            case "mob-buy-pick" when frames >= 25 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buyPanel:
            {
                buyPanel.InitSubcategory(UIBuyBrowsePanel.Categories[0][0]);
                Next("mob-buy-select");
                break;
            }

            case "mob-buy-select" when frames >= 20 && screen.Frontend?.MainPanel?.SubPanel is UIBuyBrowsePanel buyPanel:
            {
                buyPanel.Selected(0);
                FSOEnvironment.SoftwareKeyboard = true;
                Next("mob-buy-capture");
                break;
            }

            case "mob-buy-capture" when frames >= 25:
            {
                var at = screen.LotControl?.ArchTouch;
                Console.WriteLine($"[dfui08f5] ArchTouch visible={at?.Visible} holding={screen.LotControl?.ObjectHolder?.Holding != null} rotCW={at?.RotateCWButton?.Visible} rotCCW={at?.RotateCCWButton?.Visible}");
                Save("mobile-buy-holding");
                FSOEnvironment.SoftwareKeyboard = false;
                Next("mob-live");
                break;
            }

            case "mob-live" when frames >= 6 && screen.Frontend?.MainPanel != null:
            {
                var lc = screen.LotControl;
                if (lc.ObjectHolder?.Holding != null) lc.ObjectHolder.Cancel();
                lc.QueryPanel?.SetShown(false);
                var mp = screen.Frontend.MainPanel;
                mp.SetMode(UIMainPanelMode.LIVE);
                mp.OpenImmediate();
                mp.Switcher.Select(0);
                Next("mob-pip-show");
                break;
            }

            case "mob-pip-show" when frames >= 25 && screen.Frontend?.PipPanel != null:
            {
                ShowSamplePip(screen);
                Next("mob-pip-capture");
                break;
            }

            case "mob-pip-capture" when frames >= 24:
            {
                Save("mobile-pip");
                screen.Frontend?.PipPanel?.HidePip();
                Next("mob-callneighbor-show");
                break;
            }

            // ---- Dialogs still using the old look (shown last: a crash here cannot lose the captures above) ----
            case "mob-callneighbor-show" when frames >= 20:
            {
                var sel = screen.SelectedAvatar;
                try
                {
                    var nid = sel?.GetPersonData(VMPersonDataVariable.NeighborId) ?? 0;
                    var alert = new UICallNeighborAlert(nid, screen.vm);
                    UIScreen.GlobalShowDialog(alert, true);
                    callAlert = alert;
                    Next("mob-callneighbor-capture");
                }
                catch (Exception e)
                {
                    Skip("call-neighbor", "could not open the dialog: " + e.Message);
                    Next("mob-skin-show");
                }
                break;
            }

            case "mob-callneighbor-capture" when frames >= 40:
            {
                Save("call-neighbor");
                callAlert?.Close();
                callAlert = null;
                Next("mob-skin-show");
                break;
            }

            case "mob-skin-show" when frames >= 30:
            {
                var sel = screen.SelectedAvatar;
                try
                {
                    var alert = new UISelectSkinAlert(sel, "b", screen.vm);
                    UIScreen.GlobalShowDialog(alert, true);
                    skinAlert = alert;
                    Next("mob-skin-capture");
                }
                catch (Exception e)
                {
                    Skip("select-skin", "could not open the dialog: " + e.Message);
                    Next("restore-finish");
                }
                break;
            }

            case "mob-skin-capture" when frames >= 60:
            {
                Save("select-skin");
                skinAlert?.Close();
                skinAlert = null;
                Next("restore-finish");
                break;
            }

            case "restore-finish" when frames >= 20:
            {
                FSOEnvironment.SoftwareKeyboard = false;
                screen.ApplyMobileUIScale(originalScale);
                screen.SwitchInterface(originalDesktop);
                Finish();
                break;
            }
        }
    }

    private VMAvatar? headlineSim;

    // The "all" subcategory (last in the list) shows every item of the category; falls back to the first subcategory.
    private static void PickAllSubcategory(UIBuyBrowsePanel panel, int category)
    {
        var subs = UIBuyBrowsePanel.Categories[category];
        try { panel.InitSubcategory(subs[subs.Count - 1]); }
        catch (Exception e)
        {
            Console.WriteLine($"[dfui08f5] 'all' subcategory of {category} failed ({e.Message}); using the first one");
            panel.InitSubcategory(subs[0]);
        }
    }

    // Dumps the catalogue BMP (what the tiles showed before the object renders) of the first tiles of the panel next to the captures,
    // in tile order, to compare with the rendered tiles of the capture.
    private void DumpCatalogBmps(string category, UIBuyBrowsePanel panel)
    {
        int n = 0;
        var items = panel.FilterCategory?.Take(12).ToList() ?? new();
        Console.WriteLine($"[dfui08f5] {category}: {panel.FilterCategory?.Count() ?? 0} tiles, dumping the first {items.Count} catalogue BMPs");
        foreach (var el in items)
        {
            var guid = el.Item.GUID;
            try
            {
                var def = FSO.Content.Content.Get().WorldObjects.Get(guid);
                var name = def?.Resource?.Get<FSO.Files.Formats.IFF.Chunks.CTSS>(def.OBJ.CatalogStringsID)?.GetString(0);
                using var tex = def?.Resource?.Get<FSO.Files.Formats.IFF.Chunks.BMP>(def.OBJ.CatalogStringsID)?.GetTexture(FSO.Client.GameFacade.GraphicsDevice);
                if (tex == null)
                {
                    Console.WriteLine($"[dfui08f5] bmp {category} #{n:00} {guid:X8} '{name}': no catalogue BMP");
                }
                else
                {
                    var file = $"dfui08f5-bmp-{category}-{n:00}-{guid:X8}.png";
                    using var f = File.Create(Path.Combine(output, file));
                    tex.SaveAsPng(f, tex.Width, tex.Height);
                    Console.WriteLine($"[dfui08f5] bmp {category} #{n:00} {guid:X8} '{name}' {tex.Width}x{tex.Height} -> {file}");
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"[dfui08f5] bmp {category} #{n:00} {guid:X8}: {e.Message}");
            }
            n++;
        }
    }

    private static VMAvatar? PickOutdoorSim(TS1GameScreen screen)
    {
        var vm = screen.vm;
        if (vm == null) return null;
        var avatars = vm.Context.ObjectQueries.Avatars.OfType<VMAvatar>().Where(a => !a.IsPet && a.WorldUI != null).ToList();
        // Prefer the Sim nearest to the front door (the object the PiP sample uses), else the selected Sim.
        var door = vm.Entities.FirstOrDefault(x => x is not VMAvatar && x.Name != null && x.Name.StartsWith("Door", StringComparison.OrdinalIgnoreCase)
            && x.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD);
        if (door == null) return screen.SelectedAvatar ?? avatars.FirstOrDefault();
        return avatars.OrderBy(a => Math.Abs(a.Position.x - door.Position.x) + Math.Abs(a.Position.y - door.Position.y)).FirstOrDefault();
    }

    private UICallNeighborAlert? callAlert;
    private UISelectSkinAlert? skinAlert;

    private static string NextAfterTimeout(string current) => current switch
    {
        var p when p.StartsWith("desk-pip") => "desk-cheat-menu-open",
        var p when p.StartsWith("desk-cheat") => "desk-money",
        var p when p.StartsWith("desk-money") => "desk-balloon",
        var p when p.StartsWith("desk-balloon") => "desk-rotation",
        var p when p.StartsWith("desk-rotation") => "mob-switch",
        var p when p.StartsWith("desk-") => "mob-switch",
        var p when p.StartsWith("mob-build") => "mob-buy-setup",
        var p when p.StartsWith("mob-buy") => "mob-live",
        var p when p.StartsWith("mob-live") || p.StartsWith("mob-pip") => "mob-callneighbor-show",
        var p when p.StartsWith("mob-callneighbor") => "mob-skin-show",
        _ => "restore-finish",
    };

    private void ShowSamplePip(TS1GameScreen screen)
    {
        var vm = screen.vm;
        var actor = screen.SelectedAvatar;
        pipObject = vm?.Entities
            .Where(x => x is not VMAvatar && x.MultitileGroup?.BaseObject == x && x.Position != FSO.LotView.Model.LotTilePos.OUT_OF_WORLD && actor != null)
            .OrderBy(x => Math.Abs(x.Position.x - actor!.Position.x) + Math.Abs(x.Position.y - actor.Position.y))
            .FirstOrDefault() ?? actor;
        screen.Frontend.PipPanel.ShowEvent(new VMSpecialEffectEvent
        {
            PiPShow = true,
            StackObject = pipObject,
            Caller = actor,
            SizePx = 150,
            TimeoutMs = 30000,
            Caption = "A campainha tocou. Alguem esta na porta da frente.",
        });
        Console.WriteLine($"[dfui08f5] PiP sample object='{pipObject?.Name}'");
    }

    private void Finish()
    {
        Console.WriteLine($"[dfui08f5] {saved} saved, {skipped} skipped");
        Finished = true;
    }

    public void Draw(Action<string> capture)
    {
        while (captures.Count > 0) capture(captures.Dequeue());
    }
}

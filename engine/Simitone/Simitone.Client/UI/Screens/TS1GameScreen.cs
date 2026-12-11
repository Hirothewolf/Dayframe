
using FSO.Client;
using FSO.Client.Debug;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Model;
using FSO.Common;
using FSO.Common.Rendering.Framework;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Content.TS1;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using FSO.Files.RC;
using FSO.HIT;
using FSO.LotView;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Engine.TSOTransaction;
using FSO.SimAntics.Marshals;
using FSO.SimAntics.Model;
using FSO.SimAntics.Model.TS1Platform;
using FSO.SimAntics.NetPlay;
using FSO.SimAntics.NetPlay.Drivers;
using FSO.SimAntics.NetPlay.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using FSO.SimAntics.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Panels.WorldUI;
using Simitone.Client.Utils;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Screens
{
    public class TS1GameScreen : FSO.Client.UI.Framework.GameScreen
    {
        public UIContainer WindowContainer;
        public bool Downtown;
        public bool Desktop = DesktopByDefault();

        /// <summary>Dayframe (DF-UI-05): the interface the Play options chose (UIMode 1 desktop, 2 mobile), else the platform's.</summary>
        public static bool DesktopByDefault()
        {
            var mode = GlobalSettings.Default.UIMode;
            if (mode == 1) return true;
            if (mode == 2) return false;
            return !FSOEnvironment.SoftwareKeyboard;
        }

        /// <summary>Dayframe (DF-UI-07): UI scale presets (%) offered in Options when using the Mobile interface.</summary>
        public static readonly int[] MobileUIScales = { 75, 85, 100, 115, 125 };

        /// <summary>Dayframe (DF-UI-07): the stored Mobile UI scale normalized to one of <see cref="MobileUIScales"/>.</summary>
        public static int CurrentMobileUIScale()
        {
            var scale = GlobalSettings.Default.MobileUIScale;
            if (Array.IndexOf(MobileUIScales, scale) >= 0) return scale;
            int best = 100;
            int bestDiff = int.MaxValue;
            foreach (var preset in MobileUIScales)
            {
                var diff = Math.Abs(preset - scale);
                if (diff < bestDiff) { bestDiff = diff; best = preset; }
            }
            return best;
        }

        /// <summary>Effective HUD scale factor: 1.0 on Desktop, MobileUIScale/100 on Mobile.</summary>
        public float EffectiveUIScale => Desktop ? 1f : CurrentMobileUIScale() / 100f;

        /// <summary>Logical HUD dimensions inside UISimitoneFrontend (accounts for Mobile UI scale).</summary>
        public int UiWidth => Math.Max(320, (int)Math.Round(ScreenWidth / EffectiveUIScale));
        public int UiHeight => Math.Max(240, (int)Math.Round(ScreenHeight / EffectiveUIScale));

        /// <summary>
        /// Dayframe (DF-UI-05): switches between the desktop and the mobile interface on a lot. The choice is saved in config.ini
        /// (UIMode) and the frontend is rebuilt, because its panels read Desktop when they are built; the lot and the VM stay as
        /// they are.
        /// </summary>
        public void SwitchInterface(bool desktop)
        {
            GlobalSettings.Default.UIMode = desktop ? 1 : 2;
            GlobalSettings.Default.Save();
            if (desktop == Desktop) return;
            Desktop = desktop;
            RebuildFrontendPreservingOptions(false);
        }

        /// <summary>
        /// Dayframe (DF-UI-07): applies and saves the Mobile UI scale percentage and rebuilds the HUD in place so every panel
        /// rescales immediately while keeping Options open on the same category.
        /// </summary>
        public void ApplyMobileUIScale(int percent)
        {
            GlobalSettings.Default.MobileUIScale = percent;
            GlobalSettings.Default.Save();
            RebuildFrontendPreservingOptions(true);
        }

        private void RebuildFrontendPreservingOptions(bool immediate)
        {
            if (Frontend == null) return;
            var wasOptions = Frontend.MainPanel?.Mode == UIMainPanelMode.OPTIONS && Frontend.MainPanel.PanelActive;
            var prevCat = Frontend.MainPanel?.Switcher?.ActiveCategory ?? 0;
            Remove(Frontend);
            Frontend = new UISimitoneFrontend(this);
            Add(Frontend);
            BringOverlaysToFront();
            if (wasOptions)
            {
                Frontend.MainPanel.SetMode(UIMainPanelMode.OPTIONS);
                Frontend.ModeSwitcher?.EndSwitch(UIMainPanelMode.OPTIONS);
                if (immediate) Frontend.MainPanel.OpenImmediate();
                else Frontend.MainPanel.Open();
                Frontend.MainPanel.Switcher.Select(prevCat);
                if (immediate && prevCat == 1) Frontend.MainPanel.ShowPlayOptions(false);
                else if (immediate && prevCat == 2) Frontend.MainPanel.ShowGraphicsOptions(false);
                else if (immediate && prevCat == 3) Frontend.MainPanel.ShowToolsOptions(false);
            }
        }

        /// <summary>Dayframe (DF-UI-05): the frame rates the Graphics options offer.</summary>
        public static readonly int[] FrameRates = { 30, 60, 120 };

        /// <summary>
        /// Dayframe (DF-UI-05): applies a frame rate to the game loop and to the lot's VM, which keeps the original simulation pace
        /// (500/21 ticks per second) at any rate. Above 60 vertical sync is turned off, or the monitor would cap the frame rate.
        /// </summary>
        public void ApplyFrameRate(int fps)
        {
            GlobalSettings.Default.TargetRefreshRate = fps;
            FSOEnvironment.RefreshRate = fps;
            GameFacade.Game.TargetElapsedTime = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / fps);
            var graphics = GameFacade.GraphicsDeviceManager;
            if (graphics != null)
            {
                graphics.SynchronizeWithVerticalRetrace = fps <= 60;
                if (!FSOEnvironment.SoftwareKeyboard)
                    graphics.ApplyChanges();
            }
            vm?.SetGameTickRate(fps);
        }

        public UILotControl LotControl { get; set; }
        public UISimitoneFrontend Frontend { get; set; }
        public UIDebugOverlay DebugOverlay { get; private set; }
        public UIDebugLogsWindow DebugLogs { get; private set; }
        public UICheatMenu CheatMenu { get; private set; }
        private FSO.LotView.World World;
        public FSO.SimAntics.VM vm { get; set; }
        public VMNetDriver Driver;
        public UIBlueprintBg Bg;
        public uint VisualBudget { get; set; }

        //for TS1 hybrid mode
        public UINeighborhoodSelectionPanel TS1NeighPanel;
        private UINeighbourhoodSwitcher TS1NeighSwitcher;
        public FAMI ActiveFamily;
        // The selected map belongs to the browsing session, not to a lot-number range.
        private ushort NeighborhoodReturnMode = 4;

        public bool InLot
        {
            get
            {
                return (vm != null);
            }
        }

        private int m_ZoomLevel;
        public int ZoomLevel
        {
            get
            {
                return m_ZoomLevel;
            }
            set
            {
                value = Math.Max(1, Math.Min(3, value));

                if (value < 4)
                {
                    if (vm == null)
                    {

                    }
                    else
                    {
                        var targ = (WorldZoom)(4 - value); //near is 3 for some reason... will probably revise
                        //HITVM.Get().PlaySoundEvent(UIMusic.None);
                        LotControl.Visible = true;
                        Bg.Visible = false;
                        World.Visible = true;
                        //ucp.SetMode(UIUCP.UCPMode.LotMode);
                        LotControl.SetTargetZoom(targ);
                        if (m_ZoomLevel != value) vm.Context.World.InitiateSmoothZoom(targ);
                        vm.Context.World.State.Zoom = targ;
                        m_ZoomLevel = value;
                    }
                }
                else //cityrenderer! we'll need to recreate this if it doesn't exist...
                {
                    if (m_ZoomLevel < 4)
                    { //coming from lot view... snap zoom % to 0 or 1
                        if (World != null)
                        {
                            LotControl.Visible = false;
                        }
                    }
                    m_ZoomLevel = value;
                }
            }
        }

        private int _Rotation = 0;
        public int Rotation
        {
            get
            {
                return _Rotation;
            }
            set
            {
                _Rotation = value;
                // SPEC-BETA2: the rotation setter can run before a world exists (Android CAS teardown order); every
                // World access stays inside the null guard so the setter is safe to call at any time.
                Debug.Assert(World != null, "TS1GameScreen.Rotation requires an active World.");
                if (World != null)
                {
                    World.State.CenterTile = World.EstTileAtPosWithScroll(new Vector2(ScreenWidth / 2, ScreenHeight / 2));
                    switch (_Rotation)
                    {
                        case 0:
                            World.State.Rotation = WorldRotation.TopLeft; break;
                        case 1:
                            World.State.Rotation = WorldRotation.TopRight; break;
                        case 2:
                            World.State.Rotation = WorldRotation.BottomRight; break;
                        case 3:
                            World.State.Rotation = WorldRotation.BottomLeft; break;
                    }
                    World.RestoreTerrainToCenterTile();
                }
            }
        }

        public sbyte Level
        {
            get
            {
                if (World == null) return 1;
                else return World.State.Level;
            }
            set
            {
                if (World != null)
                {
                    World.State.Level = value;
                }
            }
        }

        /// <summary>
        /// Dayframe (SPEC-CAM-02 V3-V8): applies the camera view saved in the house file. Order: zoom, rotation, floor, then centre tile.
        /// Zoom: saved 1 far / 2 medium / 3 close = Simitone ZoomLevel 4 - zoom.
        /// Rotation mapping (derived from WorldState.GetScreenFromTile): the original draws view tile v = f_r(world) with the
        /// rot-0 projection (vx - vy, vx + vy). rot1 v = (63 - y, x) gives (-(x + y), x - y) = Simitone TopRight (1);
        /// rot2 v = (63 - x, 63 - y) gives (y - x, -(x + y)) = BottomRight (2); rot3 v = (y, 63 - x) gives (x + y, y - x) = BottomLeft (3).
        /// So the Simitone rotation value equals the saved rotation (identity mapping).
        /// Centre: view point at the middle of the 800x500 pane (V4/V5/V6), converted back to world tiles with the inverse of V7,
        /// clamped to [1, size - 2] (SPEC-CAM-01 K3). Terrain height is ignored. Returns true when applied.
        /// </summary>
        public bool ApplySavedView(VMTS1SavedView view)
        {
            if (vm == null || World == null || vm.Context.Architecture == null) return false;

            var z = Math.Max(1, Math.Min(3, view.Zoom));
            var rot = view.Rotation & 3;
            var floor = Math.Max(1, Math.Min((int)Math.Max((sbyte)1, World.Stories), view.Floor));
            var floorH = (z == 1) ? 58 : ((z == 2) ? 116 : 232);

            ZoomLevel = 4 - z;
            Rotation = rot;
            Level = (sbyte)floor;

            double d = (400.0 - view.ScrollX) / (8 << z);
            double s = (250.0 - view.ScrollY + floorH * (floor - 1)) / (4 << z);
            double vx = (s + d) / 2.0;
            double vy = (s - d) / 2.0;
            double wx, wy;
            switch (rot)
            {
                case 1: wx = vy; wy = 63 - vx; break;
                case 2: wx = 63 - vx; wy = 63 - vy; break;
                case 3: wx = 63 - vy; wy = vx; break;
                default: wx = vx; wy = vy; break;
            }

            var arch = vm.Context.Architecture;
            var centre = new Vector2(
                (float)Math.Max(1.0, Math.Min(arch.Width - 2.0, wx)),
                (float)Math.Max(1.0, Math.Min(arch.Height - 2.0, wy)));
            World.State.CenterTile = centre;
            World.State.ScrollAnchor = null;

            Console.WriteLine("[saved-view] lot=" + vm.GetGlobalValue(10) + " zoom=" + z + " rot=" + rot + " floor=" + floor
                + " scroll=(" + view.ScrollX + "," + view.ScrollY + ") centre=(" + centre.X.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                + "," + centre.Y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")");
            return true;
        }

        public sbyte Stories
        {
            get
            {
                if (World == null) return 2;
                return World.Stories;
            }
        }

        public VMAvatar SelectedAvatar
        {
            get
            {
                return vm.GetAvatarByPersist(vm.MyUID);
            }
        }

        public TS1GameScreen(NeighSelectionMode mode) : base()
        {
            // DF-UI-07: satin navy blueprint side strips matching the Dayframe loading screen (Option A).
            Bg = new UIBlueprintBg();
            Bg.Position = (new Vector2(ScreenWidth, ScreenHeight)) / 2;
            Add(Bg);

            WindowContainer = new UIContainer();
            Add(WindowContainer);

            if (Content.Get().TS1)
            {
                NeighSelection(mode);
            }

            DebugOverlay = new UIDebugOverlay(this);
            DebugLogs = new UIDebugLogsWindow(this);
            CheatMenu = new UICheatMenu(this);
            Add(DebugOverlay);
            Add(DebugLogs);
            Add(CheatMenu);
        }
        public int? MoveInFamily;

        public void StartMoveIn(int familyID)
        {
            MoveInFamily = familyID;
        }

        public void NeighSelection(NeighSelectionMode mode)
        {
            if (Bg != null) Bg.Visible = true;
            Content.Get().Neighborhood.PreparePersonDataFromObject = PersonGeneratorHelper.PreparePersonDataFromObject;
            Content.Get().Neighborhood.AddMissingNeighbors();
            var nbd = mode == NeighSelectionMode.Normal ? NeighborhoodReturnMode
                : (ushort)((mode == NeighSelectionMode.MoveInMagic) ? 7 : 4);
            TS1NeighPanel = new UINeighborhoodSelectionPanel(nbd);
            var switcher = new UINeighbourhoodSwitcher(TS1NeighPanel, nbd, mode != NeighSelectionMode.Normal);
            TS1NeighSwitcher = switcher;
            TS1NeighPanel.OnHouseSelect += (house) =>
            {
                if (MoveInFamily != null)
                {
                    //move them in first
                    //confirm it
                    UIMobileAlert confirmDialog = null;
                    confirmDialog = new UIMobileAlert(new UIAlertOptions()
                    {
                        Title = GameFacade.Strings.GetString("132", "0"),
                        Message = GameFacade.Strings.GetString("132", "1"),
                        Buttons = UIAlertButton.YesNo((b) =>
                        {
                            UIScreen.RemoveDialog(confirmDialog);
                            var family = MoveInFamily.Value;
                            UITravelTransition.RunDiagonal("df_trans_lot_enter.png",
                                () => MoveInAndPlay((short)house, family, switcher));
                        },
                        (b) => confirmDialog.Close())
                    });
                    UIScreen.GlobalShowDialog(confirmDialog, true);
                }
                else
                {
                    // DF-UI-07: entering a lot from the map plays the Dayframe diagonal blueprint transition.
                    UITravelTransition.RunDiagonal("df_trans_lot_enter.png", () => PlayHouse((short)house, switcher));
                }
            };
            Add(TS1NeighPanel);
            Add(switcher);
            BringOverlaysToFront();
        }

        private void BringOverlaysToFront()
        {
            if (DebugOverlay != null) SendToFront(DebugOverlay);
            if (DebugLogs != null) SendToFront(DebugLogs);
            if (CheatMenu != null) SendToFront(CheatMenu);
        }

        /// <summary>DF-UI-02: the neighbourhoods this session can load (UserData to UserData8). Reads their Neighborhood.iff.</summary>
        public List<TS1NeighborhoodEntry> AvailableNeighbourhoods()
            => TS1NeighborhoodCatalog.List(FSOEnvironment.UserDir, Content.Get().TS1BasePath);

        /// <summary>True when more than one neighbourhood exists. Checks files only, so the options dialog opens quickly.</summary>
        public bool CanSwitchNeighbourhood()
        {
            if (vm != null) return false;
            var available = 0;
            for (int id = 0; id < TS1NeighborhoodCatalog.MaxNeighborhoods; id++)
                if (TS1NeighborhoodCatalog.IsAvailable(id, FSOEnvironment.UserDir, Content.Get().TS1BasePath)) available++;
            return available > 1;
        }

        /// <summary>
        /// DF-UI-02: the neighbourhood chooser. Offered only on the neighbourhood screen: no lot is open there,
        /// so loading another neighbourhood cannot discard unsaved lot changes.
        /// </summary>
        public void ShowNeighbourhoodChooser()
        {
            if (vm != null) return;
            if (GetChildren().OfType<UINeighbourhoodChooserDialog>().Any()) return;
            CloseHouseSelect();
            List<TS1NeighborhoodEntry> entries;
            try
            {
                entries = AvailableNeighbourhoods();
            }
            catch (Exception error) when (error is System.IO.IOException || error is System.IO.InvalidDataException || error is UnauthorizedAccessException)
            {
                ShowNeighbourhoodError(error);
                return;
            }
            var current = Content.Get().Neighborhood.CurrentNeighborhoodID;
            var chooser = new UINeighbourhoodChooserDialog(entries, current, (chosenId) =>
            {
                if (chosenId != current) UITravelTransition.RunDiagonal("df_trans_neigh.png", () => SwitchNeighbourhood(chosenId));
            });
            GlobalShowDialog(chooser, true);
        }

        public static string NeighbourhoodLabel(TS1NeighborhoodEntry entry, bool current)
        {
            var name = string.Format(Localize("Neighborhood {0}", "Vizinhança {0}"), entry.Id + 1);
            var families = entry.FamiliesInHouses == 1 ? Localize("1 family", "1 família")
                : string.Format(Localize("{0} families", "{0} famílias"), entry.FamiliesInHouses);
            return current ? $"{name} ({families}, {Localize("current", "atual")})" : $"{name} ({families})";
        }

        /// <summary>Loads another neighbourhood and rebuilds the neighbourhood screen. If reading fails, the current one stays loaded.</summary>
        public bool SwitchNeighbourhood(int id)
        {
            if (vm != null) return false;
            try
            {
                Content.Get().Neighborhood.InitSpecific(id);
            }
            catch (Exception error) when (error is System.IO.IOException || error is System.IO.InvalidDataException || error is UnauthorizedAccessException)
            {
                ShowNeighbourhoodError(error);
                return false;
            }
            CloseHouseSelect();
            if (TS1NeighPanel != null) Remove(TS1NeighPanel);
            if (TS1NeighSwitcher != null) Remove(TS1NeighSwitcher);
            NeighborhoodReturnMode = 4;
            NeighSelection(NeighSelectionMode.Normal);
            return true;
        }

        private void ShowNeighbourhoodError(Exception error)
        {
            Console.Error.WriteLine(error);
            GlobalShowDialog(new UIMobileAlert(new UIAlertOptions
            {
                Title = Localize("Neighborhood not loaded", "Vizinhança não carregada"),
                Message = Localize("The current neighborhood stays open.\n", "A vizinhança atual continua aberta.\n") + error.Message,
                Buttons = UIAlertButton.Ok()
            }), true);
        }

        private static string Localize(string english, string portuguese) => FSO.Client.GameContent.ContentStrings.LocalizeUI(english, portuguese);

        // Dayframe: the lot info panel (Enter/More) is added to the screen, not to the neighbourhood panel, so removing the
        // neighbourhood panel alone left it on screen when a lot was entered by any path other than its own Enter button.
        private void CloseHouseSelect()
        {
            var panel = TS1NeighPanel?.LastHS;
            if (panel == null) return;
            TS1NeighPanel.LastHS = null;
            panel.Parent?.Remove(panel);
        }

        public void PlayHouse(short house, UIElement switcher)
        {
            var entryMode = TS1NeighPanel?.CurrentMode ?? NeighborhoodReturnMode;
            ActiveFamily = Content.Get().Neighborhood.GetFamilyForHouse((short)house);
            InitializeLot(Content.Get().Neighborhood.GetHousePath(house), false);// "UserData/Houses/House21.iff"
            NeighborhoodReturnMode = entryMode;
            CloseHouseSelect();
            Remove(TS1NeighPanel);
            if (switcher != null) Remove(switcher);
        }

        public void MoveInAndPlay(short house, int family, UIElement switcher)
        {
            MoveInFamily = null;
            var neigh = Content.Get().Neighborhood;
            var fami = neigh.GetFamily((ushort)family);
            neigh.SetFamilyForHouse(house, fami, true);
            PlayHouse(house, switcher);
        }

        public void EvictLot(FAMI family, short houseID)
        {
            // DF-SAVE-07: the family's money is put back when MoveOut fails; the error reaches the caller
            // (UIHouseSelectPanel.TryLotChange) and the neighbourhood view is refreshed only after a successful eviction.
            var oldBudget = family.Budget;
            var oldValueInArch = family.ValueInArch;
            family.Budget += family.ValueInArch;
            family.ValueInArch = 0;
            try
            {
                Content.Get().Neighborhood.MoveOut(houseID);
            }
            catch
            {
                family.Budget = oldBudget;
                family.ValueInArch = oldValueInArch;
                throw;
            }
            // BUDGET-globals B1 row 18: the original eviction ends with SetBudget; a lot still open for this family follows it.
            if (vm?.TS1State?.CurrentFamily == family) vm.TS1State.SetBudget(vm, family.Budget, "EvictLot");
            TS1NeighPanel.SelectHouse(houseID);
        }

        public override void GameResized()
        {
            base.GameResized();
            Bg.Position = (new Vector2(ScreenWidth, ScreenHeight)) / 2;
            World?.GameResized();
        }

        public void Initialize(string propertyName, bool external)
        {
            GameFacade.CurrentCityName = propertyName;
            ZoomLevel = 1; //screen always starts at near zoom
            InitializeLot(propertyName, external);
        }

        private int SwitchLot = -1;

        /// <summary>
        /// SPEC-BETA2: Android Back button during gameplay. There is no dedicated pause-menu widget, so Back uses the
        /// existing speed control: it pauses (0x) from any running speed and restores the remembered speed from pause.
        /// A blocked VM (speed -1, e.g. mid-transition) is left untouched.
        /// </summary>
        private int BackPauseResumeSpeed = 1;
        public void TogglePauseForBackButton()
        {
            if (vm == null) return;
            if (vm.SpeedMultiplier == 0)
            {
                ChangeSpeedTo(BackPauseResumeSpeed > 0 ? BackPauseResumeSpeed : 1);
            }
            else if (vm.SpeedMultiplier > 0)
            {
                BackPauseResumeSpeed = vm.SpeedMultiplier;
                ChangeSpeedTo(0);
            }
        }

        public void ChangeSpeedTo(int speed)
        {
            //0 speed is 0x
            //1 speed is 1x
            //2 speed is 3x
            //3 speed is 10x

            if (vm == null) return;
            if (vm.SpeedMultiplier == -1) return;

            switch (vm.SpeedMultiplier)
            {
                case 0:
                    switch (speed)
                    {
                        case 1:
                            HITVM.Get().PlaySoundEvent(UISounds.SpeedPTo1); break;
                        case 2:
                            HITVM.Get().PlaySoundEvent(UISounds.SpeedPTo2); break;
                        case 3:
                            HITVM.Get().PlaySoundEvent(UISounds.SpeedPTo3); break;
                    }
                    break;
                case 1:
                    switch (speed)
                    {
                        case 0:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed1ToP); break;
                        case 2:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed1To2); break;
                        case 3:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed1To3); break;
                    }
                    break;
                case 3:
                    switch (speed)
                    {
                        case 0:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed2ToP); break;
                        case 1:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed2To1); break;
                        case 3:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed2To3); break;
                    }
                    break;
                case 10:
                    switch (speed)
                    {
                        case 0:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed3ToP); break;
                        case 1:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed3To1); break;
                        case 2:
                            HITVM.Get().PlaySoundEvent(UISounds.Speed3To2); break;
                    }
                    break;
            }

            switch (speed)
            {
                case 0: vm.SpeedMultiplier = 0; break;
                case 1: vm.SpeedMultiplier = 1; break;
                case 2: vm.SpeedMultiplier = 3; break;
                case 3: vm.SpeedMultiplier = 10; break;
            }
            vm.ResetTickAlign();
        }

        // SPEC-OPT-02 B2/B3: automatic pause while the window is not focused (Sim In Background off).
        private bool? LastWindowFocused;
        private bool FocusPausePending;
        private int FocusPauseSpeed; // ChangeSpeedTo index in effect before the automatic pause (0 = paused)
        /// <summary>Last UpdateState.TouchMode seen by this screen (touch input ignores Edge Scrolling).</summary>
        public bool LastTouchMode;

        private static int LiveSpeedIndex(int multiplier)
        {
            switch (multiplier)
            {
                case 0: return 0;
                case 1: return 1;
                case 3: return 2;
                case 10: return 3;
                default: return -1; // -1: simless lot or not in live mode
            }
        }

        /// <summary>
        /// SPEC-OPT-02 B2-B4: called when the window gains or loses focus. Option off, focus lost in live mode: remember the
        /// speed (paused included) and pause like the pause button. Focus regained with an automatic pause pending: restore the
        /// remembered speed, unless the speed changed meanwhile. Option on: nothing. Returns true when it paused or restored.
        /// </summary>
        public bool OnWindowFocusChanged(bool active)
        {
            if (vm == null) { FocusPausePending = false; return false; }
            if (!active)
            {
                if (GlobalSettings.Default.SimInBackground || FocusPausePending) return false;
                if (Frontend?.MainPanel != null && Frontend.MainPanel.Mode != UIMainPanelMode.LIVE) return false;
                var index = LiveSpeedIndex(vm.SpeedMultiplier);
                if (index < 0) return false;
                FocusPauseSpeed = index;
                FocusPausePending = true;
                if (index != 0) ChangeSpeedTo(0);
                return true;
            }
            if (!FocusPausePending) return false;
            FocusPausePending = false;
            if (vm.SpeedMultiplier != 0) return false; // the speed changed while unfocused: keep it
            if (FocusPauseSpeed != 0) ChangeSpeedTo(FocusPauseSpeed);
            return true;
        }

        public override void Update(FSO.Common.Rendering.Framework.Model.UpdateState state)
        {
            GameFacade.Game.IsFixedTimeStep = (vm == null || vm.Ready);
            LastTouchMode = state.TouchMode;
            if (LastWindowFocused != state.WindowFocused)
            {
                if (LastWindowFocused != null) OnWindowFocusChanged(state.WindowFocused);
                LastWindowFocused = state.WindowFocused;
            }
            
            Visible = World?.Visible != false && World?.State.Cameras.HideUI != true;
            GameFacade.Game.IsMouseVisible = Visible;

            // FORK-01p: a focused text field (dialog name entry, CAS, cheat box) owns the keyboard; no speed hotkeys while typing.
            bool typingCheat = (CheatMenu != null && CheatMenu.Visible) || state.InputManager?.GetFocus() != null;
            if (!typingCheat)
            {
                if (state.NewKeys.Contains(Keys.D1)) ChangeSpeedTo(1);
                if (state.NewKeys.Contains(Keys.D2)) ChangeSpeedTo(2);
                if (state.NewKeys.Contains(Keys.D3)) ChangeSpeedTo(3);
                if (state.NewKeys.Contains(Keys.P)) ChangeSpeedTo(0);
                if (state.NewKeys.Contains(Keys.D0))
                {
                    //frame advance
                    ChangeSpeedTo(1);
                    GameThread.NextUpdate((FSO.Common.Rendering.Framework.Model.UpdateState ustate) => ChangeSpeedTo(0));
                }
            }
            base.Update(state);

            if (state.NewKeys.Contains(Microsoft.Xna.Framework.Input.Keys.F12) && GraphicsModeControl.Mode != GlobalGraphicsMode.Full2D)
            {
                GraphicsModeControl.ChangeMode((GraphicsModeControl.Mode == GlobalGraphicsMode.Full3D) ? GlobalGraphicsMode.Hybrid2D : GlobalGraphicsMode.Full3D);
            }

            /*
            if (state.NewKeys.Contains(Keys.F12))
            {
                ChangeSpeedTo(1);
                //running 10000 ticks
                var timer = new System.Diagnostics.Stopwatch();
                timer.Start();

                for (int i=0; i<10000; i++)
                {
                    vm.Tick();
                }

                timer.Stop();
                UIScreen.GlobalShowDialog(new UIMobileAlert(new UIAlertOptions() {
                    Title = "Benchmark",
                    Message = "10000 ticks took " + timer.ElapsedMilliseconds + "ms."
                }), true);
            }
            */

            if (World != null)
            {
                //stub smooth zoom?
            }

            if (SwitchLot > 0 && UITravelTransition.Enabled && !UITravelTransition.Active)
            {
                // DF-UI-06/07: travelling with Sims between lots keeps the original vehicle loading picture (taxi, trolley, SUV, limo, balloon),
                // distinct from solo map/lot/CAS diagonal blueprint transitions.
                var target = SwitchLot;
                SwitchLot = -1;
                UITravelTransition.RunSimTravel(UITravelTransition.RegionOfLot(target), () =>
                {
                    if (vm == null) return;
                    SwitchLot = target;
                    SwitchToPendingLot();
                });
            }
            if (SwitchLot > 0) SwitchToPendingLot();
            //vm.Context.Clock.Hours = 12;
            if (vm != null) vm.Update();

            //SaveHouseButton_OnButtonClick(null);
        }

        private void SwitchToPendingLot()
        {
            if (!Downtown) SavedLot = vm.Save();
            if (ActiveFamily != null && SwitchLot == ActiveFamily.HouseNumber)
            {
                Downtown = false;
                if (SavedLot != null)
                {
                    InitializeLot(SavedLot);
                    SavedLot = null;
                }
                else
                {
                    InitializeLot(Content.Get().Neighborhood.GetHousePath(SwitchLot), false);
                }
            }
            else
            {
                Downtown = true;
                InitializeLot(Content.Get().Neighborhood.GetHousePath(SwitchLot), false);
            }
            SwitchLot = -1;
        }

        public override void PreDraw(UISpriteBatch batch)
        {
            base.PreDraw(batch);
            vm?.PreDraw();
        }

        public void CleanupLastWorld()
        {
            if (vm == null) return;

            //clear our cache too, if the setting lets us do that
            TimedReferenceController.Clear();
            TimedReferenceController.Clear();

            if (ZoomLevel < 4) ZoomLevel = 5;
            vm.Context.Ambience.Kill();
            foreach (var ent in vm.Entities)
            { //stop object sounds
                var threads = ent.SoundThreads;
                for (int i = 0; i < threads.Count; i++)
                {
                    threads[i].Sound.RemoveOwner(ent.ObjectID);
                }
                threads.Clear();
            }
            vm.CloseNet(VMCloseNetReason.LeaveLot);
            GameFacade.Scenes.Remove(World);
            World.Dispose();
            //LotControl.Dispose();
            this.Remove(LotControl);
            this.Remove(Frontend);
            vm.SuppressBHAVChanges();
            vm = null;
            World = null;
            Driver = null;
            LotControl = null;
            // SPEC-BETA2 (FIX-C): the teardown above dropped the last screen references to the lot's managed
            // graph — world render state, VM entities/avatars, object pools. Collect exactly once at this
            // loading/travel boundary (never per frame; the early return above keeps first-entry loads free)
            // so the destination — neighborhood, CAS or the next lot — does not carry the old lot in gen2
            // until some random future collection. TimedReferenceController.Clear above already dereferenced
            // the provider texture caches; this pass collects them and the World/VM graph while the travel
            // transition hides the cost. Used by ExitLot, lot switches and CAS move-in hand-offs alike.
            GC.Collect(2, GCCollectionMode.Optimized);
            GC.WaitForPendingFinalizers();
        }

        private VMMarshal SavedLot;

        public void InitializeLot()
        {
            CleanupLastWorld();
            World = new FSO.LotView.World(GameFacade.GraphicsDevice);

            World.Opacity = 1;
            GameFacade.Scenes.Add(World);

            var globalLink = new VMTS1GlobalLinkStub();
            Driver = new VMServerDriver(globalLink);

            vm = new VM(new VMContext(World), Driver, new UIHeadlineRendererProvider());
            vm.ListenBHAVChanges();
            vm.Init();

            LotControl = new UILotControl(vm, World);
            this.AddAt(0, LotControl);

            if (m_ZoomLevel > 3)
            {
                World.Visible = false;
                LotControl.Visible = false;
            }

            ZoomLevel = Math.Max(ZoomLevel, 4);

            if (IDEHook.IDE != null) IDEHook.IDE.StartIDE(vm);

            vm.OnFullRefresh += VMRefreshed;
            //vm.OnEODMessage += LotControl.EODs.OnEODMessage;
            vm.OnRequestLotSwitch += VMLotSwitch;
            vm.OnGenericVMEvent += Vm_OnGenericVMEvent;
        }

        public void InitializeLot(VMMarshal marshal)
        {
            InitializeLot();
            vm.MyUID = 65537;
            vm.Load(marshal);

            if (ActiveFamily != null)
            {
                // Dayframe (DF-UI-07): solo away trips (Downtown, Studio Town, Magic Town) narrow RuntimeSubset via SelectOneMember;
                // restore the full household before attaching ActiveFamily to the returned home lot so every resident remains selectable.
                if (!Downtown) ActiveFamily.SelectWholeFamily();
                vm.TS1State.ActivateFamily(vm, ActiveFamily);
            }

            var settings = GlobalSettings.Default;
            // Dayframe (DF-VM-08): the local client joins as MyUID, the id the UI and its commands act as (see the other InitializeLot).
            var myClient = new VMNetClient
            {
                PersistID = vm.MyUID,
                RemoteIP = "local",
                AvatarState = new VMNetAvatarPersistState()
                {
                    Name = settings.LastUser ?? "",
                    DefaultSuits = new VMAvatarDefaultSuits(settings.DebugGender),
                    BodyOutfit = settings.DebugBody,
                    HeadOutfit = settings.DebugHead,
                    PersistID = vm.MyUID,
                    SkinTone = (byte)settings.DebugSkin,
                    Gender = (short)(settings.DebugGender ? 1 : 0),
                    Permissions = FSO.SimAntics.Model.TSOPlatform.VMTSOAvatarPermissions.Admin,
                    Budget = 1000000
                }

            };

            var server = (VMServerDriver)Driver;
            server.ConnectClient(myClient);

            GameFacade.Cursor.SetCursor(CursorType.Normal);
            ZoomLevel = 1;

            Frontend = new UISimitoneFrontend(this);
            this.Add(Frontend);
            BringOverlaysToFront();
        }

        public void ShowLoadErrors(List<VMLoadError> errors, bool verbose)
        {
            var errorMsg = GameFacade.Strings.GetString("153", "16");

            if (verbose)
            {
                errorMsg += "\n";
                foreach (var error in errors)
                {
                    errorMsg += "\n" + error.ToString();
                }
            }

            //signal thru the VM so we can stop time appropriately
            vm.LastSpeedMultiplier = vm.SpeedMultiplier;
            vm.SpeedMultiplier = 0;
            vm.SignalDialog(new VMDialogInfo
            {
                Block = true,
                Caller = null,
                Yes = "OK",
                DialogID = 0,
                Title = GameFacade.Strings.GetString("153", "17"),
                Message = errorMsg,
            });

            /*
            CloseAlert = new UIMobileAlert(new FSO.Client.UI.Controls.UIAlertOptions
            {
                Title = GameFacade.Strings.GetString("153", "17"), //missing objects!
                Message = errorMsg,
                Buttons = UIAlertButton.Ok(
                        (b) => { CloseAlert.Close(); CloseAlert = null; }
                        )
            });
            */
        }

        public void InitializeLot(string lotName, bool external)
        {
            if (lotName == "" || lotName[0] == '!') return;
            InitializeLot();
            
            if (!external)
            {
                if (!Downtown && ActiveFamily != null)
                {
                    ActiveFamily.SelectWholeFamily();
                    vm.TS1State.ActivateFamily(vm, ActiveFamily);
                }
                BlueprintReset(lotName, null);
                
                if (vm.LoadErrors.Count > 0) GameThread.NextUpdate((state) => ShowLoadErrors(vm.LoadErrors, true));

                vm.MyUID = 65537;
                var settings = GlobalSettings.Default;
                // Dayframe (DF-VM-08): the local client joins as MyUID (65537), the id the UI and every command it sends act as, so the
                // join binds the player's Sim to it. With PersistID 1 the join took 65537 away from the house's selected Sim and no Sim
                // answered to MyUID until Space or a portrait: Buy mode then found no buyer and charged nothing.
                var myClient = new VMNetClient
                {
                    PersistID = vm.MyUID,
                    RemoteIP = "local",
                    AvatarState = new VMNetAvatarPersistState()
                    {
                        Name = settings.LastUser ?? "",
                        DefaultSuits = new VMAvatarDefaultSuits(settings.DebugGender),
                        BodyOutfit = settings.DebugBody,
                        HeadOutfit = settings.DebugHead,
                        PersistID = vm.MyUID,
                        SkinTone = (byte)settings.DebugSkin,
                        Gender = (short)(settings.DebugGender ? 1 : 0),
                        Permissions = FSO.SimAntics.Model.TSOPlatform.VMTSOAvatarPermissions.Admin,
                        Budget = 1000000
                    }
                };

                if (Downtown)
                {
                    var ngbh = Content.Get().Neighborhood;
                    var crossData = ngbh.GameState;
                    var neigh = ngbh.GetNeighborIDForGUID(crossData.DowntownSimGUID);
                    if (neigh != null) {
                        var inv = ngbh.GetInventoryByNID(neigh.Value);
                        if (inv != null) {
                            var hr = inv.FirstOrDefault(x => x.Type == 2 && x.GUID == 7)?.Count ?? 0;
                            var min = inv.FirstOrDefault(x => x.Type == 2 && x.GUID == 8)?.Count ?? 0;
                            Driver.SendCommand(new VMNetSetTimeCmd()
                            {
                                Hours = hr,
                                Minutes = min,
                            });
                        }
                    }
                }

                var server = (VMServerDriver)Driver;
                server.ConnectClient(myClient);
                LoadSurrounding(short.Parse(lotName.Substring(lotName.Length - 6, 2)));

                GameFacade.Cursor.SetCursor(CursorType.Normal);
                ZoomLevel = 1;
            }

            Frontend = new UISimitoneFrontend(this);
            this.Add(Frontend);
            BringOverlaysToFront();
        }

        public void LoadSurrounding(short houseID)
        {
            return;
            var surrounding = new NBHm(new OBJ(File.OpenRead(@"C:\Users\Rhys\Desktop\fso 2018\nb4.obj")));
            NBHmHouse myH = null;
            var myHeight = vm.Context.Blueprint.InterpAltitude(new Vector3(0, 0, 0));
            if (!surrounding.Houses.TryGetValue(houseID, out myH)) return;
            foreach (var house in surrounding.Houses)
            {
                if (house.Key == houseID) continue;
                var h = house.Value;
                //let's make their lot as a surrounding lot
                var gd = World.State.Device;
                var subworld = World.MakeSubWorld(gd);
                subworld.Initialize(gd);
                var tempVM = new VM(new VMContext(subworld), new VMServerDriver(new VMTSOGlobalLinkStub()), new VMNullHeadlineProvider());
                tempVM.Init();
                BlueprintReset(Content.Get().Neighborhood.GetHousePath(house.Key), tempVM);
                subworld.State.Level = 5;
                var subHeight = tempVM.Context.Blueprint.InterpAltitude(new Vector3(0, 0, 0));
                tempVM.Context.Blueprint.BaseAlt = (int)Math.Round(((subHeight - myHeight) + myH.Position.Y - h.Position.Y) / tempVM.Context.Blueprint.TerrainFactor);
                subworld.UseFade = false;
                subworld.GlobalPosition = new Vector2((myH.Position.X - h.Position.X), (myH.Position.Z - h.Position.Z));

                foreach (var obj in tempVM.Entities)
                {
                    obj.Position = obj.Position;
                }

                vm.Context.Blueprint.SubWorlds.Add(subworld);
            }
            vm.Context.World.InitSubWorlds();
        }

        public void BlueprintReset(string path, VM vm)
        {
            string filename = Path.GetFileName(path);
            bool isSurrounding = true;
            if (vm == null)
            {
                isSurrounding = false;
                vm = this.vm;
            }
            try
            {
                using (var file = new BinaryReader(File.OpenRead(Path.Combine(FSOEnvironment.UserDir, "LocalHouse/") + filename.Substring(0, filename.Length - 4) + ".fsov")))
                {
                    var marshal = new FSO.SimAntics.Marshals.VMMarshal();
                    marshal.Deserialize(file);
                    //vm.SendCommand(new VMStateSyncCmd()
                    //{
                    //    State = marshal
                    //});

                    vm.Load(marshal);
                    vm.Reset();
                }
            }
            catch (Exception)
            {
                var floorClip = Rectangle.Empty;
                var offset = new Point();
                var targetSize = 0;

                var isIff = path.EndsWith(".iff");
                short jobLevel = -1;
                if (isIff) jobLevel = short.Parse(path.Substring(path.Length - 6, 2));
                vm.SendCommand(new VMBlueprintRestoreCmd
                {
                    JobLevel = jobLevel,
                    XMLData = File.ReadAllBytes(path),
                    IffData = isIff,

                    FloorClipX = floorClip.X,
                    FloorClipY = floorClip.Y,
                    FloorClipWidth = floorClip.Width,
                    FloorClipHeight = floorClip.Height,
                    OffsetX = offset.X,
                    OffsetY = offset.Y,
                    TargetSize = targetSize
                });
            }

            var isSimless = (ActiveFamily == null && !isSurrounding);
            vm.SpeedMultiplier = -1;
            vm.Tick();
            vm.SpeedMultiplier = 1;

            if (isSimless)
            {
                vm.SpeedMultiplier = -1;
            }
            // BUDGET-globals B2: global 32 is 1 only for an edit-mode entry with no family on a lot the rules name (zoned lots, Downtown,
            // Vacation, Studio Town, Magic Town); an unregistered lot with no family stays 0 with a budget of 0.
            vm.TS1State.SetFreeBuildMode(vm, isSimless);
        }


        private void Vm_OnGenericVMEvent(VMEventType type, object data)
        {
            switch (type)
            {
                case VMEventType.TS1BuildBuyChange:
                    Frontend?.ModeSwitcher?.UpdateBuildBuy();
                    Frontend?.DesktopUCP?.UpdateBuildBuy();
                    break;
            }
        }

        private void VMLotSwitch(uint lotId)
        {
            vm.SpeedMultiplier = 0;
            if ((short)lotId == -1)
            {
                lotId = (uint)ActiveFamily.HouseNumber;
            }
            SwitchLot = (int)lotId;
        }

        private void VMRefreshed()
        {
            if (vm == null) return;
            LotControl.ActiveEntity = null;
            LotControl.RefreshCut();
        }

        private void SaveHouseButton_OnButtonClick(UIElement button)
        {
            if (vm == null) return;

            var exporter = new VMWorldExporter();
            Directory.CreateDirectory(Path.Combine(FSOEnvironment.UserDir, "Blueprints/cas.xml"));
            exporter.SaveHouse(vm, Path.Combine(FSOEnvironment.UserDir, "Blueprints/cas.xml"));
            var marshal = vm.Save();
            Directory.CreateDirectory(Path.Combine(FSOEnvironment.UserDir, "LocalHouse/"));
            using (var output = new FileStream(Path.Combine(FSOEnvironment.UserDir, "LocalHouse/cas.fsov"), FileMode.Create))
            {
                marshal.SerializeInto(new BinaryWriter(output));
            }
        }

        private UIMobileAlert CloseAlert;
        public override bool CloseAttempt()
        {
            if (CloseAlert != null) return true;

            GameThread.NextUpdate(x =>
            {
                if (CloseAlert == null)
                {
                    var canSave = vm != null;
                    CloseAlert = new UIMobileAlert(new FSO.Client.UI.Controls.UIAlertOptions
                    {
                        Title = GameFacade.Strings.GetString("153", "1"), //quit?
                        Message = GameFacade.Strings.GetString("153", canSave?"6":"2"), //are you sure (2), save before quitting (3)
                        Buttons = 
                        canSave?
                        UIAlertButton.YesNoCancel(
                            (b) => { if (TryPersistence(Save)) GameFacade.Game.Exit(); },
                            (b) => { GameFacade.Game.Exit(); },
                            (b) => { CloseAlert.Close(); CloseAlert = null; }
                            )
                        :
                        UIAlertButton.YesNo(
                            (b) => { GameFacade.Game.Exit(); },
                            (b) => { CloseAlert.Close(); CloseAlert = null; }
                            )
                    });
                    GlobalShowDialog(CloseAlert, true);
                }
            });
            return false;
        }

        public void ReturnToNeighbourhood()
        {
            if (CloseAlert == null)
            {
                CloseAlert = new UIMobileAlert(new FSO.Client.UI.Controls.UIAlertOptions
                {
                    Title = GameFacade.Strings.GetString("153", "3"), //save
                    Message = GameFacade.Strings.GetString("153", "4"), //Do you want to save the game?
                    Buttons =
                    UIAlertButton.YesNoCancel(
                        (b) => { CompleteNeighbourhoodReturn(true); },
                        (b) => { CompleteNeighbourhoodReturn(false); },
                        (b) => { CloseAlert.Close(); CloseAlert = null; }
                        )
                });
                GlobalShowDialog(CloseAlert, true);
            }
        }

        private void CompleteNeighbourhoodReturn(bool save)
        {
            // DF-UI-06: save or reload before the transition so a failure shows on the lot and the lot is paused under the picture.
            // Reload before disposing the VM: a read failure must leave the lot open.
            if (!TryPersistence(() =>
            {
                if (save) Save();
                else Content.Get().Neighborhood.ReloadCurrent();
            })) return;

            if (vm != null) vm.SpeedMultiplier = 0;
            var alert = CloseAlert;
            CloseAlert = null;
            if (alert != null) UIScreen.RemoveDialog(alert);
            UITravelTransition.RunDiagonal("df_trans_lot_exit.png", () =>
            {
                ExitLot();
                ActiveFamily = null;
                var travel = Content.Get().Neighborhood.GameState;
                travel.ActiveFamily = null;
                travel.DowntownSimGUID = 0;
                travel.LotTransitInfo = 0;
            });
        }

        public void SaveWithFeedback()
        {
            TryPersistence(Save);
        }

        private bool TryPersistence(Action action)
        {
            return TryPersistence(action, ShowPersistenceError);
        }

        /// <summary>
        /// FS-05: runs a save or a reload of the lot screen. A file error, or a failure while the lot data is prepared for
        /// saving (LotSaveException), is reported and returns false, so the caller keeps the lot open. The save transaction
        /// touches no existing file before every new file is written, so the files are as they were. Fatal errors propagate.
        /// </summary>
        public static bool TryPersistence(Action action, Action<Exception> report)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception error) when (IsRecoverablePersistenceError(error))
            {
                Console.Error.WriteLine(error);
                report?.Invoke(error);
                return false;
            }
        }

        public static bool IsRecoverablePersistenceError(Exception error)
        {
            return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is LotSaveException;
        }

        /// <summary>Errors no handler should catch: the process cannot go on safely after them.</summary>
        public static bool IsFatalError(Exception error)
        {
            return error is OutOfMemoryException || error is StackOverflowException || error is AccessViolationException
                || error is System.Threading.ThreadAbortException || error is InsufficientExecutionStackException;
        }

        private void ShowPersistenceError(Exception error)
        {
            GlobalShowDialog(new UIMobileAlert(new UIAlertOptions
            {
                Title = Localize("Save / reload failed", "Falha ao salvar / recarregar"),
                Message = Localize(
                    "The current lot remains open. Please resolve the file error and retry, or cancel.\n",
                    "O lote atual permanece aberto. Resolva o erro de arquivo e tente novamente ou cancele.\n") + error.Message,
                Buttons = UIAlertButton.Ok()
            }), true);
        }

        /// <summary>
        /// FS-05: runs one step of Save. A failure that is not already a save error is reported as a LotSaveException,
        /// so it reaches the save dialog instead of ending the session. Fatal errors propagate.
        /// </summary>
        private static T SaveStep<T>(string what, Func<T> step)
        {
            try
            {
                return step();
            }
            catch (Exception error) when (!IsRecoverablePersistenceError(error) && !IsFatalError(error))
            {
                throw new LotSaveException(
                    Localize("Saving failed while preparing ", "Falha ao salvar ao preparar ") + what + ": " + error.Message, error);
            }
        }

        public void Save()
        {
            //save the house first
            var iff = new IffFile();
            // FS-05: nothing is written before SaveHouseAndNeighbourhood, so a failure in these steps leaves every file as it was.
            SaveStep("the lot state", () =>
            {
                vm.TS1State.UpdateSIMI(vm);
                var marshal = vm.Save();
                var fsov = new FSOV();
                fsov.ChunkLabel = "Simitone Lot Data";
                fsov.ChunkID = 1;
                fsov.ChunkProcessed = true;
                fsov.ChunkType = "FSOV";
                fsov.AddedByPatch = true;

                using (var stream = new MemoryStream())
                {
                    marshal.SerializeInto(new BinaryWriter(stream));
                    fsov.Data = stream.ToArray();
                }

                iff.AddChunk(fsov);

                var simi = vm.TS1State.SimulationInfo;
                simi.ChunkProcessed = true;
                simi.AddedByPatch = true;
                iff.AddChunk(simi);
                return iff;
            });

            SaveStep("the lot thumbnail", () =>
            {
                Texture2D roofless = null;
                var thumb = World.GetLotThumb(GameFacade.GraphicsDevice, (tex) => roofless = FSO.Common.Utils.TextureUtils.Decimate(tex, GameFacade.GraphicsDevice, 2, false));
                thumb = FSO.Common.Utils.TextureUtils.Decimate(thumb, GameFacade.GraphicsDevice, 2, false);

                var tPNG = GeneratePNG(thumb);
                tPNG.ChunkID = 513;
                iff.AddChunk(tPNG);

                var rPNG = GeneratePNG(roofless);
                rPNG.ChunkID = 512;
                iff.AddChunk(rPNG);
                return iff;
            });

            // The save transaction reports its own failures as IO errors; anything else is reported as a LotSaveException.
            var house = vm.GetGlobalValue(10);
            SaveStep("the save files", () => Content.Get().Neighborhood.SaveHouseAndNeighbourhood(house, iff));
        }

        public PNG GeneratePNG(Texture2D data)
        {
            var png = new PNG();
            using (var stream = new MemoryStream())
            {
                data.SaveAsPng(stream, data.Width, data.Height);
                png.data = stream.ToArray();
            }

            png.ChunkLabel = "Lot Thumbnail";
            png.ChunkProcessed = true;
            png.ChunkType = "PNG_";
            png.AddedByPatch = true;

            return png;
        }

        public void ExitLot()
        {
            SwitchLot = -1;
            CleanupLastWorld();
            NeighSelection(NeighSelectionMode.Normal);
            Downtown = false;
            SavedLot = null;
        }
    }

    public enum NeighSelectionMode
    {
        Normal,
        MoveIn,
        MoveInMagic
    }

    /// <summary>
    /// FS-05: a save that failed for a reason other than a file error, for example while the lot data or its thumbnail
    /// was prepared. The lot stays open and the files are as they were.
    /// </summary>
    public sealed class LotSaveException : Exception
    {
        public LotSaveException(string message, Exception inner) : base(message, inner) { }
    }
}

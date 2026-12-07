using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;
using FSO.Client.UI.Controls;

namespace Simitone.Client.UI.Panels
{
    public class UIMainPanel : UIContainer
    {
        private float _CurWidth;
        public float CurWidth
        {
            get
            {
                return _CurWidth;
            }
            set
            {
                _CurWidth = value;
                UpdateWidth();
            }
        }

        /// <summary>
        /// DF-UI-08 (0054): the ultra-subtle blueprint grid (8%) and the delicate 1 px flat gold top rule over the translucent bar.
        /// It sits right after the bar stripe in the child order, so every control of the panel draws above it. The grid skips the
        /// 52 px shaped end piece and the rule runs to the tip of the right-hand stripe, so the bar meets the Desktop arc cleanly.
        /// </summary>
        private class UIBarOverlay : UIElement
        {
            private static readonly Color GridColor = new Color(104, 140, 206) * 0.08f;
            private readonly UIMainPanel Panel;

            public UIBarOverlay(UIMainPanel panel)
            {
                Panel = panel;
            }

            public override void Draw(UISpriteBatch batch)
            {
                float w = Panel.CurWidth;
                if (!Visible || Panel.ShowingSelect || w <= 0f) return;

                int left = (int)Math.Min(w, 211f);
                if (left > 24) UIBlueprintStyle.DrawGrid(this, batch, new Rectangle(0, 0, left, 128), 24, GridColor);
                if (w > 264f) UIBlueprintStyle.DrawGrid(this, batch, new Rectangle(264, 0, (int)w - 264, 128), 24, GridColor);

                var p0 = LocalPoint(Vector2.Zero);
                var p1 = LocalPoint(new Vector2(w + 32f, 0f));
                int x0 = (int)Math.Round(p0.X);
                int x1 = (int)Math.Round(p1.X);
                int y = (int)Math.Round(p0.Y);
                if (x1 > x0) batch.Draw(TextureGenerator.GetPxWhite(batch.GraphicsDevice), new Rectangle(x0, y, x1 - x0, 1), UIStyle.Current.Accent * 0.92f);
            }
        }

        private Texture2D Div;
        private Texture2D WhitePx;
        private Rectangle DivRect;
        private UIDiagonalStripe Diag;
        public UISubpanel SubPanel;
        public TS1GameScreen Game;

        public UIStencilButton FloorUpBtn;
        public UIStencilButton FloorDownBtn;
        public UILabel FloorLabel;
        public UILabel FloorLabelShadow;
        public UICategorySwitcher Switcher;
        public UIImage Divider;
        public UIStencilButton HideButton;
        public bool ShowingSelect;

        public UISwitchAvatarPanel SwitchAvatar;
        public bool PanelActive;
        public UIMainPanelMode Mode;

        public event Action OnEndSelect;
        public event Action<UIMainPanelMode> ModeChanged;

        public string[] FloorNames = FSO.Client.GameContent.ContentStrings.Locale.GetFloorNames();
        public string[] DefaultFloorNames = new string[]
        {
            "1st",
            "2nd",
            "3rd",
            "4th",
            "5th"
        };
        public int LastFloor = -1;

        private List<UICategory> LiveCategories = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "df_live_motives.png" },
            new UICategory() { ID = 1, IconName = "df_live_job.png" },
            new UICategory() { ID = 2, IconName = "df_live_personality.png" },
            new UICategory() { ID = 3, IconName = "df_live_relationships.png" },
            new UICategory() { ID = 4, IconName = "df_live_inventory.png" }
        };


        private List<UICategory> BuyCategories = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "cat_seat.png" },
            new UICategory() { ID = 1, IconName = "cat_surf.png" },
            new UICategory() { ID = 2, IconName = "cat_appl.png" },
            new UICategory() { ID = 3, IconName = "cat_elec.png" },
            new UICategory() { ID = 4, IconName = "cat_plum.png" },
            new UICategory() { ID = 5, IconName = "cat_deco.png" },
            new UICategory() { ID = 6, IconName = "cat_misc.png" },
            new UICategory() { ID = 7, IconName = "cat_ligt.png" },
        };

        // Dayframe ADR-018: 9th Buy category ("Experimental") shown only on residential lots (UICatalogMode.Normal).
        private List<UICategory> BuyCategoriesWithExperimental = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "cat_seat.png" },
            new UICategory() { ID = 1, IconName = "cat_surf.png" },
            new UICategory() { ID = 2, IconName = "cat_appl.png" },
            new UICategory() { ID = 3, IconName = "cat_elec.png" },
            new UICategory() { ID = 4, IconName = "cat_plum.png" },
            new UICategory() { ID = 5, IconName = "cat_deco.png" },
            new UICategory() { ID = 6, IconName = "cat_misc.png" },
            new UICategory() { ID = 7, IconName = "cat_ligt.png" },
            new UICategory() { ID = UIBuyBrowsePanel.ExperimentalCategoryID, IconName = "cat_exp.png" },
        };

        private List<UICategory> BuildCategories = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "cat_build_arch.png" },
            new UICategory() { ID = 1, IconName = "cat_build_outs.png" },
            new UICategory() { ID = 2, IconName = "cat_build_objs.png" },
        };

        // Dayframe SPEC-OPT-02: one strip category per options group (0 general, 1 Play Options, 2 Graphics, 3 Tools).
        private List<UICategory> OptionsCategories = new List<UICategory>()
        {
            new UICategory() { ID = 0, IconName = "cat_opt_general.png" },
            new UICategory() { ID = 1, IconName = "cat_opt_play.png" },
            new UICategory() { ID = 2, IconName = "cat_opt_graphics.png" },
            new UICategory() { ID = 3, IconName = "cat_opt_tools.png" },
        };

        public UIMainPanel(TS1GameScreen game) : base()
        {
            Game = game;
            Diag = new UIDiagonalStripe(new Point(0, 128), UIDiagonalStripeSide.RIGHT, UIStyle.Current.BarBg);
            Add(Diag);
            Add(new UIBarOverlay(this));
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);
            var ui = Content.Get().CustomUI;
            Div = ui.Get("df_panel_div.png").Get(GameFacade.GraphicsDevice);

            if (!Game.Desktop)
            {
                var goldFlat = new Color(195, 159, 98);
                var hoverCol = Color.Lerp(UIBlueprintStyle.Ivory, goldFlat, 0.5f);
                FloorUpBtn = new UIStencilButton(ui.Get("df_level_up.png").Get(GameFacade.GraphicsDevice));
                FloorUpBtn.Position = new Vector2(80, 10);
                FloorUpBtn.Color = UIBlueprintStyle.Ivory;
                FloorUpBtn.ActiveColor = goldFlat;
                FloorUpBtn.HoverColor = hoverCol;
                FloorUpBtn.OnButtonClick += (b) => { if (Game.Level < 5) Game.Level++; };
                Add(FloorUpBtn);

                FloorDownBtn = new UIStencilButton(ui.Get("df_level_down.png").Get(GameFacade.GraphicsDevice));
                FloorDownBtn.Position = new Vector2(80, 68);
                FloorDownBtn.Color = UIBlueprintStyle.Ivory;
                FloorDownBtn.ActiveColor = goldFlat;
                FloorDownBtn.HoverColor = hoverCol;
                FloorDownBtn.OnButtonClick += (b) => { if (Game.Level > 1) Game.Level--; };
                Add(FloorDownBtn);

                FloorLabel = new UILabel();
                FloorLabel.CaptionStyle = FloorLabel.CaptionStyle.Clone();
                FloorLabel.CaptionStyle.Size = 15;
                FloorLabel.CaptionStyle.Color = UIStyle.Current.Text;
                FloorLabel.Alignment = TextAlignment.Middle | TextAlignment.Center;
                FloorLabel.Position = new Vector2(80, 64);
                FloorLabel.Size = new Vector2(51, 18);

                FloorLabelShadow = new UILabel();
                FloorLabelShadow.CaptionStyle = FloorLabel.CaptionStyle.Clone();
                FloorLabelShadow.Alignment = TextAlignment.Middle | TextAlignment.Center;
                FloorLabelShadow.Position = new Vector2(83, 67);
                FloorLabelShadow.Size = new Vector2(51, 18);
                FloorLabelShadow.CaptionStyle.Color = Color.Black * 0.5f;
                Add(FloorLabelShadow);
                Add(FloorLabel);

                Divider = new UIImage(ui.Get("df_divider.png").Get(GameFacade.GraphicsDevice));
                Divider.Position = new Vector2(146, 29);
                Add(Divider);
            }

            HideButton = new UIStencilButton(ui.Get("df_panel_hide.png").Get(GameFacade.GraphicsDevice));
            HideButton.Color = UIBlueprintStyle.Ivory;
            HideButton.ActiveColor = UIStyle.Current.Accent;
            HideButton.HoverColor = Color.Lerp(UIBlueprintStyle.Ivory, UIStyle.Current.Accent, 0.5f);
            HideButton.X = Game.UiWidth - (50 + 64 + 15);
            HideButton.Y = 26;
            HideButton.OnButtonClick += (b) => { Close(); };
            Add(HideButton);

            Switcher = new UICategorySwitcher();
            Switcher.Position = new Vector2(164 - (Game.Desktop ? 16 : 0), 0);
            Switcher.InitCategories(LiveCategories);
            Switcher.OnCategorySelect += Switcher_OnCategorySelect;
            Switcher.OnOpen += Switcher_OnOpen;
            Add(Switcher);
            
            foreach (var fade in GetFadeables())
            {
                fade.Opacity = 0;
            }

            Game.LotControl.QueryPanel.Position = new Vector2(53 + (Game.Desktop ? 25 : 0), -5);
            Add(Game.LotControl.QueryPanel);
            Game.LotControl.PickupPanel.Opacity = 0;
            Add(Game.LotControl.PickupPanel);

            CurWidth = 0;
        }

        private void Switcher_OnOpen()
        {
            var panel = SubPanel as UIBuyBrowsePanel;
            if (panel != null)
            {
                panel.Reset();
            }
        }

        public void SetMode(UIMainPanelMode mode)
        {
            if (mode == Mode) return;
            Mode = mode;

            Game.LotControl.World.State.BuildMode = 0;
            switch (mode)
            {
                case UIMainPanelMode.LIVE:
                    Switcher.InitCategories(LiveCategories);
                    break;
                case UIMainPanelMode.BUY:
                    Switcher.InitCategories(GetLotType(false) == UICatalogMode.Normal ? BuyCategoriesWithExperimental : BuyCategories);
                    Game.LotControl.World.State.BuildMode = 1;
                    break;
                case UIMainPanelMode.BUILD:
                    Switcher.InitCategories(BuildCategories);
                    Game.LotControl.World.State.BuildMode = 2;
                    break;
                case UIMainPanelMode.OPTIONS:
                    Switcher.InitCategories(OptionsCategories);
                    // Dayframe: no object stays held under the Options panel (object editing is off in Options).
                    if (Game.LotControl.ObjectHolder.Holding != null) Game.LotControl.ObjectHolder.Cancel();
                    break;
            }

            var live = (mode == UIMainPanelMode.LIVE);
            Game.LotControl.LiveMode = live;
            HideButton.Visible = live;

            ModeChanged?.Invoke(mode);
        }

        public void Switcher_OnCategorySelect(int obj)
        {
            UISubpanel panel = null;
            PlayOptionsPanel = null;
            GraphicsOptionsPanel = null;
            switch (Mode)
            {
                case UIMainPanelMode.LIVE:
                    switch (obj)
                    {
                        case 0:
                            panel = new UIMotiveSubpanel(Game); break;
                        case 1:
                            panel = new UIJobSubpanel(Game); break;
                        case 2:
                            panel = new UIPersonalitySubpanel(Game); break;
                        case 3:
                            panel = new UIRelationshipSubpanel(Game); break;
                        case 4:
                            panel = new UIInventorySubpanel(Game); break;
                    }
                    break;
                case UIMainPanelMode.BUY:
                    panel = new UIBuyBrowsePanel(Game, (sbyte)obj, GetLotType(false));
                    break;
                case UIMainPanelMode.BUILD:
                    panel = new UIBuyBrowsePanel(Game, (sbyte)obj, UICatalogMode.Build);
                    break;
                case UIMainPanelMode.OPTIONS:
                    // SPEC-OPT-02: strip category 1 shows the Play Options toggles.
                    if (obj == 1)
                    {
                        ShowPlayOptions();
                        return;
                    }
                    // DF-UI-03: strip category 2 (desktop only) shows the Graphics options toggles.
                    if (obj == 2)
                    {
                        ShowGraphicsOptions();
                        return;
                    }
                    // DF-UI-05: strip category 3 shows the tools.
                    if (obj == 3)
                    {
                        ShowToolsOptions();
                        return;
                    }
                    // DF-UI-05: the game category keeps Save, Neighbourhood, Hints & Help and Quit; Follow Sim moved to the Play
                    // options (as a toggle) and Debug and Cheats to the tools.
                    panel = new UIButtonSubpanel(Game, new UICatFunc[] {
                        new UICatFunc(GameFacade.Strings.GetString("145", "3"), "df_opt_save.png", () => { Game.SaveWithFeedback(); }),
                        new UICatFunc(GameFacade.Strings.GetString("145", "1"), "df_opt_neigh.png", () => { Game.ReturnToNeighbourhood(); }),
                        new UICatFunc(FSO.Client.GameContent.ContentStrings.LocalizeUI("Hints & Help", "Dicas & Ajuda"), "df_opt_help.png", () => {
                            UIMobileAlert alert = null;
                            var helpMsg = FSO.Client.GameContent.ContentStrings.LocalizeUI(
                                "• Tap any object or Sim to open the Pie Menu.\n• Drag with 1 finger to move the camera.\n• Pinch with 2 fingers to zoom or rotate.\n• Use the bottom-right panel to switch between Live, Buy, Build and Options.\n• Tap the active Sim icon to center camera.\n\nDayframe LSR (compatible with The Sims Complete Collection).",
                                "• Toque em qualquer objeto ou Sim para abrir o Menu Radial.\n• Arraste com 1 dedo para mover a câmera pelo lote.\n• Use pinça com 2 dedos para aplicar zoom ou rotacionar.\n• Use o painel inferior direito para alternar Modo Simulação, Compras, Construção e Opções.\n• Toque no ícone do Sim ativo para centralizar.\n\nDayframe LSR (motor compatível com The Sims Complete Collection).");
                            alert = new UIMobileAlert(new UIAlertOptions()
                            {
                                Title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Game Controls", "Controles do Jogo"),
                                Message = helpMsg,
                                Buttons = UIAlertButton.Ok((b) => { alert.Close(); })
                            });
                            UIScreen.GlobalShowDialog(alert, true);
                        }),
                        new UICatFunc(FSO.Client.GameContent.ContentStrings.Tr("@opt.about_btn"), "df_opt_about.png", () => {
                            UIMobileAlert alert = null;
                            alert = new UIMobileAlert(new UIAlertOptions()
                            {
                                Title = FSO.Client.GameContent.ContentStrings.Tr("@opt.about_title"),
                                Message = FSO.Client.GameContent.ContentStrings.Tr("@opt.about_message"),
                                Buttons = UIAlertButton.Ok((b) => { alert.Close(); })
                            });
                            UIScreen.GlobalShowDialog(alert, true);
                        }),
                        new UICatFunc(GameFacade.Strings.GetString("145", "5"), "df_opt_quit.png", () => { Game.CloseAttempt(); }),
                    });
                    break;
            }
            SetSubpanel(panel);
        }

        /// <summary>
        /// SPEC-OPT-01 F1/F6: flips the Free Will option, writes global 30 of the running lot, stores the setting and shows
        /// the new state. Returns the alert it shows.
        /// </summary>
        public UIMobileAlert ToggleFreeWill()
        {
            var on = ToggleFreeWillOption();
            UIMobileAlert alert = null;
            alert = new UIMobileAlert(new UIAlertOptions()
            {
                Title = GameFacade.Strings.GetString("145", "59"),
                Message = on
                    ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Free Will on. Your Sims will act on their own.", "Livre-arbítrio ativado. Seus Sims agirão sozinhos.")
                    : FSO.Client.GameContent.ContentStrings.LocalizeUI("Free Will off. Your Sims will wait for your orders.", "Livre-arbítrio desativado. Seus Sims esperarão suas ordens."),
                Buttons = UIAlertButton.Ok((b) => { alert.Close(); })
            });
            UIScreen.GlobalShowDialog(alert, true);
            return alert;
        }

        /// <summary>SPEC-OPT-01 F1/F6: flips Free Will, writes global 30 of the running lot and saves the setting. Returns the new value.</summary>
        public bool ToggleFreeWillOption()
        {
            var on = !FSO.SimAntics.VM.FreeWill;
            FSO.SimAntics.VM.SetFreeWill(on, Game.vm);
            GlobalSettings.Default.FreeWill = on;
            GlobalSettings.Default.Save();
            return on;
        }

        /// <summary>SPEC-OPT-02 B1: flips Sim In Background and saves the setting. Returns the new value.</summary>
        public bool ToggleSimInBackground()
        {
            var on = !GlobalSettings.Default.SimInBackground;
            GlobalSettings.Default.SimInBackground = on;
            GlobalSettings.Default.Save();
            return on;
        }

        /// <summary>SPEC-OPT-02 E1: flips Edge Scrolling and saves the setting. Returns the new value.</summary>
        public bool ToggleEdgeScrolling()
        {
            var on = !GlobalSettings.Default.EdgeScroll;
            GlobalSettings.Default.EdgeScroll = on;
            GlobalSettings.Default.Save();
            return on;
        }

        /// <summary>The Play Options subpanel <see cref="ShowPlayOptions"/> showed last (rebuilt after each toggle).</summary>
        public UIButtonSubpanel PlayOptionsPanel;

        /// <summary>DF-I18N-01b: host callback wired by Runtime.Frontend to persist settings.json cleanly.</summary>
        public static Func<string, bool> SaveWorkspaceLanguage;

        /// <summary>DF-I18N-01b: workspace language currently saved (may differ from active session language until restart).</summary>
        public static string SavedWorkspaceLanguageTag;

        /// <summary>DF-I18N-01b: active language dialog when opened from Options > Play.</summary>
        public UILanguageDialog LanguageDialog;

        /// <summary>Edge Scrolling is listed only for mouse input: touch input ignores it.</summary>
        public bool PlayOptionsShowEdgeScrolling => Game.Desktop && !Game.LastTouchMode;

        /// <summary>
        /// SPEC-OPT-02: Play Options subpanel (Options strip category 1). One icon button per option (UIText STR# 145
        /// index 59 Free Will, 65 Sim In Background, 62 Edge Scrolling), the icon showing the state (opt_*.png on,
        /// opt_*_off.png off); a click toggles the option, saves config.ini and rebuilds the subpanel with the new state.
        /// </summary>
        public UIButtonSubpanel ShowPlayOptions(bool animate = true)
        {
            UICatFunc Toggle(string label, bool on, string icon, Action toggle) => OptionToggle(label, on, icon, toggle, () => ShowPlayOptions(false));
            var funcs = new List<UICatFunc>
            {
                Toggle(GameFacade.Strings.GetString("145", "59"), FSO.SimAntics.VM.FreeWill, "opt_freewill", () => ToggleFreeWillOption()),
                Toggle(GameFacade.Strings.GetString("145", "65"), GlobalSettings.Default.SimInBackground, "opt_simbkg", () => ToggleSimInBackground()),
            };
            if (PlayOptionsShowEdgeScrolling)
                funcs.Add(Toggle(GameFacade.Strings.GetString("145", "62"), GlobalSettings.Default.EdgeScroll, "opt_edgescroll", () => ToggleEdgeScrolling()));
            // DF-UI-05: Follow Sim is a toggle here (it was an action with a dialog in the game category).
            if (Game.LotControl != null)
                funcs.Add(Toggle(FSO.Client.GameContent.ContentStrings.LocalizeUI("Follow Sim", "Seguir Sim"), Game.LotControl.AutoFollowSim, "df_opt_follow",
                    () => { Game.LotControl.AutoFollowSim = !Game.LotControl.AutoFollowSim; }));
            // DF-UI-05: switches the interface; the frontend, this panel included, is rebuilt on the next frame.
            funcs.Add(new UICatFunc(Game.Desktop
                    ? FSO.Client.GameContent.ContentStrings.LocalizeUI("Interface: Desktop", "Interface: Desktop")
                    : FSO.Client.GameContent.ContentStrings.LocalizeUI("Interface: Mobile", "Interface: Mobile"),
                "df_opt_uimode.png", () => { var desktop = !Game.Desktop; GameThread.NextUpdate((state) => Game.SwitchInterface(desktop)); }));
            // DF-UI-07: Mobile UI scale option (available in Mobile interface mode; rescales HUD live in place).
            if (!Game.Desktop)
            {
                funcs.Add(new UICatFunc(string.Format(
                        FSO.Client.GameContent.ContentStrings.LocalizeUI("UI Scale: {0}%", "Escala UI: {0}%"),
                        TS1GameScreen.CurrentMobileUIScale()),
                    "df_opt_uiscale.png", () => { GameThread.NextUpdate((state) => CycleMobileUIScale()); }));
            }
            // DF-I18N-01b: workspace language selector (saved for next restart).
            var displayLangTag = !string.IsNullOrWhiteSpace(SavedWorkspaceLanguageTag)
                ? SavedWorkspaceLanguageTag
                : FSO.Client.GameContent.ContentStrings.ActiveLanguageTag;
            var langOpt = UILanguageDialog.FindOption(displayLangTag);
            funcs.Add(new UICatFunc(
                FSO.Client.GameContent.ContentStrings.TrFormat("@opt.language_btn", langOpt.ShortCode),
                "df_opt_language.png",
                () => { OpenLanguageDialog(); }));

            PlayOptionsPanel = ShowOptionsSubpanel(funcs, animate);
            return PlayOptionsPanel;
        }

        /// <summary>DF-I18N-01b: opens the language selector modal above Options > Play.</summary>
        public UILanguageDialog OpenLanguageDialog()
        {
            if (LanguageDialog != null)
            {
                UIScreen.RemoveDialog(LanguageDialog);
                LanguageDialog = null;
            }
            string activeTag = FSO.Client.GameContent.ContentStrings.ActiveLanguageTag;
            string selectedTag = !string.IsNullOrWhiteSpace(SavedWorkspaceLanguageTag) ? SavedWorkspaceLanguageTag : activeTag;
            var dlg = new UILanguageDialog(activeTag, selectedTag, tag =>
            {
                bool saved = SaveWorkspaceLanguage == null || SaveWorkspaceLanguage(tag);
                if (saved)
                {
                    SavedWorkspaceLanguageTag = tag;
                    if (Mode == UIMainPanelMode.OPTIONS && Switcher != null && Switcher.ActiveCategory == 1)
                    {
                        GameThread.NextUpdate(_ =>
                        {
                            if (Mode == UIMainPanelMode.OPTIONS && Switcher != null && Switcher.ActiveCategory == 1)
                                ShowPlayOptions(false);
                        });
                    }
                }
                return saved;
            }, () =>
            {
                LanguageDialog = null;
            });
            LanguageDialog = dlg;
            UIScreen.GlobalShowDialog(dlg, true);
            return dlg;
        }

        /// <summary>DF-UI-07: cycles Mobile UI scale through TS1GameScreen.MobileUIScales (75..125%), saves and applies live.</summary>
        public int CycleMobileUIScale()
        {
            var scales = TS1GameScreen.MobileUIScales;
            var cur = TS1GameScreen.CurrentMobileUIScale();
            var next = scales[(Array.IndexOf(scales, cur) + 1) % scales.Length];
            Game.ApplyMobileUIScale(next);
            return next;
        }

        /// <summary>DF-UI-05: Tools subpanel (Options strip category 3): the debug overlay and the cheat menu.</summary>
        public UIButtonSubpanel ShowToolsOptions(bool animate = true)
        {
            var funcs = new List<UICatFunc>
            {
                new UICatFunc(FSO.Client.GameContent.ContentStrings.LocalizeUI("Debug", "Debug"), "df_opt_debug.png", () => { Game.DebugOverlay?.Toggle(); }),
                new UICatFunc(FSO.Client.GameContent.ContentStrings.LocalizeUI("Cheats", "Cheats"), "df_opt_cheats.png", () => { Game.CheatMenu?.Toggle(); }),
            };
            return ShowOptionsSubpanel(funcs, animate);
        }

        /// <summary>DF-UI-05: the frame rate in use, as one of <see cref="TS1GameScreen.FrameRates"/>.</summary>
        public static int CurrentFrameRate()
        {
            var rate = GlobalSettings.Default.TargetRefreshRate;
            if (Array.IndexOf(TS1GameScreen.FrameRates, rate) >= 0) return rate;
            return rate > 60 ? 120 : (rate > 30 ? 60 : 30);
        }

        /// <summary>DF-UI-05: moves to the next frame rate (30, 60, 120, back to 30), saves it (FrameRateLimit) and applies it.</summary>
        public int CycleFrameRate()
        {
            var rates = TS1GameScreen.FrameRates;
            var next = rates[(Array.IndexOf(rates, CurrentFrameRate()) + 1) % rates.Length];
            GlobalSettings.Default.FrameRateLimit = next;
            Game.ApplyFrameRate(next);
            GlobalSettings.Default.Save();
            return next;
        }

        /// <summary>An option toggle button: icon opt_*.png when on, opt_*_off.png when off; a click toggles it and rebuilds its subpanel.</summary>
        private static UICatFunc OptionToggle(string label, bool on, string icon, Action toggle, Action rebuild) =>
            new UICatFunc(label, on ? icon + ".png" : icon + "_off.png", () => { toggle(); rebuild(); });

        /// <summary>Shows an options subpanel; without animate it replaces the current one in place (no slide-in, no fade-in).</summary>
        private UIButtonSubpanel ShowOptionsSubpanel(List<UICatFunc> funcs, bool animate)
        {
            var panel = new UIButtonSubpanel(Game, funcs.ToArray(), animate);
            if (animate) SetSubpanel(panel);
            else
            {
                // Rebuilt in place: the old panel goes at once, so the two never show together.
                if (SubPanel != null) Remove(SubPanel);
                SubPanel = panel;
                panel.Position = new Vector2(263, 0);
                Add(panel);
            }
            return panel;
        }

        /// <summary>The Graphics options subpanel <see cref="ShowGraphicsOptions"/> showed last (rebuilt after each toggle).</summary>
        public UIButtonSubpanel GraphicsOptionsPanel;

        /// <summary>Anti-alias (MSAA) is listed only when the graphics device supports multisampling.</summary>
        public bool GraphicsOptionsShowAntiAlias => FSO.Common.FSOEnvironment.MSAASupport;

        /// <summary>Advanced lighting requires hardware depth and desktop shaders (unsupported on SoftwareDepth 2D).</summary>
        public bool GraphicsOptionsShowLighting => !FSO.Common.FSOEnvironment.SoftwareDepth;

        /// <summary>
        /// DF-UI-03: Graphics options subpanel (Options strip category 2, desktop only). Anti-alias (UIText STR# 145 index 14)
        /// and Lighting (145/20), the two graphics settings with an effect in the 2D host; same toggle pattern as Play Options.
        /// </summary>
        public UIButtonSubpanel ShowGraphicsOptions(bool animate = true)
        {
            UICatFunc Toggle(string label, bool on, string icon, Action toggle) => OptionToggle(label, on, icon, toggle, () => ShowGraphicsOptions(false));
            var settings = GlobalSettings.Default;
            var funcs = new List<UICatFunc>();
            if (GraphicsOptionsShowAntiAlias)
                funcs.Add(Toggle(GameFacade.Strings.GetString("145", "14"), settings.AntiAlias > 0, "opt_antialias", () => ToggleAntiAlias()));
            if (GraphicsOptionsShowLighting)
                funcs.Add(Toggle(GameFacade.Strings.GetString("145", "20"), settings.LightingMode > 0, "opt_lighting", () => ToggleLighting()));
            // DF-UI-05: frame rate 30/60/120; each click moves to the next one.
            funcs.Add(new UICatFunc(string.Format(FSO.Client.GameContent.ContentStrings.LocalizeUI("Frame rate: {0} fps", "Quadros: {0} fps"), CurrentFrameRate()),
                "df_opt_fps.png", () => { CycleFrameRate(); ShowGraphicsOptions(false); }));

            GraphicsOptionsPanel = ShowOptionsSubpanel(funcs, animate);
            return GraphicsOptionsPanel;
        }

        /// <summary>DF-UI-03: flips Anti-alias (0 off, 1 MSAA 4), saves the setting and applies it to the lot view. Returns the new value.</summary>
        public bool ToggleAntiAlias()
        {
            var on = GlobalSettings.Default.AntiAlias == 0;
            GlobalSettings.Default.AntiAlias = on ? 1 : 0;
            GlobalSettings.Default.Save();
            ApplyGraphicsSettings();
            return on;
        }

        /// <summary>DF-UI-03: flips Lighting (0 ambient, 1 advanced), saves the setting and applies it to the lot view. Returns the new value.</summary>
        public bool ToggleLighting()
        {
            if (!GraphicsOptionsShowLighting) return false;
            var on = GlobalSettings.Default.LightingMode == 0;
            GlobalSettings.Default.LightingMode = on ? 1 : 0;
            GlobalSettings.Default.Save();
            ApplyGraphicsSettings();
            return on;
        }

        /// <summary>Copies AntiAlias and LightingMode into the world configuration and rebuilds the lot view's lighting and AA targets.</summary>
        private void ApplyGraphicsSettings()
        {
            var settings = GlobalSettings.Default;
            var config = FSO.LotView.WorldConfig.Current;
            config.AA = settings.AntiAlias;
            config.LightingMode = settings.LightingMode;
            Game.vm?.Context?.World?.ChangedWorldConfig(GameFacade.GraphicsDevice);
            // Lighting off only flags an outdoors change, which the 2D view skips while the outside colour is unchanged: the new
            // ambient texture stays unfilled and the cached static surface is not redrawn. A room change relights and redraws all.
            Game.vm?.Context?.Blueprint?.Changes.SetFlag(FSO.LotView.BlueprintGlobalChanges.ROOM_CHANGED);
        }

        public UICatalogMode GetLotType(bool music)
        {
            UICatalogMode mode;
            var house = Game.vm.GetGlobalValue(10);
            var zones = Content.Get().Neighborhood.ZoningDictionary;
            short result = 1;
            zones.TryGetValue(house, out result);
            var community = result == 1;

            if (house >= 21 && house <= 31) mode = UICatalogMode.Downtown;
            else if (house >= 40 && house <= 49) mode = UICatalogMode.Vacation;
            else if (house >= 81 && house < 90) mode = UICatalogMode.Studiotown;
            else if (house >= 90 && house <= 99 && (music || community)) mode = UICatalogMode.Magictown;
            else if (community) mode = UICatalogMode.Community;
            else mode = (music && Game.vm.GetGlobalValue(32) > 0)?UICatalogMode.Downtown:UICatalogMode.Normal;

            return mode;
        }

        public void SetSubpanel(UISubpanel sub)
        {
            if (SubPanel != null)
            {
                SubPanel.Kill();
            }
            SubPanel = sub;
            if (sub != null)
            {
                SubPanel.Position = new Vector2(263, 0);
                Add(SubPanel);
            }
        }

        public void SetSubpanelPickup(float opacity)
        {
            //used to hide subpanels to make way for the PickupPanel
            if (SubPanel != null) GameFacade.Screens.Tween.To(SubPanel, 0.3f, new Dictionary<string, float>() { { "Opacity", opacity } }, TweenQuad.EaseOut);
            GameFacade.Screens.Tween.To(Switcher.MainButton, 0.3f, new Dictionary<string, float>() { { "Opacity", opacity } }, TweenQuad.EaseOut);
            GameFacade.Screens.Tween.To(Game.LotControl.PickupPanel, 0.3f, new Dictionary<string, float>() { { "Opacity", 1-opacity } }, TweenQuad.EaseOut);
            if (opacity == 0) Switcher.Close();
        }

        private void UpdateWidth()
        {
            //prepanel width is 167
            //div width is 52

            var iWidth = (int)CurWidth;
            if (iWidth < 211)
            {
                Diag.X = 0;
                Diag.BodySize = new Point(iWidth, 128);
                DivRect = new Rectangle();
            } else if (iWidth < 211+52)
            {
                Diag.X = iWidth;
                Diag.BodySize = new Point(0, 128);
                DivRect = new Rectangle(0, 0, iWidth - 211, 128);
            } else
            {
                Diag.X = 211 + 52;
                Diag.BodySize = new Point(iWidth - (211 + 52), 128);
                DivRect = new Rectangle(0, 0, 52, 128);
            }
        }

        public UIElement[] GetFadeables()
        {
            if (Game.Desktop)
            {
                return new UIElement[]
                {
                Switcher.MainButton,
                HideButton
                };
            }
            else
            {
                return new UIElement[]
                {
                FloorUpBtn,
                FloorDownBtn,
                FloorLabel,
                FloorLabelShadow,
                Switcher.MainButton,
                Divider,
                HideButton
                };
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (CurWidth > 211)
            {
                // DF-UI-08 (0048): snap shared integer screen boundaries between WhitePx, Div (panel_div.png) and Diag
                // so fractional UI scales (e.g. 85%) never open 1px seams while preserving the original Simitone bar.
                var p0 = LocalPoint(Vector2.Zero);
                var p1 = LocalPoint(new Vector2(211f, 0f));
                var p2 = LocalPoint(new Vector2(211f + 52f, 128f));
                int x0 = (int)Math.Round(p0.X);
                int x1 = (int)Math.Round(p1.X);
                int x2 = (int)Math.Round(p2.X);
                int y0 = (int)Math.Round(p0.Y);
                int y1 = (int)Math.Round(p2.Y);
                int h = y1 - y0;
                if (h > 0)
                {
                    if (ShowingSelect)
                    {
                        if (x2 > x0) batch.Draw(WhitePx, new Rectangle(x0, y0, x2 - x0, h), UIStyle.Current.BarBg);
                    }
                    else
                    {
                        if (x1 > x0) batch.Draw(WhitePx, new Rectangle(x0, y0, x1 - x0, h), UIStyle.Current.BarBg);
                        if (DivRect.Width > 0)
                        {
                            var pd = LocalPoint(new Vector2(211f + DivRect.Width, 0f));
                            int xd = (int)Math.Round(pd.X);
                            if (xd > x1) batch.Draw(Div, new Rectangle(x1, y0, xd - x1, h), DivRect, UIStyle.Current.BarBg);
                        }
                    }
                }
            }
            base.Draw(batch);

        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            Visible = _CurWidth > 0;

            if (!Game.Desktop)
            {
                if (Game.Level != LastFloor)
                {
                    LastFloor = Game.Level;
                    FloorLabel.Caption = FloorNames[LastFloor - 1];
                    FloorLabelShadow.Caption = FloorNames[LastFloor - 1];
                    FloorDownBtn.Disabled = LastFloor == 1;
                    FloorUpBtn.Disabled = LastFloor == 5;
                }
            }

            Game.LotControl.PickupPanel.Visible = Game.LotControl.PickupPanel.Opacity > 0;

            if (Mode != UIMainPanelMode.LIVE)
            {
                Game.vm.SpeedMultiplier = -1;
            } else if (Game.vm.SpeedMultiplier == -1)
            {
                Game.vm.SpeedMultiplier = 0;
            }
        }

        public void Open()
        {
            Visible = true;
            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "CurWidth", Game.UiWidth - X } }, TweenQuad.EaseOut);
            foreach (var fade in GetFadeables())
            {
                GameFacade.Screens.Tween.To(fade, 0.3f, new Dictionary<string, float>() { { "Opacity", 1f } });
            }
            PanelActive = true;
        }

        /// <summary>Opens the main panel immediately at full width and opacity (used when rebuilding the HUD on scale change).</summary>
        public void OpenImmediate()
        {
            Visible = true;
            CurWidth = Game.UiWidth - X;
            foreach (var fade in GetFadeables())
            {
                fade.Opacity = 1f;
                fade.BlendColor = Color.White;
            }
            PanelActive = true;
        }

        public void Close()
        {
            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "CurWidth", 0 } }, TweenQuad.EaseOut);
            SetSubpanel(null);
            foreach (var fade in GetFadeables())
            {
                GameFacade.Screens.Tween.To(fade, 0.3f, new Dictionary<string, float>() { { "Opacity", 0f } });
            }
            if (Switcher.CategoryExpand > 0) Switcher.Close();

            SwitchAvatar?.Kill();
            SwitchAvatar = null;
            PanelActive = false;
        }

        public void ShowSelect()
        {
            var add = new UISwitchAvatarPanel(Game);
            Add(add);

            SetSubpanel(null);
            foreach (var fade in GetFadeables())
            {
                GameFacade.Screens.Tween.To(fade, 0.3f, new Dictionary<string, float>() { { "Opacity", 0f } });
            }
            if (Switcher.CategoryExpand > 0) Switcher.Close();
            ShowingSelect = true;
            SwitchAvatar = add;

            add.OnEnd += () =>
            {
                Open();
                Switcher_OnCategorySelect(Switcher.ActiveCategory);
                SwitchAvatar = null;
                ShowingSelect = false;
                OnEndSelect?.Invoke();
            };
        }

        public override void GameResized()
        {
            base.GameResized();
            if (PanelActive) CurWidth = Game.UiWidth - X;
            HideButton.X = Game.UiWidth - (50 + X);
        }
    }

    public enum UIMainPanelMode
    {
        LIVE,
        BUY,
        BUILD,
        OPTIONS
    }
}

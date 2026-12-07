using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Content;
using Simitone.Client.UI.Controls;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels
{
    public class UINeighbourhoodSwitcher : UIContainer
    {
        public List<UIElasticButton> LeftBtns = new List<UIElasticButton>();
        public List<UIElasticButton> RightBtns = new List<UIElasticButton>();
        private UINeighborhoodSelectionPanel Panel;
        private ushort Mode;
        public bool MoveInMode;
        /// <summary>The neighbourhood chooser button; null on the other maps and while a family waits to move in.</summary>
        public UIElasticButton NeighbourhoodBtn;
        /// <summary>The Create-a-Family button; available only on residential maps (main map and Magic Town), hidden on Downtown, Vacation and Studio Town.</summary>
        public UIElasticButton CasBtn;

        public UINeighbourhoodSwitcher(UINeighborhoodSelectionPanel panel, ushort mode, bool moveIn)
        {
            Panel = panel;
            SetMode(mode, moveIn);
        }

        public void SetMode(ushort mode, bool moveIn)
        {
            MoveInMode = moveIn;
            foreach (var btn in LeftBtns) Remove(btn);
            foreach (var btn in RightBtns) Remove(btn);
            LeftBtns.Clear(); RightBtns.Clear();
            NeighbourhoodBtn = null;
            CasBtn = null;

            // DF-UI-06/07: Dayframe's own button art (ivory face, flat gold ring, navy glyph) on every map.
            // Select/Create Family is only available on maps with residential lots (main map 4 and Magic Town 7); hidden on Downtown (2), Vacation (3) and Studio Town (5).
            if (mode != 2 && mode != 3 && mode != 5)
            {
                CasBtn = AddBtn(LeftBtns, "df_ngbh_cas.png", (btn) =>
                {
                    Simitone.Client.UI.Screens.TS1CASScreen.NeighTypeFrom = Mode;
                    UITravelTransition.RunDiagonal("df_trans_cas.png", () =>
                    {
                        Panel?.CloseHouseSelectImmediate();
                        GameController.EnterCAS();
                    }, 0.25f);
                });
            }
            if (mode != 4) AddBtn(LeftBtns, "df_ngbh_back.png", (btn) => Travel(4));
            AddBtn(LeftBtns, "df_ngbh_opt.png", (btn) => ShowOptionsDialog());
            // DF-UI-05/06: the only way to the neighbourhood chooser. Main map only (Downtown, Vacation, Studio Town and
            // Magic Town belong to the current neighbourhood), and not while a family waits to move in.
            if (mode == 4 && !moveIn) NeighbourhoodBtn = AddBtn(LeftBtns, "df_ngbh_neigh.png", (btn) =>
                (UIScreen.Current as Simitone.Client.UI.Screens.TS1GameScreen)?.ShowNeighbourhoodChooser());

            if (mode != 2 && !moveIn) AddBtn(RightBtns, "df_ngbh_downt.png", (btn) => Travel(2));
            if (mode != 3 && !moveIn) AddBtn(RightBtns, "df_ngbh_vacat.png", (btn) => Travel(3));
            if (mode != 5 && !moveIn) AddBtn(RightBtns, "df_ngbh_studio.png", (btn) => Travel(5));
            if (mode != 7) AddBtn(RightBtns, "df_ngbh_magic.png", (btn) => Travel(7));
            Mode = mode;

            LayBtns();
        }

        /// <summary>DF-UI-06/07: a map change from the buttons plays the Dayframe transition of the map shown next.</summary>
        private void Travel(ushort mode)
        {
            UITravelTransition.Run(mode, () => PopMode(mode), 0.25f);
        }

        public void PopMode(ushort mode)
        {
            Panel.CloseHouseSelectImmediate();
            Panel.PopulateScreen(mode);
            SetMode(mode, MoveInMode);
        }

        private void LayBtns()
        {
            var screenW = UIScreen.Current.ScreenWidth;
            var screenH = UIScreen.Current.ScreenHeight;
            var maxCount = Math.Max(LeftBtns.Count, RightBtns.Count);
            var step = 110;
            if (maxCount > 1 && 14 + step * (maxCount - 1) + 96 > screenH - 16)
            {
                step = Math.Max(78, (screenH - 30 - 96) / (maxCount - 1));
            }
            var topPad = Math.Min(14, Math.Max(6, (screenH - (step * Math.Max(0, maxCount - 1) + 96)) / 2));

            int i = 0;
            foreach (var btn in LeftBtns)
            {
                btn.Position = new Microsoft.Xna.Framework.Vector2(17 + 48, topPad + step * i + 48);
                i++;
            }

            i = 0;
            foreach (var btn in RightBtns)
            {
                btn.Position = new Microsoft.Xna.Framework.Vector2(screenW - (17 + 96) + 48, topPad + step * i + 48);
                i++;
            }
        }

        public override void GameResized()
        {
            base.GameResized();
            LayBtns();
        }

        private UIElasticButton AddBtn(List<UIElasticButton> targ, string imgname, ButtonClickDelegate onClick)
        {
            var ui = Content.Get().CustomUI;
            var btn = new UIElasticButton(ui.Get(imgname).Get(GameFacade.GraphicsDevice));
            btn.OnButtonClick += onClick;
            targ.Add(btn);
            Add(btn);
            return btn;
        }

        /// <summary>Last options dialog opened from the map "..." button (exposed for automated verification).</summary>
        public UIMobileAlert LastOptionsAlert { get; private set; }

        private static string FormatDebugButtonLabel(DebugOverlayMode mode)
        {
            switch (mode)
            {
                case DebugOverlayMode.Compact:
                    return FSO.Client.GameContent.ContentStrings.LocalizeUI("Debug: Compact", "Debug: Compacto");
                case DebugOverlayMode.Full:
                    return FSO.Client.GameContent.ContentStrings.LocalizeUI("Debug: Full", "Debug: Completo");
                default:
                    return FSO.Client.GameContent.ContentStrings.LocalizeUI("Debug: Off", "Debug: Desligado");
            }
        }

        public void ShowOptionsDialog()
        {
            UIMobileAlert alert = null;
            var screen = UIScreen.Current as Simitone.Client.UI.Screens.TS1GameScreen;
            var debug = screen?.DebugOverlay;
            var title = FSO.Client.GameContent.ContentStrings.LocalizeUI("Options & Information", "Opções e Informações");
            var msg = FSO.Client.GameContent.ContentStrings.LocalizeUI(
                "• Touch a lot to view family or house details.\n• Tap 'More' on a lot to Bulldoze, Rezone or Export.\n• Right buttons switch destinations (Downtown, Vacation, Studio Town, Magic Town).\n• Top-left button opens Create-a-Sim; on the main map, the map button changes the neighborhood.\n\nDayframe LSR (engine compatible with The Sims Complete Collection).",
                "• Toque em um lote para ver a família ou detalhes da casa.\n• Toque em 'Mais' no lote para Demolir, Rezonear ou Exportar.\n• Os botões à direita alternam destinos (Centro, Férias, Estúdios, Magia).\n• O botão superior esquerdo abre a Criação de Sims; no mapa principal, o botão do mapa troca de vizinhança.\n\nDayframe LSR (motor compatível com The Sims Complete Collection).");

            // DF-UI-06/08: information plus direct Debug overlay toggle from the map "..." button; neighbourhood chooser stays on NeighbourhoodBtn.
            var buttons = new List<UIAlertButton>();
            if (debug != null)
            {
                buttons.Add(new UIAlertButton(UIAlertButtonType.Cancel, (b) =>
                {
                    debug.Toggle();
                    if (b is UIButton btn) btn.Caption = FormatDebugButtonLabel(debug.Mode);
                }, FormatDebugButtonLabel(debug.Mode)));
            }
            buttons.Add(new UIAlertButton(UIAlertButtonType.OK, (b) => { alert.Close(); }));

            alert = new UIMobileAlert(new UIAlertOptions()
            {
                Title = title,
                Message = msg,
                Buttons = buttons.ToArray()
            });
            LastOptionsAlert = alert;
            UIScreen.GlobalShowDialog(alert, true);
        }
    }
}

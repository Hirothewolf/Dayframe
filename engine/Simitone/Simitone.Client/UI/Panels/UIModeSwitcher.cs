using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Content;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;

namespace Simitone.Client.UI.Panels
{
    public class UIModeSwitcher : UIContainer
    {
        public UILiveButton LiveButton;
        public UIElasticButton BuyButton;
        public UIElasticButton BuildButton;
        public UIElasticButton OptionButton;

        private Microsoft.Xna.Framework.Graphics.Texture2D BuyTex;
        private Microsoft.Xna.Framework.Graphics.Texture2D BuyDisableTex;
        private Microsoft.Xna.Framework.Graphics.Texture2D BuildTex;
        private Microsoft.Xna.Framework.Graphics.Texture2D BuildDisableTex;

        private UIButton[] ButtonOrder;
        public Func<UIMainPanelMode, bool> OnModeClick;
        public TS1GameScreen Game;

        public UIModeSwitcher(TS1GameScreen screen)
        {
            Game = screen;
            var ui = Content.Get().CustomUI;
            var gd = GameFacade.GraphicsDevice;

            var btn = new UILiveButton(screen);
            btn.MotiveLevel = 0.5f;
            btn.Position = Vector2.Zero;
            btn.OnButtonClick += (b) => { SwitchMode(UIMainPanelMode.LIVE); };
            Add(btn);
            LiveButton = btn;

            BuildTex = ui.Get("df_mode_build.png").Get(gd);
            BuildDisableTex = ui.Get("df_mode_build_disable.png").Get(gd);
            BuyTex = ui.Get("df_mode_buy.png").Get(gd);
            BuyDisableTex = ui.Get("df_mode_buy_disable.png").Get(gd);

            BuildButton = new UIElasticButton(BuildTex);
            BuildButton.Position = btn.Position;
            BuildButton.OnButtonClick += (b) => { SwitchMode(UIMainPanelMode.BUILD); };
            BuildButton.Opacity = 0;
            Add(BuildButton);

            BuyButton = new UIElasticButton(BuyTex);
            BuyButton.Position = btn.Position;
            BuyButton.OnButtonClick += (b) => { SwitchMode(UIMainPanelMode.BUY); };
            BuyButton.Opacity = 0;
            Add(BuyButton);

            OptionButton = new UIElasticButton(ui.Get("df_mode_options.png").Get(gd));
            OptionButton.Position = btn.Position;
            OptionButton.OnButtonClick += (b) => { SwitchMode(UIMainPanelMode.OPTIONS); };
            OptionButton.Opacity = 0;
            Add(OptionButton);

            ButtonOrder = new UIButton[]
            {
                LiveButton,
                BuyButton,
                BuildButton,
                OptionButton
            };
            UpdateBuildBuy();
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            foreach (var btn in ButtonOrder)
            {
                btn.Visible = btn.Opacity > 0;
            }
        }

        public void UpdateBuildBuy()
        {
            var bbEnable = Game.vm.Context.Architecture.BuildBuyEnabled;
            BuyButton.Disabled = !bbEnable;
            BuildButton.Disabled = !bbEnable;
            BuyButton.Texture = bbEnable ? BuyTex : BuyDisableTex;
            BuildButton.Texture = bbEnable ? BuildTex : BuildDisableTex;
        }

        public void EndSwitch(UIMainPanelMode mode)
        {
            UIButton frontButton;
            switch (mode)
            {
                case UIMainPanelMode.BUILD:
                    frontButton = BuildButton; break;
                case UIMainPanelMode.BUY:
                    frontButton = BuyButton; break;
                case UIMainPanelMode.OPTIONS:
                    frontButton = OptionButton; break;
                default:
                    frontButton = LiveButton; break;
            }
            //become this mode
            SendToFront(frontButton);
            foreach (var button in ButtonOrder)
            {
                GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Y", 0 } }, TweenQuad.EaseOut);
                GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Opacity", (button != frontButton)?0f:1f } }, TweenQuad.EaseOut);
            }
        }

        public void SwitchMode(UIMainPanelMode mode)
        {
            UIButton frontButton;
            switch (mode)
            {
                case UIMainPanelMode.BUILD:
                    frontButton = BuildButton; break;
                case UIMainPanelMode.BUY:
                    frontButton = BuyButton; break;
                case UIMainPanelMode.OPTIONS:
                    frontButton = OptionButton; break;
                default:
                    frontButton = LiveButton; break;
            }
            if (OnModeClick?.Invoke(mode) ?? true)
            {
                //switching mode. show the modes.
                int i = 0;
                foreach (var button in ButtonOrder)
                {
                    if (button == LiveButton && Game?.LotControl.ActiveEntity == null) continue;
                    button.Visible = true;
                    GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Y", (-140)*(i++) } }, TweenQuad.EaseOut);
                    GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Opacity", 1 } }, TweenQuad.EaseOut);
                }
            }
            else
            {
                //become this mode
                //should happen as part of callback from main panel..
                /*
                SendToFront(frontButton);
                foreach (var button in ButtonOrder)
                {
                    GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Y", 0 } }, TweenQuad.EaseOut);
                    GameFacade.Screens.Tween.To(button, 0.5f, new Dictionary<string, float>() { { "Opacity", (button != frontButton) ? 0f : 1f } }, TweenQuad.EaseOut);
                }
                */
            }
        }
    }
}

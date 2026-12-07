using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework;
using FSO.Content;

namespace Simitone.Client.UI.Panels
{
    public class UIMoneyPanel : UIContainer
    {
        public int LastMoney = 0;
        private bool LastFreeBuild = false;
        private TS1GameScreen Game;
        private UILabel MoneyLabel;
        private Texture2D Bg;

        public UIMoneyPanel(TS1GameScreen game) : base()
        {
            Game = game;
            LastFreeBuild = (Game.vm?.GetGlobalValue(32) ?? 0) != 0;
            LastMoney = GetMoney();

            MoneyLabel = new UILabel();
            MoneyLabel.CaptionStyle = MoneyLabel.CaptionStyle.Clone();
            MoneyLabel.CaptionStyle.Size = 15;
            MoneyLabel.CaptionStyle.Color = Simitone.Client.UI.Controls.UIBlueprintStyle.Ivory;
            MoneyLabel.Alignment = FSO.Client.UI.Framework.TextAlignment.Center | FSO.Client.UI.Framework.TextAlignment.Middle;
            MoneyLabel.Size = new Microsoft.Xna.Framework.Vector2(128, 24);
            Add(MoneyLabel);

            Bg = Content.Get().CustomUI.Get("df_money_bg.png").Get(GameFacade.GraphicsDevice);

            Visible = !LastFreeBuild && (Game.LotControl?.ActiveEntity != null || Game.ActiveFamily != null) && !Suppress;
            UpdateMoneyDisplay();
        }

        public void DisplayChange(int change)
        {
            var newLabel = new UILabel();
            newLabel.Y = -20f;
            newLabel.CaptionStyle = MoneyLabel.CaptionStyle.Clone();
            newLabel.CaptionStyle.Size = 15;
            newLabel.CaptionStyle.Color = (change > 0) ? UIStyle.Current.PosMoney : UIStyle.Current.NegMoney;
            newLabel.Alignment = FSO.Client.UI.Framework.TextAlignment.Right | FSO.Client.UI.Framework.TextAlignment.Middle;
            newLabel.Size = new Microsoft.Xna.Framework.Vector2(128, 24);

            newLabel.Caption = ((change > 0) ? "+" : "-") + "§" + Math.Abs(change);
            Add(newLabel);

            GameFacade.Screens.Tween.To(newLabel, 1.5f, new Dictionary<string, float>() { { "Y", -50 }, { "Opacity", 0 } });
            GameThread.SetTimeout(() => { Remove(newLabel); }, 1500);
        }

        private void UpdateMoneyDisplay()
        {
            int clamped = Math.Min(LastMoney, 9999999);
            var culture = FSO.Client.GameContent.ContentStrings.Locale.NumberCulture;
            MoneyLabel.Caption = clamped < 0
                ? "-§" + Math.Abs((long)clamped).ToString("##,#0", culture)
                : "§" + clamped.ToString("##,#0", culture);
        }

        private int GetMoney()
        {
            return Game.vm?.TS1State?.GetBudget(Game.vm) ?? Game.ActiveFamily?.Budget ?? 0;
        }

        public bool Suppress { get; set; } = false;

        public override void Update(UpdateState state)
        {
            base.Update(state);
            var freeBuild = (Game.vm?.GetGlobalValue(32) ?? 0) != 0;
            Visible = !freeBuild && (Game.LotControl?.ActiveEntity != null || Game.ActiveFamily != null) && !Suppress;
            var money = GetMoney();
            if (freeBuild != LastFreeBuild)
            {
                LastFreeBuild = freeBuild;
                LastMoney = money;
                UpdateMoneyDisplay();
            }
            else if (LastMoney != money)
            {
                if (!freeBuild) DisplayChange(money - LastMoney);
                LastMoney = money;
                UpdateMoneyDisplay();
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            // DF-UI-08 (0048): snap 3-slice screen endpoints of money_bg.png so fractional UI scales (e.g. 85%) never open 1px seams.
            var p0 = LocalPoint(Vector2.Zero);
            var p1 = LocalPoint(new Vector2(12f, 0f));
            var p2 = LocalPoint(new Vector2(116f, 0f));
            var p3 = LocalPoint(new Vector2(128f, 24f));
            int x0 = (int)Math.Round(p0.X);
            int x1 = (int)Math.Round(p1.X);
            int x2 = (int)Math.Round(p2.X);
            int x3 = (int)Math.Round(p3.X);
            int y0 = (int)Math.Round(p0.Y);
            int y1 = (int)Math.Round(p3.Y);
            int h = y1 - y0;
            if (h > 0 && x3 > x0)
            {
                var col = Color.White * Opacity;
                if (x1 > x0) batch.Draw(Bg, new Rectangle(x0, y0, x1 - x0, h), new Rectangle(0, 0, 12, 24), col);
                if (x2 > x1) batch.Draw(Bg, new Rectangle(x1, y0, x2 - x1, h), new Rectangle(12, 0, 12, 24), col);
                if (x3 > x2) batch.Draw(Bg, new Rectangle(x2, y0, x3 - x2, h), new Rectangle(24, 0, 12, 24), col);
            }
            base.Draw(batch);
        }
    }
}

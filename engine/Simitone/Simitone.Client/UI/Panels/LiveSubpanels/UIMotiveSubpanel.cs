using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.SimAntics.Model;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIMotiveSubpanel : UISubpanel
    {
        public UIMotiveBar[] MotiveDisplays;
        private UILabel[] MotiveLabels;

        public UIMotiveSubpanel(TS1GameScreen game) : base (game)
        {
            MotiveDisplays = new UIMotiveBar[8];
            MotiveLabels = new UILabel[8];
            for (int i=0; i<8; i++)
            {
                var d = new UIMotiveBar();
                Add(d);
                MotiveDisplays[i] = d;

                var l = new UILabel();
                l.CaptionStyle = l.CaptionStyle.Clone();
                l.CaptionStyle.Size = 15;
                l.CaptionStyle.Color = UIStyle.Current.Text;
                l.Alignment = FSO.Client.UI.Framework.TextAlignment.Bottom;
                l.Size = new Vector2(1);
                l.Caption = GameFacade.Strings.GetString("f102", (i+1).ToString());
                Add(l);
                MotiveLabels[i] = l;
            }
            LayoutMotives();
            UpdateMotives();
            for (int i = 0; i < 8; i++)
            {
                MotiveDisplays[i].Value = (MotiveDisplays[i].MotiveValue + 100) / 200f;
            }
        }

        private void LayoutMotives()
        {
            float avail = Math.Max(320f, Size.X - 24f);
            float colStep = Math.Min(180f, Math.Max(82f, avail / 4f));
            float barScale = Math.Min(1f, (colStep - 16f) / 160f);
            float fontSize = colStep < 120f ? 12f : 15f;

            for (int i = 0; i < 8; i++)
            {
                float x = 12f + (i % 4) * colStep;
                float rowY = (i / 4) * 60f;
                MotiveDisplays[i].Position = new Vector2(x, 36f + rowY);
                MotiveDisplays[i].ScaleX = barScale;
                MotiveLabels[i].Position = new Vector2(x, 30f + rowY);
                MotiveLabels[i].CaptionStyle.Size = (int)fontSize;
            }
        }

        public override void GameResized()
        {
            base.GameResized();
            LayoutMotives();
            Invalidate();
        }

        public override void Update(UpdateState state)
        {
            UpdateMotives();
            base.Update(state);
            if (Opacity < 1)
            {
                if (DynamicOverlay.GetChildren().Count > 0)
                {
                    foreach (var m in MotiveDisplays)
                    {
                        DynamicOverlay.Remove(m);
                        Add(m);
                    }
                }
                Invalidate();
            } else
            {
                if (DynamicOverlay.GetChildren().Count == 0)
                {
                    foreach (var m in MotiveDisplays)
                    {
                        Remove(m);
                        DynamicOverlay.Add(m);
                        Invalidate();
                    }
                }
            }
        }

        private void UpdateMotives()
        {
            if (Game.SelectedAvatar == null) return;
            MotiveDisplays[0].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Hunger);
            MotiveDisplays[1].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Comfort);
            MotiveDisplays[2].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Hygiene);
            MotiveDisplays[3].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Bladder);
            MotiveDisplays[4].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Energy);
            MotiveDisplays[5].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Fun);
            MotiveDisplays[6].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Social);
            MotiveDisplays[7].MotiveValue = Game.SelectedAvatar.GetMotiveData(VMMotive.Room);
        }
    }
}

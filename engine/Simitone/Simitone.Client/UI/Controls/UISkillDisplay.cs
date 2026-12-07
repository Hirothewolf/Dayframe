using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Content;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;

namespace Simitone.Client.UI.Controls
{
    public class UISkillDisplay : UIElement
    {
        public const int PipSize = 10;
        public const int PipStep = 12;
        public const int PipRadius = 3;
        public const int TotalWidth = 9 * PipStep + PipSize;

        public UISkillDisplay() : base()
        {
        }

        private int _Value;
        public int Value {
            get
            {
                return _Value;
            }
            set
            {
                if (value != _Value) Invalidate();
                _Value = value;
            }
        }
        private int _Needed;
        public int Needed
        {
            get
            {
                return _Needed;
            }
            set
            {
                if (value != _Needed) Invalidate();
                _Needed = value;
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            float a = Math.Max(0f, Math.Min(1f, Opacity));
            if (a <= 0.005f) return;

            var neededInner = new Color(76, 56, 14, 240) * a;
            var emptyBorder = UIStyle.Current.Ivory * (0.24f * a);
            var emptyInner = new Color(16, 20, 28, 220) * a;

            for (int i = 0; i < 10; i++)
            {
                var r = new Rectangle(i * PipStep, 0, PipSize, PipSize);
                if (i < Value)
                {
                    UIBlueprintStyle.FillRounded(this, batch, r, PipRadius, UIStyle.Current.SkillActive * a);
                }
                else if (i < Needed)
                {
                    UIBlueprintStyle.FillRounded(this, batch, r, PipRadius, UIStyle.Current.SkillNeeded * a);
                    UIBlueprintStyle.FillRounded(this, batch, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 2, neededInner);
                }
                else
                {
                    UIBlueprintStyle.FillRounded(this, batch, r, PipRadius, emptyBorder);
                    UIBlueprintStyle.FillRounded(this, batch, new Rectangle(r.X + 1, r.Y + 1, r.Width - 2, r.Height - 2), 2, emptyInner);
                }
            }
        }
    }
}

using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Content;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Panels.LiveSubpanels
{
    public class UIButtonSubpanel : UISubpanel
    {
        private float _InitShow;
        public float InitShow
        {
            get
            {
                return _InitShow;
            }
            set
            {
                Invalidate();
                _InitShow = value;
            }
        }
        /// <summary>The buttons, in the order of the funcs given (Dayframe: lets callers and checks find them).</summary>
        public List<UICatButton> Buttons = new List<UICatButton>();
        private List<UILabel> Labels = new List<UILabel>();
        public UICatFunc[] Funcs;

        public UIButtonSubpanel(TS1GameScreen game, UICatFunc[] funcs) : this(game, funcs, true) { }

        /// <summary>animate false: shown at once, without the slide-in (used to rebuild a panel in place).</summary>
        public UIButtonSubpanel(TS1GameScreen game, UICatFunc[] funcs, bool animate) : base(game, animate)
        {
            Funcs = funcs;
            ComputeSpacing(out float startX, out float step, out float labelW);
            for (int i = 0; i < funcs.Length; i++)
            {
                var func = funcs[i];

                var label = new UILabel();
                label.Caption = func.Name;
                label.Alignment = TextAlignment.Middle | TextAlignment.Center;
                label.Wrapped = true;
                label.MaxLines = 3;
                label.Position = new Vector2(-77, 106);
                label.CaptionStyle = label.CaptionStyle.Clone();
                label.CaptionStyle.LineHeightModifier = -2;
                label.CaptionStyle.Color = UIStyle.Current.Text;
                FitAndPlaceLabel(label, (int)labelW, step < 95f ? 10 : 12);
                Add(label);
                Labels.Add(label);

                var subbutton = new UICatButton(Content.Get().CustomUI.Get(func.IconName).Get(GameFacade.GraphicsDevice));
                subbutton.OnButtonClick += (btn) => { func.Func(); };
                subbutton.Position = new Vector2(-50, 16);
                Add(subbutton);
                Buttons.Add(subbutton);

                float targetBtnX = startX + i * step;
                float targetLblX = targetBtnX + 32.5f - labelW / 2f;

                if (!animate)
                {
                    label.X = targetLblX;
                    subbutton.X = targetBtnX;
                    _InitShow = 1f;
                    continue;
                }
                GameFacade.Screens.Tween.To(label, 0.5f, new Dictionary<string, float>() { { "X", targetLblX } }, TweenQuad.EaseOut);
                GameFacade.Screens.Tween.To(subbutton, 0.5f, new Dictionary<string, float>() { { "X", targetBtnX } }, TweenQuad.EaseOut);
                GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "InitShow", 1f } }, TweenQuad.EaseOut);
            }

            InitShow = InitShow;
        }

        private void ComputeSpacing(out float startX, out float step, out float labelW)
        {
            int count = Math.Max(1, Funcs?.Length ?? 1);
            float avail = Math.Max(260f, Size.X - 36f);
            step = Math.Min(120f, Math.Max(74f, avail / count));
            startX = Math.Min(50f, Math.Max(16f, (avail - (count - 1) * step - 65f) / 2f + 12f));
            if (step >= 115f) startX = 50f;
            labelW = Math.Min(120f, Math.Max(72f, step - 4f));
        }

        public override void GameResized()
        {
            base.GameResized();
            ComputeSpacing(out float startX, out float step, out float labelW);
            for (int i = 0; i < Buttons.Count && i < Labels.Count; i++)
            {
                float targetBtnX = startX + i * step;
                Buttons[i].X = targetBtnX;
                Labels[i].X = targetBtnX + 32.5f - labelW / 2f;
                FitAndPlaceLabel(Labels[i], (int)labelW, step < 95f ? 10 : 12);
            }
            Invalidate();
        }

        private static bool HasSingleWordExceedingWidth(string text, int maxWidth, TextStyle style)
        {
            if (string.IsNullOrEmpty(text) || maxWidth <= 0) return false;
            var words = text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < words.Length; i++)
            {
                if ((int)style.MeasureString(words[i]).X > maxWidth)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// Dayframe (DF-UI-04 / DF-I18N-01): shrinks font down to 10pt when a localized option label wraps past 2 lines or
        /// splits a compound word, and keeps all lines strictly between the button frame (81) and the bottom of the bar (127).
        /// </summary>
        public static void FitAndPlaceLabel(UILabel label, int width, int startSize)
        {
            int chosenSize = startSize;
            for (int sz = startSize; sz >= 9; sz--)
            {
                chosenSize = sz;
                label.CaptionStyle.Size = sz;
                label.Size = new Vector2(width, 1);
                int n = label.NumLines;
                if (n <= 2 && !HasSingleWordExceedingWidth(label.Caption, width, label.CaptionStyle))
                    break;
            }
            label.CaptionStyle.Size = chosenSize;
            label.Size = new Vector2(width, 1);

            int lines = Math.Max(1, label.NumLines);
            float lineH = label.CaptionStyle.LineHeight;
            float localTop = (1f - lines * lineH) / 2f;
            float targetY = 106f - (lines - 1) * lineH / 2f;
            float minY = 82f - localTop;
            float maxY = 127f - (localTop + lines * lineH);
            label.Y = (minY <= maxY) ? Math.Min(maxY, Math.Max(minY, targetY)) : minY;
        }
    }

    public class UICatFunc
    {
        public string Name;
        public string IconName;
        public Action Func;

        public UICatFunc(string name, string iconName, Action func)
        {
            Name = name;
            IconName = iconName;
            Func = func;
        }
    }
}

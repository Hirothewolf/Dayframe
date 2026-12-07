using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.Model;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using System;
using System.Collections.Generic;

namespace Simitone.Client.UI.Panels
{
    public class UIMobileAlert : UIMobileDialog
    {
        private UIAlertOptions m_Options;
        private TextRendererResult m_MessageText;
        private TextStyle m_TextStyle;

        private UIImage Icon;
        private Vector2 IconSpace;

        private List<UIButton> Buttons;
        private UITextBox TextBox;
        private Rectangle TextBoxRect;
        private float LastTextAlpha = -1f;

        public string ResponseText
        {
            get
            {
                return (TextBox == null) ? null : TextBox.CurrentText;
            }
            set
            {
                if (TextBox != null) TextBox.CurrentText = value;
            }
        }

        public UIMobileAlert(UIAlertOptions options) : base()
        {
            this.m_Options = options;

            m_TextStyle = TextStyle.DefaultLabel.Clone();
            m_TextStyle.Size = 16;
            m_TextStyle.Color = UIBlueprintStyle.SoftIvory;

            Caption = options.Title;

            Icon = new UIImage();
            Icon.Visible = false;
            Icon.Position = new Vector2(CardX + 28, BodyTop);
            Icon.SetSize(0, 0);
            Add(Icon);

            ComputeText();

            Buttons = new List<UIButton>();
            foreach (var button in options.Buttons)
            {
                string buttonText = "";
                if (button.Text != null) buttonText = button.Text;
                else
                {
                    switch (button.Type)
                    {
                        case UIAlertButtonType.OK:
                            buttonText = GameFacade.Strings.GetString("142", "0");
                            break;
                        case UIAlertButtonType.Yes:
                            buttonText = GameFacade.Strings.GetString("142", "2");
                            break;
                        case UIAlertButtonType.No:
                            buttonText = GameFacade.Strings.GetString("142", "3");
                            break;
                        case UIAlertButtonType.Cancel:
                            buttonText = GameFacade.Strings.GetString("142", "1");
                            break;
                    }
                }
                var btnElem = AddButton(buttonText, button.Type, button.Handler == null);
                Buttons.Add(btnElem);
                if (button.Handler != null) btnElem.OnButtonClick += button.Handler;
            }

            if (options.TextEntry)
            {
                TextBox = new UITextBox();
                TextBox.MaxChars = options.MaxChars;
                TextBox.TextStyle = TextBox.TextStyle.Clone();
                TextBox.TextStyle.Size = 17;
                TextBox.TextStyle.Color = UIBlueprintStyle.NavyText;
                TextBox.TextMargin = new Rectangle(8, 4, 8, 0);
                this.Add(TextBox);
            }

            RefreshSize();
            OnAnimationChanged(InterpolatedAnimation);
        }

        public override void GameResized()
        {
            base.GameResized();
            ComputeText();
            RefreshSize();
            OnAnimationChanged(InterpolatedAnimation);
        }

        private int BodyTop => HasTitle ? (HeaderHeight + 22) : 28;

        public void RefreshSize()
        {
            int bodyTop = BodyTop;
            // FreeSO TextRenderer.BoundingBox.Height subtracts one line height (yPosition - (m_LineHeight + topLeft.Y)); add it back for exact multi-line bounds.
            int lineH = (int)Math.Ceiling(m_TextStyle.MeasureString("W").Y);
            int rawMsgH = (m_MessageText == null || string.IsNullOrWhiteSpace(m_Options.Message))
                ? 0
                : Math.Max(lineH, m_MessageText.BoundingBox.Height + lineH);
            int contentH = Math.Max((int)IconSpace.Y, rawMsgH);
            int h = bodyTop + Math.Max(30, contentH) + 28;

            if (m_Options.TextEntry && TextBox != null)
            {
                TextBoxRect = new Rectangle(CardX + 28, h, CardW - 56, 40);
                int innerH = TextBoxRect.Height - 6;
                float textLineH = TextBox.TextStyle.MeasureString("Ag").Y;
                int topPad = Math.Max(0, (int)Math.Round((innerH - textLineH) * 0.5f) - 2);
                TextBox.TextMargin = new Rectangle(8, topPad, 8, 0);
                TextBox.Position = new Vector2(TextBoxRect.X + 8, TextBoxRect.Y + 3);
                TextBox.SetSize(TextBoxRect.Width - 16, innerH);
                TextBox.ForceDirty();
                h += 58;
            }

            if (Buttons.Count > 0)
            {
                h = ResetButtons(h, true);
            }
            else
            {
                h += 8;
            }

            if (m_Options.Height > 0 && h < m_Options.Height)
            {
                int targetH = Math.Min(m_Options.Height, ScrHeight - 48);
                if (targetH > h)
                {
                    int delta = targetH - h;
                    foreach (var btn in Buttons) btn.Y += delta;
                    h = targetH;
                }
            }

            if (Height != h)
            {
                SetHeight(h);
                ComputeText();
            }
        }

        private int ResetButtons(int topY, bool setY)
        {
            const int gap = 16;
            const int btnH = 46;
            const int rowStep = 58;
            int maxRowW = Math.Max(220, CardW - 56);
            int centerX = CardX + CardW / 2;

            int btnY = topY;
            int runningWidth = 0;
            int start = 0;
            int i = 0;
            for (i = 0; i < Buttons.Count; i++)
            {
                var btn = Buttons[i];
                int bw = (int)Math.Max(136, Math.Min(maxRowW, btn.Width));
                if (runningWidth == 0 || runningWidth + bw <= maxRowW)
                {
                    btn.X = centerX + runningWidth;
                }
                else
                {
                    runningWidth -= gap;
                    for (int j = start; j < i; j++) Buttons[j].X -= runningWidth / 2;
                    btnY += rowStep;
                    runningWidth = 0;
                    start = i;
                    btn.X = centerX;
                }
                runningWidth += bw + gap;
                if (setY) btn.Y = btnY;
            }
            if (runningWidth > 0)
            {
                runningWidth -= gap;
                for (int j = start; j < i; j++) Buttons[j].X -= runningWidth / 2;
            }
            return btnY + btnH + 26;
        }

        public void SetIcon(Texture2D img, int width, int height)
        {
            if (img == null || img.IsDisposed || img.Height < 4 || img.Width < 4) return;
            Icon.Texture = img;
            Icon.Visible = true;

            float scale = Math.Min(3, Math.Min((float)height / (float)img.Height, (float)width / (float)img.Width));
            if (scale * img.Height + 16 < height) height = (int)(scale * img.Height + 16);
            IconSpace = new Vector2(width + 20, height);
            Icon.SetSize(img.Width * scale, img.Height * scale);
            Icon.Position = new Vector2(CardX + 28, BodyTop) + new Vector2(width / 2 - (img.Width * scale / 2), height / 2 - (img.Height * scale / 2));

            ComputeText();
            RefreshSize();
            OnAnimationChanged(InterpolatedAnimation);
        }

        /// <summary>
        /// Map of buttons attached to this message box.
        /// </summary>
        public Dictionary<UIAlertButtonType, UIButton> ButtonMap = new Dictionary<UIAlertButtonType, UIButton>();

        private UIButton AddButton(string label, UIAlertButtonType type, bool InternalHandler)
        {
            var btn = new UIBigButton(type == UIAlertButtonType.OK || type == UIAlertButtonType.Yes);
            btn.ButtonHeight = 46;
            btn.CaptionStyle.Size = 17;
            btn.Caption = label;
            int minW = 148;
            int measured = (int)Math.Ceiling(btn.CaptionStyle.MeasureString(label ?? "").X) + 56;
            btn.Width = Math.Min(Math.Max(minW, measured), Math.Max(minW, CardW - 64));
            btn.Opacity = 0f;
            btn.Visible = false;

            if (InternalHandler)
                btn.OnButtonClick += new ButtonClickDelegate(x =>
                {
                    HandleClose();
                });

            // DF-UI-02: a list of choices repeats a button type; the map keeps the first button of each type.
            if (!ButtonMap.ContainsKey(type)) ButtonMap.Add(type, btn);

            this.Add(btn);
            return btn;
        }

        private void HandleClose()
        {
            Close();
        }

        private bool m_TextDirty = false;
        public override void CalculateMatrix()
        {
            base.CalculateMatrix();
            m_TextDirty = true;
        }

        private void ComputeText()
        {
            int padX = 28;
            m_MessageText = TextRenderer.ComputeText(m_Options.Message ?? "", new TextRendererOptions
            {
                Alignment = TextAlignment.Left | TextAlignment.Top,
                MaxWidth = Math.Max(220, CardW - padX * 2),
                Position = new Vector2(CardX + padX, BodyTop),
                Scale = Vector2.One,
                TextStyle = m_TextStyle,
                WordWrap = true,
                TopLeftIconSpace = IconSpace
            }, this);

            m_TextDirty = false;
        }

        protected override void OnAnimationChanged(float alpha)
        {
            float a = Math.Max(0f, Math.Min(1f, alpha));
            if (a >= 0.99f) a = 1f;
            else if (a <= 0.005f) a = 0f;
            bool vis = a > 0.01f;
            if (Icon != null && Icon.Texture != null)
            {
                Icon.Opacity = a;
                Icon.Visible = vis;
            }
            if (Buttons != null)
            {
                foreach (var btn in Buttons)
                {
                    btn.Opacity = a;
                    btn.Visible = vis;
                }
            }
            if (TextBox != null)
            {
                TextBox.Opacity = a;
                TextBox.Visible = vis;
                if (Math.Abs(a - LastTextAlpha) > 0.01f || (a == 1f && LastTextAlpha != 1f) || (a == 0f && LastTextAlpha != 0f))
                {
                    LastTextAlpha = a;
                    TextBox.TextStyle.Color = UIBlueprintStyle.NavyText * a;
                    TextBox.ForceDirty();
                }
            }
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            OnAnimationChanged(InterpolatedAnimation);
        }

        public override void Removed()
        {
            // FORK-01p: release keyboard focus held by this dialog's text box, or GetFocus()-gated hotkeys stay dead after it closes.
            var input = GameFacade.Screens?.inputManager;
            if (TextBox != null && input != null && input.GetFocus() == TextBox) input.SetFocus(null);
            base.Removed();
        }

        protected override void DrawCardDecorations(UISpriteBatch batch, float alpha)
        {
            if (m_Options.TextEntry && TextBox != null)
            {
                UIBlueprintStyle.FillRingedRounded(this, batch, TextBoxRect, 10, 3, UIBlueprintStyle.Ivory, alpha);
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Math.Max(0f, Math.Min(1f, InterpolatedAnimation));
            if (a <= 0.005f) return;

            m_TextStyle.Color = UIBlueprintStyle.SoftIvory * a;
            base.Draw(batch);

            if (m_TextDirty)
            {
                ComputeText();
            }

            if (m_MessageText != null)
            {
                TextRenderer.DrawText(m_MessageText.DrawingCommands, this, batch);
            }
        }
    }
}

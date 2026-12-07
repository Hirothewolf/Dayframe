using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Content.TS1;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Model;
using System;
using System.Collections.Generic;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// Compact, responsive neighborhood selector dialog with 2-column grid and vertical scroll,
    /// replacing the overflowing stacked-button UIMobileAlert.
    /// </summary>
    public class UINeighbourhoodChooserDialog : UIContainer
    {
        private readonly List<TS1NeighborhoodEntry> Entries;
        private readonly int CurrentId;
        private readonly Action<int> OnSelect;

        private Texture2D WhitePx;
        private int CardW;
        private int CardH;
        private int CardX;
        private int CardY;

        private UILabel TitleLabel;
        private UILabel SubtitleLabel;
        private UILabel CloseBtnLabel;
        private UILabel CancelBtnLabel;
        private UILabel ScrollHintLabel;

        private UIMouseEventRef BackdropMouse;
        private UIMouseEventRef CloseMouse;
        private UIMouseEventRef CancelMouse;
        private UIMouseEventRef ListMouse;
        private UIMouseEventRef ScrollUpMouse;
        private UIMouseEventRef ScrollDownMouse;

        private int ScrollRow;
        private int MaxScrollRow;
        private int Columns = 2;
        private int VisibleRows = 4;
        private int HoverIndex = -1;
        private bool CloseHovered;
        private bool CancelHovered;
        private int LastScrollWheel;

        private Rectangle ListViewport;
        private Rectangle CloseRect;
        private Rectangle CancelRect;
        private Rectangle ScrollUpRect;
        private Rectangle ScrollDownRect;

        // DF-UI-07: short open/close smooth opacity dissolve with subtle vertical slide (1:1 crisp rendering, no scale distortion).
        private const float OpenDuration = 0.22f;
        private const float CloseDuration = 0.18f;
        private float AnimTime;
        private float AnimAlpha;
        private int OpenFrames;
        private bool Closing;

        public UINeighbourhoodChooserDialog(List<TS1NeighborhoodEntry> entries, int currentId, Action<int> onSelect) : base()
        {
            Entries = entries ?? new List<TS1NeighborhoodEntry>();
            CurrentId = currentId;
            OnSelect = onSelect;
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);

            TitleLabel = new UILabel();
            TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
            TitleLabel.CaptionStyle.Size = 20;
            TitleLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            TitleLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
            TitleLabel.Caption = ContentStrings.LocalizeUI("Select Neighborhood", "Selecionar Vizinhança");
            Add(TitleLabel);

            SubtitleLabel = new UILabel();
            SubtitleLabel.CaptionStyle = SubtitleLabel.CaptionStyle.Clone();
            SubtitleLabel.CaptionStyle.Size = 12;
            SubtitleLabel.CaptionStyle.Color = UIBlueprintStyle.SoftIvory;
            SubtitleLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
            SubtitleLabel.Caption = ContentStrings.LocalizeUI(
                "Each neighborhood keeps its own families and houses.",
                "Cada vizinhança tem as próprias famílias e casas.");
            Add(SubtitleLabel);

            CloseBtnLabel = new UILabel();
            CloseBtnLabel.CaptionStyle = CloseBtnLabel.CaptionStyle.Clone();
            CloseBtnLabel.CaptionStyle.Size = 18;
            CloseBtnLabel.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            CloseBtnLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            CloseBtnLabel.Caption = "X";
            Add(CloseBtnLabel);

            CancelBtnLabel = new UILabel();
            CancelBtnLabel.CaptionStyle = CancelBtnLabel.CaptionStyle.Clone();
            CancelBtnLabel.CaptionStyle.Size = 14;
            CancelBtnLabel.CaptionStyle.Color = UIBlueprintStyle.NavyText;
            CancelBtnLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            CancelBtnLabel.Caption = ContentStrings.LocalizeUI("Close", "Fechar");
            Add(CancelBtnLabel);

            ScrollHintLabel = new UILabel();
            ScrollHintLabel.CaptionStyle = ScrollHintLabel.CaptionStyle.Clone();
            ScrollHintLabel.CaptionStyle.Size = 11;
            ScrollHintLabel.CaptionStyle.Color = UIBlueprintStyle.SoftIvory;
            ScrollHintLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
            Add(ScrollHintLabel);

            ListMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnListMouse);
            CloseMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnCloseMouse);
            CancelMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnCancelMouse);
            ScrollUpMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), (t, s) => { if (t == UIMouseEventType.MouseDown) AdjustScroll(-1); });
            ScrollDownMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), (t, s) => { if (t == UIMouseEventType.MouseDown) AdjustScroll(1); });
            // Register backdrop LAST so interactive controls win hit-testing at equal UI depth.
            BackdropMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnBackdropMouse);

            RecalculateLayout();
            ApplyAnimation(0f);
        }

        private void ApplyAnimation(float t)
        {
            AnimAlpha = Math.Max(0f, Math.Min(1f, t));
            if (AnimAlpha >= 0.99f) AnimAlpha = 1f;
            else if (AnimAlpha <= 0.005f) AnimAlpha = 0f;
            ScaleX = 1f;
            ScaleY = 1f;
            X = 0f;
            Y = (1f - AnimAlpha) * 8f;
            Opacity = AnimAlpha;
            TitleLabel.Opacity = AnimAlpha;
            SubtitleLabel.Opacity = AnimAlpha;
            CloseBtnLabel.Opacity = AnimAlpha;
            CancelBtnLabel.Opacity = AnimAlpha;
            ScrollHintLabel.Opacity = AnimAlpha;
        }

        private void RecalculateLayout()
        {
            var sw = GameFacade.Screens?.CurrentUIScreen?.ScreenWidth ?? 1280;
            var sh = GameFacade.Screens?.CurrentUIScreen?.ScreenHeight ?? 720;

            CardW = Math.Min(640, Math.Max(340, sw - 48));
            CardH = Math.Min(450, Math.Max(280, sh - 48));
            CardX = (sw - CardW) / 2;
            CardY = (sh - CardH) / 2;

            Columns = CardW >= 500 ? 2 : 1;
            int headerH = 66;
            int footerH = 48;
            int listPadX = 18;
            int listPadTop = 12;
            int listPadBottom = 10;

            ListViewport = new Rectangle(
                CardX + listPadX,
                CardY + headerH + listPadTop,
                CardW - listPadX * 2,
                Math.Max(90, CardH - headerH - footerH - listPadTop - listPadBottom));

            int rowH = 64;
            VisibleRows = Math.Max(1, ListViewport.Height / rowH);
            int totalRows = (Entries.Count + Columns - 1) / Columns;
            MaxScrollRow = Math.Max(0, totalRows - VisibleRows);
            ScrollRow = Math.Max(0, Math.Min(ScrollRow, MaxScrollRow));

            TitleLabel.Position = new Vector2(CardX + 20, CardY + 8);
            TitleLabel.Size = new Vector2(CardW - 76, 30);

            SubtitleLabel.Position = new Vector2(CardX + 20, CardY + 38);
            SubtitleLabel.Size = new Vector2(CardW - 76, 20);

            CloseRect = new Rectangle(CardX + CardW - 44, CardY + 12, 32, 32);
            CloseBtnLabel.Position = new Vector2(CloseRect.X, CloseRect.Y);
            CloseBtnLabel.Size = new Vector2(CloseRect.Width, CloseRect.Height);

            CancelRect = new Rectangle(CardX + CardW - 126, CardY + CardH - 40, 108, 30);
            CancelBtnLabel.Position = new Vector2(CancelRect.X, CancelRect.Y);
            CancelBtnLabel.Size = new Vector2(CancelRect.Width, CancelRect.Height);

            ScrollUpRect = new Rectangle(CardX + CardW - 196, CardY + CardH - 40, 28, 30);
            ScrollDownRect = new Rectangle(CardX + CardW - 162, CardY + CardH - 40, 28, 30);

            ScrollHintLabel.Position = new Vector2(CardX + 20, CardY + CardH - 40);
            ScrollHintLabel.Size = new Vector2(Math.Max(100, CardW - 230), 30);
            UpdateScrollHint();

            BackdropMouse.Region = new Rectangle(0, 0, sw, sh);
            ListMouse.Region = ListViewport;
            CloseMouse.Region = CloseRect;
            CancelMouse.Region = CancelRect;
            ScrollUpMouse.Region = MaxScrollRow > 0 ? ScrollUpRect : Rectangle.Empty;
            ScrollDownMouse.Region = MaxScrollRow > 0 ? ScrollDownRect : Rectangle.Empty;
        }

        private void UpdateScrollHint()
        {
            if (MaxScrollRow > 0)
            {
                ScrollHintLabel.Caption = string.Format(
                    ContentStrings.LocalizeUI("{0} neighborhoods (scroll to view more)", "{0} vizinhanças (role para ver mais)"),
                    Entries.Count);
            }
            else
            {
                ScrollHintLabel.Caption = string.Format(
                    ContentStrings.LocalizeUI("{0} neighborhoods available", "{0} vizinhanças disponíveis"),
                    Entries.Count);
            }
        }

        private void AdjustScroll(int delta)
        {
            if (MaxScrollRow <= 0) return;
            ScrollRow = Math.Max(0, Math.Min(MaxScrollRow, ScrollRow + delta));
        }

        private Rectangle GetItemRect(int index)
        {
            int row = index / Columns;
            int col = index % Columns;
            int visRow = row - ScrollRow;
            int gapX = 12;
            int gapY = 8;
            int cellW = (ListViewport.Width - gapX * (Columns - 1)) / Columns;
            int cellH = 56;
            return new Rectangle(
                ListViewport.X + col * (cellW + gapX),
                ListViewport.Y + visRow * (cellH + gapY),
                cellW,
                cellH);
        }

        private int HitTestItem(Point p)
        {
            if (!ListViewport.Contains(p)) return -1;
            int firstIndex = ScrollRow * Columns;
            int lastIndex = Math.Min(Entries.Count - 1, (ScrollRow + VisibleRows) * Columns - 1);
            for (int i = firstIndex; i <= lastIndex; i++)
            {
                if (GetItemRect(i).Contains(p)) return i;
            }
            return -1;
        }

        private void OnBackdropMouse(UIMouseEventType type, UpdateState state)
        {
            // DF-UI-07: ignore stray clicks during the first frames of opening so first-open lag/double-clicks cannot close the chooser immediately.
            if (Closing || OpenFrames < 12 || AnimAlpha < 1f) return;
            if (type == UIMouseEventType.MouseDown)
            {
                var p = state.MouseState.Position;
                var cardRect = new Rectangle(CardX, CardY, CardW, CardH);
                if (!cardRect.Contains(p))
                {
                    Close();
                }
            }
        }

        private void OnCloseMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) CloseHovered = true;
            else if (type == UIMouseEventType.MouseOut) CloseHovered = false;
            else if (type == UIMouseEventType.MouseDown) Close();
        }

        private void OnCancelMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) CancelHovered = true;
            else if (type == UIMouseEventType.MouseOut) CancelHovered = false;
            else if (type == UIMouseEventType.MouseDown) Close();
        }

        private void OnListMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOut)
            {
                HoverIndex = -1;
                return;
            }
            HoverIndex = HitTestItem(state.MouseState.Position);
            if (type == UIMouseEventType.MouseDown && HoverIndex >= 0 && HoverIndex < Entries.Count)
                Choose(Entries[HoverIndex].Id);
        }

        /// <summary>The neighbourhoods listed, in order (frontend checks).</summary>
        public IReadOnlyList<TS1NeighborhoodEntry> Listed => Entries;

        /// <summary>DF-UI-06: selects a listed neighbourhood as a click on its card does; false when it is not listed.</summary>
        public bool Choose(int id)
        {
            if (Closing || !Entries.Exists(entry => entry.Id == id)) return false;
            Closing = true;
            UIScreen.RemoveDialog(this);
            OnSelect?.Invoke(id);
            return true;
        }

        public void Close()
        {
            if (Closing) return;
            Closing = true;
            AnimTime = (1f - AnimAlpha) * CloseDuration;
            BackdropMouse.Region = Rectangle.Empty;
            ListMouse.Region = Rectangle.Empty;
            CloseMouse.Region = Rectangle.Empty;
            CancelMouse.Region = Rectangle.Empty;
            ScrollUpMouse.Region = Rectangle.Empty;
            ScrollDownMouse.Region = Rectangle.Empty;
        }

        public override void GameResized()
        {
            base.GameResized();
            RecalculateLayout();
            ApplyAnimation(AnimAlpha);
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);

            float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            if (Closing)
            {
                AnimTime += dt;
                float u = Math.Min(1f, AnimTime / CloseDuration);
                ApplyAnimation(1f - u * u);
                if (u >= 1f) UIScreen.RemoveDialog(this);
                return;
            }
            if (AnimAlpha < 1f)
            {
                AnimTime += dt;
                float u = Math.Min(1f, AnimTime / OpenDuration);
                ApplyAnimation(1f - (1f - u) * (1f - u));
            }
            if (OpenFrames < 60) OpenFrames++;

            if (state.NewKeys.Contains(Keys.Escape))
            {
                Close();
                return;
            }
            if (state.NewKeys.Contains(Keys.Up)) AdjustScroll(-1);
            if (state.NewKeys.Contains(Keys.Down)) AdjustScroll(1);

            int wheel = state.MouseState.ScrollWheelValue;
            if (LastScrollWheel != 0 && wheel != LastScrollWheel && ListViewport.Contains(state.MouseState.Position))
            {
                AdjustScroll(wheel < LastScrollWheel ? 1 : -1);
            }
            LastScrollWheel = wheel;

            if (ListViewport.Contains(state.MouseState.Position))
            {
                HoverIndex = HitTestItem(state.MouseState.Position);
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = AnimAlpha;
            if (a <= 0.001f) return;

            var sw = GameFacade.Screens?.CurrentUIScreen?.ScreenWidth ?? 1280;
            var sh = GameFacade.Screens?.CurrentUIScreen?.ScreenHeight ?? 720;

            // Dim backdrop (overscanned so subtle card scale keeps full viewport coverage)
            DrawLocalTexture(batch, WhitePx, null, new Vector2(-sw, -sh), new Vector2(sw * 3, sh * 3), new Color(6, 16, 28, 175) * a);

            // DF-UI-05: navy and gold card (approved preview of 2026-11-25): gold frame, blueprint grid, gold rule under the header.
            UIBlueprintStyle.DrawPanel(this, batch, new Rectangle(CardX, CardY, CardW, CardH), a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardX + 20, CardY + 62, CardW - 84, 2), UIBlueprintStyle.Gold * a);

            // Close: a round ivory button with a gold ring; Close/Fechar: an ivory pill with a gold ring.
            UIBlueprintStyle.FillRingedRounded(this, batch, CloseRect, CloseRect.Width / 2, 3, CloseHovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory, a);
            UIBlueprintStyle.FillRingedRounded(this, batch, CancelRect, CancelRect.Height / 2, 3, CancelHovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory, a);

            // Scroll buttons when needed
            if (MaxScrollRow > 0)
            {
                UIBlueprintStyle.FillRingedRounded(this, batch, ScrollUpRect, 8, 2, ScrollRow > 0 ? UIBlueprintStyle.Ivory : UIBlueprintStyle.SoftIvory * 0.6f, a);
                UIBlueprintStyle.FillRingedRounded(this, batch, ScrollDownRect, 8, 2, ScrollRow < MaxScrollRow ? UIBlueprintStyle.Ivory : UIBlueprintStyle.SoftIvory * 0.6f, a);

                var arrowStyle = TitleLabel.CaptionStyle.Clone();
                arrowStyle.Size = 13;
                arrowStyle.Color = UIBlueprintStyle.NavyText;
                DrawLocalString(batch, "^", new Vector2(ScrollUpRect.X + 9, ScrollUpRect.Y + 6), arrowStyle);
                DrawLocalString(batch, "v", new Vector2(ScrollDownRect.X + 9, ScrollDownRect.Y + 6), arrowStyle);
            }

            // Neighborhood cards: matte ivory with navy text; the current one has a thick gold outline, a hovered one a thin one.
            var nameStyle = TitleLabel.CaptionStyle.Clone();
            nameStyle.Size = 15;
            var subStyle = SubtitleLabel.CaptionStyle.Clone();
            subStyle.Size = 12;

            int firstIndex = ScrollRow * Columns;
            int lastIndex = Math.Min(Entries.Count - 1, (ScrollRow + VisibleRows) * Columns - 1);
            for (int i = firstIndex; i <= lastIndex; i++)
            {
                var entry = Entries[i];
                var rect = GetItemRect(i);
                bool isCurrent = entry.Id == CurrentId;
                bool isHover = i == HoverIndex;

                if (isCurrent) UIBlueprintStyle.FillRingedRounded(this, batch, rect, 12, 4, UIBlueprintStyle.Ivory, a);
                else if (isHover) UIBlueprintStyle.FillRingedRounded(this, batch, rect, 12, 2, UIBlueprintStyle.IvoryHover, a);
                else UIBlueprintStyle.FillRounded(this, batch, rect, 12, UIBlueprintStyle.Ivory * a);

                var nName = string.Format(ContentStrings.LocalizeUI("Neighborhood {0}", "Vizinhança {0}"), entry.Id + 1);
                if (isCurrent)
                {
                    nName += "  [" + ContentStrings.LocalizeUI("Current", "Atual") + "]";
                }
                var famText = entry.FamiliesInHouses == 1
                    ? ContentStrings.LocalizeUI("1 family", "1 família")
                    : string.Format(ContentStrings.LocalizeUI("{0} families", "{0} famílias"), entry.FamiliesInHouses);

                nameStyle.Color = UIBlueprintStyle.NavyText;
                subStyle.Color = UIBlueprintStyle.NavySubText;

                DrawLocalString(batch, nameStyle.TruncateToWidth(nName, rect.Width - 20), new Vector2(rect.X + 12, rect.Y + 8), nameStyle);
                DrawLocalString(batch, famText, new Vector2(rect.X + 12, rect.Y + 32), subStyle);
            }

            base.Draw(batch);
        }

        private void DrawBorder(UISpriteBatch batch, Rectangle r, Color color)
        {
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Y), new Vector2(r.Width, 1), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Bottom - 1), new Vector2(r.Width, 1), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.X, r.Y), new Vector2(1, r.Height), color);
            DrawLocalTexture(batch, WhitePx, null, new Vector2(r.Right - 1, r.Y), new Vector2(1, r.Height), color);
        }
    }
}

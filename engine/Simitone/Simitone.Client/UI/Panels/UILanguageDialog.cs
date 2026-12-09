using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Controls;
using System;
using System.Collections.Generic;

namespace Simitone.Client.UI.Panels
{
    public sealed class DayframeLanguageOption
    {
        public string Tag { get; }
        public byte Code { get; }
        public string ShortCode { get; }
        public string NativeName { get; }
        public bool HasFullUi { get; }
        public string NativeUiHint { get; }

        public DayframeLanguageOption(string tag, byte code, string shortCode, string nativeName, bool hasFullUi, string nativeUiHint)
        {
            Tag = tag;
            Code = code;
            ShortCode = shortCode;
            NativeName = nativeName;
            HasFullUi = hasFullUi;
            NativeUiHint = nativeUiHint;
        }
    }

    /// <summary>
    /// DF-I18N-01b / DF-INST-02: Language selector modal opened from Options > Play.
    /// Uses UIBlueprintStyle directly so panel frame, grid, cards and buttons stay uniform across Dayframe UI.
    /// </summary>
    public class UILanguageDialog : UIContainer
    {
        public static readonly DayframeLanguageOption[] SupportedLanguages = new[]
        {
            new DayframeLanguageOption("pt-BR", 14, "PT-BR", "Português (Brasil)", true, "Interface e textos do jogo"),
            new DayframeLanguageOption("en",     1, "EN",    "English",            true, "Interface & game text"),
            new DayframeLanguageOption("es",     6, "ES",    "Español",            true, "Interfaz y textos del juego"),
            new DayframeLanguageOption("fr",     3, "FR",    "Français",           true, "Interface et textes du jeu"),
            new DayframeLanguageOption("de",     4, "DE",    "Deutsch",            true, "Oberfläche & Spieltexte"),
            new DayframeLanguageOption("it",     5, "IT",    "Italiano",           true, "Interfaccia e testi di gioco"),
            new DayframeLanguageOption("nl",     7, "NL",    "Nederlands",         true, "Interface & spelteksten"),
            new DayframeLanguageOption("da",     8, "DA",    "Dansk",              true, "Grænseflade & spiltekst"),
            new DayframeLanguageOption("sv",     9, "SV",    "Svenska",            true, "Gränssnitt & speltexter"),
            new DayframeLanguageOption("no",    10, "NO",    "Norsk",              true, "Grensesnitt & spilltekster"),
            new DayframeLanguageOption("fi",    11, "FI",    "Suomi",              true, "Käyttöliittymä & pelitekstit"),
            new DayframeLanguageOption("pl",    16, "PL",    "Polski",             true, "Interfejs i teksty gry")
        };

        public static DayframeLanguageOption FindOption(string tag)
        {
            if (!string.IsNullOrWhiteSpace(tag))
            {
                for (int i = 0; i < SupportedLanguages.Length; i++)
                {
                    if (string.Equals(SupportedLanguages[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                        return SupportedLanguages[i];
                }
            }
            return SupportedLanguages[0];
        }

        private readonly Func<string, bool> OnSaveLanguage;
        private readonly Action OnClosed;
        private readonly Texture2D WhitePx;

        private int CardX;
        private int CardY;
        private int CardW;
        private int CardH;
        private int CellW;
        private int CellH;
        private Rectangle GridViewport;
        private Rectangle CloseCircleRect;
        private Rectangle FooterCloseRect;

        private readonly UILabel TitleLabel;
        private readonly UILabel SubtitleLabel;
        private readonly UILabel StatusLabel;
        private readonly UILabel FooterCloseLabel;

        private readonly UIMouseEventRef GridMouse;
        private readonly UIMouseEventRef CloseCircleMouse;
        private readonly UIMouseEventRef FooterCloseMouse;
        private readonly UIMouseEventRef BackdropMouse;

        private int HoverIndex = -1;
        private bool CloseCircleHovered;
        private bool FooterCloseHovered;

        private const float OpenDuration = 0.20f;
        private const float CloseDuration = 0.16f;
        private float AnimTime;
        private float AnimAlpha;
        private int OpenFrames;
        private bool Closing;

        public string ActiveTag { get; }
        public string SelectedTag { get; private set; }
        public bool SaveFailed { get; private set; }
        public string SubtitleText => SubtitleLabel.Caption;
        public string FooterText => StatusLabel.Caption;

        public UILanguageDialog(string activeTag, string selectedTag, Func<string, bool> onSaveLanguage, Action onClosed = null) : base()
        {
            ActiveTag = FindOption(activeTag).Tag;
            SelectedTag = FindOption(string.IsNullOrWhiteSpace(selectedTag) ? activeTag : selectedTag).Tag;
            OnSaveLanguage = onSaveLanguage;
            OnClosed = onClosed;
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);

            TitleLabel = new UILabel();
            TitleLabel.CaptionStyle = TitleLabel.CaptionStyle.Clone();
            TitleLabel.CaptionStyle.Size = 24;
            TitleLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            TitleLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            TitleLabel.Caption = ContentStrings.Tr("@lang.dialog.title");
            Add(TitleLabel);

            SubtitleLabel = new UILabel();
            SubtitleLabel.CaptionStyle = SubtitleLabel.CaptionStyle.Clone();
            SubtitleLabel.CaptionStyle.Size = 13;
            SubtitleLabel.CaptionStyle.Color = UIBlueprintStyle.SoftIvory;
            SubtitleLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            SubtitleLabel.Caption = ContentStrings.Tr("@lang.dialog.subtitle");
            Add(SubtitleLabel);

            StatusLabel = new UILabel();
            StatusLabel.CaptionStyle = StatusLabel.CaptionStyle.Clone();
            StatusLabel.CaptionStyle.Size = 13;
            StatusLabel.CaptionStyle.Color = UIBlueprintStyle.Mint;
            StatusLabel.Alignment = TextAlignment.Left | TextAlignment.Middle;
            StatusLabel.Caption = "";
            Add(StatusLabel);

            FooterCloseLabel = new UILabel();
            FooterCloseLabel.CaptionStyle = FooterCloseLabel.CaptionStyle.Clone();
            FooterCloseLabel.CaptionStyle.Size = 15;
            FooterCloseLabel.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            FooterCloseLabel.Alignment = TextAlignment.Center | TextAlignment.Middle;
            FooterCloseLabel.Caption = ContentStrings.Tr("@lang.dialog.close");
            Add(FooterCloseLabel);

            GridMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnGridMouse);
            CloseCircleMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnCloseCircleMouse);
            FooterCloseMouse = ListenForMouse(new Rectangle(0, 0, 1, 1), OnFooterCloseMouse);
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
            StatusLabel.Opacity = AnimAlpha;
            FooterCloseLabel.Opacity = AnimAlpha;
        }

        private void RecalculateLayout()
        {
            var sw = GameFacade.Screens?.CurrentUIScreen?.ScreenWidth ?? 1280;
            var sh = GameFacade.Screens?.CurrentUIScreen?.ScreenHeight ?? 720;

            // Leave room for the bottom Options bar (128px) so the modal stays cleanly framed above it.
            int availH = Math.Max(360, sh - 144);
            CardW = Math.Min(680, Math.Max(480, sw - 48));
            int padX = 28;
            int headerH = 92;
            int footerH = 62;
            int rows = (SupportedLanguages.Length + 1) / 2;
            int gapY = availH >= 540 ? 10 : 7;
            int maxGridH = availH - headerH - footerH - 20;
            CellH = Math.Max(40, Math.Min(54, (maxGridH - gapY * (rows - 1)) / rows));
            int gridH = rows * CellH + (rows - 1) * gapY;

            CardH = headerH + 14 + gridH + footerH;
            CardX = (sw - CardW) / 2;
            CardY = Math.Max(16, (sh - 128 - CardH) / 2);

            int gapX = 14;
            GridViewport = new Rectangle(CardX + padX, CardY + headerH + 14, CardW - padX * 2, gridH);
            CellW = (GridViewport.Width - gapX) / 2;

            TitleLabel.Position = new Vector2(CardX + 48, CardY + 18);
            TitleLabel.Size = new Vector2(CardW - 96, 30);

            SubtitleLabel.Position = new Vector2(CardX + 28, CardY + 50);
            SubtitleLabel.Size = new Vector2(CardW - 56, 22);

            CloseCircleRect = new Rectangle(CardX + CardW - 48, CardY + 16, 32, 32);

            FooterCloseRect = new Rectangle(CardX + CardW - padX - 118, CardY + CardH - 48, 118, 34);
            FooterCloseLabel.Position = new Vector2(FooterCloseRect.X, FooterCloseRect.Y);
            FooterCloseLabel.Size = new Vector2(FooterCloseRect.Width, FooterCloseRect.Height);

            StatusLabel.Position = new Vector2(CardX + padX, CardY + CardH - 48);
            StatusLabel.Size = new Vector2(Math.Max(120, FooterCloseRect.X - (CardX + padX) - 14), 34);

            BackdropMouse.Region = new Rectangle(0, 0, sw, sh);
            GridMouse.Region = GridViewport;
            CloseCircleMouse.Region = CloseCircleRect;
            FooterCloseMouse.Region = FooterCloseRect;
        }

        private Rectangle GetCardRect(int index)
        {
            int row = index / 2;
            int col = index % 2;
            int gapX = 14;
            int rows = (SupportedLanguages.Length + 1) / 2;
            int gapY = rows > 1 ? (GridViewport.Height - rows * CellH) / (rows - 1) : 0;
            return new Rectangle(
                GridViewport.X + col * (CellW + gapX),
                GridViewport.Y + row * (CellH + gapY),
                CellW,
                CellH);
        }

        private int HitTestCard(Point p)
        {
            if (!GridViewport.Contains(p)) return -1;
            for (int i = 0; i < SupportedLanguages.Length; i++)
            {
                if (GetCardRect(i).Contains(p)) return i;
            }
            return -1;
        }

        private void OnBackdropMouse(UIMouseEventType type, UpdateState state)
        {
            if (Closing || OpenFrames < 12 || AnimAlpha < 1f) return;
            if (type == UIMouseEventType.MouseDown)
            {
                var cardRect = new Rectangle(CardX, CardY, CardW, CardH);
                if (!cardRect.Contains(state.MouseState.Position))
                    Close();
            }
        }

        private void OnCloseCircleMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) CloseCircleHovered = true;
            else if (type == UIMouseEventType.MouseOut) CloseCircleHovered = false;
            else if (type == UIMouseEventType.MouseDown) Close();
        }

        private void OnFooterCloseMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOver) FooterCloseHovered = true;
            else if (type == UIMouseEventType.MouseOut) FooterCloseHovered = false;
            else if (type == UIMouseEventType.MouseDown) Close();
        }

        private void OnGridMouse(UIMouseEventType type, UpdateState state)
        {
            if (type == UIMouseEventType.MouseOut)
            {
                HoverIndex = -1;
                return;
            }
            HoverIndex = HitTestCard(state.MouseState.Position);
            if (type == UIMouseEventType.MouseDown && HoverIndex >= 0 && HoverIndex < SupportedLanguages.Length)
            {
                SelectLanguage(SupportedLanguages[HoverIndex].Tag);
            }
        }

        public bool SelectLanguage(string tag)
        {
            if (Closing) return false;
            var opt = FindOption(tag);
            if (!string.Equals(opt.Tag, tag, StringComparison.OrdinalIgnoreCase)) return false;

            bool ok = true;
            try
            {
                if (OnSaveLanguage != null)
                    ok = OnSaveLanguage(opt.Tag);
            }
            catch
            {
                ok = false;
            }

            if (ok)
            {
                SelectedTag = opt.Tag;
                SaveFailed = false;
                StatusLabel.CaptionStyle.Color = UIBlueprintStyle.Mint;
                StatusLabel.Caption = ContentStrings.Tr("@lang.dialog.saved");
            }
            else
            {
                SaveFailed = true;
                StatusLabel.CaptionStyle.Color = UIBlueprintStyle.ErrorRed;
                StatusLabel.Caption = ContentStrings.Tr("@lang.dialog.save_error");
            }
            return ok;
        }

        public void Close()
        {
            if (Closing) return;
            Closing = true;
            AnimTime = (1f - AnimAlpha) * CloseDuration;
            BackdropMouse.Region = Rectangle.Empty;
            GridMouse.Region = Rectangle.Empty;
            CloseCircleMouse.Region = Rectangle.Empty;
            FooterCloseMouse.Region = Rectangle.Empty;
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
                if (u >= 1f)
                {
                    UIScreen.RemoveDialog(this);
                    OnClosed?.Invoke();
                }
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

            if (GridViewport.Contains(state.MouseState.Position))
                HoverIndex = HitTestCard(state.MouseState.Position);
            else
                HoverIndex = -1;
        }

        /// <summary>
        /// D9: shrinks a cloned TextStyle down to 11pt until a language card title fits beside its badge without ellipsis.
        /// </summary>
        public static TextStyle FitCardTitleStyle(string text, TextStyle baseStyle, int maxWidth)
        {
            var fitted = baseStyle.Clone();
            int limit = Math.Max(60, maxWidth);
            while (fitted.Size > 11 && fitted.MeasureString(text).X > limit)
                fitted.Size--;
            return fitted;
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = AnimAlpha;
            if (a <= 0.001f) return;

            var sw = GameFacade.Screens?.CurrentUIScreen?.ScreenWidth ?? 1280;
            var sh = GameFacade.Screens?.CurrentUIScreen?.ScreenHeight ?? 720;

            // Subtle dark dim behind modal while keeping the Options bar legible at the bottom.
            DrawLocalTexture(batch, WhitePx, null, new Vector2(-sw, -sh), new Vector2(sw * 3, sh * 3), new Color(6, 16, 28, 165) * a);

            UIBlueprintStyle.DrawPanel(this, batch, new Rectangle(CardX, CardY, CardW, CardH), a);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardX + 28, CardY + 84, CardW - 56, 1), UIBlueprintStyle.Gold * (0.80f * a));

            // Circular X close button (top-right): dark navy with gold ring + crisp geometric cross.
            UIBlueprintStyle.FillBorderedRounded(
                this, batch, CloseCircleRect, CloseCircleRect.Width / 2, 2,
                CloseCircleHovered ? UIBlueprintStyle.Ivory : UIBlueprintStyle.Gold,
                CloseCircleHovered ? UIBlueprintStyle.Navy : UIBlueprintStyle.NavyDeep, a);
            UIBlueprintStyle.DrawCross(this, batch, CloseCircleRect, 2.0f, UIBlueprintStyle.Ivory * a);

            // Bottom-right "Fechar" dark navy pill with gold ring.
            UIBlueprintStyle.FillBorderedRounded(
                this, batch, FooterCloseRect, FooterCloseRect.Height / 2, 2,
                FooterCloseHovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Gold,
                FooterCloseHovered ? UIBlueprintStyle.Navy : UIBlueprintStyle.NavyDeep, a);

            var nameStyle = TitleLabel.CaptionStyle.Clone();
            nameStyle.Size = CellH >= 48 ? 16 : 14;
            nameStyle.Color = UIBlueprintStyle.NavyText * a;

            var subStyle = SubtitleLabel.CaptionStyle.Clone();
            subStyle.Size = CellH >= 48 ? 11 : 10;
            subStyle.Color = UIBlueprintStyle.NavySubText * a;

            var badgeStyle = SubtitleLabel.CaptionStyle.Clone();
            badgeStyle.Size = 10;
            badgeStyle.Color = UIBlueprintStyle.NavyText * a;

            string fullSupportLabel = ContentStrings.Tr("@lang.dialog.full_support");
            string currentBadge = ContentStrings.Tr("@lang.dialog.badge_current");
            string selectedBadge = ContentStrings.Tr("@lang.dialog.badge_selected");

            for (int i = 0; i < SupportedLanguages.Length; i++)
            {
                var opt = SupportedLanguages[i];
                var rect = GetCardRect(i);
                bool isSelected = string.Equals(opt.Tag, SelectedTag, StringComparison.OrdinalIgnoreCase);
                bool isActive = string.Equals(opt.Tag, ActiveTag, StringComparison.OrdinalIgnoreCase);
                bool isHover = i == HoverIndex;

                if (isSelected)
                    UIBlueprintStyle.FillRingedRounded(this, batch, rect, 10, 3, UIBlueprintStyle.Ivory, a);
                else if (isHover)
                    UIBlueprintStyle.FillRingedRounded(this, batch, rect, 10, 2, UIBlueprintStyle.IvoryHover, a);
                else
                    UIBlueprintStyle.FillRounded(this, batch, rect, 10, UIBlueprintStyle.Ivory * a);

                string badgeText = isSelected
                    ? (isActive ? currentBadge : selectedBadge)
                    : null;

                int badgeW = 0;
                int badgeH = 18;
                if (!string.IsNullOrEmpty(badgeText))
                {
                    badgeW = (int)Math.Ceiling(badgeStyle.MeasureString(badgeText).X) + 14;
                }

                int availTitleW = rect.Width - 18 - (badgeW > 0 ? badgeW + 8 : 0);
                var rowNameStyle = FitCardTitleStyle(opt.NativeName, nameStyle, availTitleW);
                string drawName = rowNameStyle.TruncateToWidth(opt.NativeName, Math.Max(60, availTitleW));
                var drawNameSize = rowNameStyle.MeasureString(drawName);

                if (opt.HasFullUi)
                {
                    // Two-line card: native name + full UI subtitle; keep title + badge centered cleanly without truncation or overlap.
                    float topRowY = rect.Y + (rect.Height >= 50 ? 7f : 4f);

                    if (badgeW > 0)
                    {
                        float groupW = drawNameSize.X + 8f + badgeW;
                        float startX = rect.X + (rect.Width - groupW) * 0.5f;
                        DrawLocalString(batch, drawName, new Vector2(startX, topRowY), rowNameStyle);
                        var badgeRect = new Rectangle((int)Math.Round(startX + drawNameSize.X + 8f), (int)Math.Round(topRowY + (drawNameSize.Y - badgeH) * 0.5f), badgeW, badgeH);
                        UIBlueprintStyle.FillRounded(this, batch, badgeRect, badgeH / 2, UIBlueprintStyle.Gold * a);
                        DrawLocalString(batch, badgeText, Vector2.Zero, badgeStyle, badgeRect, TextAlignment.Center | TextAlignment.Middle);
                    }
                    else
                    {
                        DrawLocalString(batch, drawName, Vector2.Zero, rowNameStyle, new Rectangle(rect.X, (int)topRowY, rect.Width, (int)Math.Ceiling(drawNameSize.Y)), TextAlignment.Center | TextAlignment.Top);
                    }

                    string drawSub = subStyle.TruncateToWidth(fullSupportLabel, rect.Width - 18);
                    int subY = rect.Y + rect.Height - (rect.Height >= 50 ? 22 : 18);
                    DrawLocalString(batch, drawSub, Vector2.Zero, subStyle, new Rectangle(rect.X + 8, subY, rect.Width - 16, 18), TextAlignment.Center | TextAlignment.Middle);
                }
                else
                {
                    // Single-line card: centered native name (plus badge if selected).
                    if (badgeW > 0)
                    {
                        float groupW = drawNameSize.X + 8f + badgeW;
                        float startX = rect.X + (rect.Width - groupW) * 0.5f;
                        float nameY = rect.Y + (rect.Height - drawNameSize.Y) * 0.5f;
                        DrawLocalString(batch, drawName, new Vector2(startX, nameY), rowNameStyle);
                        var badgeRect = new Rectangle((int)Math.Round(startX + drawNameSize.X + 8f), rect.Y + (rect.Height - badgeH) / 2, badgeW, badgeH);
                        UIBlueprintStyle.FillRounded(this, batch, badgeRect, badgeH / 2, UIBlueprintStyle.Gold * a);
                        DrawLocalString(batch, badgeText, Vector2.Zero, badgeStyle, badgeRect, TextAlignment.Center | TextAlignment.Middle);
                    }
                    else
                    {
                        DrawLocalString(batch, drawName, Vector2.Zero, rowNameStyle, rect, TextAlignment.Center | TextAlignment.Middle);
                    }
                }
            }

            base.Draw(batch);
        }
    }
}

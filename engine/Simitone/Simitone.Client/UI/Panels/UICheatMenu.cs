using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.SimAntics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;

using Simitone.Client.UI.Controls;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// Full Cheat Menu (Ctrl+Shift+C / Options / Debug Overlay):
    /// one-click buttons for all supported cheats plus the classic text input box
    /// with Up/Down command history and PT-BR feedback.
    /// </summary>
    public class UICheatMenu : UIContainer
    {
        private readonly TS1GameScreen Game;
        private readonly Texture2D WhitePx;
        private readonly TextStyle TitleStyle;
        private readonly TextStyle SectionStyle;
        private readonly TextStyle ButtonStyle;
        private readonly TextStyle SubStyle;
        private readonly TextStyle FeedbackStyle;

        private readonly UITextBox InputBox;
        private readonly Texture2D InputBgTex;
        private readonly UIMouseEventRef PanelMouse;

        private readonly List<string> History = new List<string>();
        private int HistoryIndex = -1;

        private string FeedbackText = "";
        private bool FeedbackSuccess = true;

        private int CardW = 540;
        private int CardH = 420;
        private int CardX;
        private int CardY;

        private Rectangle CloseRect;
        private Rectangle RunBtnRect;
        private readonly List<QuickCheatEntry> QuickCheats = new List<QuickCheatEntry>();
        private readonly List<Rectangle> QuickRects = new List<Rectangle>();
        private int HoverIndex = -1;
        private bool CloseHovered;
        private bool RunHovered;
        private bool? PendingMoveObjects;

        // DF-UI-07: short open/close fade + subtle scale animation (0.22s ease-out open, 0.18s ease-in close).
        private const float OpenDuration = 0.22f;
        private const float CloseDuration = 0.18f;
        private const float MinScale = 0.94f;
        private bool IsOpen;
        private float AnimProgress;
        private float AnimAlpha;

        private class QuickCheatEntry
        {
            public Func<string> Label;
            public Func<string> Subtitle;
            public Func<bool> IsActive;
            public Func<string> Command;
        }

        private TextStyle QuickSubStyle;

        public UICheatMenu(TS1GameScreen game) : base()
        {
            Game = game;
            WhitePx = TextureGenerator.GetPxWhite(GameFacade.GraphicsDevice);

            TitleStyle = TextStyle.DefaultLabel.Clone();
            TitleStyle.Size = 18;
            TitleStyle.Color = UIBlueprintStyle.Ivory;

            SectionStyle = TextStyle.DefaultLabel.Clone();
            SectionStyle.Size = 12;
            SectionStyle.Color = UIBlueprintStyle.Gold;

            ButtonStyle = TextStyle.DefaultLabel.Clone();
            ButtonStyle.Size = 13;
            ButtonStyle.Color = UIBlueprintStyle.NavyText;

            SubStyle = TextStyle.DefaultLabel.Clone();
            SubStyle.Size = 10;
            SubStyle.Color = UIBlueprintStyle.SoftIvory;

            // DF-UI-05: the quick cheat subtitles sit on ivory buttons.
            QuickSubStyle = SubStyle.Clone();
            QuickSubStyle.Color = UIBlueprintStyle.NavySubText;

            FeedbackStyle = TextStyle.DefaultLabel.Clone();
            FeedbackStyle.Size = 12;
            FeedbackStyle.Color = new Color(160, 245, 190);

            InputBgTex = new Texture2D(GameFacade.GraphicsDevice, 1, 1);
            InputBgTex.SetData(new[] { UIBlueprintStyle.Ivory });

            InputBox = new UITextBox();
            InputBox.CurrentText = "";
            InputBox.FlashOnEmpty = true;
            InputBox.MaxLines = 1;
            InputBox.SetBackgroundTexture(InputBgTex, 0, 0, 0, 0);
            InputBox.TextStyle = InputBox.TextStyle.Clone();
            InputBox.TextStyle.Color = UIBlueprintStyle.NavyText;
            InputBox.TextStyle.Size = 14;
            Add(InputBox);

            BuildQuickCheats();

            PanelMouse = ListenForMouse(Rectangle.Empty, OnMouseEvent);
            Visible = false;
            InputBox.Visible = false;
            RecalculateLayout();
        }

        private void BuildQuickCheats()
        {
            string Loc(string en, string pt) => ContentStrings.LocalizeUI(en, pt);

            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("+§1,000 (rosebud)", "+§1.000 (rosebud)"),
                Subtitle = () => "rosebud / klapaucius",
                IsActive = () => false,
                Command = () => "rosebud"
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("+§50,000", "+§50.000"),
                Subtitle = () => "giveMoney 50000",
                IsActive = () => false,
                Command = () => "giveMoney 50000"
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("+§1,000,000 (motherlode)", "+§1.000.000 (motherlode)"),
                Subtitle = () => "motherlode",
                IsActive = () => false,
                Command = () => "motherlode"
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () =>
                {
                    bool actual = Game?.vm?.Context?.Cheats?.MoveObjects == true;
                    bool effective = PendingMoveObjects ?? actual;
                    string state = effective ? Loc("ON", "LIG") : Loc("OFF", "DESL");
                    if (PendingMoveObjects.HasValue && PendingMoveObjects.Value != actual)
                    {
                        return Loc("Move Objects: ", "Mover Objetos: ") + state + Loc(" (pending)", " (pend.)");
                    }
                    return Loc("Move Objects: ", "Mover Objetos: ") + state;
                },
                Subtitle = () => "move_objects on/off",
                IsActive = () => PendingMoveObjects ?? (Game?.vm?.Context?.Cheats?.MoveObjects == true),
                Command = () =>
                {
                    bool current = PendingMoveObjects ?? (Game?.vm?.Context?.Cheats?.MoveObjects == true);
                    return current ? "move_objects off" : "move_objects on";
                }
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("Free Will: ", "Livre-Arbítrio: ") + (VM.FreeWill ? Loc("ON", "LIG") : Loc("OFF", "DESL")),
                Subtitle = () => "autonomy on/off",
                IsActive = () => VM.FreeWill,
                Command = () => VM.FreeWill ? "autonomy off" : "autonomy on"
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("Fill Sim Motives", "Encher Motivos do Sim"),
                Subtitle = () => "max_motives",
                IsActive = () => false,
                Command = () => "max_motives"
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () =>
                {
                    int nextHr = ((Game?.vm?.Context?.Clock?.Hours ?? 8) + 1) % 24;
                    return string.Format(Loc("Advance Clock (+1h -> {0:00}h)", "Avançar Relógio (+1h -> {0:00}h)"), nextHr);
                },
                Subtitle = () => "set_hour <0-23>",
                IsActive = () => false,
                Command = () => "set_hour " + (((Game?.vm?.Context?.Clock?.Hours ?? 8) + 1) % 24)
            });
            QuickCheats.Add(new QuickCheatEntry
            {
                Label = () => Loc("Water & Terrain Tools", "Ferramentas Água / Terreno"),
                Subtitle = () => "water_tool",
                IsActive = () => false,
                Command = () => "water_tool"
            });
        }

        public void Open()
        {
            IsOpen = true;
            Visible = true;
            InputBox.Visible = true;
            RecalculateLayout();
            ApplyAnimation(AnimProgress);
            GameFacade.Screens?.inputManager?.SetFocus(InputBox);
        }

        public void Close()
        {
            IsOpen = false;
            PanelMouse.Region = Rectangle.Empty;
            if (GameFacade.Screens?.inputManager?.GetFocus() == InputBox)
            {
                GameFacade.Screens.inputManager.SetFocus(null);
            }
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        private void ApplyAnimation(float linear)
        {
            AnimProgress = Math.Max(0f, Math.Min(1f, linear));
            AnimAlpha = IsOpen
                ? 1f - (1f - AnimProgress) * (1f - AnimProgress)
                : AnimProgress * AnimProgress;
            float s = MinScale + (1f - MinScale) * AnimAlpha;
            float cx = CardX + CardW * 0.5f;
            float cy = CardY + CardH * 0.5f;
            ScaleX = s;
            ScaleY = s;
            X = cx * (1f - s);
            Y = cy * (1f - s);
            Opacity = AnimAlpha;
            InputBox.Opacity = AnimAlpha;
            InputBox.Visible = Visible && AnimAlpha > 0.05f;
        }

        private void RecalculateLayout()
        {
            var sw = Game?.ScreenWidth ?? 1280;
            var sh = Game?.ScreenHeight ?? 720;

            // DF-UI-05: wide enough for the longest quick cheat labels ("Avançar Relógio (+1h -> 09h)", "Ferramentas Água / Terreno").
            CardW = Math.Min(640, Math.Max(360, sw - 36));
            CardH = Math.Min(442, Math.Max(340, sh - 48));
            CardX = (sw - CardW) / 2;
            CardY = (sh - CardH) / 2;

            CloseRect = new Rectangle(CardX + CardW - 38, CardY + 8, 28, 28);

            int inputY = CardY + 62;
            int runW = 92;
            int inputW = Math.Max(140, CardW - 36 - runW - 8);
            InputBox.Position = new Vector2(CardX + 18, inputY);
            InputBox.SetSize(inputW, 30);

            RunBtnRect = new Rectangle(CardX + 18 + inputW + 8, inputY, runW, 30);

            QuickRects.Clear();
            int cols = CardW >= 460 ? 2 : 1;
            int gapX = 10;
            int gapY = 8;
            int startY = CardY + 160;
            int cellW = (CardW - 36 - gapX * (cols - 1)) / cols;
            int cellH = 48;

            for (int i = 0; i < QuickCheats.Count; i++)
            {
                int r = i / cols;
                int c = i % cols;
                QuickRects.Add(new Rectangle(
                    CardX + 18 + c * (cellW + gapX),
                    startY + r * (cellH + gapY),
                    cellW,
                    cellH));
            }

            PanelMouse.Region = IsOpen ? new Rectangle(0, 0, sw, sh) : Rectangle.Empty;
        }

        public override void GameResized()
        {
            base.GameResized();
            RecalculateLayout();
            ApplyAnimation(AnimProgress);
        }

        private void RunCommand(string command, bool recordHistory)
        {
            if (recordHistory && !string.IsNullOrWhiteSpace(command))
            {
                if (History.Count == 0 || History[History.Count - 1] != command)
                {
                    History.Add(command);
                }
                HistoryIndex = -1;
            }

            var res = UICheatTextbox.ExecuteCommand(Game, Game?.vm, command);
            FeedbackSuccess = res.Success;
            FeedbackText = res.Message ?? "";

            if (res.Success && Game?.vm != null && !string.IsNullOrWhiteSpace(command))
            {
                var trimmed = command.Trim();
                if (trimmed.StartsWith("move_objects", StringComparison.OrdinalIgnoreCase)
                    || trimmed.StartsWith("moveobjects", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    var arg = parts.Length > 1 ? parts[1].ToLowerInvariant() : null;
                    bool actual = Game.vm.Context.Cheats.MoveObjects;
                    bool target = arg == "on" || arg == "1" || arg == "true" || arg == "sim"
                        ? true
                        : (arg == "off" || arg == "0" || arg == "false" || arg == "nao" || arg == "não"
                            ? false
                            : !(PendingMoveObjects ?? actual));
                    if (Game.vm.SpeedMultiplier <= 0 && target != actual)
                    {
                        PendingMoveObjects = target;
                        FeedbackText += ContentStrings.LocalizeUI(" (applies on unpause)", " (aplica ao despausar)");
                    }
                    else
                    {
                        PendingMoveObjects = null;
                    }
                }
            }
        }

        private void OnMouseEvent(UIMouseEventType type, UpdateState state)
        {
            if (!IsOpen) return;
            var p = state.MouseState.Position;

            CloseHovered = CloseRect.Contains(p);
            RunHovered = RunBtnRect.Contains(p);
            HoverIndex = -1;
            for (int i = 0; i < QuickRects.Count; i++)
            {
                if (QuickRects[i].Contains(p))
                {
                    HoverIndex = i;
                    break;
                }
            }

            if (type != UIMouseEventType.MouseDown) return;

            var cardRect = new Rectangle(CardX, CardY, CardW, CardH);
            if (!cardRect.Contains(p) || CloseHovered)
            {
                Close();
                return;
            }

            if (RunHovered)
            {
                RunCommand(InputBox.CurrentText, true);
                return;
            }

            if (HoverIndex >= 0 && HoverIndex < QuickCheats.Count)
            {
                var cmd = QuickCheats[HoverIndex].Command();
                InputBox.CurrentText = cmd;
                RunCommand(cmd, true);
            }
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);

            if (PendingMoveObjects.HasValue && Game?.vm != null && Game.vm.Context.Cheats.MoveObjects == PendingMoveObjects.Value)
            {
                PendingMoveObjects = null;
            }

            var pressedKeys = state.KeyboardState.GetPressedKeys();
            if ((pressedKeys.Contains(Keys.LeftControl) || pressedKeys.Contains(Keys.RightControl))
                && (pressedKeys.Contains(Keys.LeftShift) || pressedKeys.Contains(Keys.RightShift))
                && state.NewKeys.Contains(Keys.C))
            {
                Toggle();
                return;
            }

            if (!Visible) return;

            float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            if (IsOpen && AnimProgress < 1f)
            {
                ApplyAnimation(AnimProgress + dt / OpenDuration);
            }
            else if (!IsOpen)
            {
                ApplyAnimation(AnimProgress - dt / CloseDuration);
                if (AnimProgress <= 0f)
                {
                    Visible = false;
                    InputBox.Visible = false;
                }
                return;
            }

            if (state.NewKeys.Contains(Keys.Escape))
            {
                Close();
                return;
            }

            if (state.NewKeys.Contains(Keys.Enter))
            {
                RunCommand(InputBox.CurrentText, true);
                return;
            }

            if (state.NewKeys.Contains(Keys.Up) && History.Count > 0)
            {
                if (HistoryIndex < 0) HistoryIndex = History.Count - 1;
                else HistoryIndex = Math.Max(0, HistoryIndex - 1);
                InputBox.CurrentText = History[HistoryIndex];
            }
            else if (state.NewKeys.Contains(Keys.Down) && History.Count > 0 && HistoryIndex >= 0)
            {
                HistoryIndex++;
                if (HistoryIndex >= History.Count)
                {
                    HistoryIndex = -1;
                    InputBox.CurrentText = "";
                }
                else
                {
                    InputBox.CurrentText = History[HistoryIndex];
                }
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = AnimAlpha;
            if (!Visible || a <= 0.001f) return;

            var sw = Game?.ScreenWidth ?? 1280;
            var sh = Game?.ScreenHeight ?? 720;

            // Backdrop (overscanned so subtle card scale keeps full viewport coverage)
            DrawLocalTexture(batch, WhitePx, null, new Vector2(-sw, -sh), new Vector2(sw * 3, sh * 3), new Color(6, 14, 24, 155) * a);

            // DF-UI-05: navy and gold card (approved preview of 2026-11-25).
            UIBlueprintStyle.DrawPanel(this, batch, new Rectangle(CardX, CardY, CardW, CardH), a);
            DrawLocalString(batch, ContentStrings.LocalizeUI("Cheats Menu (Ctrl+Shift+C)", "Menu de Cheats (Ctrl+Shift+C)"),
                new Vector2(CardX + 16, CardY + 10), TitleStyle);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardX + 16, CardY + 40, CardW - 66, 2), UIBlueprintStyle.Gold * a);

            // Close button: round ivory with a gold ring
            UIBlueprintStyle.FillRingedRounded(this, batch, CloseRect, CloseRect.Width / 2, 3, CloseHovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory, a);
            var xSize = ButtonStyle.MeasureString("X");
            DrawLocalString(batch, "X", new Vector2(CloseRect.X + (CloseRect.Width - xSize.X) / 2f, CloseRect.Y + (CloseRect.Height - xSize.Y) / 2f), ButtonStyle);

            // Classic console label (no arrow glyphs: the UI font has none)
            DrawLocalString(batch, ContentStrings.LocalizeUI("Classic Console (supports rosebud;!;!;! and the Up/Down keys for history)", "Console Clássico (aceita rosebud;!;!;! e as setas do teclado para o histórico)"),
                new Vector2(CardX + 18, CardY + 46), SubStyle);

            // Input: ivory field with a gold ring; Run: ivory pill with a gold ring
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle((int)InputBox.X - 3, (int)InputBox.Y - 3, (int)InputBox.Width + 6, (int)InputBox.Height + 6), 6, UIBlueprintStyle.Gold * a);
            UIBlueprintStyle.FillRingedRounded(this, batch, RunBtnRect, RunBtnRect.Height / 2, 3, RunHovered ? UIBlueprintStyle.IvoryHover : UIBlueprintStyle.Ivory, a);
            var runLabel = ContentStrings.LocalizeUI("Execute", "Executar");
            var runSize = ButtonStyle.MeasureString(runLabel);
            DrawLocalString(batch, runLabel, new Vector2(RunBtnRect.X + (RunBtnRect.Width - runSize.X) / 2f, RunBtnRect.Y + (RunBtnRect.Height - runSize.Y) / 2f), ButtonStyle);

            // Feedback bar (up to 2 wrapped lines)
            int feedbackMaxW = CardW - 36;
            if (!string.IsNullOrEmpty(FeedbackText))
            {
                FeedbackStyle.Color = FeedbackSuccess ? new Color(156, 245, 190) : new Color(255, 150, 150);
                WrapToTwoLines(FeedbackText, FeedbackStyle, feedbackMaxW, out string line1, out string line2);
                DrawLocalString(batch, line1, new Vector2(CardX + 18, CardY + 96), FeedbackStyle);
                if (!string.IsNullOrEmpty(line2))
                {
                    DrawLocalString(batch, line2, new Vector2(CardX + 18, CardY + 112), FeedbackStyle);
                }
            }
            else
            {
                string tip = ContentStrings.LocalizeUI("Tip: Type 'help' or click a quick cheat below.", "Dica: Digite 'ajuda' ou clique em um cheat rápido abaixo.");
                WrapToTwoLines(tip, SubStyle, feedbackMaxW, out string line1, out string line2);
                DrawLocalString(batch, line1, new Vector2(CardX + 18, CardY + 98), SubStyle);
                if (!string.IsNullOrEmpty(line2))
                {
                    DrawLocalString(batch, line2, new Vector2(CardX + 18, CardY + 112), SubStyle);
                }
            }

            // Quick cheats header (gold) and rule
            DrawLocalString(batch, ContentStrings.LocalizeUI("Quick Cheats (1-click)", "Cheats Rápidos (1 clique)"), new Vector2(CardX + 18, CardY + 136), SectionStyle);
            UIBlueprintStyle.FillRect(this, batch, new Rectangle(CardX + 18, CardY + 153, CardW - 36, 1), UIBlueprintStyle.Gold * (0.7f * a));

            // Quick cheat buttons: matte ivory with navy text; an active one is flat gold, a hovered one has a gold ring.
            for (int i = 0; i < QuickCheats.Count && i < QuickRects.Count; i++)
            {
                var r = QuickRects[i];
                var q = QuickCheats[i];
                bool active = q.IsActive();
                bool hover = i == HoverIndex;

                if (active) UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Gold * a);
                else if (hover) UIBlueprintStyle.FillRingedRounded(this, batch, r, 10, 2, UIBlueprintStyle.IvoryHover, a);
                else UIBlueprintStyle.FillRounded(this, batch, r, 10, UIBlueprintStyle.Ivory * a);

                DrawLocalString(batch, ButtonStyle.TruncateToWidth(q.Label(), r.Width - 16), new Vector2(r.X + 10, r.Y + 6), ButtonStyle);
                DrawLocalString(batch, QuickSubStyle.TruncateToWidth(q.Subtitle(), r.Width - 16), new Vector2(r.X + 10, r.Y + 26), QuickSubStyle);
            }

            base.Draw(batch);
        }

        private static void WrapToTwoLines(string text, TextStyle style, int maxW, out string line1, out string line2)
        {
            line1 = text ?? "";
            line2 = null;
            if (string.IsNullOrEmpty(line1) || maxW <= 20) return;
            if (style.MeasureString(line1).X <= maxW) return;

            var words = line1.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length <= 1)
            {
                line1 = style.TruncateToWidth(line1, maxW);
                return;
            }

            int splitIdx = 0;
            string current = "";
            for (int i = 0; i < words.Length; i++)
            {
                string candidate = i == 0 ? words[i] : current + " " + words[i];
                if (style.MeasureString(candidate).X <= maxW)
                {
                    current = candidate;
                    splitIdx = i + 1;
                }
                else
                {
                    break;
                }
            }

            if (splitIdx == 0)
            {
                line1 = style.TruncateToWidth(words[0], maxW);
                splitIdx = 1;
            }
            else
            {
                line1 = current;
            }

            if (splitIdx < words.Length)
            {
                string rest = string.Join(" ", words, splitIdx, words.Length - splitIdx);
                line2 = style.MeasureString(rest).X <= maxW ? rest : style.TruncateToWidth(rest, maxW);
            }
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

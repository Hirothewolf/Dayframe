using FSO.Client.UI.Framework;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Controls;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;
using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Xna.Framework.Graphics;
using FSO.Content;
using Simitone.Client.UI.Model;
using FSO.Client;
using FSO.Client.GameContent;
using Microsoft.Xna.Framework;
using FSO.SimAntics.NetPlay.Model.Commands;
using FSO.Common.Utils;

namespace Simitone.Client.UI.Panels
{
    public enum SimAbsenceState
    {
        Present,
        AtWork,
        AtSchool
    }

    public class UISwitchAvatarPanel : UIContainer
    {
        private TS1GameScreen Game;
        private Texture2D Bg;
        public event Action OnEnd;
        public List<UIAvatarSelectButton> Buttons { get; } = new List<UIAvatarSelectButton>();

        private static TextStyle BadgeTextStyle;

        /// <summary>School-age rule shared by the switch badge and the job panel: no job (-1) or a known age under 18. An age of 0 means "not read yet".</summary>
        public static bool IsSchoolAge(int jobType, int age) => jobType == -1 || (age > 0 && age < 18);

        public static SimAbsenceState GetAbsenceState(VMAvatar avatar)
        {
            if (avatar == null) return SimAbsenceState.Present;
            if (avatar.GetPersonData(VMPersonDataVariable.TS1AtWorkSchool) != 0)
            {
                bool isSchool = !avatar.IsPet &&
                    IsSchoolAge(avatar.GetPersonData(VMPersonDataVariable.JobType),
                                avatar.GetPersonData(VMPersonDataVariable.PersonsAge));
                return isSchool ? SimAbsenceState.AtSchool : SimAbsenceState.AtWork;
            }
            return SimAbsenceState.Present;
        }

        private static string GetAbsenceLabel(SimAbsenceState state)
        {
            if (state == SimAbsenceState.AtSchool)
            {
                try
                {
                    var s = GameFacade.Strings?.GetString("154", "16");
                    if (!string.IsNullOrWhiteSpace(s) && !s.StartsWith("???")) return s.Trim();
                }
                catch { }
                return ContentStrings.LocalizeUI("School", "Escola");
            }
            return UIJobSubpanel.GetLiveString(136, 0, "Work", "Trabalho");
        }

        /// <summary>
        /// Draws a compact dark-HUD pill badge ("Trabalho" / "Escola" with mini vector briefcase/book icon)
        /// anchored cleanly at the lower edge of the Sim portrait.
        /// </summary>
        public static void DrawAbsenceBadge(UIElement el, UISpriteBatch batch, SimAbsenceState state, Vector2 center, float alpha)
        {
            if (state == SimAbsenceState.Present || alpha <= 0.01f) return;

            if (BadgeTextStyle == null)
            {
                BadgeTextStyle = TextStyle.DefaultLabel.Clone();
                BadgeTextStyle.Size = 9;
            }
            BadgeTextStyle.Color = Color.White * alpha;

            string label = GetAbsenceLabel(state);
            float textW = BadgeTextStyle.MeasureString(label).X;
            int pillW = Math.Max(60, Math.Min(82, (int)Math.Ceiling(textW) + 22));
            const int pillH = 17;
            var rect = new Rectangle(
                (int)Math.Round(center.X - pillW / 2f),
                (int)Math.Round(center.Y - pillH / 2f),
                pillW,
                pillH);

            bool school = state == SimAbsenceState.AtSchool;
            var borderCol = (school ? new Color(95, 230, 165, 235) : new Color(110, 185, 255, 235)) * alpha;
            var fillCol = (school ? new Color(16, 40, 32, 240) : new Color(16, 28, 46, 240)) * alpha;
            var iconCol = (school ? new Color(150, 245, 195, 255) : new Color(165, 215, 255, 255)) * alpha;

            UIBlueprintStyle.FillRounded(el, batch, rect, 8, borderCol);
            UIBlueprintStyle.FillRounded(el, batch, new Rectangle(rect.X + 1, rect.Y + 1, rect.Width - 2, rect.Height - 2), 7, fillCol);

            int ix = rect.X + 6;
            int iy = rect.Y + 4;
            if (school)
            {
                // Mini open book (9x8): two side-by-side pages + spine gap.
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix, iy + 1, 4, 6), iconCol);
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix + 5, iy + 1, 4, 6), iconCol);
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix + 1, iy + 7, 7, 1), iconCol * 0.7f);
            }
            else
            {
                // Mini briefcase (9x8): handle + body + dark clasp.
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix + 3, iy, 3, 2), iconCol);
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix, iy + 2, 9, 6), iconCol);
                UIBlueprintStyle.FillRect(el, batch, new Rectangle(ix + 4, iy + 4, 1, 2), fillCol);
            }

            var textRect = new Rectangle(rect.X + 17, rect.Y, rect.Width - 20, rect.Height);
            el.DrawLocalString(batch, label, Vector2.Zero, BadgeTextStyle, textRect, TextAlignment.Center | TextAlignment.Middle);
        }

        public UISwitchAvatarPanel(TS1GameScreen screen)
        {
            Game = screen;
            Bg = Content.Get().CustomUI.Get("df_pswitch_bg.png").Get(GameFacade.GraphicsDevice);

            var familyMembers = Game.vm.Context.ObjectQueries.Avatars.Where(x => Game.vm.TS1State.CurrentFamily.RuntimeSubset.Contains(x.Object.OBJ.GUID));
            int i = 0;
            foreach (var fam in familyMembers)
            {
                var btn = new UIAvatarSelectButton(UIIconCache.GetObject(fam));
                btn.Avatar = fam as VMAvatar;
                btn.Name = fam.Name;
                if (fam.PersistID > 0) btn.Outlined = true;
                btn.Opacity = 0f;
                var id = fam.ObjectID;
                btn.OnButtonClick += (b) => { Select(id); };
                btn.Y = 54;
                GameFacade.Screens.Tween.To(btn, 0.3f, new Dictionary<string, float>() { { "X", 185 + (i++) * 100 }, { "Opacity", 1f } }, TweenQuad.EaseOut);
                Buttons.Add(btn);
                Add(btn);
            }
        }

        private void Select(short selected)
        {
            Game.vm.SendCommand(new VMNetChangeControlCmd() { TargetID = selected });
            Kill();
        }

        public void Kill()
        {
            foreach (var child in Children)
            {
                GameFacade.Screens.Tween.To(child, 0.3f, new Dictionary<string, float>() { { "Opacity", 0f } }, TweenQuad.EaseOut);
            }
            GameFacade.Screens.Tween.To(this, 0.3f, new Dictionary<string, float>() { { "Opacity", 0f } }, TweenQuad.EaseOut);
            OnEnd?.Invoke();
            GameThread.SetTimeout(() => Parent.Remove(this), 300);
        }

        public override void Draw(UISpriteBatch batch)
        {
            // DF-UI-08 (0048): share an exact integer screen seam between the two halves of pswitch_bg.png so 85% scale shows no vertical line.
            int half = Bg.Width / 2;
            float rightEnd = Math.Max(60f + half + half * 12f, (Game?.UiWidth ?? 1280f) - 60f);
            var p0 = LocalPoint(new Vector2(60f, 0f));
            var pm = LocalPoint(new Vector2(60f + half, 0f));
            var p1 = LocalPoint(new Vector2(rightEnd, Bg.Height));
            int x0 = (int)Math.Round(p0.X);
            int xm = (int)Math.Round(pm.X);
            int x1 = (int)Math.Round(p1.X);
            int y0 = (int)Math.Round(p0.Y);
            int y1 = (int)Math.Round(p1.Y);
            int h = y1 - y0;
            if (h > 0)
            {
                var col = Color.White * Opacity;
                if (xm > x0) batch.Draw(Bg, new Rectangle(x0, y0, xm - x0, h), new Rectangle(0, 0, half, Bg.Height), col);
                if (x1 > xm) batch.Draw(Bg, new Rectangle(xm, y0, x1 - xm, h), new Rectangle(half, 0, Bg.Width - half, Bg.Height), col);
            }
            base.Draw(batch);
        }
    }

    public class UIAvatarSelectButton : UIElasticButton
    {
        public Texture2D Icon;
        public Texture2D Outline;
        public bool Outlined;
        /// <summary>Live family member reference used for absent work/school indicator (null in CAS).</summary>
        public VMAvatar Avatar;
        /// <summary>DF-UI-07: draws the Dayframe navy/gold circular medallion instead of Simitone's cyan circle (used in CAS).</summary>
        public bool BlueprintStyle;
        /// <summary>Visual fade alpha separate from UIButton.Opacity so CAS medallions stay clickable when shown.</summary>
        public float VisualAlpha = 1f;
        public string Name;
        public TextStyle Style;

        public UIAvatarSelectButton(Texture2D icon) : base(Content.Get().CustomUI.Get("df_pswitch_icon_bg.png").Get(GameFacade.GraphicsDevice))
        {
            Icon = icon;
            Outline = Content.Get().CustomUI.Get("df_pswitch_icon_sel.png").Get(GameFacade.GraphicsDevice);
            Style = TextStyle.DefaultLabel.Clone();
            Style.Color = Color.White;
        }

        public override void Draw(UISpriteBatch SBatch)
        {
            if (BlueprintStyle)
            {
                float a = Math.Max(0f, Math.Min(1f, VisualAlpha * Opacity));
                if (a <= 0.005f) return;
                BlendColor = Color.White;
                int d = 74;
                int half = d / 2;
                UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(-half + 2, -half + 4, d, d), half, UIBlueprintStyle.Shadow * a);
                if (Outlined)
                {
                    UIBlueprintStyle.FillRingedRounded(this, SBatch, new Rectangle(-half - 2, -half - 2, d + 4, d + 4), half + 2, 4, UIBlueprintStyle.NavyDeep, a);
                }
                else
                {
                    UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(-half, -half, d, d), half, UIBlueprintStyle.Gold * (0.90f * a));
                    UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(-half + 2, -half + 2, d - 4, d - 4), half - 2, UIBlueprintStyle.NavyDeep * a);
                }
                if (Icon != null) DrawLocalTexture(SBatch, Icon, null, new Vector2(Icon.Width, Icon.Height) / -2, Vector2.One, Color.White * a);
                if (Name != null)
                {
                    Style.Color = UIBlueprintStyle.Ivory;
                    Style.Size = 10;
                    var size = Style.MeasureString(Name);
                    Style.Size = (int)Math.Min(14, Math.Max(9, (96 / Math.Max(1f, size.X)) * 10));
                    var name2 = Style.TruncateToWidth(Name, 96);
                    DrawLocalString(SBatch, name2, new Vector2(0, half + 14), Style, new Rectangle(0, 0, 1, 1), TextAlignment.Center | TextAlignment.Middle);
                }
                return;
            }

            var absence = UISwitchAvatarPanel.GetAbsenceState(Avatar);
            bool isAbsent = absence != SimAbsenceState.Present;
            var circleTint = isAbsent ? new Color(165, 170, 182, 255) : Color.White;
            var portraitTint = isAbsent ? new Color(145, 155, 168, 255) : Color.White;

            DrawLocalTexture(SBatch, Texture, null, new Vector2(Texture.Width, Texture.Height) / -2, Vector2.One, circleTint);
            if (Icon != null) DrawLocalTexture(SBatch, Icon, null, new Vector2(Icon.Width, Icon.Height) / -2, Vector2.One, portraitTint);
            if (Outlined) DrawLocalTexture(SBatch, Outline, null, new Vector2(Outline.Width, Outline.Height) / -2, Vector2.One, Color.White);
            if (isAbsent) UISwitchAvatarPanel.DrawAbsenceBadge(this, SBatch, absence, new Vector2(0, 26), Opacity);

            if (Name != null)
            {
                Style.Color = isAbsent ? new Color(210, 222, 235, 255) : Color.White;
                Style.Size = 10;
                var size = Style.MeasureString(Name);
                Style.Size = (int)Math.Min(15, Math.Max(8, (100 / Math.Max(1f, size.X)) * 10));
                var name2 = Style.TruncateToWidth(Name, 100);
                DrawLocalString(SBatch, name2, new Vector2(0, Texture.Height / 2 + 16), Style, new Rectangle(0, 0, 1, 1), TextAlignment.Center | TextAlignment.Middle);
            }
        }
    }
}

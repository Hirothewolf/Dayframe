using FSO.Client;
using FSO.Content;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Client.UI.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework;
using FSO.Common.Rendering.Framework.Model;
using Simitone.Client.UI.Screens;
using Simitone.Client.UI.Panels;
using FSO.SimAntics;
using Simitone.Client.UI.Model;

namespace Simitone.Client.UI.Controls
{
    public class UILiveButton : UIElasticButton
    {
        public float MotiveLevel; //-1 to 1;
        private TS1GameScreen Game;

        private Texture2D AvatarHead;
        private Texture2D SwitchIcon;
        public bool Switching;
        private VMAvatar Avatar;

        public UILiveButton(TS1GameScreen screen) : base(Content.Get().CustomUI.Get("df_live_sim_bg.png").Get(GameFacade.GraphicsDevice))
        {
            var ui = Content.Get().CustomUI;
            SwitchIcon = ui.Get("df_mode_live.png").Get(GameFacade.GraphicsDevice);
            Game = screen;
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            var sel = Game.SelectedAvatar;
            MotiveLevel = (sel?.GetMotiveData(FSO.SimAntics.Model.VMMotive.Mood) ?? 0) / 100f;

            if (Avatar != sel)
            {
                Avatar = sel;
                AvatarHead = (Avatar == null)?null:UIIconCache.GenHeadTex(Avatar);
            }
        }

        public override void Draw(UISpriteBatch SBatch)
        {
            if (Switching)
            {
                DrawLocalTexture(SBatch, SwitchIcon, new Vector2(SwitchIcon.Width, SwitchIcon.Height) / -2);
            }
            else
            {
                base.Draw(SBatch);
                // DF-UI-08 Fatia 2: flat solid circular mood ring (r=42, 4px) over NavyDeep medallion (zero gradient, no plumbob bars).
                float a = Math.Max(0f, Math.Min(1f, Opacity));
                Color moodCol = MotiveLevel >= 0.2f
                    ? new Color(74, 212, 122)
                    : (MotiveLevel >= -0.25f ? new Color(195, 159, 98) : new Color(224, 96, 86));
                UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(-42, -42, 84, 84), 42, moodCol * a);
                UIBlueprintStyle.FillRounded(this, SBatch, new Rectangle(-38, -38, 76, 76), 38, UIBlueprintStyle.NavyDeep * a);

                var absence = UISwitchAvatarPanel.GetAbsenceState(Avatar);
                bool isAbsent = absence != SimAbsenceState.Present;
                if (AvatarHead != null)
                {
                    var tint = isAbsent ? new Color(150, 160, 174, 255) : Color.White;
                    DrawLocalTexture(SBatch, AvatarHead, null, new Vector2(AvatarHead.Width / -2, AvatarHead.Height / -2), Vector2.One, tint);
                }
                if (isAbsent)
                {
                    UISwitchAvatarPanel.DrawAbsenceBadge(this, SBatch, absence, new Vector2(0, 28), Opacity);
                }
            }
        }
    }
}

using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Simitone.Client.UI.Model
{
    public class UIStyle
    {
        public static UIStyle DARK = new UIStyle();
        
        public static UIStyle Current = DARK;


        //class definition

        // DF-UI-08 (0054): the bottom bar is deep navy #0E1B40 at 84% (premultiplied), no longer flat black.
        public Color Bg = new Color(14, 27, 64) * 0.84f;
        // DF-UI-08 (0057): the bottom bar background (both WhitePx rectangles, the panel divider and the diagonal stripe) is NavyDeep at 65%.
        // Cards, the PiP and dialogs keep Bg (84%).
        public Color BarBg = new Color(14, 27, 64) * 0.65f;
        // DF-UI-08 (0057): the category strip that rises from the bar (and its diagonal stripe) is NavyDeep at 75% (user choice, 2026-12-01).
        public Color StripBg = new Color(14, 27, 64) * 0.75f;
        // DF-UI-08 (0056): body of the detail cards (query, relationship, inventory, job): NavyDeep at ~98% (alpha 250).
        public Color TitleBg = new Color(14, 27, 64) * (250f / 255f);
        // DF-UI-08 (0056): the palette of Dayframe's panels. Pure white text becomes ivory; dark gold draws rules and borders.
        public Color NavyDeep = new Color(14, 27, 64);
        public Color NavyTile = new Color(28, 50, 108);
        public Color Ivory = new Color(246, 240, 226);
        public Color GoldDark = new Color(135, 102, 48);
        public Color SkillNone = new Color(190, 198, 214);

        public Color BtnNormal = Color.White;
        public Color BtnActive = new Color(0, 255, 128, 255);
        public Color BtnDisable = new Color(128, 128, 128, 255);

        public Color ActiveSelection = Color.Yellow;
        // DF-UI-08 (0054): flat gold #C39F62 for active tabs, headings and rules on the bottom bar.
        public Color Accent = new Color(195, 159, 98);

        public Color Text = Color.White;
        public Color SecondaryText = new Color(195, 159, 98, 255);

        public Color DialogBg = Color.Black * 0.8f;
        public Color DialogText = Color.White;
        public Color DialogTitle = Color.Black;

        public Color BtnTxt = new Color(0, 31, 63);
        public Color GreenBtnTxt = new Color(0, 63, 16);
        public Color BtnTxtShadow = Color.White * 0.5f;

        public Color PosMoney = new Color(0, 255, 128, 255);
        public Color NegMoney = new Color(255, 128, 0, 255);

        public Color SkillInactive = new Color(99, 109, 242, 255);
        public Color SkillActive = new Color(195, 159, 98, 255);
        // DF-UI-08 (0056): flat gold #C39F62 (was amber) for skills that are still missing.
        public Color SkillNeeded = new Color(195, 159, 98, 255);

        public Color TransColor = new Color(0, 41, 69, 255);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Controls;
using System.Threading;
using FSO.Client;
using FSO.Common.Rendering.Framework.Model;
using FSO.Content;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Controls;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using FSO.Common.Utils;
using FSO.SimAntics;

namespace Simitone.Client.UI.Screens
{
    public class LoadingScreen : FSO.Client.UI.Framework.GameScreen
    {
        public string[] LoadText = new string[] {
            "", //Started = 0,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Identifying Works...", "Identificando arquivos..."), //ScanningFiles = 1,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Categorising Works...", "Categorizando conteúdo..."), //InitGlobal = 2,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Arranging Wardrobes...", "Organizando guarda-roupas..."), //InitBCF = 3,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Reticulating Splines...", "Reticulando splines..."), //InitAvatars = 4,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Performing Sound Check...", "Verificando áudio..."), //InitAudio = 5,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Arranging Furniture...", "Arrumando móveis..."), //InitObjects = 6,
            FSO.Client.GameContent.ContentStrings.LocalizeUI("Building Concert Hall...", "Construindo vizinhança..."), //InitArch = 7,
            " " //Done = 8,
        };

        public static event Action<Exception> OnLoadFailed;

        public UIElement Bg;
        public UIBlueprintBg Background;
        public UIBlueprintHouse House;
        public UISimitoneLogo Logo;
        public UISimitoneLoadLabel LastLabel;
        public bool LoadingComplete;
        public UITweenInstance LogoTween;

        private float _i;
        public float InterpolatedAnimation
        {
            set
            {
                House.Opacity = value;
                _i = value;
            }

            get
            {
                return _i;
            }
        }

        public LoadingScreen()
        {
            Content.InitBasic(GlobalSettings.Default.StartupPath, GameFacade.GraphicsDevice);

            // DF-UI-05/06/07: Dayframe's own loading screen (TS1GameScreen uses UIBlueprintBg too for the neighbourhood view's side strips). The navy
            // blueprint spreads from black, from the centre outwards, as the game loads, and the progress is a line-art house
            // drawn in gold (no band, no bar).
            Background = new UIBlueprintBg();
            Background.Reveal = 0f;
            Background.Position = (new Vector2(ScreenWidth, ScreenHeight)) / 2;
            Bg = Background;
            Add(Bg);

            House = new UIBlueprintHouse();
            Add(House);
            LayoutHouse();

            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "InterpolatedAnimation", 1f } }, TweenQuad.EaseOut);

            Logo = new UISimitoneLogo();
            Logo.Position = new Vector2(ScreenWidth, ScreenHeight) / 2;
            Add(Logo);
            LogoTween = GameFacade.Screens.Tween.To(Logo, 1f, new Dictionary<string, float>() { { "Y", ScreenHeight / 4f } }, TweenQuad.EaseOut);

            InterpolatedAnimation = InterpolatedAnimation;

            (new Thread(() => {
                try
                {
                    VMContext.InitVMConfig(true);
                    FSO.Content.Content.Init(GlobalSettings.Default.StartupPath, GameFacade.GraphicsDevice);
                    lock (this)
                    {
                        LoadingComplete = true;
                    }
                }
                catch (Exception ex)
                {
                    OnLoadFailed?.Invoke(ex);
                }
            })).Start();
        }

        public void Close()
        {
            GameThread.SetTimeout(() =>
            {
                GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "InterpolatedAnimation", 0f } }, TweenQuad.EaseOut);
                GameFacade.Screens.Tween.To(Logo, 0.5f, new Dictionary<string, float>() { { "Y", -200f } }, TweenQuad.EaseIn);
                GameFacade.Screens.Tween.To(Bg, 0.5f, new Dictionary<string, float>() { { "Opacity", 0f } }, TweenQuad.EaseOut);

                GameThread.SetTimeout(() =>
                {
                    House.Parent?.Remove(House);
                    Logo.Parent?.Remove(Logo);
                    Bg.Parent?.Remove(Bg);
                }, 500);
            }, 750);
        }

        /// <summary>DF-UI-06: the house sits between the plate (centred at a quarter of the height) and the status line.</summary>
        private void LayoutHouse()
        {
            float top = ScreenHeight / 4f + UISimitoneLogo.PlaqueH / 2f + 16f, bottom = ScreenHeight * 0.75f - 28f;
            float size = Math.Min(Math.Min(ScreenWidth * 0.30f, (bottom - top) / UIBlueprintHouse.Aspect), 420f);
            House.Size = Math.Max(120f, size);
            House.Position = new Vector2(ScreenWidth / 2f, (top + bottom) / 2f);
        }

        public override void GameResized()
        {
            base.GameResized();
            GameFacade.Screens.Tween.Stop(LogoTween, true);
            Bg.Position = (new Vector2(ScreenWidth, ScreenHeight)) / 2;
            Logo.Position = new Vector2(ScreenWidth, ScreenHeight/2) / 2;
            LayoutHouse();
            if (LastLabel != null) LastLabel.Position = new Vector2(ScreenWidth / 2, ScreenHeight * 0.75f);

            InterpolatedAnimation = InterpolatedAnimation;
        }

        public ContentLoadingProgress LastProgress = ContentLoadingProgress.Invalid;
        private float StepTime;
        private float ShownProgress;
        private float CompleteTime;
        private bool Entering;

        public override void Update(UpdateState state)
        {
            float dt = state.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            if (LastProgress != Content.LoadProgress)
            {
                LastProgress = Content.LoadProgress;

                if (LastLabel != null)
                {
                    LastLabel.Kill();
                }
                LastLabel = new UISimitoneLoadLabel(LoadText[(int)LastProgress]);
                LastLabel.Position = new Vector2(ScreenWidth/2, ScreenHeight * 0.75f);
                Add(LastLabel);
                StepTime = 0f;
            }
            StepTime += dt;

            bool complete;
            lock (this)
            {
                complete = LoadingComplete;
            }
            // DF-UI-06: the house and the background follow the load. Within a step the drawing keeps moving towards the next
            // step without reaching it, so long steps still show progress; once loading is done the drawing completes quickly
            // and the game starts (at most 0.8 s later).
            float steps = (float)ContentLoadingProgress.Done;
            float step = Math.Max(0, (int)LastProgress);
            float target = complete ? 1f : Math.Min(1f, (step + 0.85f * (1f - (float)Math.Exp(-StepTime / 2.5f))) / steps);
            if (target > ShownProgress) ShownProgress += (target - ShownProgress) * Math.Min(1f, dt * (complete ? 6f : 3.5f));
            if (complete && ShownProgress > 0.995f) ShownProgress = 1f;
            if (complete && !Entering)
            {
                CompleteTime += dt;
                if (ShownProgress >= 1f || CompleteTime > 0.8f)
                {
                    Entering = true;
                    ShownProgress = 1f;
                    GameController.EnterGameMode("", false);
                }
            }
            House.Progress = ShownProgress;
            Background.Reveal = ShownProgress;
            base.Update(state);
        }
    }

    /// <summary>
    /// DF-UI-05/06: the loading plate in the approved navy and gold style (preview of 2026-11-25): a matte ivory plate with a
    /// flat gold frame, the gold line-art house emblem and "Dayframe" in navy. The plate fits the emblem and the title.
    /// </summary>
    public class UISimitoneLogo : UIElement
    {
        public const int PlaqueH = 118;
        private const string BrandText = "Dayframe";

        private readonly Texture2D Emblem;
        private readonly TextStyle TitleStyle;

        public UISimitoneLogo() : base()
        {
            Emblem = Content.Get().CustomUI.Get("load_emblem.png").Get(GameFacade.GraphicsDevice);
            TitleStyle = TextStyle.DefaultLabel.Clone();
            TitleStyle.Size = 44;
            TitleStyle.Color = UIBlueprintStyle.NavyText;
        }

        public override void Draw(UISpriteBatch batch)
        {
            float a = Opacity;
            if (a <= 0.001f) return;

            // Emblem and title side by side, centred on the plate.
            float emblemScale = Emblem == null ? 0 : 78f / Emblem.Height;
            float emblemW = Emblem == null ? 0 : Emblem.Width * emblemScale;
            TitleStyle.Color = UIBlueprintStyle.NavyText * a;
            var measured = TitleStyle.MeasureString(BrandText);
            float gap = Emblem == null ? 0 : 22f;
            float x = -(emblemW + gap + measured.X) / 2f;

            int plateW = (int)Math.Ceiling(emblemW + gap + measured.X + 84f);
            var plate = new Rectangle(-plateW / 2, -PlaqueH / 2, plateW, PlaqueH);
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(plate.X + 4, plate.Y + 6, plate.Width, plate.Height), 8, UIBlueprintStyle.Shadow * a);
            UIBlueprintStyle.FillRounded(this, batch, plate, 8, UIBlueprintStyle.Gold * a);
            UIBlueprintStyle.FillRounded(this, batch, new Rectangle(plate.X + 5, plate.Y + 5, plate.Width - 10, plate.Height - 10), 4, UIBlueprintStyle.Ivory * a);
            if (Emblem != null)
                DrawLocalTexture(batch, Emblem, null, new Vector2(x, -39f), new Vector2(emblemScale, emblemScale), Color.White * a);
            DrawLocalString(batch, BrandText, new Vector2(x + emblemW + gap, -measured.Y / 2f), TitleStyle);
        }
    }

    /// <summary>
    /// DF-UI-05/06: full-screen satin navy with the blueprint grid, drawn around its position (the screen centre). Below a
    /// Reveal of 1 (the game loading) the screen starts black and the navy spreads from the centre outwards, the grid appearing
    /// with it.
    /// </summary>
    public class UIBlueprintBg : UIElement
    {
        public float Reveal = 1f;

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            var screen = GameFacade.Screens.CurrentUIScreen;
            int w = screen.ScreenWidth, h = screen.ScreenHeight;
            var r = new Rectangle(-w / 2, -h / 2, w, h);
            float a = Opacity;
            if (Reveal >= 1f)
            {
                UIBlueprintStyle.FillRect(this, batch, r, UIBlueprintStyle.Navy * a);
                UIBlueprintStyle.DrawGrid(this, batch, r, 40, UIBlueprintStyle.Grid * a);
                return;
            }
            float t = Math.Max(0f, Reveal);
            float e = t * t * (3f - 2f * t);
            float radius = (float)Math.Sqrt((float)w * w + (float)h * h) / 2f * (0.15f + 1.35f * e);
            float wash = Math.Max(0f, Math.Min(1f, (t - 0.75f) / 0.25f));
            UIBlueprintStyle.FillRect(this, batch, r, Color.Lerp(Color.Black, UIBlueprintStyle.Navy, wash) * a);
            UIBlueprintStyle.FillRadial(this, batch, Vector2.Zero, radius, UIBlueprintStyle.Navy * a);
            UIBlueprintStyle.DrawGridReveal(this, batch, r, 40, UIBlueprintStyle.Grid * a, Vector2.Zero, radius * 0.8f, 160f);
        }
    }

    /// <summary>
    /// DF-UI-06: the loading progress. A small gabled house in isometric line art, made for Dayframe: its plan in faint dashes,
    /// drawn over in gold line by line as Progress goes from 0 to 1, with an ivory pen dot at the tip. Size is the drawing's
    /// width in UI units; the drawing is centred on the element's position.
    /// </summary>
    public class UIBlueprintHouse : UIElement
    {
        public float Progress;
        public float Size = 300f;
        /// <summary>Height over width of the drawing.</summary>
        public const float Aspect = 0.999f;

        // x0, y0, x1, y1 per segment, the drawing 1 unit wide and centred on (0, 0), in drawing order: slab, walls, roof,
        // fascia, chimney, door, windows, path to the door.
        private static readonly float[] Segments =
        {
            -0.4878f, 0.1616f, 0.0610f, 0.4784f,
            0.0610f, 0.4784f, 0.4878f, 0.2320f,
            -0.4878f, 0.1827f, 0.0610f, 0.4995f,
            0.0610f, 0.4995f, 0.4878f, 0.2531f,
            -0.4878f, 0.1827f, -0.4878f, 0.1616f,
            0.0610f, 0.4995f, 0.0610f, 0.4784f,
            0.4878f, 0.2531f, 0.4878f, 0.2320f,
            // D14: the slab's back edges from the left and right corners up to the walls, so the foundation is closed.
            -0.4878f, 0.1616f, -0.4268f, 0.1264f,
            0.4878f, 0.2320f, 0.4268f, 0.1968f,
            -0.4268f, 0.1616f, 0.0610f, 0.4432f,
            0.0610f, 0.4432f, 0.4268f, 0.2320f,
            -0.4268f, 0.1616f, -0.4268f, -0.0948f,
            0.0610f, 0.4432f, 0.0610f, 0.1868f,
            0.4268f, 0.2320f, 0.4268f, -0.1060f,
            -0.2805f, -0.4995f, 0.2805f, -0.1757f,
            -0.2805f, -0.4995f, -0.5000f, -0.1371f,
            0.2805f, -0.1757f, 0.0610f, 0.1868f,
            0.2805f, -0.1757f, 0.5000f, -0.0667f,
            -0.5000f, -0.1371f, 0.0610f, 0.1868f,
            -0.5000f, -0.1202f, 0.0610f, 0.2037f,
            0.2805f, -0.1588f, 0.0610f, 0.2037f,
            0.2805f, -0.1588f, 0.5000f, -0.0498f,
            -0.5000f, -0.1202f, -0.5000f, -0.1371f,
            0.0610f, 0.2037f, 0.0610f, 0.1868f,
            0.5000f, -0.0498f, 0.5000f, -0.0667f,
            -0.1890f, -0.2157f, -0.1890f, -0.4045f,
            -0.2561f, -0.2545f, -0.2561f, -0.4432f,
            -0.1280f, -0.3164f, -0.1280f, -0.4397f,
            -0.1951f, -0.4784f, -0.1280f, -0.4397f,
            -0.1280f, -0.4397f, -0.1890f, -0.4045f,
            -0.1890f, -0.4045f, -0.2561f, -0.4432f,
            -0.2561f, -0.4432f, -0.1951f, -0.4784f,
            -0.2561f, -0.2545f, -0.1890f, -0.2157f,
            -0.1890f, -0.2157f, -0.1280f, -0.3164f,
            -0.0915f, 0.3552f, -0.0915f, 0.1510f,
            -0.0915f, 0.1510f, -0.0061f, 0.2003f,
            -0.0061f, 0.2003f, -0.0061f, 0.4045f,
            -0.3720f, 0.0947f, -0.3720f, -0.0039f,
            -0.3720f, -0.0039f, -0.2744f, 0.0525f,
            -0.2744f, 0.0525f, -0.2744f, 0.1510f,
            -0.2744f, 0.1510f, -0.3720f, 0.0947f,
            -0.3232f, 0.1229f, -0.3232f, 0.0243f,
            -0.3720f, 0.0454f, -0.2744f, 0.1017f,
            -0.2317f, 0.1757f, -0.2317f, 0.0771f,
            -0.2317f, 0.0771f, -0.1341f, 0.1334f,
            -0.1341f, 0.1334f, -0.1341f, 0.2320f,
            -0.1341f, 0.2320f, -0.2317f, 0.1757f,
            -0.1829f, 0.2038f, -0.1829f, 0.1053f,
            -0.2317f, 0.1264f, -0.1341f, 0.1827f,
            0.2988f, 0.2074f, 0.2988f, 0.1088f,
            0.2988f, 0.1088f, 0.1890f, 0.1721f,
            0.1890f, 0.1721f, 0.1890f, 0.2707f,
            0.1890f, 0.2707f, 0.2988f, 0.2074f,
            0.2439f, 0.2390f, 0.2439f, 0.1405f,
            0.2988f, 0.1581f, 0.1890f, 0.2214f,
            0.2744f, -0.0672f, 0.2744f, -0.1236f,
            0.2744f, -0.1236f, 0.2134f, -0.0884f,
            0.2134f, -0.0884f, 0.2134f, -0.0320f,
            0.2134f, -0.0320f, 0.2744f, -0.0672f,
            -0.0915f, 0.3552f, -0.1220f, 0.3728f,
            -0.0061f, 0.4045f, -0.0366f, 0.4221f
        };
        private static float[] Lengths;
        private static float Total;
        private static readonly Color Plan = new Color(150, 182, 238) * 0.36f;

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            float a = Opacity;
            if (a <= 0.001f) return;
            if (Lengths == null)
            {
                var lengths = new float[Segments.Length / 4];
                float total = 0f;
                for (int i = 0; i < lengths.Length; i++)
                {
                    lengths[i] = Vector2.Distance(new Vector2(Segments[i * 4], Segments[i * 4 + 1]), new Vector2(Segments[i * 4 + 2], Segments[i * 4 + 3]));
                    total += lengths[i];
                }
                Total = total;
                Lengths = lengths;
            }

            bool complete = Progress >= 1f;
            float drawn = Math.Max(0f, Math.Min(1f, Progress)) * Total;
            Vector2? tip = null;
            for (int i = 0; i < Lengths.Length; i++)
            {
                var p0 = new Vector2(Segments[i * 4], Segments[i * 4 + 1]) * Size;
                var p1 = new Vector2(Segments[i * 4 + 2], Segments[i * 4 + 3]) * Size;
                float len = Lengths[i];
                if (complete || drawn >= len)
                {
                    UIBlueprintStyle.DrawLine(this, batch, p0, p1, 2.4f, UIBlueprintStyle.Gold * a);
                }
                else
                {
                    var from = p0;
                    if (drawn > 0f)
                    {
                        from = Vector2.Lerp(p0, p1, drawn / len);
                        UIBlueprintStyle.DrawLine(this, batch, p0, from, 2.4f, UIBlueprintStyle.Gold * a);
                        tip = from;
                    }
                    UIBlueprintStyle.DrawDashedLine(this, batch, from, p1, 1.3f, 6f, 5f, Plan * a);
                }
                drawn -= len;
            }
            if (tip != null)
                UIBlueprintStyle.FillRounded(this, batch, new Rectangle((int)Math.Round(tip.Value.X) - 4, (int)Math.Round(tip.Value.Y) - 4, 8, 8), 4, UIBlueprintStyle.Ivory * a);
        }
    }

    public class UISimitoneLoadLabel : UIContainer
    {
        public UILabel Label;

        private float _Alpha;
        public float Alpha
        {
            get
            {
                return _Alpha;
            }
            set
            {
                Label.CaptionStyle.Color = UIBlueprintStyle.Ivory * value;
                _Alpha = value;
            }
        }

        public UISimitoneLoadLabel(string text)
        {
            Label = new UILabel();
            Label.CaptionStyle = Label.CaptionStyle.Clone();
            Label.CaptionStyle.Size = 37;
            Label.CaptionStyle.Color = UIBlueprintStyle.Ivory;
            Label.Caption = text;
            Label.Alignment = TextAlignment.Center | TextAlignment.Middle;
            Label.Size = new Vector2(1, 1);
            // DF-UI-07: slide loading status horizontally from the side with smooth opacity fade instead of Simitone's bottom-up rise.
            Label.X = 120f;
            Label.Y = 0f;
            Add(Label);
            Alpha = Alpha;
            GameFacade.Screens.Tween.To(Label, 0.4f, new Dictionary<string, float>() { { "X", 0f } }, TweenQuad.EaseOut);
            GameFacade.Screens.Tween.To(this, 0.4f, new Dictionary<string, float>() { { "Alpha", 1f } }, TweenQuad.EaseOut);
        }

        public void Kill()
        {
            GameFacade.Screens.Tween.To(Label, 0.4f, new Dictionary<string, float>() { { "X", -120f } }, TweenQuad.EaseIn);
            GameFacade.Screens.Tween.To(this, 0.4f, new Dictionary<string, float>() { { "Alpha", 0f } }, TweenQuad.EaseIn);
            GameThread.SetTimeout(() => { Parent?.Remove(this); }, 400);
        }
    }
}

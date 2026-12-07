using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.IO;
using FSO.Content.Framework;
using FSO.Content.Model;
using FSO.Files.Formats.IFF.Chunks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using FSO.HIT;
using FSO.Client;
using FSO.Content;
using FSO.Common.Utils;
using Simitone.Client.UI.Controls;
using Simitone.Client.Utils;
using FSO.Common;
using System.IO;
using FSO.Files.RC;

namespace Simitone.Client.UI.Panels
{
    public class UINeighborhoodSelectionPanel : UIContainer
    {

        public static NeighborhoodViewConfig[] Neighborhoods = new NeighborhoodViewConfig[]
        {
            new NeighborhoodViewConfig()
            {
                Graphic = "Nbhd\\NScreen.BMP",
                Scale = 1f,
                FullImageAnimations = new NeighborhoodImageAnim[] {new NeighborhoodImageAnim("Nbhd\\DiffN1-N2_8.bmp", "Nbhd\\DiffN1-N3_8.bmp", "Nbhd\\DiffN1-N4_8.bmp") }
            },
            new NeighborhoodViewConfig()
            {
                Graphic = "Downtown\\DScreen.bmp",
                Music = "station_dtnhood",
                Scale = 1f,
                FullImageAnimations = new NeighborhoodImageAnim[] {new NeighborhoodImageAnim("Downtown\\dscreen00.bmp", "Downtown\\dscreen01.bmp", "Downtown\\dscreen02.bmp", "Downtown\\dscreen03.bmp", "Downtown\\dscreen04.bmp") }
            },
            new NeighborhoodViewConfig()
            {
                Graphic = "VIsland\\visland.bmp",
                Music = "station_vacation",
                Scale = 1f,
                FullImageAnimations = new NeighborhoodImageAnim[] {
                    new NeighborhoodImageAnim("VIsland\\visland_waves001.bmp", "VIsland\\visland_waves002.bmp", "VIsland\\visland_waves003.bmp", "VIsland\\visland_waves004.bmp", "VIsland\\visland_waves005.bmp"),
                    new NeighborhoodImageAnim("VIsland\\visland_port.bmp"),
                    new NeighborhoodImageAnim("VIsland\\visland_trees.bmp"),
                } //TODO: nessie
            },
            new NeighborhoodViewConfig()
            {
                Graphic = "Community\\NScreen_unleashed.bmp",
                Scale = 2f,
                Pulsate = false,
                FullImageAnimations = new NeighborhoodImageAnim[] {new NeighborhoodImageAnim("Community\\NScreen_unleashed_waves001.bmp", "Community\\NScreen_unleashed_waves002.bmp", "Community\\NScreen_unleashed_waves003.bmp", "Community\\NScreen_unleashed_waves004.bmp", "Community\\NScreen_unleashed_waves005.bmp", "Community\\NScreen_unleashed_waves006.bmp") },
                BGSound = "river_loop"
            },
            new NeighborhoodViewConfig()
            {
                Graphic = "Studiotown\\DScreen.bmp",
                Music = "station_superstar",
                Scale = 1f,
                FullImageAnimations = new NeighborhoodImageAnim[] {new NeighborhoodImageAnim("Studiotown\\DScreen_top_layer.bmp") } //TODO: cars
            },
            new NeighborhoodViewConfig(),
            new NeighborhoodViewConfig()
            {
                Graphic = "Magicland\\DScreen.bmp",
                Pulsate = false,
                Music = "music_magictown",
                BGSound = "mt_river_loop",
                Scale = 1f,
                FullImageAnimations = new NeighborhoodImageAnim[] {new NeighborhoodImageAnim(new Vector2(0, 62), "Magicland\\DScreen_waves1.bmp", "Magicland\\DScreen_waves2.bmp", "Magicland\\DScreen_waves3.bmp", "Magicland\\DScreen_waves4.bmp", "Magicland\\DScreen_waves5.bmp", "Magicland\\DScreen_waves6.bmp") } //todo: blimp
            },
        };

        public TS1Provider Provider;
        public event Action<int> OnHouseSelect;
        public HITSound BgSound;
        public Dictionary<int, Vector2> HousePositions;

        private Vector2 _cp = new Vector2(800, 600) / 2;
        public float CenterPositionX
        {
            get
            {
                return _cp.X;
            }
            set
            {
                _cp.X = value;
            }
        }

        public float CenterPositionY
        {
            get
            {
                return _cp.Y;
            }
            set
            {
                _cp.Y = value;
                UpdatePosition();
            }
        }

        private float _z = 1f;
        public float Zoom
        {
            get
            {
                return _z;
            }
            set
            {
                _z = value;
            }
        }

        public UINeighborhoodSelectionPanel(ushort mode)
        {
            Provider = Content.Get().TS1Global;
            PopulateScreen(mode);
            GameResized();
        }

        public void UpdatePosition()
        {
            base.GameResized();
            var scale = GlobalSettings.Default.GraphicsHeight / 600.0f;
            ScaleX = ScaleY = scale * Zoom;

            X = (GlobalSettings.Default.GraphicsWidth) / 2 - _cp.X * ScaleX;
            Y = (GlobalSettings.Default.GraphicsHeight) / 2 - _cp.Y * ScaleY;
        }

        public override void GameResized()
        {
            UpdatePosition();
        }

        private Texture2D texture;
        private int Mode;
        public ushort CurrentMode => (ushort)Mode;

        public void PopulateScreen(ushort mode)
        {
            CloseHouseSelectImmediate();
            if (mode == 0 || mode > Neighborhoods.Length || string.IsNullOrEmpty(Neighborhoods[mode - 1].Graphic))
                throw new ArgumentOutOfRangeException(nameof(mode), mode, "No neighborhood view is defined for this region.");
            var locations = Content.Get().Neighborhood.LotLocations.Get<STR>(mode);
            if (locations == null)
                throw new InvalidDataException("No lot-location table is available for region " + mode + ".");

            var childClone = new List<UIElement>(Children);
            var config = Neighborhoods[mode - 1];
            foreach (var child in childClone) Remove(child);

            var shad = new UIImage(Content.Get().CustomUI.Get("df_ngbh_outline.png").Get(GameFacade.GraphicsDevice))
                .With9Slice(24, 24, 24, 24);
            shad.SetSize(800 + 48, 600 + 48);
            shad.Position = new Vector2(-24);
            Add(shad);

            var bg = new UIImage(((ITextureRef)Provider.Get(config.Graphic)).Get(GameFacade.GraphicsDevice));
            Add(bg);
            bg.ListenForMouse((evt, state) =>
            {
                if (evt == UIMouseEventType.MouseDown) ResetZoom();
            });

            HousePositions = new Dictionary<int, Vector2>();
            var buttons = new List<UINeighborhoodHouseButton>();

            for (int i = 0; i < locations.Length; i++)
            {
                // FORK-01j: only "<lot>, <x>, <y>" rows of the canonical table are lots; blank, header or comment rows are skipped.
                var loc = locations.GetString(i, STRLangCode.EnglishUS)?.Split(',');
                if (loc == null || loc.Length < 3
                    || !int.TryParse(loc[0], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var num) || num <= 0
                    || !int.TryParse(loc[1], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var posX)
                    || !int.TryParse(loc[2], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var posY))
                    continue;
                if (num == 99) continue;
                var button = new UINeighborhoodHouseButton(num, SelectHouse, config.Scale);
                button.Position = new Vector2(posX, posY);
                button.ClipToMap();
                HousePositions[num] = button.Position;
                buttons.Add(button);
            }

            var ordered = buttons.OrderBy(x => x.Y);
            foreach (var btn in ordered) Add(btn);

            foreach (var layer in config.FullImageAnimations)
            {
                var lelem = new UINeighborhoodAnimationLayer(layer, config.Pulsate, config.FrameDuration);
                lelem.Position = layer.Position;
                Add(lelem);
            }

            BgSound?.RemoveOwner(-25);
            if (config.Music != null) FSO.HIT.HITVM.Get().PlaySoundEvent(config.Music);
            if (config.BGSound != null)
            {
                BgSound = HITVM.Get().PlaySoundEvent(config.BGSound);
                BgSound?.AddOwner(-25);
            }
            Mode = mode;
            Zoom = Zoom;
            CenterPositionX = CenterPositionX;
            CenterPositionY = CenterPositionY;
            //SimitoneNeighOBJExporter.SaveOBJ(Path.Combine(FSOEnvironment.UserDir, "NeighModel" + mode + "/"), locations);
        }

        /// <summary>DF-UI-07: immediately dismisses any open lot card and resets map zoom (used while covered by a transition).</summary>
        public void CloseHouseSelectImmediate()
        {
            if (LastHS != null)
            {
                var hs = LastHS;
                LastHS = null;
                hs.Parent?.Remove(hs);
            }
            Zoom = 1f;
            CenterPositionX = 400;
            CenterPositionY = 300;
        }

        public void ResetZoom()
        {
            if (LastHS == null) return;
            LastHS.Kill();
            LastHS = null;
            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "Zoom", 1f }, { "CenterPositionX", 400 }, { "CenterPositionY", 300 } }, TweenQuad.EaseOut);
        }

        public UIHouseSelectPanel LastHS;

        /// <summary>
        /// Dayframe (SPEC-TRAVEL-01 T6): set for the map a phone lot selection opens. On the vacation map, a lot that any
        /// family occupies is refused with a notice and the map stays open, as in the original.
        /// </summary>
        public bool RefuseOccupiedVacationLots;

        /// <summary>
        /// Dayframe (SPEC-TRAVEL-01 M2): set when the in-lot transport opens the selector. In the Magic Town map (mode 7) the
        /// residential lots 90-92 are refused with a notice and the map stays open.
        /// </summary>
        public bool RefuseResidentialMagicTownLots;

        public void SelectHouse(int house)
        {
            if (RefuseResidentialMagicTownLots && Mode == 7 && house >= 90 && house <= 92)
            {
                // SPEC-TRAVEL-01 M2: the original's Magic Town picker shows UIText STR# 261 index 0 (title) and 1 (message).
                UIScreen.GlobalShowDialog(new UIMobileAlert(new UIAlertOptions
                {
                    Title = FSO.Client.GameFacade.Strings.GetString("261", "0"),
                    Message = FSO.Client.GameFacade.Strings.GetString("261", "1")
                }), true);
                return;
            }
            if (RefuseOccupiedVacationLots && Mode == 3 && Content.Get().Neighborhood.GetFamilyForHouse((short)house) != null)
            {
                // SPEC-TRAVEL-01 T6: the original's vacation picker shows a picture dialog (picture 0x1383, not reproduced) with
                // UIText STR# 132 index 20 (title) and 21 (message).
                UIScreen.GlobalShowDialog(new UIMobileAlert(new UIAlertOptions
                {
                    Title = FSO.Client.GameFacade.Strings.GetString("132", "20"),
                    Message = FSO.Client.GameFacade.Strings.GetString("132", "21")
                }), true);
                return;
            }
            if (LastHS != null && LastHS.HouseID == house)
            {
                ResetZoom();
            }
            else
            {
                LastHS?.Kill();
                LastHS = new UIHouseSelectPanel(house);
                GameFacade.Screens.CurrentUIScreen.Add(LastHS);
                GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() {
                    { "Zoom", (Mode==4)?3f:1.5f },
                    { "CenterPositionX", HousePositions[house].X - ((Mode==4)?90f:180f) },
                    { "CenterPositionY", HousePositions[house].Y } }, TweenQuad.EaseOut);

                LastHS.OnSelected += (h) =>
                {
                    OnHouseSelect?.Invoke(h);
                    //HITVM.Get().PlaySoundEvent("bkground_fade");
                };
            }
        }

        public override void Removed()
        {
            base.Removed();
            BgSound?.RemoveOwner(-25);
        }

        public override void Draw(UISpriteBatch batch)
        {
            base.Draw(batch);
            //DrawLocalTexture(batch, texture, new Vector2());
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
        }
    }

    public class UINeighborhoodAnimationLayer : UIElement
    {

        public Texture2D[] Frames;
        public int FrameNum;
        public int SubFrame;
        public int FrameTime;
        private int TotalFrames;
        public NeighborhoodImageAnim Anim;

        public UINeighborhoodAnimationLayer(NeighborhoodImageAnim anim, bool pulsate, int frameTime)
        {
            var provider = Content.Get().TS1Global;
            Frames = anim.Frames.Select(x => ((ITextureRef)provider.Get(x)).Get(GameFacade.GraphicsDevice)).ToArray();
            SubFrame = frameTime;
            FrameTime = frameTime;
            FrameTime *= GlobalSettings.Default.TargetRefreshRate;
            FrameTime /= 60;
            TotalFrames = pulsate ? (Frames.Length * 2 - 2) : Frames.Length;
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            if (--SubFrame <= 0)
            {
                SubFrame = FrameTime;
                FrameNum++;
                if (TotalFrames != 0) FrameNum %= TotalFrames;
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            var realFrame = (FrameNum >= Frames.Length) ? ((Frames.Length - 2) - (FrameNum - Frames.Length)) : FrameNum;
            var fm2 = (TotalFrames != 0) ? ((FrameNum + 1) % TotalFrames) : 0;
            var realFrame2 = (fm2 >= Frames.Length) ? ((Frames.Length - 2) - (fm2 - Frames.Length)) : fm2;
            DrawLocalTexture(batch, Frames[Math.Max(0, realFrame)], Vector2.Zero);
            DrawLocalTexture(batch, Frames[Math.Max(0, realFrame2)], null, Vector2.Zero, Vector2.One, Color.White * (1 - ((float)SubFrame / FrameTime)));
        }
    }

    public class NeighborhoodViewConfig
    {
        public string Graphic;
        public float Scale;
        public NeighborhoodImageAnim[] FullImageAnimations = new NeighborhoodImageAnim[0];
        public int FrameDuration = 15;
        public bool Pulsate = true;
        public string Music = "bkground_nhood1";
        public string BGSound;
    }

    public class NeighborhoodImageAnim
    {
        public string[] Frames;
        public Vector2 Position;

        public NeighborhoodImageAnim(params string[] frames)
        {
            Frames = frames;
        }

        public NeighborhoodImageAnim(Vector2 position, params string[] frames) : this(frames)
        {
            Position = position;
        }
    }

    public class UINeighborhoodHouseButton : UIElement
    {
        private Texture2D HouseTex;
        private Texture2D HouseOpenTex;
        private float HouseScale;
        private bool Hovered;
        private THMB Offsets;
        private UIMouseEventRef ClickRef;
        private Rectangle FullHit;
        public float AlphaTime { get; set; }

        public UINeighborhoodHouseButton(int houseNumber, Action<int> selectionCallback, float scale)
        {
            if (houseNumber == 71) { }
            AlphaTime = 0;
            var house = Content.Get().Neighborhood.GetHouse(houseNumber);
            HouseTex = house.Get<BMP>(513)?.GetTexture(GameFacade.GraphicsDevice);
            if (HouseTex != null) {
                HouseOpenTex = house.Get<BMP>(512).GetTexture(GameFacade.GraphicsDevice);
                Offsets = house.Get<THMB>(512); //get offsets before scaling
            } else
            {
                HouseTex = house.Get<PNG>(513).GetTexture(GameFacade.GraphicsDevice);
                HouseOpenTex = house.Get<PNG>(512).GetTexture(GameFacade.GraphicsDevice);
                Offsets = new THMB() { Width = HouseTex.Width / 2, Height = HouseTex.Height / 2 };
            }

            HouseScale = scale;

            var w = (int)(HouseTex.Width / HouseScale);
            var h = (int)(HouseTex.Height / HouseScale);
            FullHit = new Rectangle(w / -2, w / -4, w, h/2);
            ClickRef =
                ListenForMouse(FullHit, (evt, state) =>
                {
                    switch (evt)
                    {
                        case UIMouseEventType.MouseUp:
                            HITVM.Get().PlaySoundEvent(FSO.Client.UI.Model.UISounds.NeighborhoodClick);
                            selectionCallback(houseNumber); break;
                        case UIMouseEventType.MouseOver:
                            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "AlphaTime", 1f } });
                            HITVM.Get().PlaySoundEvent(FSO.Client.UI.Model.UISounds.NeighborhoodRollover);
                            Hovered = true; break;
                        case UIMouseEventType.MouseOut:
                            GameFacade.Screens.Tween.To(this, 0.5f, new Dictionary<string, float>() { { "AlphaTime", 0f } });
                            Hovered = false; break;
                    }
                });
        }

        public void ClipToMap()
        {
            ClickRef.Region = Rectangle.Intersect(FullHit, new Rectangle((int)Math.Floor(-X), (int)Math.Floor(-Y), 800, 600));
        }

        public override void Draw(UISpriteBatch batch)
        {
            var yOff = new Vector2(Offsets.XOff, -Offsets.BaseYOff) / HouseScale;
            var yOff2 = yOff;
            yOff2.Y -= Offsets.AddYOff / (HouseScale);
            if (AlphaTime > 0)
            {
                DrawInMap(batch, HouseOpenTex, new Vector2(-Offsets.Width, -Offsets.Height) / HouseScale + yOff2, Color.White);
            }
            DrawInMap(batch, HouseTex, new Vector2(-Offsets.Width, -Offsets.Height) / HouseScale + yOff, Color.White * (1 - AlphaTime));
        }

        /// <summary>
        /// Dayframe (DF-UI-06): draws only the part of a lot image inside the 800x600 neighbourhood map. The map is narrower than
        /// the screen, so a lot at its edge was drawn over the side strips; in the original the map fills the screen and the
        /// screen edge cuts such a lot.
        /// </summary>
        private void DrawInMap(UISpriteBatch batch, Texture2D tex, Vector2 pos, Color color)
        {
            if (tex == null) return;
            float s = 1f / HouseScale;
            // The map, in this button's coordinates (the button sits on the panel, whose map starts at 0,0).
            float left = Math.Max(pos.X, -X), top = Math.Max(pos.Y, -Y);
            float right = Math.Min(pos.X + tex.Width * s, 800 - X), bottom = Math.Min(pos.Y + tex.Height * s, 600 - Y);
            if (right <= left || bottom <= top) return;
            var src = new Rectangle((int)Math.Floor((left - pos.X) / s), (int)Math.Floor((top - pos.Y) / s),
                (int)Math.Ceiling((right - left) / s), (int)Math.Ceiling((bottom - top) / s));
            src.Width = Math.Min(src.Width, tex.Width - src.X);
            src.Height = Math.Min(src.Height, tex.Height - src.Y);
            if (src.Width <= 0 || src.Height <= 0) return;
            DrawLocalTexture(batch, tex, src, pos + new Vector2(src.X, src.Y) * s, new Vector2(s, s), color);
        }

        public override void Removed()
        {
            HouseTex?.Dispose();
            HouseOpenTex?.Dispose();
        }
    }
}

using FSO.Client;
using FSO.Client.UI.Framework;
using FSO.Common.Rendering.Framework.Model;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Simitone.Client.UI.Controls;
using System;
using System.IO;
using System.Linq;

namespace Simitone.Client.UI.Panels
{
    /// <summary>
    /// DF-UI-06/07: unified Dayframe blueprint opacity dissolve played across all navigation and travel transitions
    /// (map changes, neighbourhood switches, lot entry/exit, CAS entry/exit, travel map selection and Sim travel between lots).
    /// Covers the screen smoothly with satin navy, 40 px blueprint grid and the destination's centred ivory/gold emblem,
    /// swaps the scene cleanly underneath while 100% opaque, and dissolves smoothly out.
    /// </summary>
    public class UITravelTransition : UIContainer
    {
        /// <summary>False in automated runs: the action then runs at once, as before the transition existed.</summary>
        public static bool Enabled = true;
        /// <summary>True from the call until the curtain has finished dissolving out.</summary>
        public static bool Active => Current != null;
        private static UITravelTransition Current;

        private const float DissolveInTime = 0.26f;
        private const float DissolveOutTime = 0.26f;

        private enum Stage { In, Covered, Acting, Hold, Out }

        private readonly float InTime;
        private readonly float OutTime;
        private readonly Action TransAction;
        private readonly Func<bool> UntilReady;
        private readonly Action OnTimeout;
        private readonly float HoldTime;
        private readonly float MaxWaitTime;
        private readonly Texture2D Icon;
        private Stage State = Stage.In;
        private float StageTime;
        private int Draws;

        /// <summary>
        /// DF-UI-07: Dayframe blueprint opacity dissolve with a destination emblem.
        /// Runs the action at once when transitions are off or one is already playing.
        /// </summary>
        public static void RunDiagonal(string iconName, Action action, float hold = 0.25f)
        {
            RunUntil(iconName, action, null, null, hold, 0f);
        }

        /// <summary>Dayframe blueprint dissolve picking the emblem for a map region (Downtown, Vacation, Studio, Magic, Main).</summary>
        public static void Run(ushort region, Action action, float hold = 0.25f)
        {
            RunDiagonal(IconForRegion(region), action, hold);
        }

        /// <summary>
        /// DF-UI-07: Sim travel between lots, unified into the Dayframe blueprint dissolve using the destination region's emblem.
        /// </summary>
        public static void RunSimTravel(ushort region, Action action, float hold = 0.30f)
        {
            RunDiagonal(IconForRegion(region), action, hold);
        }

        /// <summary>
        /// DF-UI-07: starts the opaque blueprint dissolve immediately, runs <paramref name="action"/> once covered,
        /// and holds the cover until <paramref name="untilReady"/> returns true (or <paramref name="maxWait"/> elapses,
        /// running <paramref name="onTimeout"/> while still covered before dissolving out).
        /// </summary>
        public static void RunUntil(string iconName, Action action, Func<bool> untilReady, Action onTimeout = null, float hold = 0.25f, float maxWait = 4.0f)
        {
            if (Current != null && Current.State != Stage.Acting && !UIScreen.Current.GetChildren().Contains(Current)) Current = null;
            if (!Enabled || Current != null || GameFacade.GraphicsDevice == null)
            {
                action();
                return;
            }
            Current = new UITravelTransition(iconName, action, untilReady, onTimeout, hold, maxWait);
            UIScreen.GlobalShowDialog(Current, true);
        }

        public static string IconForRegion(ushort region)
        {
            switch (region)
            {
                case 2: return "df_trans_downt.png";
                case 3: return "df_trans_vacat.png";
                case 5: return "df_trans_studio.png";
                case 7: return "df_trans_magic.png";
                default: return "df_trans_lot_enter.png";
            }
        }

        /// <summary>The region (map) a lot is listed on, from the neighbourhood's lot-location tables; the main map when none lists it.</summary>
        public static ushort RegionOfLot(int lot)
        {
            var locations = Content.Get().Neighborhood.LotLocations;
            if (locations == null) return 4;
            foreach (ushort mode in new ushort[] { 2, 3, 5, 7, 4, 1 })
            {
                var table = locations.Get<STR>(mode);
                if (table == null) continue;
                for (int i = 0; i < table.Length; i++)
                {
                    var entry = table.GetString(i);
                    var comma = entry.IndexOf(',');
                    if (comma > 0 && int.TryParse(entry.Substring(0, comma).Trim(), out var number) && number == lot) return mode;
                }
            }
            return 4;
        }

        private UITravelTransition(string iconName, Action action, Func<bool> untilReady, Action onTimeout, float hold, float maxWait)
        {
            InTime = DissolveInTime;
            OutTime = DissolveOutTime;
            TransAction = action;
            UntilReady = untilReady;
            OnTimeout = onTimeout;
            HoldTime = hold;
            MaxWaitTime = maxWait;
            Icon = LoadIcon(iconName);
            ListenForMouse(new Rectangle(-4096, -4096, 16384, 16384), (type, state) => { });
        }

        private static Texture2D LoadIcon(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            try
            {
                return Content.Get().CustomUI.Get(name)?.Get(GameFacade.GraphicsDevice);
            }
            catch (Exception error) when (error is IOException || error is InvalidDataException || error is ArgumentException || error is NotSupportedException)
            {
                Console.Error.WriteLine($"Dayframe: transition icon {name} not loaded: {error.Message}");
                return null;
            }
        }

        public override void Update(UpdateState state)
        {
            base.Update(state);
            KeepOnTop();
            float dt = state?.Time == null ? 1f / 60f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);
            StageTime += dt;
            switch (State)
            {
                case Stage.In:
                    if (StageTime >= InTime) Enter(Stage.Covered);
                    break;
                case Stage.Covered:
                    // The covering frame has been presented: run the action on the next update, with this dialog lifted so
                    // whatever the action adds goes underneath it.
                    if (Draws >= 2)
                    {
                        Enter(Stage.Acting);
                        GameThread.NextUpdate(_ => Act());
                    }
                    break;
                case Stage.Hold:
                    if (UntilReady != null)
                    {
                        bool ready = UntilReady();
                        bool timedOut = MaxWaitTime > 0f && StageTime >= MaxWaitTime;
                        if (timedOut && !ready)
                        {
                            OnTimeout?.Invoke();
                            Enter(Stage.Out);
                        }
                        else if (ready && StageTime >= HoldTime && Draws >= 2)
                        {
                            Enter(Stage.Out);
                        }
                    }
                    else if (StageTime >= HoldTime && Draws >= 2)
                    {
                        Enter(Stage.Out);
                    }
                    break;
                case Stage.Out:
                    if (StageTime >= OutTime)
                    {
                        UIScreen.RemoveDialog(this);
                        Current = null;
                    }
                    break;
            }
        }

        /// <summary>The destination may add its interface a few frames after the action (the lot controls): stay above it.</summary>
        private void KeepOnTop()
        {
            var parent = Parent as UIContainer;
            if (parent != null && parent.GetChildren().LastOrDefault() != this) parent.SendToFront(this);
        }

        private void Enter(Stage stage)
        {
            State = stage;
            StageTime = 0f;
            Draws = 0;
        }

        private void Act()
        {
            UIScreen.RemoveDialog(this);
            try
            {
                TransAction();
            }
            finally
            {
                Parent = null;
                UIScreen.GlobalShowDialog(this, true);
                Enter(Stage.Hold);
                // DF-UI-07: actions that defer screen replacement via GameThread.NextUpdate (e.g. GameController.EnterGameMode
                // when leaving CAS) discard the old screen on the next tick; reattach this curtain to the new screen so Stage.Hold
                // and Stage.Out complete smoothly and Current is cleared.
                GameThread.NextUpdate(_ =>
                {
                    if (Current != this) return;
                    var screen = UIScreen.Current;
                    if (screen != null && !screen.GetChildren().Contains(this))
                    {
                        Parent = null;
                        Draws = 0;
                        UIScreen.GlobalShowDialog(this, true);
                    }
                });
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            if (!Visible) return;
            Draws++;
            int w = UIScreen.Current.ScreenWidth, h = UIScreen.Current.ScreenHeight;

            float a = 1f;
            float iconAlpha = 1f;
            float iconScale = 1f;
            if (State == Stage.In)
            {
                float t = Math.Min(1f, StageTime / InTime);
                a = t * t * (3f - 2f * t);
                iconAlpha = a;
                iconScale = 0.94f + 0.06f * a;
            }
            else if (State == Stage.Out)
            {
                float u = Math.Min(1f, StageTime / OutTime);
                a = 1f - u * u * (3f - 2f * u);
                iconAlpha = a;
                iconScale = 0.96f + 0.04f * a;
            }

            if (a <= 0.005f) return;

            var full = new Rectangle(0, 0, w, h);
            UIBlueprintStyle.FillRect(this, batch, full, UIBlueprintStyle.Navy * a);
            UIBlueprintStyle.DrawGrid(this, batch, full, 40, UIBlueprintStyle.Grid * a);

            if (Icon != null && iconAlpha > 0.005f)
            {
                float targetSize = Math.Min(210f, Math.Min(w, h) * 0.28f) * iconScale;
                float s = targetSize / Math.Max(Icon.Width, Icon.Height);
                float dw = Icon.Width * s;
                float dh = Icon.Height * s;
                var pos = new Vector2((w - dw) * 0.5f, (h - dh) * 0.5f);
                DrawLocalTexture(batch, Icon, null, pos + new Vector2(0f, 5f), new Vector2(s, s), Color.Black * (0.28f * iconAlpha));
                DrawLocalTexture(batch, Icon, null, pos, new Vector2(s, s), Color.White * iconAlpha);
            }
        }
    }
}

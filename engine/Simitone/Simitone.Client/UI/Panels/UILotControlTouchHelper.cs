using FSO.Client.UI.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using FSO.Common.Rendering.Framework.Model;
using Microsoft.Xna.Framework;
using FSO.Client;
using FSO.Common;
using FSO.HIT;
using FSO.Client.UI.Model;
using Simitone.Client.UI.Screens;
using FSO.LotView.RC;
using FSO.Common.Utils;

namespace Simitone.Client.UI.Panels
{
    public class UILotControlTouchHelper : UIElement
    {
        private UILotControl Master;
        public HashSet<int> MiceDown = new HashSet<int>();
        private int UpdatesSinceDraw;
        private Vector2 ScrollVelocity;
        private Vector2 LastValidScrollVelocity;
        private float MiceDownElapsedSec;
        private Point TapPoint;
        private const float TAP_HOLD_SECONDS = 0.27f; // Real elapsed hold threshold immune to fixed-timestep catch-up.
        private const int TAP_POINT_DIST = 30;
        private List<Vector2> ScrollVelocityHistory = new List<Vector2>();

        private int Mode = 0; //-1: none, 0: touch, 1: scroll, 2: zoomscroll, 3: touched
        public bool IsDragging => Mode == 1 || Mode == 2 || ScrollVelocity.LengthSquared() > 0.01f;
        //you can't revert back to touch after activating it
        private Vector2 BaseVector;
        private float StartScale;
        private float RotateAngle;
        //for 3D rotate
        private float? LastAngleX;

        private UIRotationAnimation RotationAnim;

        /// <summary>
        /// SPEC-BETA2 (FIX-B): set while a suppressed pan drag has actually displaced the view; consumed by
        /// the suppression true->false edge in Update to request exactly one static-surface rebuild on release.
        /// </summary>
        private bool PannedSinceSuppress;

        private float[] SnapZooms =
        {
            0.25f,
            0.5f,
            1f
        };

        public UILotControlTouchHelper(UILotControl master)
        {
            Master = master;
        }

        private Point ComputeShowPiePoint()
        {
            if (Math.Abs(Master.World.BackbufferScale - 1f) < 0.0001f) return TapPoint;
            var screenMiddle = new Point(
                (int)(GameFacade.Screens.CurrentUIScreen.ScreenWidth * FSOEnvironment.DPIScaleFactor / 2f),
                (int)(GameFacade.Screens.CurrentUIScreen.ScreenHeight * FSOEnvironment.DPIScaleFactor / 2f));
            return ((TapPoint - screenMiddle).ToVector2() / Master.World.BackbufferScale).ToPoint() + screenMiddle;
        }

        private int LastMouseWheel;
        private bool ScrollWheelInvalid;
        private int ZoomFreezeTime;
        public bool _3D;
        public override void Update(UpdateState state)
        {
            var _3d = _3D;
            base.Update(state);
            bool rotated = false;
            float dt = state?.Time == null ? 1f / 30f : (float)Math.Min(0.1, state.Time.ElapsedGameTime.TotalSeconds);

            if (!FSOEnvironment.SoftwareKeyboard)
            {
                if (!state.WindowFocused) ScrollWheelInvalid = true;
                else if (ScrollWheelInvalid)
                {
                    LastMouseWheel = state.MouseState.ScrollWheelValue;
                    ScrollWheelInvalid = false;
                }
                if (state.WindowFocused && state.MouseState.ScrollWheelValue != LastMouseWheel)
                {
                    var diff = state.MouseState.ScrollWheelValue - LastMouseWheel;
                    LastMouseWheel = state.MouseState.ScrollWheelValue;
                    if (_3d)
                    {
                        Master.AdjustZoom3D(diff / 1600f);
                        ZoomFreezeTime = 10;
                    }
                    else
                    {
                        // Dayframe: unified discrete 2D zoom path shared with UIDesktopUCP +/- buttons and keyboard shortcuts.
                        Master.StepZoom(diff > 0 ? 1 : -1);
                        ZoomFreezeTime = 0;
                    }
                }
            }

            MiceDown = new HashSet<int>(MiceDown.Intersect(state.MouseStates.Select(x => x.ID)));

            // SPEC-BETA2 (FIX-B): pan-gesture static rebuild suppression, evaluated at exactly ONE point per
            // update from live gesture state so the flag can never get stuck: it is armed only while the
            // previous frame ended in an active one-finger scroll drag (Mode == 1 with exactly one pointer
            // down). Every other condition — release, cancel, a second finger landing (pinch), tap/hold
            // modes, or focus loss draining MiceDown — clears it here, and the true->false edge requests
            // exactly one static rebuild via WorldState.RequestStaticRebuildOnRelease (only if the drag
            // displaced the view). The world dying with the flag set is harmless: the state dies with it.
            var panWorld = Master?.World;
            if (panWorld != null)
            {
                var panActive = Mode == 1 && MiceDown.Count == 1;
                if (panWorld.State.SuppressStaticRebuild != panActive)
                {
                    if (panActive)
                    {
                        panWorld.State.SuppressStaticRebuild = true;
                    }
                    else
                    {
                        panWorld.State.SuppressStaticRebuild = false;
                        if (PannedSinceSuppress) panWorld.State.RequestStaticRebuildOnRelease();
                        PannedSinceSuppress = false;
                    }
                }
            }

            int transitionTo = -2;
            if (MiceDown.Count == 0)
            {
                if (Mode != -1) transitionTo = -1;
            } else if (MiceDown.Count == 1)
            {
                if (Mode == -1) transitionTo = 0;
                if (Mode == 2) transitionTo = 1;
            } else if (MiceDown.Count >= 2)
            {
                //cannot possibly be a touch
                if (Mode < 2) transitionTo = 2;
                if (Mode == -1) Mode = 0;
            }

            switch (Mode)
            {
                case -1:
                    if (transitionTo == 0)
                    {
                        var mouse = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.First());
                        if (mouse != null)
                        {
                            TapPoint = new Point(mouse.MouseState.X, mouse.MouseState.Y);
                            MiceDownElapsedSec = 0f;
                            Mode = 0;
                        }
                    }
                    break;
                case 0:
                case 1:
                    if (transitionTo == 2)
                    {
                        //register the first distance between the two taps
                        var m1 = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.ElementAt(0));
                        var m2 = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.ElementAt(1));
                        BaseVector = (new Point(m2.MouseState.X, m2.MouseState.Y) - new Point(m1.MouseState.X, m1.MouseState.Y)).ToVector2();
                        StartScale = Master.TargetZoom;
                        if (_3d) LastAngleX = null;

                        //scroll anchor should change to center of two touches without drastically changing scroll
                        TapPoint = (new Point(m2.MouseState.X / 2, m2.MouseState.Y / 2) + new Point(m1.MouseState.X / 2, m1.MouseState.Y / 2));

                        Mode = 2;
                    }
                    else
                    {
                        if (Mode == 0)
                        {
                            ScrollVelocity = new Vector2();
                            if (transitionTo == -1)
                            {
                                Mode = -1;
                                Master.ShowPieMenu(ComputeShowPiePoint(), state);
                            }
                            else
                            {
                                var mouse = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.First());
                                float tapDist = TAP_POINT_DIST * FSOEnvironment.DPIScaleFactor;
                                if ((TapPoint - new Point(mouse.MouseState.X, mouse.MouseState.Y)).ToVector2().Length() > tapDist)
                                {
                                    Mode = 1; //become a scroll
                                }
                                else if ((MiceDownElapsedSec += dt) > TAP_HOLD_SECONDS)
                                {
                                    Mode = 3;
                                    Master.ShowPieMenu(ComputeShowPiePoint(), state);
                                }
                            }
                        }
                        if (Mode == 1)
                        {
                            if (transitionTo == -1)
                            {
                                //release our scroll velocity
                                Mode = -1;
                            } else
                            {
                                var mouse = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.First());
                                var newTap = new Point(mouse.MouseState.X, mouse.MouseState.Y);
                                ScrollVelocity = (newTap - TapPoint).ToVector2();
                                TapPoint = newTap;
                                // SPEC-BETA2 (FIX-B): this drag frame displaced the view — remember it so the
                                // suppression true->false edge requests a static rebuild on release.
                                if (ScrollVelocity.LengthSquared() > 0f) PannedSinceSuppress = true;
                            }
                        }
                    }
                    break;
                case 2:
                    if (transitionTo != -2)
                    {
                        //release rotation gesture. todo.
                    }
                    if (transitionTo == 1)
                    {
                        //go back to being a normal scroll
                        //again, anchor should change to single point without drastic scroll change
                        var mouse = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.First());
                        TapPoint = new Point(mouse.MouseState.X, mouse.MouseState.Y);
                        Mode = 1;
                    } else if (transitionTo == -1)
                    {
                        Mode = -1;
                    } else if (transitionTo == -2)
                    {
                        var m1 = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.ElementAt(0));
                        var m2 = state.MouseStates.FirstOrDefault(x => x.ID == MiceDown.ElementAt(1));
                        var vector = (new Point(m2.MouseState.X, m2.MouseState.Y) - new Point(m1.MouseState.X, m1.MouseState.Y)).ToVector2();
                        var newTap = (new Point(m2.MouseState.X / 2, m2.MouseState.Y / 2) + new Point(m1.MouseState.X / 2, m1.MouseState.Y / 2));
                        ScrollVelocity = (newTap - TapPoint).ToVector2();
                        TapPoint = newTap;

                        var zoom = (vector.Length() / BaseVector.Length()) * StartScale;
                        if (!_3d) zoom = Math.Max(0.25f, Math.Min(zoom, 1f)); // Dayframe: pinch had no limit in 2D
                        if (!float.IsNaN(zoom))Master.TargetZoom = zoom;

                        //clockwise if dot product b against a rotated 90 degrees clockwise is positive
                        var a = BaseVector;
                        var b = vector;
                        a.Normalize(); b.Normalize();
                        var clockwise = ((-a.Y) * b.X + a.X * b.Y) > 0;
                        var angle = (float)Math.Acos(Vector2.Dot(a, b));
                        RotateAngle = (clockwise) ? angle : -angle;

                        if (_3d)
                        {
                            var rcState = Master.Rotate;
                            if (LastAngleX != null)
                            {
                                float rot = rcState.RotationX - (float)DirectionUtils.Difference(RotateAngle, LastAngleX.Value);
                                if (!float.IsNaN(rot))
                                    rcState.RotationX = rot;
                            }
                            LastAngleX = RotateAngle;
                            rcState.RotationY += ScrollVelocity.Y / 200;
                            ScrollVelocity = Vector2.Zero;
                        } else { 
                            if (Math.Abs(RotateAngle) > Math.PI / 8) Master.TargetZoom = StartScale;
                        }
                    }
                    break;
                case 3:
                    if (transitionTo == -1) Mode = -1;
                    break;
            }
            if (Mode != 2 && RotateAngle != 0 && !_3d)
            {
                if (Math.Abs(RotateAngle) > Math.PI / 4)
                {
                    //confirmed
                    var screen = ((TS1GameScreen)GameFacade.Screens.CurrentUIScreen);
                    if (RotateAngle > 0)
                    {
                        screen.Rotation = (screen.Rotation + 1) % 4;
                    } else
                    {
                        screen.Rotation = (screen.Rotation + 3) % 4;
                    }

                    HITVM.Get().PlaySoundEvent(UISounds.ObjectRotate);
                    rotated = true;
                }
                RotateAngle = 0;
            }
            ScrollVelocityHistory.Insert(0, ScrollVelocity);
            if (ScrollVelocityHistory.Count > 5) ScrollVelocityHistory.RemoveAt(ScrollVelocityHistory.Count - 1);
            if (transitionTo == -1)
            {
                if (ScrollVelocityHistory.Count > 1)
                {
                    int total = 0;
                    ScrollVelocity = new Vector2();
                    for (int i=1; i<ScrollVelocityHistory.Count; i++)
                    {
                        total++;
                        ScrollVelocity += ScrollVelocityHistory[i];
                    }
                    ScrollVelocity /= total;
                }
                ScrollVelocityHistory.Clear();
            }

            if (Mode == -1)
            {
                ScrollVelocity *= 0.95f * Math.Min(ScrollVelocity.Length(), 1);
                if (Master.TargetZoom < 1.25f && ZoomFreezeTime == 0 && !_3d) {
                    int snapIdx = Master.GetDiscreteZoomIndex();
                    float snapZoom = UILotControl.DiscreteZoomLevels[snapIdx];
                    float dist = Math.Abs(Master.TargetZoom - snapZoom);
                    if (dist > 0)
                    {
                        var move = snapZoom - Master.TargetZoom;
                        if (move != 0) {
                            if (move > 0) Master.TargetZoom += 0.01f;
                            else Master.TargetZoom -= 0.01f;
                        }
                        if (move * (snapZoom - Master.TargetZoom) <= 0)
                        {
                            Master.SetDiscreteZoom(snapIdx);
                        }
                    }
                }
                if (ZoomFreezeTime > 0) ZoomFreezeTime--;
            }
            if (ScrollVelocity.Length() > 0.001f) Master.World.Scroll(-ScrollVelocity / (Master.TargetZoom * 128), false);

            UpdatesSinceDraw++;

            if (Math.Abs(RotateAngle) > Math.PI / 8 && !_3d) //>20 degrees starts a rotation gesture. 40 degrees ends it. 
            {
                if (RotationAnim == null)
                {
                    RotationAnim = new UIRotationAnimation();
                    RotationAnim.Position = new Vector2(GameFacade.Screens.CurrentUIScreen.ScreenWidth / 2 - 180, GameFacade.Screens.CurrentUIScreen.ScreenHeight / 2 - 180);
                    Master.Add(RotationAnim);
                }
                RotationAnim.Step = Math.Min(1, (Math.Abs(RotateAngle) / ((float)Math.PI / 8) - 1) * 0.8f);
                RotationAnim.ScaleX = (RotateAngle > 0) ? 1f:-1f;
                RotationAnim.Opacity = RotationAnim.Step;
            } else
            {
                if (RotationAnim != null)
                {
                    RotationAnim.Kill(rotated);
                    RotationAnim = null;
                }
            }
        }

        public override void Draw(UISpriteBatch batch)
        {
            UpdatesSinceDraw = 1;
        }
    }
}

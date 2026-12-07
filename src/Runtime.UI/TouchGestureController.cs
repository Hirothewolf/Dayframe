using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Microsoft.Xna.Framework.Input.Touch;

namespace RuntimeLab.UI;

public readonly record struct SafeAreaInsets(int Left, int Top, int Right, int Bottom)
{
    public static SafeAreaInsets Zero => new(0, 0, 0, 0);

    public Rectangle Apply(int viewportWidth, int viewportHeight)
    {
        var x = Math.Clamp(Left, 0, Math.Max(0, viewportWidth / 4));
        var y = Math.Clamp(Top, 0, Math.Max(0, viewportHeight / 4));
        var r = Math.Clamp(Right, 0, Math.Max(0, viewportWidth / 4));
        var b = Math.Clamp(Bottom, 0, Math.Max(0, viewportHeight / 4));
        return new Rectangle(x, y, Math.Max(1, viewportWidth - x - r), Math.Max(1, viewportHeight - y - b));
    }
}

public readonly record struct TouchPointSample(int Id, Vector2 Position);

/// <summary>
/// DPI-aware touch gesture processor supporting single-tap selection, single-finger drag camera pan,
/// two-finger pinch zoom, and stationary long-press contextual actions without mouse/keyboard.
/// </summary>
public sealed class TouchGestureController(UiThemeTokens theme)
{
    private enum GestureState
    {
        Idle = 0,
        PendingSingleFinger = 1,
        Dragging = 2,
        LongPressTriggered = 3,
        Pinching = 4
    }

    private GestureState state = GestureState.Idle;
    private int primaryId = -1;
    private Vector2 startPosition;
    private Vector2 lastPosition;
    private double downDurationMs;
    private float lastPinchDistance;

    private bool prevMouseLeft;
    private int prevScrollWheel;

    public float DpiScale { get; set; } = 1.0f;

    public void Reset()
    {
        state = GestureState.Idle;
        primaryId = -1;
        downDurationMs = 0;
        lastPinchDistance = 0;
    }

    public void UpdateFromHardware(
        double elapsedMs,
        bool allowMouseFallback,
        Func<Point, bool> tryConsumeHudTap,
        Func<Point, bool> isOverHud,
        IRuntimeUiCommands commands)
    {
        var touches = TouchPanel.GetState();
        if (touches.Count > 0)
        {
            var samples = new List<TouchPointSample>(touches.Count);
            foreach (var t in touches)
            {
                if (t.State is TouchLocationState.Pressed or TouchLocationState.Moved)
                    samples.Add(new TouchPointSample(t.Id, t.Position));
            }
            ProcessSamples(samples, elapsedMs, tryConsumeHudTap, isOverHud, commands);
            return;
        }

        if (!allowMouseFallback)
        {
            ProcessSamples([], elapsedMs, tryConsumeHudTap, isOverHud, commands);
            return;
        }

        var mouse = Mouse.GetState();
        var scrollDelta = mouse.ScrollWheelValue - prevScrollWheel;
        prevScrollWheel = mouse.ScrollWheelValue;
        if (scrollDelta != 0)
        {
            var factor = 1.0f + Math.Clamp(scrollDelta / 1200f, -0.25f, 0.25f);
            commands.ZoomCamera(factor);
        }

        var leftDown = mouse.LeftButton == ButtonState.Pressed;
        if (leftDown)
        {
            ProcessSamples([new TouchPointSample(1, new Vector2(mouse.X, mouse.Y))], elapsedMs, tryConsumeHudTap, isOverHud, commands);
        }
        else if (prevMouseLeft)
        {
            ProcessSamples([], elapsedMs, tryConsumeHudTap, isOverHud, commands);
        }
        prevMouseLeft = leftDown;
    }

    public void ProcessSamples(
        IReadOnlyList<TouchPointSample> activeTouches,
        double elapsedMs,
        Func<Point, bool> tryConsumeHudTap,
        Func<Point, bool> isOverHud,
        IRuntimeUiCommands commands)
    {
        var slopPx = Math.Max(8f, theme.TapSlopDp * Math.Max(1f, DpiScale));

        if (activeTouches.Count == 0)
        {
            if (state == GestureState.PendingSingleFinger)
            {
                var pt = lastPosition.ToPoint();
                if (!tryConsumeHudTap(pt))
                    commands.SelectAt(pt);
            }
            Reset();
            return;
        }

        if (activeTouches.Count >= 2)
        {
            var p0 = activeTouches[0].Position;
            var p1 = activeTouches[1].Position;
            var distance = Vector2.Distance(p0, p1);
            if (state != GestureState.Pinching)
            {
                state = GestureState.Pinching;
                lastPinchDistance = Math.Max(1f, distance);
                lastPosition = (p0 + p1) * 0.5f;
                return;
            }

            if (lastPinchDistance > 1f && distance > 1f)
            {
                var ratio = distance / lastPinchDistance;
                if (Math.Abs(ratio - 1.0f) >= 0.01f)
                {
                    commands.ZoomCamera(ratio);
                    lastPinchDistance = distance;
                }
            }
            var midpoint = (p0 + p1) * 0.5f;
            var panDelta = midpoint - lastPosition;
            if (panDelta.LengthSquared() > 1f)
            {
                commands.PanCamera(panDelta);
                lastPosition = midpoint;
            }
            return;
        }

        // Exactly 1 active touch
        var touch = activeTouches[0];
        if (state == GestureState.Idle || state == GestureState.Pinching || touch.Id != primaryId)
        {
            primaryId = touch.Id;
            startPosition = touch.Position;
            lastPosition = touch.Position;
            downDurationMs = 0;
            state = GestureState.PendingSingleFinger;
            return;
        }

        var currentPos = touch.Position;
        var totalMove = Vector2.Distance(currentPos, startPosition);
        var frameDelta = currentPos - lastPosition;
        lastPosition = currentPos;

        if (state == GestureState.PendingSingleFinger)
        {
            if (totalMove > slopPx)
            {
                if (!isOverHud(startPosition.ToPoint()))
                {
                    state = GestureState.Dragging;
                    commands.DismissContextActions();
                    commands.PanCamera(currentPos - startPosition);
                }
            }
            else
            {
                downDurationMs += elapsedMs;
                if (downDurationMs >= theme.LongPressDurationMs && !isOverHud(startPosition.ToPoint()))
                {
                    state = GestureState.LongPressTriggered;
                    commands.OpenContextActionsAt(currentPos.ToPoint());
                }
            }
        }
        else if (state == GestureState.Dragging)
        {
            if (frameDelta.LengthSquared() > 0.25f)
                commands.PanCamera(frameDelta);
        }
    }
}

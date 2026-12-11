using Android.Content;
using Android.Text;
using Android.Views.InputMethods;
using Android.Widget;
using FSO.Client.UI.Framework;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// SPEC-BETA2: hidden, focusable text field that acts as the native IME's commit target. MonoGame's Android
/// view exposes no text-input event, so the soft keyboard has nowhere to deliver commits; this 1x1 transparent
/// field receives them and queues every character (backspace included, as '\b') for the game loop to drain
/// into the engine's per-frame text channel. Commits arrive on the UI thread and the drain runs on the game
/// thread, so the queue is lock-protected.
/// </summary>
internal sealed class AndroidImeBridge : EditText
{
    private readonly object gate = new();
    private readonly List<char> pending = new();
    private bool resetting;

    public AndroidImeBridge(Context context) : base(context)
    {
        SetBackgroundColor(Android.Graphics.Color.Transparent);
        SetTextColor(Android.Graphics.Color.Transparent);
        SetPadding(0, 0, 0, 0);
        TextSize = 1f;
        SetMinWidth(1);
        SetMinHeight(1);
        InputType = InputTypes.ClassText | InputTypes.TextFlagNoSuggestions;
        Clickable = false;
        Focusable = true;
        FocusableInTouchMode = true;
    }

    /// <summary>
    /// SPEC-BETA2 (U2): true when the engine text field that raised the current IME show sits in the upper
    /// half of the screen (its rect, in absolute screen pixels, is derived from the engine focus: the show
    /// request originates from the focused field, and a UIElement's matrix maps local coordinates to screen
    /// pixels). Reading engine state from the UI thread is a benign race here — positions are stable while a
    /// field holds focus. Any failure (state not ready, focus not a positioned element) returns the
    /// conservative true, which keeps the game view unobstructed.
    /// </summary>
    private bool FocusedEngineFieldInUpperScreenHalf()
    {
        try
        {
            var focused = FSO.Client.GameFacade.LastUpdateState?.InputManager?.GetFocus() as UIElement;
            var screenH = Resources?.DisplayMetrics?.HeightPixels ?? 0;
            if (focused == null || screenH <= 0) return true;
            var topLeft = focused.Matrix.TransformPoint(0f, 0f);
            var centerY = topLeft.Y + focused.Size.Y * focused.Scale.Y * 0.5f;
            return centerY < screenH * 0.5f;
        }
        catch
        {
            // Engine state momentarily unavailable: keep the conservative default (game view unobstructed).
            return true;
        }
    }

    /// <summary>
    /// SPEC-BETA2 (U2): the IME invokes this when it binds to the field for input — the exact moment it
    /// reads the field's EditorInfo, i.e. the show of the keyboard. In landscape the keyboard covers the
    /// bottom half of the screen, and with WindowSoftInputMode=AdjustNothing the game SurfaceView never
    /// moves, so visibility of the text being typed has to come from the IME itself: a field visible in the
    /// upper half (e.g. the CAS family last name) keeps <c>ImeFlags.NoExtractUi</c> (Android's
    /// IME_FLAG_NO_EXTRACT_UI) so the IME never replaces the game view with a fullscreen extract overlay,
    /// while a field in the lower half (covered by the keyboard in landscape) drops the flag so the IME may
    /// show its extract UI/edit bar — the typed text stays visible without displacing the SurfaceView. Focus
    /// switches between engine fields always pass through hide-then-show (focus-out hides the IME before the
    /// next field's show), so the IME rebinds and this runs again on every show.
    /// </summary>
    public override IInputConnection? OnCreateInputConnection(EditorInfo? outAttrs)
    {
        var connection = base.OnCreateInputConnection(outAttrs);
        if (outAttrs != null)
        {
            if (FocusedEngineFieldInUpperScreenHalf())
                outAttrs.ImeOptions |= ImeFlags.NoExtractUi;
            else
                outAttrs.ImeOptions &= ~ImeFlags.NoExtractUi;
        }
        return connection;
    }

    protected override void OnTextChanged(Java.Lang.ICharSequence? text, int start, int before, int count)
    {
        base.OnTextChanged(text, start, before, count);
        if (resetting) return;

        var current = text?.ToString() ?? string.Empty;
        if (count > 0)
        {
            // Committed text: queue the newly inserted segment, one entry per character.
            var end = Math.Min(start + count, current.Length);
            for (var i = start; i < end; i++) QueueCharacter(current[i]);
        }
        else if (before > 0)
        {
            // IME backspace/cut: queue one '\b' per removed character so the engine applies the same
            // deletion semantics as the physical Back key. The field keeps its history (it is 1x1 px and
            // transparent, so nothing is visible) precisely so deletions always arrive here as real deltas.
            for (var i = 0; i < before; i++) QueueCharacter('\b');
        }
    }

    /// <summary>Moves every queued character into <paramref name="destination"/>; true when anything moved.</summary>
    public bool TryDequeueAll(List<char> destination)
    {
        lock (gate)
        {
            if (pending.Count == 0) return false;
            destination.AddRange(pending);
            pending.Clear();
            return true;
        }
    }

    /// <summary>Discards pending characters, resets the field history and releases focus when the IME is hidden.</summary>
    public void ResetForImeHide()
    {
        lock (gate) pending.Clear();
        resetting = true;
        Text = string.Empty;
        resetting = false;
        ClearFocus();
    }

    private void QueueCharacter(char character)
    {
        lock (gate) pending.Add(character);
    }
}
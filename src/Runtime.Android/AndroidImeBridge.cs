using Android.Content;
using Android.Text;
using Android.Widget;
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
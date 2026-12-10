using Android.App;
using Android.Content;
using Android.Views.InputMethods;
using FSO.Common.Rendering.Framework.IO;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// SPEC-BETA2: shows/hides the native soft keyboard when UI focus moves into/out of a text field, via the platform
/// InputMethodManager. The hidden AndroidImeBridge is the IME's commit target (MonoGame's Android view exposes no
/// text-input event). Calls arrive on the game thread, so every IME interaction is marshalled to the UI thread and
/// is best-effort: IME quirks must never break the UI focus flow.
/// </summary>
internal sealed class AndroidTextInputHandler : PlatformTextInputHandler
{
    private readonly Activity activity;

    public AndroidTextInputHandler(Activity activity)
    {
        this.activity = activity;
    }

    public override void ShowSoftInput()
    {
        activity.RunOnUiThread(() =>
        {
            try
            {
                var bridge = (activity as DayframeActivity)?.ImeBridge;
                var view = bridge ?? activity.CurrentFocus ?? activity.Window?.DecorView;
                bridge?.RequestFocus();
                var imm = activity.GetSystemService(Context.InputMethodService) as InputMethodManager;
                if (imm != null && view != null)
                    imm.ShowSoftInput(view, ShowFlags.Implicit);
            }
            catch (System.Exception ex)
            {
                Android.Util.Log.Warn("DayframeIME", $"ShowSoftInput failed: {ex.Message}");
            }
        });
    }

    public override void HideSoftInput()
    {
        activity.RunOnUiThread(() =>
        {
            try
            {
                var imm = activity.GetSystemService(Context.InputMethodService) as InputMethodManager;
                if (imm == null) return;
                var token = activity.CurrentFocus?.WindowToken ?? activity.Window?.DecorView?.WindowToken;
                if (token != null)
                    imm.HideSoftInputFromWindow(token, HideSoftInputFlags.None);
                (activity as DayframeActivity)?.ImeBridge?.ResetForImeHide();
            }
            catch (System.Exception ex)
            {
                Android.Util.Log.Warn("DayframeIME", $"HideSoftInput failed: {ex.Message}");
            }
        });
    }
}
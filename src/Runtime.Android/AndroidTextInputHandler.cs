using Android.App;
using Android.Content;
using Android.Views.InputMethods;
using FSO.Common.Rendering.Framework.IO;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// SPEC-BETA2: shows/hides the native soft keyboard when UI focus moves into/out of a text field, via the platform
/// InputMethodManager. Every call is best-effort: IME quirks must never break the UI focus flow.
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
        try
        {
            var imm = activity.GetSystemService(Context.InputMethodService) as InputMethodManager;
            var view = activity.CurrentFocus ?? activity.Window?.DecorView;
            if (imm != null && view != null)
                imm.ShowSoftInput(view, ShowFlags.Implications);
        }
        catch (System.Exception ex)
        {
            Android.Util.Log.Warn("DayframeIME", $"ShowSoftInput failed: {ex.Message}");
        }
    }

    public override void HideSoftInput()
    {
        try
        {
            var imm = activity.GetSystemService(Context.InputMethodService) as InputMethodManager;
            if (imm == null) return;
            var token = activity.CurrentFocus?.WindowToken ?? activity.Window?.DecorView?.WindowToken;
            if (token != null)
                imm.HideSoftInputFromWindow(token, HideSoftInputFlags.None);
        }
        catch (System.Exception ex)
        {
            Android.Util.Log.Warn("DayframeIME", $"HideSoftInput failed: {ex.Message}");
        }
    }
}
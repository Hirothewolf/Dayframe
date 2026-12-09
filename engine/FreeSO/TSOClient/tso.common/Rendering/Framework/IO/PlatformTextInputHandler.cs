namespace FSO.Common.Rendering.Framework.IO
{
    /// <summary>
    /// SPEC-BETA2: platform hook for the on-screen keyboard. Mobile hosts replace <see cref="Default"/> with an
    /// implementation that shows/hides the native IME when UI focus moves into or out of a text field. The base
    /// implementation does nothing, so desktop hosts keep their physical keyboard behaviour.
    /// </summary>
    public class PlatformTextInputHandler
    {
        public static PlatformTextInputHandler Default = new PlatformTextInputHandler();

        /// <summary>A text field gained focus: show the soft keyboard.</summary>
        public virtual void ShowSoftInput() { }

        /// <summary>A text field lost focus: hide the soft keyboard.</summary>
        public virtual void HideSoftInput() { }
    }
}
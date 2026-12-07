using System.Runtime.InteropServices;
using FSO.Common.Rendering.Framework.IO;

namespace RuntimeLab.Frontend;

/// <summary>
/// Safe Windows P/Invoke helpers for clipboard text (D1) and foreground window handoff (D6).
/// Graceful no-op on non-Windows platforms.
/// </summary>
internal static class Win32Helpers
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;
    private const int SwRestore = 9;
    public const int AsfwAny = -1;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AllowSetForegroundWindow(int dwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);

    public static string GetClipboardText()
    {
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            if (!IsClipboardFormatAvailable(CfUnicodeText)) return "";
            if (!OpenClipboard(0)) return "";
            try
            {
                nint handle = GetClipboardData(CfUnicodeText);
                if (handle == 0) return "";
                nint ptr = GlobalLock(handle);
                if (ptr == 0) return "";
                try
                {
                    return Marshal.PtrToStringUni(ptr) ?? "";
                }
                finally
                {
                    GlobalUnlock(handle);
                }
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
            return "";
        }
    }

    public static bool SetClipboardText(string text)
    {
        if (!OperatingSystem.IsWindows()) return false;
        text ??= "";
        try
        {
            if (!OpenClipboard(0)) return false;
            try
            {
                EmptyClipboard();
                int bytes = (text.Length + 1) * sizeof(char);
                nint hGlobal = GlobalAlloc(GmemMoveable, (nuint)bytes);
                if (hGlobal == 0) return false;
                nint ptr = GlobalLock(hGlobal);
                if (ptr == 0)
                {
                    GlobalFree(hGlobal);
                    return false;
                }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                    Marshal.WriteInt16(ptr, text.Length * sizeof(char), 0);
                }
                finally
                {
                    GlobalUnlock(hGlobal);
                }
                if (SetClipboardData(CfUnicodeText, hGlobal) == 0)
                {
                    GlobalFree(hGlobal);
                    return false;
                }
                return true;
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch
        {
            return false;
        }
    }

    public static void GrantForegroundPermission(int processId = AsfwAny)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { AllowSetForegroundWindow(processId); } catch { }
    }

    public static bool FocusWindow(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0) return false;
        try
        {
            ShowWindow(hwnd, SwRestore);
            if (SetForegroundWindow(hwnd))
            {
                BringWindowToTop(hwnd);
                return true;
            }

            // Fallback: temporarily attach input queue to current foreground thread when Windows throttles focus handoff.
            nint fg = GetForegroundWindow();
            if (fg != 0 && fg != hwnd)
            {
                uint fgThread = GetWindowThreadProcessId(fg, out _);
                uint curThread = GetCurrentThreadId();
                if (fgThread != 0 && fgThread != curThread && AttachThreadInput(curThread, fgThread, true))
                {
                    try
                    {
                        ShowWindow(hwnd, SwRestore);
                        BringWindowToTop(hwnd);
                        SetForegroundWindow(hwnd);
                    }
                    finally
                    {
                        AttachThreadInput(curThread, fgThread, false);
                    }
                }
            }
            return GetForegroundWindow() == hwnd;
        }
        catch
        {
            return false;
        }
    }
}

internal sealed class Win32ClipboardHandler : ClipboardHandler
{
    public override string Get() => Win32Helpers.GetClipboardText();
    public override void Set(string text) => Win32Helpers.SetClipboardText(text);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using FSO.Common.Rendering.Framework.IO;

namespace RuntimeLab.Frontend;

/// <summary>
/// Cross-platform desktop helpers for clipboard text and foreground window handoff.
/// Win32 P/Invokes are isolated inside Win32Native and only reached under OperatingSystem.IsWindows().
/// Linux uses wl-paste/wl-copy (Wayland) or xclip/xsel (X11) with silent graceful fallback.
/// </summary>
internal static class PlatformHelpers
{
    public const int AsfwAny = -1;

    private static class Win32Native
    {
        public const uint CfUnicodeText = 13;
        public const uint GmemMoveable = 0x0002;
        public const int SwRestore = 9;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool OpenClipboard(nint hWndNewOwner);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern nint GetClipboardData(uint uFormat);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern nint SetClipboardData(uint uFormat, nint hMem);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint GlobalLock(nint hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GlobalUnlock(nint hMem);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern nint GlobalFree(nint hMem);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AllowSetForegroundWindow(int dwProcessId);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetForegroundWindow(nint hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool BringWindowToTop(nint hWnd);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        public static extern nint GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

        [DllImport("kernel32.dll")]
        public static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    }

    public static string GetClipboardText()
    {
        if (OperatingSystem.IsWindows())
            return GetWindowsClipboardText();
        if (OperatingSystem.IsLinux())
            return GetLinuxClipboardText();
        return "";
    }

    public static bool SetClipboardText(string text)
    {
        text ??= "";
        if (OperatingSystem.IsWindows())
            return SetWindowsClipboardText(text);
        if (OperatingSystem.IsLinux())
            return SetLinuxClipboardText(text);
        return false;
    }

    public static void GrantForegroundPermission(int processId = AsfwAny)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { Win32Native.AllowSetForegroundWindow(processId); } catch { }
    }

    public static bool FocusWindow(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0) return false;
        try
        {
            Win32Native.ShowWindow(hwnd, Win32Native.SwRestore);
            if (Win32Native.SetForegroundWindow(hwnd))
            {
                Win32Native.BringWindowToTop(hwnd);
                return true;
            }

            nint fg = Win32Native.GetForegroundWindow();
            if (fg != 0 && fg != hwnd)
            {
                uint fgThread = Win32Native.GetWindowThreadProcessId(fg, out _);
                uint curThread = Win32Native.GetCurrentThreadId();
                if (fgThread != 0 && fgThread != curThread && Win32Native.AttachThreadInput(curThread, fgThread, true))
                {
                    try
                    {
                        Win32Native.ShowWindow(hwnd, Win32Native.SwRestore);
                        Win32Native.BringWindowToTop(hwnd);
                        Win32Native.SetForegroundWindow(hwnd);
                    }
                    finally
                    {
                        Win32Native.AttachThreadInput(curThread, fgThread, false);
                    }
                }
            }
            return Win32Native.GetForegroundWindow() == hwnd;
        }
        catch
        {
            return false;
        }
    }

    private static string GetWindowsClipboardText()
    {
        try
        {
            if (!Win32Native.IsClipboardFormatAvailable(Win32Native.CfUnicodeText)) return "";
            if (!Win32Native.OpenClipboard(0)) return "";
            try
            {
                nint handle = Win32Native.GetClipboardData(Win32Native.CfUnicodeText);
                if (handle == 0) return "";
                nint ptr = Win32Native.GlobalLock(handle);
                if (ptr == 0) return "";
                try
                {
                    return Marshal.PtrToStringUni(ptr) ?? "";
                }
                finally
                {
                    Win32Native.GlobalUnlock(handle);
                }
            }
            finally
            {
                Win32Native.CloseClipboard();
            }
        }
        catch
        {
            return "";
        }
    }

    private static bool SetWindowsClipboardText(string text)
    {
        try
        {
            if (!Win32Native.OpenClipboard(0)) return false;
            try
            {
                Win32Native.EmptyClipboard();
                int bytes = (text.Length + 1) * sizeof(char);
                nint hGlobal = Win32Native.GlobalAlloc(Win32Native.GmemMoveable, (nuint)bytes);
                if (hGlobal == 0) return false;
                nint ptr = Win32Native.GlobalLock(hGlobal);
                if (ptr == 0)
                {
                    Win32Native.GlobalFree(hGlobal);
                    return false;
                }
                try
                {
                    Marshal.Copy(text.ToCharArray(), 0, ptr, text.Length);
                    Marshal.WriteInt16(ptr, text.Length * sizeof(char), 0);
                }
                finally
                {
                    Win32Native.GlobalUnlock(hGlobal);
                }
                if (Win32Native.SetClipboardData(Win32Native.CfUnicodeText, hGlobal) == 0)
                {
                    Win32Native.GlobalFree(hGlobal);
                    return false;
                }
                return true;
            }
            finally
            {
                Win32Native.CloseClipboard();
            }
        }
        catch
        {
            return false;
        }
    }

    private static string GetLinuxClipboardText()
    {
        bool hasWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var tools = hasWayland
            ? new (string File, string[] Args)[]
            {
                ("wl-paste", ["--no-newline"]),
                ("xclip", ["-selection", "clipboard", "-o"]),
                ("xsel", ["--clipboard", "--output"])
            }
            : new (string File, string[] Args)[]
            {
                ("xclip", ["-selection", "clipboard", "-o"]),
                ("xsel", ["--clipboard", "--output"]),
                ("wl-paste", ["--no-newline"])
            };

        foreach (var (file, args) in tools)
        {
            if (TryRunClipboardRead(file, args, out var output))
                return output;
        }
        return "";
    }

    private static bool SetLinuxClipboardText(string text)
    {
        bool hasWayland = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        var tools = hasWayland
            ? new (string File, string[] Args)[]
            {
                ("wl-copy", []),
                ("xclip", ["-selection", "clipboard", "-i"]),
                ("xsel", ["--clipboard", "--input"])
            }
            : new (string File, string[] Args)[]
            {
                ("xclip", ["-selection", "clipboard", "-i"]),
                ("xsel", ["--clipboard", "--input"]),
                ("wl-copy", [])
            };

        foreach (var (file, args) in tools)
        {
            if (TryRunClipboardWrite(file, args, text))
                return true;
        }
        return false;
    }

    private static bool TryRunClipboardRead(string file, string[] args, out string text)
    {
        text = "";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            var stdout = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(500))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            if (proc.ExitCode != 0) return false;
            text = stdout;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryRunClipboardWrite(string file, string[] args, string text)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = file,
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return false;
            proc.StandardInput.Write(text);
            proc.StandardInput.Close();
            if (!proc.WaitForExit(500))
            {
                try { proc.Kill(); } catch { }
                return false;
            }
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }
}

internal sealed class PlatformClipboardHandler : ClipboardHandler
{
    public override string Get() => PlatformHelpers.GetClipboardText();
    public override void Set(string text) => PlatformHelpers.SetClipboardText(text);
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RuntimeLab.Frontend;

internal enum NativeDialogStatus
{
    Selected = 0,
    Cancelled = 1,
    Unavailable = 2
}

internal sealed record NativeDialogResult(NativeDialogStatus Status, string? Path = null);

/// <summary>
/// Cross-platform native folder/file dialog for the Desktop installer "Browse" button:
/// - Windows: Win32 COM IFileOpenDialog on a dedicated STA thread (zero WinForms/WPF dependency).
/// - Linux: zenity or kdialog invoked via ArgumentList (zero shell interpolation), respecting KDE/GNOME preference.
/// Returns NativeDialogStatus.Unavailable when no native picker is present so the caller falls back
/// seamlessly to the built-in MonoGame Blueprint browser modal.
/// </summary>
internal static class NativeFileDialog
{
    public static NativeDialogResult PickFolder(string title, string? initialDirectory)
    {
        if (OperatingSystem.IsWindows())
            return RunWindowsDialogOnSta(pickFolder: true, title, initialDirectory);
        if (OperatingSystem.IsLinux())
            return RunLinuxDialog(pickFolder: true, title, initialDirectory);
        return new NativeDialogResult(NativeDialogStatus.Unavailable);
    }

    public static NativeDialogResult PickZipFile(string title, string? initialDirectory)
    {
        if (OperatingSystem.IsWindows())
            return RunWindowsDialogOnSta(pickFolder: false, title, initialDirectory);
        if (OperatingSystem.IsLinux())
            return RunLinuxDialog(pickFolder: false, title, initialDirectory);
        return new NativeDialogResult(NativeDialogStatus.Unavailable);
    }

    // =========================================================================
    // Windows COM IFileOpenDialog (Vista+, isolated behind OperatingSystem.IsWindows())
    // =========================================================================
    [SupportedOSPlatform("windows")]
    private static NativeDialogResult RunWindowsDialogOnSta(bool pickFolder, string title, string? initialDirectory)
    {
        NativeDialogResult result = new(NativeDialogStatus.Unavailable);
        var thread = new Thread(() =>
        {
            try
            {
                result = Win32FileDialog.Show(pickFolder, title, initialDirectory);
            }
            catch
            {
                result = new NativeDialogResult(NativeDialogStatus.Unavailable);
            }
        });
        if (OperatingSystem.IsWindows())
            thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();
        return result;
    }

    [SupportedOSPlatform("windows")]
    private static class Win32FileDialog
    {
        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosNoChangeDir = 0x00000008;
        private const uint FosPathMustExist = 0x00000800;
        private const uint FosFileMustExist = 0x00001000;
        private const uint SigdnFileSysPath = 0x80058000;
        private const int ErrorCancelledHResult = unchecked((int)0x800704C7);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ComDlgFilterSpec
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string Name;
            [MarshalAs(UnmanagedType.LPWStr)] public string Spec;
        }

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialogRCW { }

        [ComImport]
        [Guid("42f85136-db7e-439c-85f1-e4075d135fc8")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileDialog
        {
            [PreserveSig] int Show(IntPtr hwndOwner);
            void SetFileTypes(uint cFileTypes, [MarshalAs(UnmanagedType.LPArray)] ComDlgFilterSpec[] rgFilterSpec);
            void SetFileTypeIndex(uint iFileType);
            void GetFileTypeIndex(out uint piFileType);
            void Advise(IntPtr pfde, out uint pdwCookie);
            void Unadvise(uint dwCookie);
            void SetOptions(uint fos);
            void GetOptions(out uint pfos);
            void SetDefaultFolder(IShellItem psi);
            void SetFolder(IShellItem psi);
            void GetFolder(out IShellItem ppsi);
            void GetCurrentSelection(out IShellItem ppsi);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
            void GetResult(out IShellItem ppsi);
            void AddPlace(IShellItem psi, int fdap);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
            void Close(int hr);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr pFilter);
        }

        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
            void GetParent(out IShellItem ppsi);
            void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
            void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
            void Compare(IShellItem psi, uint hint, out int piOrder);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        private static extern int SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
            IntPtr pbc,
            ref Guid riid,
            [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);

        public static NativeDialogResult Show(bool pickFolder, string title, string? initialDirectory)
        {
            IFileDialog? dialog = null;
            IShellItem? initialItem = null;
            IShellItem? resultItem = null;
            try
            {
                dialog = (IFileDialog)new FileOpenDialogRCW();
                dialog.GetOptions(out uint options);
                options |= FosForceFileSystem | FosNoChangeDir | FosPathMustExist;
                if (pickFolder)
                    options |= FosPickFolders;
                else
                    options |= FosFileMustExist;
                dialog.SetOptions(options);

                if (!string.IsNullOrWhiteSpace(title))
                    dialog.SetTitle(title);

                if (!pickFolder)
                {
                    var filters = new[]
                    {
                        new ComDlgFilterSpec { Name = "ZIP (*.zip)", Spec = "*.zip" },
                        new ComDlgFilterSpec { Name = "*.*", Spec = "*.*" }
                    };
                    dialog.SetFileTypes((uint)filters.Length, filters);
                    dialog.SetFileTypeIndex(1);
                }

                if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
                {
                    var iidShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
                    if (SHCreateItemFromParsingName(Path.GetFullPath(initialDirectory), IntPtr.Zero, ref iidShellItem, out initialItem) == 0
                        && initialItem != null)
                    {
                        dialog.SetFolder(initialItem);
                    }
                }

                int hr = dialog.Show(IntPtr.Zero);
                if (hr == ErrorCancelledHResult)
                    return new NativeDialogResult(NativeDialogStatus.Cancelled);
                if (hr != 0)
                    return new NativeDialogResult(NativeDialogStatus.Unavailable);

                dialog.GetResult(out resultItem);
                if (resultItem == null)
                    return new NativeDialogResult(NativeDialogStatus.Cancelled);

                resultItem.GetDisplayName(SigdnFileSysPath, out string selectedPath);
                return string.IsNullOrWhiteSpace(selectedPath)
                    ? new NativeDialogResult(NativeDialogStatus.Cancelled)
                    : new NativeDialogResult(NativeDialogStatus.Selected, selectedPath);
            }
            catch
            {
                return new NativeDialogResult(NativeDialogStatus.Unavailable);
            }
            finally
            {
                if (resultItem != null) Marshal.ReleaseComObject(resultItem);
                if (initialItem != null) Marshal.ReleaseComObject(initialItem);
                if (dialog != null) Marshal.ReleaseComObject(dialog);
            }
        }
    }

    // =========================================================================
    // Linux zenity / kdialog (ArgumentList only, zero shell interpolation)
    // =========================================================================
    private static NativeDialogResult RunLinuxDialog(bool pickFolder, string title, string? initialDirectory)
    {
        bool hasDisplay = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY"))
            || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"));
        if (!hasDisplay)
            return new NativeDialogResult(NativeDialogStatus.Unavailable);

        string startDir = !string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory)
            ? Path.GetFullPath(initialDirectory)
            : (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? "/");

        var desktop = Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "";
        bool preferKde = desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase);

        var attempts = preferKde
            ? new Func<NativeDialogResult>[] { () => TryKdialog(pickFolder, title, startDir), () => TryZenity(pickFolder, title, startDir) }
            : new Func<NativeDialogResult>[] { () => TryZenity(pickFolder, title, startDir), () => TryKdialog(pickFolder, title, startDir) };

        foreach (var attempt in attempts)
        {
            var res = attempt();
            if (res.Status != NativeDialogStatus.Unavailable)
                return res;
        }
        return new NativeDialogResult(NativeDialogStatus.Unavailable);
    }

    private static NativeDialogResult TryZenity(bool pickFolder, string title, string startDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "zenity",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("--file-selection");
        if (pickFolder)
            psi.ArgumentList.Add("--directory");
        if (!string.IsNullOrWhiteSpace(title))
            psi.ArgumentList.Add("--title=" + title);
        var normalizedStart = startDir.TrimEnd('/') + "/";
        psi.ArgumentList.Add("--filename=" + normalizedStart);
        if (!pickFolder)
            psi.ArgumentList.Add("--file-filter=ZIP (*.zip) | *.zip *.ZIP");
        return ExecuteLinuxPicker(psi);
    }

    private static NativeDialogResult TryKdialog(bool pickFolder, string title, string startDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "kdialog",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        if (pickFolder)
        {
            psi.ArgumentList.Add("--getexistingdirectory");
            psi.ArgumentList.Add(startDir);
        }
        else
        {
            psi.ArgumentList.Add("--getopenfilename");
            psi.ArgumentList.Add(startDir);
            psi.ArgumentList.Add("*.zip *.ZIP |ZIP archives");
        }
        if (!string.IsNullOrWhiteSpace(title))
        {
            psi.ArgumentList.Add("--title");
            psi.ArgumentList.Add(title);
        }
        return ExecuteLinuxPicker(psi);
    }

    private static NativeDialogResult ExecuteLinuxPicker(ProcessStartInfo psi)
    {
        try
        {
            using var proc = Process.Start(psi);
            if (proc == null)
                return new NativeDialogResult(NativeDialogStatus.Unavailable);
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();
            if (proc.ExitCode == 0)
            {
                var path = stdout.Trim();
                return string.IsNullOrWhiteSpace(path)
                    ? new NativeDialogResult(NativeDialogStatus.Cancelled)
                    : new NativeDialogResult(NativeDialogStatus.Selected, path);
            }
            // zenity/kdialog return exit code 1 (or 5 timeout) on Cancel.
            if (proc.ExitCode == 1 || proc.ExitCode == 5)
                return new NativeDialogResult(NativeDialogStatus.Cancelled);
            return new NativeDialogResult(NativeDialogStatus.Unavailable);
        }
        catch
        {
            return new NativeDialogResult(NativeDialogStatus.Unavailable);
        }
    }
}

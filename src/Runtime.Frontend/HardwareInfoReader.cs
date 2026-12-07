using System.Runtime.InteropServices;
using System.Text;
using FSO.Client;
using Simitone.Client.UI.Panels;

namespace RuntimeLab.Frontend;

/// <summary>
/// Cross-platform desktop hardware info reader (CPU, GPU, OpenGL driver) for the debug overlay.
/// - Windows: Win32 registry ProcessorNameString + opengl32.dll glGetString (isolated in Win32Native).
/// - Linux (x64 & ARM64): /proc/cpuinfo & devicetree model + libGL/libOpenGL/libGLESv2 via NativeLibrary.
/// Never throws; missing or unreadable fields degrade cleanly to "—".
/// </summary>
internal static class HardwareInfoReader
{
    private const uint GL_VENDOR = 0x1F00;
    private const uint GL_RENDERER = 0x1F01;
    private const uint GL_VERSION = 0x1F02;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GlGetStringDelegate(uint name);

    private static class Win32Native
    {
        public static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));
        public const uint KEY_READ = 0x20019;
        public const uint REG_SZ = 1;
        public const uint REG_EXPAND_SZ = 2;

        [DllImport("opengl32.dll", EntryPoint = "glGetString")]
        public static extern IntPtr GlGetString(uint name);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint options, uint samDesired, out IntPtr result);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        public static extern int RegQueryValueExW(IntPtr hKey, string valueName, IntPtr reserved, out uint type, byte[]? data, ref uint dataSize);

        [DllImport("advapi32.dll")]
        public static extern int RegCloseKey(IntPtr hKey);
    }

    public static DebugHardwareInfo ReadDesktop()
    {
        string cpu = ReadCpuName();
        var (vendor, renderer, version) = ReadDesktopGlStrings();

        string gpu = FormatGpuName(vendor, renderer);
        if (string.IsNullOrWhiteSpace(gpu))
        {
            try { gpu = GameFacade.GraphicsDevice?.Adapter?.Description?.Trim() ?? ""; }
            catch { gpu = ""; }
        }

        return new DebugHardwareInfo
        {
            CpuName = string.IsNullOrWhiteSpace(cpu) ? "—" : cpu,
            GpuName = string.IsNullOrWhiteSpace(gpu) ? "—" : gpu,
            DriverVersion = string.IsNullOrWhiteSpace(version) ? "—" : version
        };
    }

    internal static string FormatGpuName(string? vendor, string? renderer)
    {
        var r = CleanString(renderer);
        var v = CleanString(vendor);
        if (string.IsNullOrEmpty(r)) return v;
        if (string.IsNullOrEmpty(v)) return r;
        var firstVendorWord = v.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
        if (r.Contains(v, StringComparison.OrdinalIgnoreCase)
            || (firstVendorWord.Length >= 3 && r.Contains(firstVendorWord, StringComparison.OrdinalIgnoreCase)))
        {
            return r;
        }
        return v + " " + r;
    }

    private static string ReadCpuName()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var reg = ReadWindowsRegistryString(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
                if (!string.IsNullOrWhiteSpace(reg)) return CleanString(reg);
            }
            else if (OperatingSystem.IsLinux())
            {
                if (File.Exists("/proc/cpuinfo"))
                {
                    string? modelName = null;
                    string? armModel = null;
                    string? hardware = null;
                    foreach (var line in File.ReadLines("/proc/cpuinfo"))
                    {
                        var idx = line.IndexOf(':');
                        if (idx < 0) continue;
                        var key = line[..idx].Trim();
                        var val = CleanString(line[(idx + 1)..]);
                        if (string.IsNullOrEmpty(val)) continue;
                        if (key.Equals("model name", StringComparison.OrdinalIgnoreCase))
                        {
                            modelName = val;
                            break;
                        }
                        if (armModel == null && key.Equals("Model", StringComparison.OrdinalIgnoreCase))
                            armModel = val;
                        else if (hardware == null && key.Equals("Hardware", StringComparison.OrdinalIgnoreCase))
                            hardware = val;
                    }
                    if (!string.IsNullOrEmpty(modelName)) return modelName;
                    if (!string.IsNullOrEmpty(armModel)) return armModel;
                    if (!string.IsNullOrEmpty(hardware)) return hardware;
                }

                // Linux ARM64 boards / SoCs often expose the board/CPU model via devicetree.
                const string dtModel = "/sys/firmware/devicetree/base/model";
                if (File.Exists(dtModel))
                {
                    var text = CleanString(File.ReadAllText(dtModel).TrimEnd('\0'));
                    if (!string.IsNullOrEmpty(text)) return text;
                }

                return $"Linux {RuntimeInformation.ProcessArchitecture}";
            }
        }
        catch { }
        return "";
    }

    private static string? ReadWindowsRegistryString(string subKey, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        IntPtr hKey = IntPtr.Zero;
        try
        {
            if (Win32Native.RegOpenKeyExW(Win32Native.HKEY_LOCAL_MACHINE, subKey, 0, Win32Native.KEY_READ, out hKey) != 0 || hKey == IntPtr.Zero)
                return null;

            uint size = 0;
            if (Win32Native.RegQueryValueExW(hKey, valueName, IntPtr.Zero, out uint type, null, ref size) != 0 || size == 0 || size > 4096)
                return null;
            if (type != Win32Native.REG_SZ && type != Win32Native.REG_EXPAND_SZ)
                return null;

            var buf = new byte[size];
            if (Win32Native.RegQueryValueExW(hKey, valueName, IntPtr.Zero, out _, buf, ref size) != 0)
                return null;

            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hKey != IntPtr.Zero) Win32Native.RegCloseKey(hKey);
        }
    }

    private static (string Vendor, string Renderer, string Version) ReadDesktopGlStrings()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string vendor = PtrToUtf8(Win32Native.GlGetString(GL_VENDOR));
                string renderer = PtrToUtf8(Win32Native.GlGetString(GL_RENDERER));
                string version = PtrToUtf8(Win32Native.GlGetString(GL_VERSION));
                return (CleanString(vendor), CleanString(renderer), CleanString(version));
            }
            if (OperatingSystem.IsLinux())
            {
                foreach (var libName in new[] { "libGL.so.1", "libOpenGL.so.0", "libGLESv2.so.2" })
                {
                    if (!NativeLibrary.TryLoad(libName, out IntPtr lib)) continue;
                    try
                    {
                        if (!NativeLibrary.TryGetExport(lib, "glGetString", out IntPtr fn)) continue;
                        var glGetString = Marshal.GetDelegateForFunctionPointer<GlGetStringDelegate>(fn);
                        string vendor = CleanString(PtrToUtf8(glGetString(GL_VENDOR)));
                        string renderer = CleanString(PtrToUtf8(glGetString(GL_RENDERER)));
                        string version = CleanString(PtrToUtf8(glGetString(GL_VERSION)));
                        if (!string.IsNullOrEmpty(renderer) || !string.IsNullOrEmpty(version))
                            return (vendor, renderer, version);
                    }
                    finally
                    {
                        NativeLibrary.Free(lib);
                    }
                }
            }
        }
        catch { }
        return ("", "", "");
    }

    private static string PtrToUtf8(IntPtr ptr) =>
        ptr == IntPtr.Zero ? "" : (Marshal.PtrToStringUTF8(ptr) ?? "");

    private static string CleanString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return string.Join(' ', raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}

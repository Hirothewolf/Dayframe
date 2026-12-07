using System.Runtime.InteropServices;
using System.Text;
using FSO.Client;
using Simitone.Client.UI.Panels;

namespace RuntimeLab.Frontend;

/// <summary>
/// DF-DBG-01: reads desktop CPU (Windows registry ProcessorNameString, read-only; no WMI),
/// DesktopGL GPU (GL_RENDERER / GL_VENDOR) and driver (GL_VERSION) once on demand.
/// Never throws; missing or unreadable fields degrade cleanly to "—".
/// </summary>
internal static class HardwareInfoReader
{
    private const uint GL_VENDOR = 0x1F00;
    private const uint GL_RENDERER = 0x1F01;
    private const uint GL_VERSION = 0x1F02;

    private static readonly IntPtr HKEY_LOCAL_MACHINE = new(unchecked((int)0x80000002));
    private const uint KEY_READ = 0x20019;
    private const uint REG_SZ = 1;
    private const uint REG_EXPAND_SZ = 2;

    [DllImport("opengl32.dll", EntryPoint = "glGetString")]
    private static extern IntPtr WinGlGetString(uint name);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(IntPtr hKey, string subKey, uint options, uint samDesired, out IntPtr result);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr hKey, string valueName, IntPtr reserved, out uint type, byte[]? data, ref uint dataSize);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr hKey);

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
        // Avoid duplicating vendor when renderer already starts with or names it (e.g. "Intel" + "Intel(R) Graphics").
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
                var reg = ReadRegistryString(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString");
                if (!string.IsNullOrWhiteSpace(reg)) return CleanString(reg);
            }
            else if (File.Exists("/proc/cpuinfo"))
            {
                foreach (var line in File.ReadLines("/proc/cpuinfo"))
                {
                    if (line.StartsWith("model name", StringComparison.OrdinalIgnoreCase))
                    {
                        var idx = line.IndexOf(':');
                        if (idx >= 0) return CleanString(line[(idx + 1)..]);
                    }
                }
            }
        }
        catch { }
        return "";
    }

    private static string? ReadRegistryString(string subKey, string valueName)
    {
        IntPtr hKey = IntPtr.Zero;
        try
        {
            if (RegOpenKeyExW(HKEY_LOCAL_MACHINE, subKey, 0, KEY_READ, out hKey) != 0 || hKey == IntPtr.Zero)
                return null;

            uint size = 0;
            if (RegQueryValueExW(hKey, valueName, IntPtr.Zero, out uint type, null, ref size) != 0 || size == 0 || size > 4096)
                return null;
            if (type != REG_SZ && type != REG_EXPAND_SZ)
                return null;

            var buf = new byte[size];
            if (RegQueryValueExW(hKey, valueName, IntPtr.Zero, out _, buf, ref size) != 0)
                return null;

            return Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
        }
        catch
        {
            return null;
        }
        finally
        {
            if (hKey != IntPtr.Zero) RegCloseKey(hKey);
        }
    }

    private static (string Vendor, string Renderer, string Version) ReadDesktopGlStrings()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                string vendor = PtrToUtf8(WinGlGetString(GL_VENDOR));
                string renderer = PtrToUtf8(WinGlGetString(GL_RENDERER));
                string version = PtrToUtf8(WinGlGetString(GL_VERSION));
                return (CleanString(vendor), CleanString(renderer), CleanString(version));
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

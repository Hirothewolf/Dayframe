using Android.Opengl;
using Android.OS;
using Simitone.Client.UI.Panels;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// DF-DBG-01 (Android GLES): reads GPU (GL_RENDERER), driver (portion of GL_VERSION after "OpenGL ES x.y",
/// e.g. Adreno "V@0615.0"), and CPU (Build.SocManufacturer + Build.SocModel on API 31+, falling back to
/// Build.Hardware or /proc/cpuinfo "Hardware"). Called once on demand and cached by UIDebugOverlay.
/// Never throws; missing values degrade cleanly to "—".
/// </summary>
internal static class AndroidHardwareInfoReader
{
    public static DebugHardwareInfo ReadAndroid()
    {
        string cpu = ReadCpuName();
        var (gpu, driver) = ReadGlesStrings();

        return new DebugHardwareInfo
        {
            CpuName = string.IsNullOrWhiteSpace(cpu) ? "—" : cpu,
            GpuName = string.IsNullOrWhiteSpace(gpu) ? "—" : gpu,
            DriverVersion = string.IsNullOrWhiteSpace(driver) ? "—" : driver
        };
    }

    private static string ReadCpuName()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                string mfg = CleanSocPart(Build.SocManufacturer);
                string model = CleanSocPart(Build.SocModel);
                if (!string.IsNullOrEmpty(model))
                {
                    if (!string.IsNullOrEmpty(mfg) && !model.Contains(mfg, StringComparison.OrdinalIgnoreCase))
                        return mfg + " " + model;
                    return model;
                }
                if (!string.IsNullOrEmpty(mfg))
                    return mfg;
            }
        }
        catch { }

        try
        {
            string hw = CleanSocPart(Build.Hardware);
            if (!string.IsNullOrEmpty(hw))
                return hw;
        }
        catch { }

        try
        {
            if (File.Exists("/proc/cpuinfo"))
            {
                foreach (var line in File.ReadLines("/proc/cpuinfo"))
                {
                    if (line.StartsWith("Hardware", StringComparison.OrdinalIgnoreCase))
                    {
                        int colon = line.IndexOf(':');
                        if (colon >= 0)
                        {
                            string val = CleanSocPart(line[(colon + 1)..]);
                            if (!string.IsNullOrEmpty(val))
                                return val;
                        }
                    }
                }
            }
        }
        catch { }

        return "";
    }

    public static string ReadRawGlVersion()
    {
        try { return Clean(GLES20.GlGetString(GLES20.GlVersion)); }
        catch { return ""; }
    }

    private static (string Gpu, string Driver) ReadGlesStrings()
    {
        try
        {
            string renderer = Clean(GLES20.GlGetString(GLES20.GlRenderer));
            string version = Clean(GLES20.GlGetString(GLES20.GlVersion));
            string driver = ParseGlesDriverVersion(version);
            return (renderer, driver);
        }
        catch
        {
            return ("", "");
        }
    }

    internal static string ParseGlesDriverVersion(string? glVersion)
    {
        string raw = Clean(glVersion);
        if (string.IsNullOrEmpty(raw)) return "";

        // Strip leading "OpenGL ES x.y" (e.g. "OpenGL ES 3.2 V@0615.0 (GIT@...)" -> "V@0615.0 (GIT@...)")
        const string prefix = "OpenGL ES";
        if (raw.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            string rest = raw[prefix.Length..].TrimStart();
            // Skip version token "x.y" (e.g. "3.2" or "2.0")
            int spaceIdx = rest.IndexOf(' ');
            if (spaceIdx > 0)
            {
                string afterVer = rest[(spaceIdx + 1)..].Trim();
                if (!string.IsNullOrEmpty(afterVer))
                    return afterVer;
            }
        }
        return raw;
    }

    private static string CleanSocPart(string? raw)
    {
        string s = Clean(raw);
        if (string.IsNullOrEmpty(s) || s.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return "";
        return s;
    }

    private static string Clean(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        return string.Join(' ', raw.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}

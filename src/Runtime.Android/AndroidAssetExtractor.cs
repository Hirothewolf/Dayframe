using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using RuntimeLab.Storage;

namespace RuntimeLab.AndroidHost;

/// <summary>
/// Unpacks Dayframe's bundled open/own assets (APK Assets/Content/*) into workspace/Content/
/// atomically on first boot or whenever the APK is updated, eliminating PC/ADB SyncData.
/// Subsequent launches verify a tiny version/update-time stamp and skip extraction in under 5 ms.
/// </summary>
internal static class AndroidAssetExtractor
{
    private const string StampFileName = ".dayframe-assets.stamp";
    private const string AssetRoot = "Content";

    public static void EnsureExtracted(Context context, string workspaceDir)
    {
        ArgumentNullException.ThrowIfNull(context);
        Directory.CreateDirectory(workspaceDir);

        var contentDir = Path.Combine(workspaceDir, "Content");
        var stampPath = Path.Combine(contentDir, StampFileName);
        var expectedStamp = ComputeApkStamp(context);

        if (File.Exists(stampPath))
        {
            try
            {
                var currentStamp = File.ReadAllText(stampPath).Trim();
                if (string.Equals(currentStamp, expectedStamp, StringComparison.Ordinal))
                {
                    var check = Ts1ContentPreflight.CheckAndroidCompiledAssets(workspaceDir, caseSensitive: true, allowIosFallback: true);
                    if (!check.Any(i => i.Severity == "error"))
                        return;
                }
            }
            catch
            {
                // Fall through to clean extraction.
            }
        }

        var assets = context.Assets ?? throw new InvalidOperationException("Android AssetManager is unavailable.");
        var stagingDir = Path.Combine(workspaceDir, "Content.extracting");
        var backupDir = Path.Combine(workspaceDir, "Content.old");

        SafeDeleteDir(stagingDir);
        SafeDeleteDir(backupDir);
        Directory.CreateDirectory(stagingDir);

        try
        {
            int copied = ExtractAssetTree(assets, AssetRoot, stagingDir);
            if (copied == 0)
                throw new InvalidDataException("APK bundled Content/ assets are missing or empty.");

            File.WriteAllText(Path.Combine(stagingDir, StampFileName), expectedStamp);

            if (Directory.Exists(contentDir))
                Directory.Move(contentDir, backupDir);
            Directory.Move(stagingDir, contentDir);
            SafeDeleteDir(backupDir);

            Android.Util.Log.Info("DayframeAssets", $"Extracted {copied} bundled Dayframe assets into {contentDir} (stamp={expectedStamp}).");
        }
        catch
        {
            SafeDeleteDir(stagingDir);
            if (!Directory.Exists(contentDir) && Directory.Exists(backupDir))
            {
                try { Directory.Move(backupDir, contentDir); } catch { }
            }
            throw;
        }
    }

    private static int ExtractAssetTree(AssetManager assets, string assetPath, string targetDir)
    {
        var entries = assets.List(assetPath);
        if (entries == null || entries.Length == 0)
            return 0;

        Directory.CreateDirectory(targetDir);
        int count = 0;
        var buffer = new byte[65536];

        foreach (var entry in entries)
        {
            if (string.IsNullOrEmpty(entry)) continue;
            var childAssetPath = assetPath + "/" + entry;
            var childTarget = Path.Combine(targetDir, entry);

            var subEntries = assets.List(childAssetPath);
            if (subEntries != null && subEntries.Length > 0)
            {
                count += ExtractAssetTree(assets, childAssetPath, childTarget);
            }
            else
            {
                using var input = assets.Open(childAssetPath);
                using var output = new FileStream(childTarget, FileMode.Create, FileAccess.Write, FileShare.None);
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    output.Write(buffer, 0, read);
                count++;
            }
        }

        return count;
    }

    private static string ComputeApkStamp(Context context)
    {
        try
        {
            var pm = context.PackageManager;
            var pkg = context.PackageName;
            if (pm != null && !string.IsNullOrEmpty(pkg))
            {
                PackageInfo? info = OperatingSystem.IsAndroidVersionAtLeast(33)
                    ? pm.GetPackageInfo(pkg, PackageManager.PackageInfoFlags.Of(0L))
#pragma warning disable CA1422
                    : pm.GetPackageInfo(pkg, 0);
#pragma warning restore CA1422
                if (info != null)
                {
                    long code = OperatingSystem.IsAndroidVersionAtLeast(28)
                        ? info.LongVersionCode
#pragma warning disable CA1422
                        : info.VersionCode;
#pragma warning restore CA1422
                    return $"v{code}:{info.VersionName}:{info.LastUpdateTime}";
                }
            }
        }
        catch { }
        return "v1:fallback";
    }

    private static void SafeDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch { }
    }
}

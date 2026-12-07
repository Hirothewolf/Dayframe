using System.Text;
using System.Text.RegularExpressions;

namespace RuntimeLab.Storage;

public static partial class ContentPath
{
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        path = path.Replace('\\', '/');
        var parts = path.Split('/');
        if (path.Length > 1024 || parts.Length > 64) throw new InvalidDataException("Content path is too long.");
        foreach (var part in parts)
        {
            if (part.Length == 0 || part.Length > 255 || part is "." or ".."
                || part.EndsWith('.') || part.EndsWith(' ')
                || part.Any(c => c < 32 || "<>:\"|?*".Contains(c))
                || DeviceName().IsMatch(part.Split('.')[0]))
                throw new InvalidDataException($"Unsafe content path: {path}");
        }
        return path;
    }

    public static string Key(string path) => Normalize(path).Normalize(NormalizationForm.FormC).ToUpperInvariant();

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]|CONIN\$|CONOUT\$)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();
}

internal static class LocalPaths
{
    internal static string Root(string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        NoLinks(full);
        return full;
    }

    internal static bool Within(string parent, string candidate) =>
        candidate.Equals(parent, StringComparison.OrdinalIgnoreCase)
        || candidate.StartsWith(Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar,
            StringComparison.OrdinalIgnoreCase);

    internal static void Disjoint(string first, string second)
    {
        if (Within(first, second) || Within(second, first))
            throw new InvalidDataException("Source and workspace must be separate, non-nested directories.");
    }

    internal static string Resolve(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, ContentPath.Normalize(relative).Replace('/', Path.DirectorySeparatorChar)));
        if (!Within(root, full)) throw new InvalidDataException("Path escaped its root.");
        NoLinks(full);
        return full;
    }

    // Check ancestors as well: a regular file below a junction is still redirected.
    // This is not an OS sandbox against a concurrent adversarial link replacement.
    internal static void NoLinks(string full)
    {
        for (string? current = Path.GetFullPath(full); current != null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links and junctions are not accepted.");
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    internal static void Id(string id)
    {
        if (!Guid.TryParseExact(id, "N", out var parsed) || parsed.ToString("N") != id)
            throw new InvalidDataException("Expected a lowercase 32-character installation/profile ID.");
    }
}

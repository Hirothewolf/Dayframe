using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace RuntimeLab.Storage;

public static class Inventory
{
    private static readonly HashSet<string> ExcludedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".sys", ".bat", ".cmd", ".ps1", ".psm1", ".psd1",
        ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".msi", ".msp",
        ".scr", ".cpl", ".lnk", ".url", ".reg", ".cab", ".hdr", ".ex_", ".inx"
    };

    public static SourceInventory Inspect(string source, CancellationToken cancellation = default,
        Action<ImportProgress>? progress = null)
    {
        source = LocalPaths.Root(source);
        // Fail before a recursive walk of installer media or an arbitrary parent folder.
        var roots = Directory.EnumerateDirectories(source).Select(Path.GetFileName).ToArray();
        if (!roots.Any(x => string.Equals(x, "GameData", StringComparison.OrdinalIgnoreCase))
            || !roots.Any(x => x != null && IsNeighborhoodDirectory(x)))
            throw new InvalidDataException("Expected extracted game data with GameData and UserData folders; installer media is not supported.");
        var inventory = Scan(source, excludePrograms: true, cancellation, progress);
        var neighborhood = inventory.Files.FirstOrDefault(x =>
            x.Path.Split('/') is [var dir, var file] && IsNeighborhoodDirectory(dir)
            && file.Equals("Neighborhood.iff", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("No UserData*/Neighborhood.iff was found.");
        var far = inventory.Files.FirstOrDefault(x => x.Path.EndsWith(".far", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("No FAR archive was found.");
        using (var stream = Open(source, neighborhood.Path))
        {
            Span<byte> header = stackalloc byte[60];
            stream.ReadExactly(header);
            var text = Encoding.ASCII.GetString(header);
            if (!text.StartsWith("IFF FILE 2.5:TYPE FOLLOWED BY SIZE", StringComparison.Ordinal)
                && !text.StartsWith("IFF FILE 2.0:TYPE FOLLOWED BY SIZE", StringComparison.Ordinal))
                throw new InvalidDataException("Neighborhood.iff has an unsupported IFF header.");
        }
        using (var stream = Open(source, far.Path))
        {
            Span<byte> header = stackalloc byte[16];
            stream.ReadExactly(header);
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
            if (!header[..8].SequenceEqual("FAR!byAZ"u8)
                || BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) != 1
                || offset < 16 || offset > stream.Length - 4)
                throw new InvalidDataException("The sampled FAR archive has an invalid header/table offset.");
        }
        return inventory;
    }

    public static bool IsNeighborhoodDirectory(string name) =>
        name.Equals("UserData", StringComparison.OrdinalIgnoreCase)
        || (name.StartsWith("UserData", StringComparison.OrdinalIgnoreCase)
            && name.Length > 8 && name[8..].All(char.IsAsciiDigit)
            && int.TryParse(name[8..], out var number) && number >= 2
            && number.ToString(System.Globalization.CultureInfo.InvariantCulture) == name[8..]);

    internal static SourceInventory Scan(string root, bool excludePrograms, CancellationToken cancellation,
        Action<ImportProgress>? progress = null)
    {
        var files = new List<ContentEntry>();
        var excluded = new List<string>();
        var directories = new List<string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out var dir))
        {
            LocalPaths.NoLinks(dir);
            foreach (var path in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
            {
                cancellation.ThrowIfCancellationRequested();
                LocalPaths.NoLinks(path);
                var relative = ContentPath.Normalize(Path.GetRelativePath(root, path));
                if (!names.Add(ContentPath.Key(relative))) throw new InvalidDataException($"Case/Unicode collision: {relative}");
                if (Directory.Exists(path)) { directories.Add(relative); pending.Push(path); continue; }
                if (excludePrograms && ExcludedExtensions.Contains(Path.GetExtension(relative)))
                {
                    excluded.Add(relative);
                    continue;
                }
                using var input = Open(root, relative);
                files.Add(Hash(input, relative, cancellation, progress));
            }
        }
        return new SourceInventory(files.OrderBy(x => x.Path, StringComparer.Ordinal).ToArray(),
            excluded.Order(StringComparer.Ordinal).ToArray(), directories.Order(StringComparer.Ordinal).ToArray());
    }

    internal static FileStream Open(string root, string relative) =>
        new(LocalPaths.Resolve(root, relative), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

    internal static ContentEntry Hash(Stream stream, string relative, CancellationToken cancellation,
        Action<ImportProgress>? progress = null, Stream? copyTo = null)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        long length = 0;
        int read;
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            read = stream.Read(buffer);
            if (read == 0) break;
            hash.AppendData(buffer, 0, read);
            copyTo?.Write(buffer, 0, read);
            length += read;
            progress?.Invoke(new ImportProgress(copyTo == null ? "hash" : "copy", relative, length));
        }
        return new ContentEntry(relative, length, Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant());
    }

    internal static void ValidateEntries(ContentEntry[] entries, string[] directories)
    {
        if (entries == null || entries.Length == 0) throw new InvalidDataException("Empty snapshot manifest.");
        var files = new HashSet<string>(StringComparer.Ordinal);
        var spellings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (directories == null || directories.Distinct(StringComparer.Ordinal).Count() != directories.Length)
            throw new InvalidDataException("Missing or duplicate manifest directories.");
        var directoryNames = new HashSet<string>(directories, StringComparer.Ordinal);
        var directoryKeys = new HashSet<string>(directories.Select(ContentPath.Key), StringComparer.Ordinal);
        foreach (var dir in directories)
        {
            if (dir != ContentPath.Normalize(dir) || !spellings.TryAdd(ContentPath.Key(dir), dir))
                throw new InvalidDataException("Directory name collision in manifest.");
        }
        foreach (var entry in entries)
        {
            if (entry == null || entry.Path != ContentPath.Normalize(entry.Path) || entry.Length < 0
                || entry.Sha256 == null || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid manifest entry.");
            if (!files.Add(ContentPath.Key(entry.Path))) throw new InvalidDataException("Duplicate manifest path.");
            var parts = entry.Path.Split('/');
            for (var i = 1; i <= parts.Length; i++)
            {
                var name = string.Join('/', parts.Take(i));
                var key = ContentPath.Key(name);
                if (spellings.TryGetValue(key, out var existing) && existing != name)
                    throw new InvalidDataException("Case/Unicode collision in manifest.");
                spellings[key] = name;
            }
        }
        foreach (var entry in entries)
        {
            if (directoryKeys.Contains(ContentPath.Key(entry.Path)))
                throw new InvalidDataException("File/directory collision.");
            var path = entry.Path;
            while (path.Contains('/'))
            {
                path = path[..path.LastIndexOf('/')];
                if (files.Contains(ContentPath.Key(path))) throw new InvalidDataException("File/directory collision.");
                if (!directoryNames.Contains(path)) throw new InvalidDataException("Missing parent directory in manifest.");
            }
        }
        foreach (var directory in directories)
        {
            var path = directory;
            while (path.Contains('/'))
            {
                path = path[..path.LastIndexOf('/')];
                if (!directoryNames.Contains(path)) throw new InvalidDataException("Missing parent directory in manifest.");
            }
        }
    }
}

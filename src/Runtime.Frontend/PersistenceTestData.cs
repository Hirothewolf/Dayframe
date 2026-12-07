using System.Security.Cryptography;
using System.Text.Json;

namespace RuntimeLab.Frontend;

// M8 explicitly authorizes disposable save copies. No installation/base-data copy is made.
internal static class PersistenceTestData
{
    public static string Prepare(string source, string output)
    {
        NavigationScenario.RequireExternalOutput(output);
        RejectLinks(source);
        var destination = Path.Combine(output, "users");
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Disposable save destination already exists; use a fresh test output.");
        Directory.CreateDirectory(destination);
        foreach (var name in new[] { "UserData", "UserData2" })
        {
            var folder = Path.Combine(source, name);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Prepared neighborhood missing: " + name);
            CopyDirectory(folder, Path.Combine(destination, name));
        }
        var config = Path.Combine(source, "config.ini");
        if (File.Exists(config)) CopyVerified(config, Path.Combine(destination, "config.ini"));
        File.WriteAllText(Path.Combine(output, "disposable-seed-hashes.json"), JsonSerializer.Serialize(
            Inventory(destination), new JsonSerializerOptions { WriteIndented = true }));
        return destination;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var item in new DirectoryInfo(source).EnumerateFileSystemInfos())
        {
            if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked save entry: " + item.FullName);
            var target = Path.Combine(destination, item.Name);
            if ((item.Attributes & FileAttributes.Directory) != 0) CopyDirectory(item.FullName, target);
            else CopyVerified(item.FullName, target);
        }
    }

    private static void CopyVerified(string source, string destination)
    {
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using (var target = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            input.CopyTo(target);
        input.Position = 0;
        var original = SHA256.HashData(input);
        using var copied = File.OpenRead(destination);
        if (!original.SequenceEqual(SHA256.HashData(copied))) throw new IOException("Disposable seed hash mismatch.");
    }

    public static Dictionary<string, string> Inventory(string root)
    {
        RejectLinks(root);
        var result = new Dictionary<string, string>();
        void Walk(string directory)
        {
            foreach (var item in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if ((item.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked save entry.");
                if ((item.Attributes & FileAttributes.Directory) != 0) Walk(item.FullName);
                else
                {
                    using var stream = File.OpenRead(item.FullName);
                    result[Path.GetRelativePath(root, item.FullName)] = Convert.ToHexString(SHA256.HashData(stream));
                }
            }
        }
        Walk(root);
        return result;
    }

    private static void RejectLinks(string path)
    {
        for (var item = new DirectoryInfo(Path.GetFullPath(path)); item != null; item = item.Parent)
            if (item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked save ancestor: " + item.FullName);
    }
}

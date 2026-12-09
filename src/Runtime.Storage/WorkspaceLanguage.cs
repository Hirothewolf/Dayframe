using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RuntimeLab.Storage;

public sealed record ResolvedLanguage(string Tag, byte Code, string Source);

public sealed record WorkspaceSettings(int Schema, string Language);

public static class WorkspaceLanguage
{
    public const string DefaultTag = "pt-BR";
    public const byte DefaultCode = 14;
    public const string FallbackTag = "en";
    public const byte FallbackCode = 1;
    private const int CurrentSchema = 1;
    private const long MaxSettingsBytes = 64 * 1024;

    private static readonly JsonSerializerOptions SettingsJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private static readonly (string Tag, byte Code)[] CanonicalTable =
    [
        ("en", 1),
        ("en-GB", 2),
        ("fr", 3),
        ("de", 4),
        ("it", 5),
        ("es", 6),
        ("nl", 7),
        ("da", 8),
        ("sv", 9),
        ("no", 10),
        ("fi", 11),
        ("he", 12),
        ("ru", 13),
        ("pt-BR", 14),
        ("ja", 15),
        ("pl", 16),
        ("zh-CN", 17),
        ("zh-TW", 18),
        ("th", 19),
        ("ko", 20),
        ("sk", 21)
    ];

    private static readonly Dictionary<string, (string Tag, byte Code)> CanonicalByTag =
        CanonicalTable.ToDictionary(x => x.Tag, x => x, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] BetaSelectorTagList =
    [
        "en", "fr", "de", "it", "es", "nl", "da", "sv", "no", "fi", "pt-BR", "pl"
    ];

    private static readonly HashSet<string> BetaSelectorSet =
        new(BetaSelectorTagList, StringComparer.OrdinalIgnoreCase);

    public static IReadOnlyList<string> BetaSelectorTags => BetaSelectorTagList;

    public static bool TryParseTag(string? raw, out string canonicalTag, out byte code)
    {
        canonicalTag = string.Empty;
        code = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var normalized = raw.Trim().Replace('_', '-');
        if (CanonicalByTag.TryGetValue(normalized, out var direct))
        {
            canonicalTag = direct.Tag;
            code = direct.Code;
            return true;
        }

        if (normalized.Equals("pt", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("pt-", StringComparison.OrdinalIgnoreCase))
        {
            canonicalTag = "pt-BR";
            code = 14;
            return true;
        }

        if (normalized.Equals("nb", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("nb-", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("nn", StringComparison.OrdinalIgnoreCase)
            || normalized.StartsWith("nn-", StringComparison.OrdinalIgnoreCase))
        {
            canonicalTag = "no";
            code = 10;
            return true;
        }

        if (normalized.Equals("en-US", StringComparison.OrdinalIgnoreCase))
        {
            canonicalTag = "en";
            code = 1;
            return true;
        }

        if (normalized.StartsWith("zh-Hans", StringComparison.OrdinalIgnoreCase))
        {
            canonicalTag = "zh-CN";
            code = 17;
            return true;
        }

        if (normalized.StartsWith("zh-Hant", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("zh-HK", StringComparison.OrdinalIgnoreCase))
        {
            canonicalTag = "zh-TW";
            code = 18;
            return true;
        }

        var dash = normalized.IndexOf('-');
        if (dash > 0)
        {
            var baseTag = normalized[..dash];
            if (CanonicalByTag.TryGetValue(baseTag, out var baseEntry))
            {
                canonicalTag = baseEntry.Tag;
                code = baseEntry.Code;
                return true;
            }
        }

        return false;
    }

    public static ResolvedLanguage MapSystemCultureToBetaSelector(string? cultureName)
    {
        if (TryParseTag(cultureName, out var tag, out var code))
        {
            if (tag.Equals("en-GB", StringComparison.OrdinalIgnoreCase))
                return new ResolvedLanguage(FallbackTag, FallbackCode, "system");
            if (BetaSelectorSet.Contains(tag))
                return new ResolvedLanguage(tag, code, "system");
        }
        return new ResolvedLanguage(FallbackTag, FallbackCode, "system");
    }

    public static bool TryReadSettings(string workspaceRoot, out string canonicalTag, out byte code)
    {
        canonicalTag = string.Empty;
        code = 0;
        var root = LocalPaths.Root(workspaceRoot);
        var path = LocalPaths.Resolve(root, "settings.json");
        if (!File.Exists(path)) return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxSettingsBytes) return false;
            var settings = JsonSerializer.Deserialize<WorkspaceSettings>(stream, SettingsJson);
            if (settings == null || settings.Schema != CurrentSchema) return false;
            return TryParseTag(settings.Language, out canonicalTag, out code);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static void WriteSettings(string workspaceRoot, string languageTag)
    {
        if (!TryParseTag(languageTag, out var canonicalTag, out _))
            throw new ArgumentException($"Unsupported language tag: '{languageTag}'.", nameof(languageTag));

        var root = LocalPaths.Root(workspaceRoot);
        Directory.CreateDirectory(root);
        var target = LocalPaths.Resolve(root, "settings.json");
        var temp = LocalPaths.Resolve(root, $"settings.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new WorkspaceSettings(CurrentSchema, canonicalTag), SettingsJson);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (IOException) { }
            }
        }
    }

    public static ResolvedLanguage Resolve(
        string? workspaceRoot,
        string? envLanguage,
        bool allowSystemLanguage = false,
        string? systemCultureName = null)
    {
        if (!string.IsNullOrWhiteSpace(envLanguage))
        {
            if (TryParseTag(envLanguage, out var envTag, out var envCode))
                return new ResolvedLanguage(envTag, envCode, "env");
            Console.Error.WriteLine($"[i18n] Ignoring unrecognized DAYFRAME_LANG='{envLanguage}'.");
        }

        if (!string.IsNullOrWhiteSpace(workspaceRoot)
            && TryReadSettings(workspaceRoot, out var settingsTag, out var settingsCode))
        {
            return new ResolvedLanguage(settingsTag, settingsCode, "settings.json");
        }

        if (allowSystemLanguage)
            return MapSystemCultureToBetaSelector(systemCultureName ?? CultureInfo.CurrentUICulture.Name);

        return new ResolvedLanguage(DefaultTag, DefaultCode, "default");
    }

    public static void EnsureSessionConfigLanguage(string userDataDirectory, byte languageCode)
    {
        var root = LocalPaths.Root(userDataDirectory);
        Directory.CreateDirectory(root);
        var configPath = LocalPaths.Resolve(root, "config.ini");
        var temp = LocalPaths.Resolve(root, $"config.{Guid.NewGuid():N}.tmp");
        var newLine = $"LanguageCode={languageCode.ToString(CultureInfo.InvariantCulture)}";

        List<string> lines;
        if (!File.Exists(configPath))
        {
            lines =
            [
                "# FreeSO Settings File. Properties are self explanatory.",
                newLine
            ];
        }
        else
        {
            lines = new List<string>(File.ReadAllLines(configPath));
            var updated = false;
            for (var i = 0; i < lines.Count; i++)
            {
                var trimmed = lines[i].Trim();
                if (trimmed.Length == 0 || trimmed[0] == '#' || trimmed[0] == '[') continue;
                var eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                var key = trimmed[..eq].Trim();
                if (key.Equals("LanguageCode", StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = newLine;
                    updated = true;
                }
            }
            if (!updated) lines.Add(newLine);
        }

        var utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, utf8NoBom))
            {
                foreach (var line in lines) writer.WriteLine(line);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, configPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                try { File.Delete(temp); }
                catch (IOException) { }
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.IO;
using FSO.Common;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;

namespace FSO.Client.GameContent
{
    public sealed class DayframeLocaleRules
    {
        private readonly STRLangCode Lang;

        public bool Use24HourClock { get; }
        public CultureInfo NumberCulture { get; }

        public DayframeLocaleRules(STRLangCode lang)
        {
            Lang = lang;
            Use24HourClock = lang != STRLangCode.EnglishUS;
            NumberCulture = ResolveNumberCulture(lang);
        }

        private static CultureInfo ResolveNumberCulture(STRLangCode lang)
        {
            switch (lang)
            {
                case STRLangCode.Portuguese: return CultureInfo.GetCultureInfo("pt-BR");
                case STRLangCode.Spanish: return CultureInfo.GetCultureInfo("es-ES");
                case STRLangCode.French: return CultureInfo.GetCultureInfo("fr-FR");
                case STRLangCode.German: return CultureInfo.GetCultureInfo("de-DE");
                case STRLangCode.Italian: return CultureInfo.GetCultureInfo("it-IT");
                case STRLangCode.Dutch: return CultureInfo.GetCultureInfo("nl-NL");
                case STRLangCode.Danish: return CultureInfo.GetCultureInfo("da-DK");
                case STRLangCode.Swedish: return CultureInfo.GetCultureInfo("sv-SE");
                case STRLangCode.Norwegian: return CultureInfo.GetCultureInfo("nb-NO");
                case STRLangCode.Finish: return CultureInfo.GetCultureInfo("fi-FI");
                case STRLangCode.Polish: return CultureInfo.GetCultureInfo("pl-PL");
                default: return CultureInfo.InvariantCulture;
            }
        }

        public string FormatClockTime(int hour, int min)
        {
            if (Use24HourClock)
            {
                return hour.ToString().PadLeft(2, '0') + ":" + min.ToString().PadLeft(2, '0');
            }
            string suffix = (hour > 11) ? "PM" : "AM";
            int h12 = hour % 12;
            if (h12 == 0) h12 = 12;
            return h12.ToString() + ":" + min.ToString().PadLeft(2, '0') + " " + suffix;
        }

        public string FormatShortHour(int time)
        {
            if (Lang == STRLangCode.Portuguese) return $"{time:00}h";
            if (Use24HourClock) return $"{time:00}:00";
            int h = time % 12;
            if (h == 0) h = 12;
            return h + ((time >= 12) ? "pm" : "am");
        }

        public string FormatClockHour(int time)
        {
            if (Use24HourClock) return $"{time:00}:00";
            int h = time % 12;
            if (h == 0) h = 12;
            return $"{h}:00 " + ((time >= 12) ? "PM" : "AM");
        }

        public string[] GetFloorNames()
        {
            return new[]
            {
                ContentStrings.Tr("@floor.1"),
                ContentStrings.Tr("@floor.2"),
                ContentStrings.Tr("@floor.3"),
                ContentStrings.Tr("@floor.4"),
                ContentStrings.Tr("@floor.5")
            };
        }

        public string NormalizeBuildSubcategoryLabel(string str)
        {
            if (string.IsNullOrEmpty(str)) return str;
            if (Lang == STRLangCode.Portuguese)
            {
                if (str.StartsWith("Ferramenta ", StringComparison.OrdinalIgnoreCase))
                    str = str.Substring("Ferramenta ".Length).Trim();
                if (str.Equals("Parede & Cerca", StringComparison.OrdinalIgnoreCase))
                    return "Paredes e Cercas";
                return str;
            }
            return str;
        }
    }

    public class ContentStrings
    {
        private static readonly object LangLock = new object();
        private static int LoadedLangCode = -1;
        private static Dictionary<string, string> EnglishTable = new Dictionary<string, string>(StringComparer.Ordinal);
        private static Dictionary<string, string> ActiveTable = new Dictionary<string, string>(StringComparer.Ordinal);
        private static DayframeLocaleRules CurrentLocale = new DayframeLocaleRules(STRLangCode.EnglishUS);

        private Dictionary<string, Dictionary<string, Dictionary<string, string>>> StringTable;
        public static bool TS1;

        public ContentStrings()
        {
            EnsureLanguageTablesLoaded();
            StringTable = new Dictionary<string, Dictionary<string, Dictionary<string, string>>>();
            var langdir = GlobalSettings.Default.CurrentLang.ToLowerInvariant() + ".dir";

            if (TS1)
            {
                LoadTS1();
            }
            else
            {
                var tsodir = Path.Combine(GlobalSettings.Default.StartupPath, @"gamedata/uitext/");

                if (Directory.Exists(Path.Combine(tsodir, langdir)))
                    Load("UIText", Path.Combine(tsodir, langdir));
                else
                    Load("UIText", Path.Combine(tsodir, "english.dir"));
            }
            var fsodir = Path.Combine(FSOEnvironment.ContentDir, "UI/uitext/");
            if (Directory.Exists(Path.Combine(fsodir, langdir)))
                Load("UIText", Path.Combine(fsodir, langdir));
            else if (Directory.Exists(Path.Combine(fsodir, "english.dir")))
                Load("UIText", Path.Combine(fsodir, "english.dir"));
            ApplyLocalizedFSOOverrides();
        }

        public static string ActiveLanguageTag => MapLanguageTag((STRLangCode)GlobalSettings.Default.LanguageCode);

        public static DayframeLocaleRules Locale
        {
            get
            {
                EnsureLanguageTablesLoaded();
                return CurrentLocale;
            }
        }

        private static string MapLanguageTag(STRLangCode lang)
        {
            switch (lang)
            {
                case STRLangCode.EnglishUS: return "en";
                case STRLangCode.EnglishUK: return "en-GB";
                case STRLangCode.French: return "fr";
                case STRLangCode.German: return "de";
                case STRLangCode.Italian: return "it";
                case STRLangCode.Spanish: return "es";
                case STRLangCode.Dutch: return "nl";
                case STRLangCode.Danish: return "da";
                case STRLangCode.Swedish: return "sv";
                case STRLangCode.Norwegian: return "no";
                case STRLangCode.Finish: return "fi";
                case STRLangCode.Hebrew: return "he";
                case STRLangCode.Russian: return "ru";
                case STRLangCode.Portuguese: return "pt-BR";
                case STRLangCode.Japanese: return "ja";
                case STRLangCode.Polish: return "pl";
                case STRLangCode.SimplifiedChinese: return "zh-CN";
                case STRLangCode.TraditionalChinese: return "zh-TW";
                case STRLangCode.Thai: return "th";
                case STRLangCode.Korean: return "ko";
                case STRLangCode.Slovak: return "sk";
                default: return "en";
            }
        }

        public static Dictionary<string, string> LoadLanguageTable(string tag)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(tag)) return result;

            string primaryPath = Path.Combine(FSOEnvironment.ContentDir ?? "Content/", "lang", $"{tag}.json");
            string resolvedPath = File.Exists(primaryPath)
                ? primaryPath
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Content", "lang", $"{tag}.json");

            if (!File.Exists(resolvedPath)) return result;

            try
            {
                string json = File.ReadAllText(resolvedPath, Encoding.UTF8);
                using (var doc = JsonDocument.Parse(json))
                {
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            if (prop.Value.ValueKind == JsonValueKind.String)
                            {
                                result[prop.Name] = prop.Value.GetString() ?? "";
                            }
                        }
                    }
                }
            }
            catch
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            return result;
        }

        private static void EnsureLanguageTablesLoaded()
        {
            int code = GlobalSettings.Default.LanguageCode;
            if (LoadedLangCode == code && CurrentLocale != null) return;

            lock (LangLock)
            {
                code = GlobalSettings.Default.LanguageCode;
                if (LoadedLangCode == code && CurrentLocale != null) return;

                if (EnglishTable == null || EnglishTable.Count == 0)
                {
                    EnglishTable = LoadLanguageTable("en");
                }

                var lang = (STRLangCode)code;
                string tag = MapLanguageTag(lang);
                ActiveTable = tag == "en" ? EnglishTable : LoadLanguageTable(tag);
                CurrentLocale = new DayframeLocaleRules(lang);
                LoadedLangCode = code;
            }
        }

        public static string Tr(string key)
        {
            if (string.IsNullOrEmpty(key)) return key ?? "";
            EnsureLanguageTablesLoaded();
            if (ActiveTable != null && ActiveTable.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val))
                return val;
            if (EnglishTable != null && EnglishTable.TryGetValue(key, out var enVal) && !string.IsNullOrEmpty(enVal))
                return enVal;
            return key;
        }

        public static string TrFormat(string key, params object[] args)
        {
            return string.Format(CultureInfo.InvariantCulture, Tr(key), args);
        }

        public static string LocalizeUI(string en, string pt)
        {
            EnsureLanguageTablesLoaded();
            if ((ActiveTable != null && ActiveTable.Count > 0) || (EnglishTable != null && EnglishTable.Count > 0))
                return Tr(en);
            return GlobalSettings.Default.LanguageCode == (byte)STRLangCode.Portuguese ? pt : en;
        }

        private void ApplyLocalizedFSOOverrides()
        {
            if (!StringTable.TryGetValue("UIText", out var table))
            {
                table = new Dictionary<string, Dictionary<string, string>>();
                StringTable["UIText"] = table;
            }
            if (!table.TryGetValue("f102", out var motives))
            {
                motives = new Dictionary<string, string>();
                table["f102"] = motives;
            }
            motives["1"] = Tr("@fso.f102.1");
            motives["2"] = Tr("@fso.f102.2");
            motives["3"] = Tr("@fso.f102.3");
            motives["4"] = Tr("@fso.f102.4");
            motives["5"] = Tr("@fso.f102.5");
            motives["6"] = Tr("@fso.f102.6");
            motives["7"] = Tr("@fso.f102.7");
            motives["8"] = Tr("@fso.f102.8");

            if (!table.TryGetValue("f100", out var generic))
            {
                generic = new Dictionary<string, string>();
                table["f100"] = generic;
            }
            generic["2"] = Tr("@fso.f100.2");
            generic["3"] = Tr("@fso.f100.3");
            generic["7"] = Tr("@fso.f100.7");
        }
        private void UnusedCtorEnd() {
        }

        public string this[string dir, string table, string id]
        {
            get
            {
                return GetString(dir, table, id);
            }
        }

        /// <summary>
        /// Gets a string in the specified table with the specified ID.
        /// </summary>
        /// <param name="table">Name of string table (*.cst).</param>
        /// <param name="id">ID of string.</param>
        /// <returns>The retrieved string, or null if not found.</returns>
        public string GetString(string table, string id)
        {
            return GetString("UIText", table, id) ?? "";
        }

        /// <summary>
        /// Gets a string from the specified directory in the specified table with the specified ID.
        /// </summary>
        /// <param name="dir">Directory containing string table.</param>
        /// <param name="table">Name of string table (*.cst).</param>
        /// <param name="id">ID of string.</param>
        /// <returns>The retrieved string, or null if not found.</returns>
        public string GetString(string dir, string table, string id)
        {
            string value = "***MISSING***";
            if (StringTable.ContainsKey(dir))
            {
                if (StringTable[dir].ContainsKey(table))
                {
                    StringTable[dir][table].TryGetValue(id, out value);
                }
            }

            return value;
        }

        /// <summary>
        /// Gets a string from the specified table with the specified ID, and replaces %d and %s with the
        /// arguments passed.
        /// </summary>
        /// <param name="table">Table to retrieve string from.</param>
        /// <param name="id">ID of string.</param>
        /// <param name="args">Args with which to replace %d and %s in the retrieved string.</param>
        /// <returns>The retrieved string containing the arguments passed.</returns>
        public string GetString(string table, string id, string[] args)
        {
            string ArgsStr = GetString("UIText", table, id);

            if (ArgsStr != null)
            {
                StringBuilder SBuilder = new StringBuilder();
                int ArgsCounter = 0;

                for (int i = 0; i < ArgsStr.Length; i++)
                {
                    var c = ArgsStr[i];
                    if (c == '%' && i < ArgsStr.Length-1 && (ArgsStr[i+1] == 's' || ArgsStr[i+1] == 'd'))
                    {
                        if (ArgsCounter < args.Length)
                        {
                            SBuilder.Append(args[ArgsCounter]);
                            ArgsCounter++;
                            i++; //skip the argument specifier
                        }
                    }
                    else
                        SBuilder.Append(c);
                }

                return SBuilder.ToString();
            }

            return "";
        }

        public void LoadTS1()
        {
            var path = Path.Combine(Content.Content.TS1HybridBasePath, "GameData/UIText.iff");
            var iff = new IffFile(path);

            var dirName = "UIText";
            Dictionary<string, Dictionary<string, string>> table;
            if (!StringTable.TryGetValue(dirName, out table))
            {
                table = new Dictionary<string, Dictionary<string, string>>();
                StringTable.Add(dirName, table);
            }

            var tables = iff.List<STR>();
            foreach (var str in tables)
            {
                var tableData = new Dictionary<string, string>();
                for (int i=0; i<str.Length; i++)
                {
                    // UI language is independent from the simulation's canonical STR language.
                    tableData[i.ToString()] = str.GetString(i, (STRLangCode)GlobalSettings.Default.LanguageCode);
                }
                table[str.ChunkID.ToString()] = tableData; //overwrites previous.
            }
        }

        /// <summary>
        /// Loads all string tables from a specified directory.
        /// </summary>
        /// <param name="dirName">Name of directory containing string tables.</param>
        /// <param name="basePath">Base path of directory.</param>
        public void Load(string dirName, string basePath)
        {
            Dictionary<string, Dictionary<string, string>> table;
            if (!StringTable.TryGetValue(dirName, out table))
            {
                table = new Dictionary<string, Dictionary<string, string>>();
                StringTable.Add(dirName, table);
            }

            var files = Directory.GetFiles(basePath);
            foreach (var file in files)
            {
                var tableID = Path.GetFileName(file);
                var second_ = tableID.IndexOf("_", 1);
                if (second_ == -1) return;

                tableID = tableID.Substring(1, second_ - 1);

                var tableData = new Dictionary<string, string>();

                var contentLines = File.ReadAllLines(file).ToList();
                /** Expected pattern: {digit} ^ {TXT} ^ **/

                var io = 0;
                var pos = 0;
                var index = 0;

                for (int i = 0; i < contentLines.Count; i++){
                    var line = contentLines[i];
                    if (line.StartsWith("//"))
                    {
                        /** Remove comment **/
                        contentLines.RemoveAt(i);
                        i--;
                    }
                }

                var content = String.Join("\r\n", contentLines.ToArray());

                while ((pos = content.IndexOf("^", io)) != -1)
                {
                    var id = content.Substring(io, pos - io).Trim();
                    var lastLB = id.LastIndexOf("\r\n");
                    if (lastLB != -1)
                    {
                        id = id.Substring(lastLB + 2).Trim();
                    }
                    var endPOW = content.IndexOf("^", pos + 1);
                    if (endPOW == -1) { break; }

                    pos++;
                    var strValue = content.Substring(pos, endPOW - pos);
                    io = endPOW + 1;
                    if (id.Length == 0)
                    {
                        id = index.ToString();
                    }

                    tableData[id] = strValue;
                    index++;
                }

                table[tableID] = tableData; //overwrites previous.
            }
        }
    }
}

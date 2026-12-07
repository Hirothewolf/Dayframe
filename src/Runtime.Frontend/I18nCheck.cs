using System.Text.RegularExpressions;
using FSO.Client;
using FSO.Client.GameContent;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Model;
using FSO.SimAntics.Primitives;
using RuntimeLab.Storage;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Opt-in DF-I18N-01a/b/c / Spec §10 A13a/b/c verification (DAYFRAME_I18N_CHECK=1 on --smoke, disposable saves):
// verifies GlobalSettings.LanguageCode, STR.DisplayLangCode, STR.DefaultLangCode, session config.ini,
// UIText.iff strings, lot 7 CTSS object names, lot 7 refrigerator pie menu, Dayframe lang JSON tables & UI,
// walls/floors/pool Build.iff localization, object dialog localization, and preserved Neighborhood.iff FAMs sets.
internal sealed class I18nCheck(ResolvedLanguage expected)
{
    public static bool Enabled => Environment.GetEnvironmentVariable("DAYFRAME_I18N_CHECK") == "1";

    private int pass;
    private int fail;

    public bool Finished { get; private set; }
    public bool Passed => Finished && fail == 0;

    private void Check(string tag, bool ok, string detail)
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"[i18n-check] {(ok ? "PASS" : "FAIL")} {tag}: {detail}");
    }

    public void Run(TS1GameScreen screen, FrontendReport report)
    {
        if (Finished) return;
        var expectedLang = (STRLangCode)expected.Code;
        var vm = screen.vm;

        var anyLot = Environment.GetEnvironmentVariable("DAYFRAME_I18N_ANY_LOT") == "1";
        Check("lot7", (anyLot ? report.LotId > 0 : report.LotId == 7) && vm != null && vm.Ready,
            $"lot={report.LotId}, vmReady={vm?.Ready ?? false}, resolved={expected.Tag}({expected.Code}) source={expected.Source}");
        Check("language-code", GlobalSettings.Default.LanguageCode == expected.Code,
            $"GlobalSettings.LanguageCode={GlobalSettings.Default.LanguageCode}, expected={expected.Code}");
        Check("display-lang", STR.DisplayLangCode == expectedLang,
            $"STR.DisplayLangCode={STR.DisplayLangCode}, expected={expectedLang}");
        Check("default-lang", STR.DefaultLangCode == STRLangCode.EnglishUS,
            $"STR.DefaultLangCode={STR.DefaultLangCode} (canonical simulation language must stay EnglishUS)");

        var storedCode = new GlobalSettings(GlobalSettings.Default.ActivePath).LanguageCode;
        Check("config-ini", storedCode == expected.Code,
            $"stored LanguageCode={storedCode} in '{GlobalSettings.Default.ActivePath}', expected={expected.Code}");

        // Check UIText.iff strings loaded by ContentStrings.LoadTS1
        var uiTextPath = Path.Combine(FSO.Content.Content.TS1HybridBasePath, "GameData", "UIText.iff");
        var uiIff = new IffFile(uiTextPath);
        var str142 = uiIff.Get<STR>(142);
        var str145 = uiIff.Get<STR>(145);
        var want142 = str142?.GetString(2, expectedLang);
        var want145 = str145?.GetString(59, expectedLang);
        var got142 = GameFacade.Strings.GetString("142", "2");
        var got145 = GameFacade.Strings.GetString("145", "59");
        var en142 = str142?.GetString(2, STRLangCode.EnglishUS);
        var pt142 = str142?.GetString(2, STRLangCode.Portuguese);
        var en145 = str145?.GetString(59, STRLangCode.EnglishUS);
        var pt145 = str145?.GetString(59, STRLangCode.Portuguese);
        var uiDistinct = expectedLang switch
        {
            STRLangCode.Portuguese => got142 != en142 && got145 != en145,
            STRLangCode.EnglishUS => got142 != pt142 && got145 != pt145,
            STRLangCode.Spanish => got142 != en142 && got142 != pt142 && got145 != en145 && got145 != pt145,
            _ => true
        };
        Check("uitext", !string.IsNullOrEmpty(want142) && !string.IsNullOrEmpty(want145)
                && got142 == want142 && got145 == want145 && uiDistinct,
            $"142/2='{got142}' (want '{want142}'), 145/59='{got145}' (want '{want145}'), distinct={uiDistinct}");

        if (vm == null || !vm.Ready)
        {
            Finish();
            return;
        }

        // Check CTSS object names on lot 7
        var ctssCount = 0;
        var ctssMismatches = 0;
        var distinctFromEn = 0;
        var distinctFromPt = 0;
        var samples = new List<string>();
        foreach (var entity in vm.Entities
            .Where(x => x is not VMAvatar && x.MultitileGroup?.BaseObject == x && x.MultitileGroup.Name == "")
            .OrderBy(x => x.ObjectID))
        {
            var ctss = entity.Object?.Resource?.Get<CTSS>(entity.Object.OBJ.CatalogStringsID);
            if (ctss == null) continue;
            ctssCount++;
            var actual = entity.ToString();
            var want = ctss.GetString(0, expectedLang);
            if (actual != want) ctssMismatches++;
            if (actual != ctss.GetString(0, STRLangCode.EnglishUS)) distinctFromEn++;
            if (actual != ctss.GetString(0, STRLangCode.Portuguese)) distinctFromPt++;
            if (samples.Count < 5) samples.Add($"{entity.ObjectID}:'{actual}'");
        }
        var ctssDistinct = expectedLang switch
        {
            STRLangCode.Portuguese => distinctFromEn > 0,
            STRLangCode.EnglishUS => distinctFromPt > 0,
            STRLangCode.Spanish => distinctFromEn > 0 && distinctFromPt > 0,
            _ => true
        };
        Check("lot7-ctss", ctssCount > 0 && ctssMismatches == 0 && ctssDistinct,
            $"count={ctssCount}, mismatches={ctssMismatches}, diffEn={distinctFromEn}, diffPt={distinctFromPt}, samples=[{string.Join(", ", samples)}]");

        // Locate lot 7 refrigerator using canonical English CTSS / OBJD label (language-independent)
        VMEntity? fridge = null;
        CTSS? fridgeCtss = null;
        foreach (var candidate in vm.Entities
            .Where(x => x is not VMAvatar && x.MultitileGroup?.BaseObject == x)
            .OrderBy(x => x.ObjectID))
        {
            var ctss = candidate.Object?.Resource?.Get<CTSS>(candidate.Object.OBJ.CatalogStringsID);
            var enName = ctss?.GetString(0, STRLangCode.EnglishUS) ?? "";
            var chunkLabel = candidate.Object?.OBJ?.ChunkLabel ?? "";
            if (enName.Contains("Fridge", StringComparison.OrdinalIgnoreCase)
                || enName.Contains("Refrigerator", StringComparison.OrdinalIgnoreCase)
                || chunkLabel.Contains("fridge", StringComparison.OrdinalIgnoreCase)
                || chunkLabel.Contains("refriger", StringComparison.OrdinalIgnoreCase))
            {
                fridge = candidate;
                fridgeCtss = ctss;
                break;
            }
        }
        var fridgeName = fridge?.ToString() ?? "";
        var fridgeWant = fridgeCtss?.GetString(0, expectedLang) ?? "";
        var fridgeEn = fridgeCtss?.GetString(0, STRLangCode.EnglishUS) ?? "";
        var fridgePt = fridgeCtss?.GetString(0, STRLangCode.Portuguese) ?? "";
        Check("lot7-fridge", fridge != null && fridgeCtss != null && !string.IsNullOrEmpty(fridgeName) && fridgeName == fridgeWant,
            $"id={fridge?.ObjectID}, name='{fridgeName}', want='{fridgeWant}', en='{fridgeEn}', pt='{fridgePt}'");

        // Check lot 7 refrigerator pie menu for an adult resident Sim
        var familyId = vm.TS1State.CurrentFamily?.ChunkID ?? 0;
        var actor = vm.Entities.OfType<VMAvatar>()
            .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == familyId
                && x.GetPersonData(VMPersonDataVariable.PersonsAge) >= 18)
            .OrderBy(x => x.ObjectID)
            .FirstOrDefault();

        if (fridge == null || actor == null)
        {
            Check("lot7-fridge-menu", false, $"fridge={(fridge != null)}, actor={(actor != null)}");
            Finish();
            return;
        }

        var menu = fridge.GetPieMenu(vm, actor, false, false);
        var expectedSet = CollectMenuStrings(fridge, expectedLang);
        var enSet = CollectMenuStrings(fridge, STRLangCode.EnglishUS);
        var ptSet = CollectMenuStrings(fridge, STRLangCode.Portuguese);

        var anyEmptyOrMissing = menu.Any(m => string.IsNullOrWhiteSpace(m.Name) || m.Name.Contains("***MISSING***", StringComparison.Ordinal));
        var unmatched = menu.Where(m => !MatchesStringSet(m.Name, expectedSet)).Select(m => m.Name).ToArray();
        var diffFromEn = menu.Count(m => !MatchesStringSet(m.Name, enSet));
        var diffFromPt = menu.Count(m => !MatchesStringSet(m.Name, ptSet));
        var menuDistinct = expectedLang switch
        {
            STRLangCode.Portuguese => diffFromEn > 0,
            STRLangCode.EnglishUS => diffFromPt > 0,
            STRLangCode.Spanish => diffFromEn > 0 && diffFromPt > 0,
            _ => true
        };

        Check("lot7-fridge-menu", menu.Count > 0 && !anyEmptyOrMissing && unmatched.Length == 0 && menuDistinct,
            $"actor='{actor.Name}', count={menu.Count}, unmatched={unmatched.Length}, diffEn={diffFromEn}, diffPt={diffFromPt}, entries=[{string.Join(" | ", menu.Select(m => m.Name))}]");

        // A13b: verify Dayframe lang JSON tables (en, pt-BR, es) completeness and placeholder parity
        var enTbl = ContentStrings.LoadLanguageTable("en");
        var ptTbl = ContentStrings.LoadLanguageTable("pt-BR");
        var esTbl = ContentStrings.LoadLanguageTable("es");

        var missingPt = enTbl.Keys.Count(k => !ptTbl.TryGetValue(k, out var v) || string.IsNullOrEmpty(v));
        var missingEn = ptTbl.Keys.Count(k => !enTbl.TryGetValue(k, out var v) || string.IsNullOrEmpty(v));
        var missingEsAt = enTbl.Keys.Where(k => k.StartsWith('@')).Count(k => !esTbl.TryGetValue(k, out var v) || string.IsNullOrEmpty(v));
        var placeholderMismatches = 0;
        foreach (var kv in enTbl)
        {
            var enPh = ExtractPlaceholders(kv.Value);
            if (ptTbl.TryGetValue(kv.Key, out var ptVal) && !string.IsNullOrEmpty(ptVal))
            {
                if (!enPh.SequenceEqual(ExtractPlaceholders(ptVal), StringComparer.Ordinal))
                    placeholderMismatches++;
            }
            if (esTbl.TryGetValue(kv.Key, out var esVal) && !string.IsNullOrEmpty(esVal))
            {
                if (!enPh.SequenceEqual(ExtractPlaceholders(esVal), StringComparer.Ordinal))
                    placeholderMismatches++;
            }
        }
        Check("lang-tables",
            enTbl.Count >= 340 && missingPt == 0 && missingEn == 0 && missingEsAt == 0 && placeholderMismatches == 0,
            $"en={enTbl.Count}, pt={ptTbl.Count}, es={esTbl.Count}, missingPt={missingPt}, missingEn={missingEn}, missingEsAt={missingEsAt}, placeholderMismatches={placeholderMismatches}");

        // A13b: verify Dayframe UI active language strings and locale rules
        var activeTag = ContentStrings.ActiveLanguageTag;
        var activeTbl = expected.Tag switch
        {
            "en" => enTbl,
            "pt-BR" => ptTbl,
            "es" => esTbl,
            _ => ContentStrings.LoadLanguageTable(expected.Tag)
        };
        string LookupExpected(string key) =>
            activeTbl.TryGetValue(key, out var v) && !string.IsNullOrEmpty(v)
                ? v
                : (enTbl.TryGetValue(key, out var ev) ? ev : key);

        var uiMotive = ContentStrings.Tr("@fso.f102.1");
        var uiSkill = ContentStrings.Tr("@skill.name.0");
        var uiSpell = ContentStrings.Tr("@spell.adult.1");
        var uiFloor = ContentStrings.Locale.GetFloorNames()[0];
        var uiHour = ContentStrings.Locale.FormatShortHour(14);
        var wantHour = expectedLang switch
        {
            STRLangCode.EnglishUS => "2pm",
            STRLangCode.Portuguese => "14h",
            _ => "14:00"
        };

        var uiMatchesActive = activeTag == expected.Tag
            && uiMotive == LookupExpected("@fso.f102.1")
            && uiSkill == LookupExpected("@skill.name.0")
            && uiSpell == LookupExpected("@spell.adult.1")
            && uiFloor == LookupExpected("@floor.1")
            && uiHour == wantHour;

        var uiDistinctAll = expectedLang switch
        {
            STRLangCode.EnglishUS =>
                uiMotive != ptTbl.GetValueOrDefault("@fso.f102.1") && uiMotive != esTbl.GetValueOrDefault("@fso.f102.1")
                && uiSkill != ptTbl.GetValueOrDefault("@skill.name.0") && uiSkill != esTbl.GetValueOrDefault("@skill.name.0")
                && uiSpell != ptTbl.GetValueOrDefault("@spell.adult.1") && uiSpell != esTbl.GetValueOrDefault("@spell.adult.1")
                && uiFloor != ptTbl.GetValueOrDefault("@floor.1") && uiFloor != esTbl.GetValueOrDefault("@floor.1")
                && uiHour != "14h" && uiHour != "14:00",
            STRLangCode.Portuguese =>
                uiMotive != enTbl.GetValueOrDefault("@fso.f102.1") && uiMotive != esTbl.GetValueOrDefault("@fso.f102.1")
                && uiSkill != enTbl.GetValueOrDefault("@skill.name.0") && uiSkill != esTbl.GetValueOrDefault("@skill.name.0")
                && uiSpell != enTbl.GetValueOrDefault("@spell.adult.1") && uiSpell != esTbl.GetValueOrDefault("@spell.adult.1")
                && uiFloor != enTbl.GetValueOrDefault("@floor.1") && uiFloor != esTbl.GetValueOrDefault("@floor.1")
                && uiHour != "2pm" && uiHour != "14:00",
            STRLangCode.Spanish =>
                uiMotive != enTbl.GetValueOrDefault("@fso.f102.1") && uiMotive != ptTbl.GetValueOrDefault("@fso.f102.1")
                && uiSkill != enTbl.GetValueOrDefault("@skill.name.0") && uiSkill != ptTbl.GetValueOrDefault("@skill.name.0")
                && uiSpell != enTbl.GetValueOrDefault("@spell.adult.1") && uiSpell != ptTbl.GetValueOrDefault("@spell.adult.1")
                && uiFloor != enTbl.GetValueOrDefault("@floor.1") && uiFloor != ptTbl.GetValueOrDefault("@floor.1")
                && uiHour != "2pm" && uiHour != "14h",
            _ => true
        };

        Check("dayframe-ui", uiMatchesActive && uiDistinctAll,
            $"tag='{activeTag}' (want '{expected.Tag}'), motive='{uiMotive}', skill='{uiSkill}', spell='{uiSpell}', floor='{uiFloor}', hour14='{uiHour}', distinct={uiDistinctAll}");

        // A13c: verify Build.iff wall styles, floors, and pool localized names
        var buildPath = Path.Combine(FSO.Content.Content.TS1HybridBasePath, "GameData", "Build.iff");
        var buildIff = new IffFile(buildPath);
        var strWall = buildIff.Get<STR>(0x81);
        var strFloor = buildIff.Get<STR>(0x82);
        var strWater = buildIff.Get<STR>(0x85);

        var wantWall = strWall?.GetString(1, expectedLang) ?? "";
        var wantFloor = strFloor?.GetString(1, expectedLang) ?? "";
        var wantPool = strWater?.GetString(1, expectedLang) ?? "";
        var enWall = strWall?.GetString(1, STRLangCode.EnglishUS) ?? "";
        var enFloor = strFloor?.GetString(1, STRLangCode.EnglishUS) ?? "";
        var enPool = strWater?.GetString(1, STRLangCode.EnglishUS) ?? "";

        var content = FSO.Content.Content.Get();
        var gotWall = content.WorldWalls.GetWallStyle(1)?.Name ?? "";
        var gotFloor = content.WorldFloors.Entries.TryGetValue(1, out var flr1) ? (flr1.Name ?? "") : "";
        var gotPool = content.WorldFloors.Entries.TryGetValue(65535, out var poolRef) ? (poolRef.Name ?? "") : "";

        var wfDistinct = expectedLang switch
        {
            STRLangCode.Portuguese or STRLangCode.Spanish => gotWall != enWall && (gotFloor != enFloor || gotPool != enPool),
            _ => true
        };
        Check("walls-floors",
            !string.IsNullOrEmpty(wantWall) && !string.IsNullOrEmpty(wantFloor) && !string.IsNullOrEmpty(wantPool)
            && gotWall == wantWall && gotFloor == wantFloor && gotPool == wantPool && wfDistinct,
            $"wall='{gotWall}' (want '{wantWall}'), floor1='{gotFloor}' (want '{wantFloor}'), pool='{gotPool}' (want '{wantPool}'), diffEn=({gotWall != enWall},{gotFloor != enFloor},{gotPool != enPool})");

        // A13c: verify object dialog localization via VMDialogHandler.ShowDialog and preserved Neighborhood.iff FAMs language sets
        VMEntity? dialogObj = null;
        STR? dialogStr = null;
        int dialogIdx = 0;
        var compareLang = expectedLang == STRLangCode.EnglishUS ? STRLangCode.Portuguese : STRLangCode.EnglishUS;
        foreach (var tryIdxZeroOnly in new[] { true, false })
        {
            if (dialogObj != null) break;
            foreach (var ent in vm.Entities
                .Where(x => x is VMGameObject && x.MultitileGroup != null && x.Object?.Resource != null)
                .OrderBy(x => x.ObjectID))
            {
                var candidates = new List<STR>();
                var s301 = ent.Object.Resource.Get<STR>(301);
                if (s301 != null) candidates.Add(s301);
                var s300 = ent.Object.Resource.Get<STR>(300);
                if (s300 != null) candidates.Add(s300);
                if (!tryIdxZeroOnly)
                {
                    foreach (var s in ent.Object.Resource.List<STR>() ?? Enumerable.Empty<STR>())
                    {
                        if (s != null && s.ChunkID != 301 && s.ChunkID != 300) candidates.Add(s);
                    }
                }
                foreach (var str in candidates)
                {
                    int limit = tryIdxZeroOnly ? Math.Min(1, str.Length) : Math.Min(str.Length, 255);
                    for (int idx = 0; idx < limit; idx++)
                    {
                        var val = str.GetString(idx, expectedLang);
                        var other = str.GetString(idx, compareLang);
                        if (!string.IsNullOrWhiteSpace(val) && !string.IsNullOrWhiteSpace(other) && val != other)
                        {
                            dialogObj = ent;
                            dialogStr = str;
                            dialogIdx = idx;
                            break;
                        }
                    }
                    if (dialogObj != null) break;
                }
                if (dialogObj != null) break;
            }
        }

        VMDialogInfo? capturedDialog = null;
        string? expectedDialogMsg = null;
        if (dialogObj != null && dialogStr != null && actor.Thread != null)
        {
            var frame = new VMStackFrame
            {
                Thread = actor.Thread,
                Caller = actor,
                Callee = dialogObj,
                StackObject = dialogObj,
                CodeOwner = dialogObj.Object,
                Routine = new VMRoutine { ID = 4096 },
                Locals = new short[16],
                Args = new short[16]
            };
            VM.VMDialogHandler captureHandler = info =>
            {
                if (info != null) capturedDialog = info;
            };
            vm.OnDialog += captureHandler;
            try
            {
                expectedDialogMsg = FSO.SimAntics.Engine.VMDialogHandler.ParseDialogString(
                    frame,
                    dialogStr.GetString(dialogIdx, expectedLang),
                    dialogStr);
                FSO.SimAntics.Engine.VMDialogHandler.ShowDialog(
                    frame,
                    new VMDialogOperand { MessageStringID = (byte)(dialogIdx + 1), Flags = VMDialogFlags.Continue },
                    dialogStr);
            }
            finally
            {
                vm.OnDialog -= captureHandler;
            }
        }

        var nbhPath = Path.Combine(FSO.Common.FSOEnvironment.UserDir, "UserData", "Neighborhood.iff");
        var nbhExists = File.Exists(nbhPath);
        var famsCount = 0;
        var famsWithBothEnPt = 0;
        if (nbhExists)
        {
            var nbhIff = new IffFile(nbhPath);
            var famsList = nbhIff.List<FAMs>();
            if (famsList != null)
            {
                famsCount = famsList.Count;
                foreach (var fam in famsList)
                {
                    var hasEn = (fam.LanguageSets[0]?.Strings?.Length ?? 0) > 0;
                    var hasPt = (fam.LanguageSets[(int)STRLangCode.Portuguese - 1]?.Strings?.Length ?? 0) > 0;
                    if (hasEn && hasPt) famsWithBothEnPt++;
                }
            }
        }

        var dialogOk = dialogObj != null && dialogStr != null && capturedDialog != null
            && !string.IsNullOrEmpty(expectedDialogMsg) && capturedDialog.Message == expectedDialogMsg;
        var savesOk = nbhExists && famsCount > 0 && famsWithBothEnPt > 0;
        Check("object-dialog-and-saves", dialogOk && savesOk,
            $"dialogOk={dialogOk} (obj={dialogObj?.ObjectID}, str={dialogStr?.ChunkID}[{dialogIdx}], msg='{capturedDialog?.Message}'), savesOk={savesOk} (nbhExists={nbhExists}, fams={famsCount}, bothEnPt={famsWithBothEnPt})");

        // Item 4 regression guard: verify Build/Buy/Options labels across all 11 Latin-1 languages fit strictly within Y=82..127
        // without stripping Spanish "Herramienta ..." prefixes, and verify 0 unsupported mobile.xnb glyphs in JSON tables.
        var allLangs = new[]
        {
            STRLangCode.EnglishUS, STRLangCode.French, STRLangCode.German, STRLangCode.Italian,
            STRLangCode.Spanish, STRLangCode.Dutch, STRLangCode.Danish, STRLangCode.Swedish,
            STRLangCode.Norwegian, STRLangCode.Finish, STRLangCode.Portuguese
        };
        var str139 = uiIff.Get<STR>(139);
        var buildIds = new[] { 0, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        var optIds = new[] { 1, 3, 5, 59, 62, 65 };
        var buyTables = new ushort[] { 200, 201, 202, 203, 204, 205, 206, 207, 210 };

        var strippedBad = new List<string>();
        var boundsBad = new List<string>();
        var totalTested = 0;

        void TestLabelBounds(string tag, string text, bool isCatalog, int width)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            totalTested++;
            var lbl = new UILabel
            {
                Caption = text,
                Alignment = TextAlignment.Middle | TextAlignment.Center,
                Wrapped = true,
                MaxLines = 3
            };
            lbl.CaptionStyle = lbl.CaptionStyle.Clone();
            lbl.CaptionStyle.LineHeightModifier = -2;
            if (isCatalog)
                UIBuyBrowsePanel.FitAndPlaceCatalogLabel(lbl, width);
            else
                UIButtonSubpanel.FitAndPlaceLabel(lbl, width, width < 95 ? 10 : 12);

            int lines = Math.Max(1, lbl.NumLines);
            float lineH = lbl.CaptionStyle.LineHeight;
            float boxH = isCatalog ? 24f : 1f;
            float top = lbl.Y + (boxH - lines * lineH) / 2f;
            float bot = top + lines * lineH;
            if (lines > 3 || top < 81.5f || bot > 127.5f)
                boundsBad.Add($"{tag}@{width}px(sz={lbl.CaptionStyle.Size},lines={lines},top={top:0.0},bot={bot:0.0},'{text}')");
        }

        foreach (var lang in allLangs)
        {
            var rules = new DayframeLocaleRules(lang);
            foreach (var idx in buildIds)
            {
                var raw = str139?.GetString(idx, lang);
                if (string.IsNullOrWhiteSpace(raw)) continue;
                var norm = rules.NormalizeBuildSubcategoryLabel(raw);
                if (norm.StartsWith("de ", StringComparison.OrdinalIgnoreCase)
                    || norm.StartsWith("d'", StringComparison.OrdinalIgnoreCase))
                {
                    strippedBad.Add($"{lang}:139[{idx}]='{norm}'");
                }
                if (lang == STRLangCode.Spanish && (idx == 2 || idx == 3 || idx == 7 || idx == 10)
                    && !norm.StartsWith("Herramienta", StringComparison.OrdinalIgnoreCase))
                {
                    strippedBad.Add($"es-missing-prefix:139[{idx}]='{norm}'");
                }
                TestLabelBounds($"{lang}:build:{idx}", norm, true, 150);
                TestLabelBounds($"{lang}:build:{idx}", norm, true, 90);
            }
            foreach (var tblId in buyTables)
            {
                var tbl = uiIff.Get<STR>(tblId);
                if (tbl == null) continue;
                for (int i = 0; i < Math.Min(8, tbl.Length); i++)
                {
                    var s = tbl.GetString(i, lang);
                    if (string.IsNullOrWhiteSpace(s)) continue;
                    TestLabelBounds($"{lang}:buy:{tblId}[{i}]", s, true, 150);
                    TestLabelBounds($"{lang}:buy:{tblId}[{i}]", s, true, 90);
                }
            }
            foreach (var idx in optIds)
            {
                var s = str145?.GetString(idx, lang);
                if (string.IsNullOrWhiteSpace(s)) continue;
                TestLabelBounds($"{lang}:opt:{idx}", s, false, 116);
                TestLabelBounds($"{lang}:opt:{idx}", s, false, 76);
            }
        }

        var forbiddenGlyphs = new[] { '\u2713', '\u2714', '\u25B8', '\u2192', '\u2605' };
        var badGlyphCount = new[] { enTbl, ptTbl, esTbl }
            .SelectMany(t => t.Values)
            .Count(v => v.IndexOfAny(forbiddenGlyphs) >= 0);

        Check("catalog-and-option-labels",
            totalTested > 500 && strippedBad.Count == 0 && boundsBad.Count == 0 && badGlyphCount == 0,
            $"tested={totalTested}, strippedBad={strippedBad.Count} [{string.Join("; ", strippedBad.Take(4))}], boundsBad={boundsBad.Count} [{string.Join("; ", boundsBad.Take(4))}], badGlyphs={badGlyphCount}");

        // D8 + D9: currency thousands separator follows UI language and language dialog cards never truncate beside badges.
        var formattedMoney = "§" + 17890.ToString("##,#0", ContentStrings.Locale.NumberCulture);
        var wantMoney = expectedLang == STRLangCode.EnglishUS ? "§17,890" : "§17.890";
        var dialogTruncated = new List<string>();
        var baseCardNameStyle = FSO.Client.UI.Framework.TextStyle.DefaultLabel.Clone();
        baseCardNameStyle.Size = 16;
        var baseBadgeStyle = FSO.Client.UI.Framework.TextStyle.DefaultLabel.Clone();
        baseBadgeStyle.Size = 10;
        const int cardCellW = (680 - 56 - 14) / 2;
        foreach (var tbl in new[] { enTbl, ptTbl, esTbl })
        {
            foreach (var bKey in new[] { "@lang.dialog.badge_current", "@lang.dialog.badge_selected" })
            {
                var bTxt = tbl.GetValueOrDefault(bKey, "");
                int bW = (int)Math.Ceiling(baseBadgeStyle.MeasureString(bTxt).X) + 14;
                int availW = cardCellW - 18 - bW - 8;
                foreach (var opt in Simitone.Client.UI.Panels.UILanguageDialog.SupportedLanguages)
                {
                    var fitStyle = Simitone.Client.UI.Panels.UILanguageDialog.FitCardTitleStyle(opt.NativeName, baseCardNameStyle, availW);
                    var drawn = fitStyle.TruncateToWidth(opt.NativeName, availW);
                    if (!string.Equals(drawn, opt.NativeName, StringComparison.Ordinal))
                        dialogTruncated.Add($"{opt.NativeName}+{bTxt}=>'{drawn}'(pt={fitStyle.Size})");
                }
            }
        }
        Check("currency-and-language-dialog",
            formattedMoney == wantMoney && dialogTruncated.Count == 0,
            $"money='{formattedMoney}' (want '{wantMoney}'), dialogTruncated={dialogTruncated.Count} [{string.Join("; ", dialogTruncated.Take(3))}]");

        if (Environment.GetEnvironmentVariable("DAYFRAME_RENAME_I18N_CHECK") == "1")
            RunRenameChecks(actor, expectedLang);

        Finish();
    }

    // Spec §7.5: verify creating/naming a family, human Sim, pet (TemplateDog/TemplateCat multi-language CTSS),
    // and in-lot TextEntry Sim rename across pt-BR, en, and es on a disposable workspace copy.
    private void RunRenameChecks(VMAvatar actor, STRLangCode expectedLang)
    {
        var (famName, simName, simBio, dogName, catName, inLotRename) = expectedLang switch
        {
            STRLangCode.Portuguese => ("Conceição", "João Pedro", "Mora na vila há anos.", "Tóbi", "Miauçú", "Bete Nova"),
            STRLangCode.Spanish => ("Muñoz", "Sofía", "Vive en el barrio tranquilo.", "Peluchín", "Mishi", "Sofía Nueva"),
            _ => ("Oakridge", "Alex", "Moved into the neighborhood.", "Biscuit", "Whiskers", "Bob Renamed")
        };

        var testLangs = new[] { STRLangCode.EnglishUS, STRLangCode.Portuguese, STRLangCode.Spanish };
        var content = FSO.Content.Content.Get();
        var nbhPath = Path.Combine(FSO.Common.FSOEnvironment.UserDir, "UserData", "Neighborhood.iff");

        // 1. Create family + human Sim with accented Latin-1 names, save to disk, reload from disk
        var simInfo = new FSO.SimAntics.Utils.SimTemplateCreateInfo("mafat", "lgt")
        {
            Name = simName,
            Bio = simBio
        };
        var createdFamily = FSO.SimAntics.Utils.SimitoneNeighbourGenerator.CreateFamily(famName, 1, new[] { simInfo });
        var createdGuid = createdFamily.FamilyGUIDs[0];
        var createdNeigh = content.Neighborhood.Neighbors.Entries.FirstOrDefault(n => n.GUID == createdGuid);
        var charPath = Path.Combine(FSO.Common.FSOEnvironment.UserDir, "UserData", "Characters", (createdNeigh?.Name ?? "") + ".iff");

        var reloadedNbh = new IffFile(nbhPath);
        var reloadedFams = reloadedNbh.Get<FAMs>(createdFamily.ChunkID);
        var famOk = reloadedFams != null && testLangs.All(l => reloadedFams.GetString(0, l) == famName);

        var existingMultiLangOk = (reloadedNbh.List<FAMs>() ?? new List<FAMs>())
            .Any(f => f.ChunkID != createdFamily.ChunkID
                && (f.LanguageSets[0]?.Strings?.Length ?? 0) > 0
                && (f.LanguageSets[(int)STRLangCode.Portuguese - 1]?.Strings?.Length ?? 0) > 0
                && f.GetString(0, STRLangCode.EnglishUS) != f.GetString(0, STRLangCode.Portuguese));

        bool simOk = false;
        if (File.Exists(charPath))
        {
            var reloadedChar = new IffFile(charPath);
            var ctss = reloadedChar.Get<CTSS>(2000);
            simOk = ctss != null
                && testLangs.All(l => ctss.GetString(0, l) == simName && ctss.GetString(1, l) == simBio);
        }
        Check("rename-family-and-sim", famOk && simOk && existingMultiLangOk,
            $"fam='{reloadedFams?.GetString(0, expectedLang)}' ok={famOk}, sim='{simName}' file='{Path.GetFileName(charPath)}' ok={simOk}, existingMultiLangPreserved={existingMultiLangOk}");

        // 2. Create dog (0x4A70DF92) & cat (0x7BEA0977) from real templates whose CTSS 2000 ships 20 sets of "Luna"
        bool VerifyPetTemplate(uint templateGuid, string kind, string petName, out string seenSummary)
        {
            var petGuid = FSO.SimAntics.Utils.SimitoneNeighbourGenerator.GenerateGUID(Array.Empty<uint>());
            var petInfo = new FSO.SimAntics.Utils.SimTemplateCreateInfo(kind, false)
            {
                CustomGUID = templateGuid,
                Name = petName,
                Bio = simBio
            };
            var neigh = FSO.SimAntics.Utils.SimitoneNeighbourGenerator.CreateNeighbor(petGuid, petInfo);
            var petPath = Path.Combine(FSO.Common.FSOEnvironment.UserDir, "UserData", "Characters", (neigh?.Name ?? "") + ".iff");
            if (!File.Exists(petPath))
            {
                seenSummary = "missing-file";
                return false;
            }
            var iff = new IffFile(petPath);
            var ctss = iff.Get<CTSS>(2000);
            var enVal = ctss?.GetString(0, STRLangCode.EnglishUS) ?? "<null>";
            var ptVal = ctss?.GetString(0, STRLangCode.Portuguese) ?? "<null>";
            var esVal = ctss?.GetString(0, STRLangCode.Spanish) ?? "<null>";
            var bioVal = ctss?.GetString(1, expectedLang) ?? "<null>";
            seenSummary = $"en='{enVal}',pt='{ptVal}',es='{esVal}',bio='{bioVal}'";
            return ctss != null && enVal == petName && ptVal == petName && esVal == petName && bioVal == simBio;
        }

        var dogOk = VerifyPetTemplate(0x4A70DF92, "dog", dogName, out var dogSeen);
        var catOk = VerifyPetTemplate(0x7BEA0977, "kat", catName, out var catSeen);
        Check("rename-pet-from-template", dogOk && catOk,
            $"dog({dogOk}): [{dogSeen}]; cat({catOk}): [{catSeen}]");

        // 3. In-lot TextEntry rename (VMDialogPrivateStrings.cs:103 -> entity.Name = ...) on existing multi-language Sim
        var origCtss = actor.Object?.Resource?.Get<CTSS>(actor.Object.OBJ.CatalogStringsID);
        var origEn = origCtss?.GetString(0, STRLangCode.EnglishUS);
        var origPt = origCtss?.GetString(0, STRLangCode.Portuguese);
        var prevGroupName = actor.MultitileGroup.Name;
        var prevDisplayLang = STR.DisplayLangCode;
        bool inLotOk;
        try
        {
            actor.Name = inLotRename;
            inLotOk = testLangs.All(l =>
            {
                STR.DisplayLangCode = l;
                return actor.Name == inLotRename && actor.ToString() == inLotRename;
            });
        }
        finally
        {
            STR.DisplayLangCode = prevDisplayLang;
            actor.MultitileGroup.Name = prevGroupName;
        }
        var ctssIntact = origCtss != null
            && origCtss.GetString(0, STRLangCode.EnglishUS) == origEn
            && origCtss.GetString(0, STRLangCode.Portuguese) == origPt;
        Check("rename-inlot-textentry", inLotOk && ctssIntact,
            $"renamed='{inLotRename}', inLotAllLangsOk={inLotOk}, origCtssIntact={ctssIntact} (en='{origEn}', pt='{origPt}')");
    }

    private static string[] ExtractPlaceholders(string text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        return Regex.Matches(text, @"\{[0-4](?::[^}]+)?\}")
            .Select(m => m.Value)
            .OrderBy(v => v, StringComparer.Ordinal)
            .ToArray();
    }

    private void Finish()
    {
        Finished = true;
        Console.WriteLine($"[i18n-check] {pass} PASS, {fail} FAIL");
    }

    private static HashSet<string> CollectMenuStrings(VMEntity entity, STRLangCode lang)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        void AddChunk(STR? chunk)
        {
            if (chunk == null) return;
            for (var i = 0; i < chunk.Length; i++)
            {
                var value = chunk.GetString(i, lang);
                if (string.IsNullOrWhiteSpace(value)) continue;
                var trimmed = value.Trim();
                result.Add(trimmed);
                if (trimmed.Contains('/'))
                {
                    foreach (var part in trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        result.Add(part);
                }
            }
        }

        AddChunk(entity.TreeTableStrings);
        foreach (ushort id in new ushort[] { 301, 302, 303 })
        {
            AddChunk(entity.Object?.Resource?.Get<STR>(id));
            AddChunk(entity.SemiGlobal?.Get<STR>(id));
        }
        return result;
    }

    private static bool MatchesStringSet(string? menuName, HashSet<string> set)
    {
        if (string.IsNullOrWhiteSpace(menuName)) return false;
        var trimmed = menuName.Trim();
        if (set.Contains(trimmed)) return true;
        if (trimmed.Contains('/'))
        {
            var parts = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return parts.Length > 0 && parts.All(set.Contains);
        }
        return false;
    }
}

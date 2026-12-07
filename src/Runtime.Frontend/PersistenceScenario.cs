using System.Reflection;
using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

internal sealed class PersistenceScenario
{
    private readonly string output;
    private readonly string users;
    private string phase = "select";
    private int frames;
    private int baselineBudget;
    private int changedBudget;
    private int savedBudget;
    private short lot;
    private uint avatarGuid;
    private short baselineHunger;
    private short savedHunger;
    private const ushort MarkerID = 65000;
    private const short InventoryID = 32760;
    private Dictionary<string, string> baselineFiles = [];
    private Dictionary<string, string> savedFiles = [];
    private BuyBuildModeScenario? edits;
    private string editsDirectory = "";
    private VM? sameVm;
    private FAMI? oldFamily;
    private GameObjectResource? heldResource;
    private FileStream? failureLock;
    private string? invalidFixturePath;
    private byte[]? invalidFixtureOriginal;
    private IffFile? liveNeighborhood;
    private readonly Queue<string> captures = new();
    public PersistenceReport Report { get; } = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public PersistenceScenario(string output, string users)
    {
        this.output = output;
        this.users = users;
        Report.DisposableUserRoot = users;
    }

    public void Update(TS1GameScreen screen)
    {
        if (Report.Success) return;
        frames++;
        var provider = Content.Get().Neighborhood;
        if (phase != "select") RequirePath(provider.UserPath);
        switch (phase)
        {
            case "select" when frames >= 20:
                provider.InitSpecific(1);
                RequirePath(provider.UserPath);
                screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single().PopMode(4);
                lot = (short)provider.MainResource.List<FAMI>().Where(x => x.HouseNumber > 0 && x.HouseNumber <= 10
                    && x.FamilyGUIDs.Length > 0).OrderBy(x => x.HouseNumber).First().HouseNumber;
                Report.Lot = lot;
                baselineBudget = provider.GetFamilyForHouse(lot).Budget;
                baselineFiles = PersistenceTestData.Inventory(users);
                Enter(screen, "initial-load");
                break;
            case "initial-load" when screen.vm?.Ready == true:
                var family = screen.vm.TS1State.CurrentFamily;
                avatarGuid = screen.vm.Entities.OfType<VMAvatar>()
                    .First(x => family.FamilyGUIDs.Contains(x.Object.OBJ.GUID)).Object.OBJ.GUID;
                baselineHunger = Actor(screen).GetMotiveData(VMMotive.Hunger);
                // The server creates banlist.txt during first lot initialization.
                // Establish the no-save-write boundary after that normal startup.
                baselineFiles = PersistenceTestData.Inventory(users);
                Require(Content.Get().WorldObjects.Get(avatarGuid).Resource.MainIff.Get<BCON>(MarkerID) == null,
                    "synthetic character marker ID unused");
                BeginEdits("discard-edits");
                break;
            case "discard-edits":
            case "save-edits":
                edits!.Update(screen);
                if (edits.Report.Error != null) throw new InvalidOperationException(edits.Report.Error);
                if (!edits.Report.Success) break;
                screen.vm.SpeedMultiplier = 0;
                changedBudget = screen.vm.TS1State.CurrentFamily.Budget;
                Require(changedBudget == edits.Report.FinalBudget && changedBudget != baselineBudget, "real Buy/Build mutated family budget");
                Actor(screen).SetMotiveData(VMMotive.Hunger, -77);
                heldResource = Content.Get().WorldObjects.Get(avatarGuid).Resource;
                heldResource.MainIff.AddChunk(new BCON { ChunkID = MarkerID, ChunkProcessed = true, AddedByPatch = true,
                    ChunkLabel = "Dayframe authored M8 marker", Constants = [1234] });
                provider.AvatarChanged(avatarGuid);
                provider.TypeAttributes.TypeAttributesByGUID[0xD0F00001] = [1234];
                provider.Neighborhood.InventoryByID[InventoryID] = [new InventoryItem { Type = 1, GUID = 0xD0F00001, Count = 1234 }];
                provider.GameState.ActiveFamily = screen.vm.TS1State.CurrentFamily;
                provider.GameState.DowntownSimGUID = avatarGuid;
                provider.GameState.LotTransitInfo = 87;
                oldFamily = provider.GetFamilyForHouse(lot);
                sameVm = screen.vm;
                if (phase == "discard-edits")
                {
                    oldFamily.HouseNumber = lot + 1; // authored in-memory family metadata rollback fixture
                    Report.DiscardEdits = edits.Report;
                    screen.ReturnToNeighbourhood();
                    Next("cancel");
                }
                else
                {
                    Report.SaveEdits = edits.Report;
                    savedBudget = changedBudget;
                    savedHunger = Actor(screen).GetMotiveData(VMMotive.Hunger);
                    screen.ReturnToNeighbourhood();
                    Next("save-yes");
                }
                break;
            case "cancel" when ReadyAlert(screen, UIAlertButtonType.Cancel):
                Capture("cancel-dialog.png");
                Click(screen, UIAlertButtonType.Cancel, () => Next("cancelled"));
                break;
            case "cancelled" when frames >= 12:
                Require(ReferenceEquals(screen.vm, sameVm) && screen.vm.TS1State.CurrentFamily.Budget == changedBudget,
                    "Cancel retains same VM and modified budget");
                Require(Actor(screen).GetMotiveData(VMMotive.Hunger) == -77, "Cancel retains motive mutation");
                Require(oldFamily!.HouseNumber == lot + 1, "Cancel retains modified family metadata");
                Require(SameFiles(baselineFiles, PersistenceTestData.Inventory(users)), "Cancel writes no save files");
                screen.ReturnToNeighbourhood();
                Next("discard-no");
                break;
            case "discard-no" when ReadyAlert(screen, UIAlertButtonType.No):
                Capture("discard-dialog.png");
                Click(screen, UIAlertButtonType.No, () => Next("discarded"));
                break;
            case "discarded" when frames >= 12:
                Require(screen.vm == null && screen.LotControl == null, "No unloads the old lot");
                Require(provider.GetFamilyForHouse(lot).Budget == baselineBudget, "No restores family budget before re-entry");
                Require(!ReferenceEquals(provider.GetFamilyForHouse(lot), oldFamily), "No replaces stale family reference");
                Require(provider.GetFamilyForHouse(lot).HouseNumber == lot, "No restores family household metadata");
                Require(provider.DirtyAvatars.Count == 0, "No clears dirty avatars");
                Require(!provider.TypeAttributes.TypeAttributesByGUID.ContainsKey(0xD0F00001), "No restores neighborhood type attributes");
                Require(!provider.Neighborhood.InventoryByID.ContainsKey(InventoryID), "No restores neighborhood inventory");
                Require(provider.GameState.ActiveFamily == null && provider.GameState.DowntownSimGUID == 0
                    && provider.GameState.LotTransitInfo == 0, "No clears cross-lot travel references");
                Require(Content.Get().WorldObjects.Get(avatarGuid).Resource.MainIff.Get<BCON>(MarkerID) == null,
                    "No invalidates character resource cache even while previous resource is held");
                Require(SameFiles(baselineFiles, PersistenceTestData.Inventory(users)), "No leaves all seed files unchanged");
                CheckReturn(screen);
                Capture("discarded-neighborhood.png");
                Enter(screen, "discard-reload");
                break;
            case "discard-reload" when screen.vm?.Ready == true:
                screen.vm.SpeedMultiplier = 0;
                Require(!BoughtObjectAt(screen, Report.DiscardEdits!), "Discard removes purchased object after reload");
                Require(FloorPattern(screen, Report.DiscardEdits!) == Report.DiscardEdits!.FloorPatternBefore,
                    "Discard restores floor after reload");
                Require(Math.Abs(Actor(screen).GetMotiveData(VMMotive.Hunger) - baselineHunger) <= 4,
                    "Discard restores motive from disk within native startup tick tolerance");
                BeginEdits("save-edits");
                break;
            case "save-yes" when ReadyAlert(screen, UIAlertButtonType.Yes):
                Capture("save-dialog.png");
                Click(screen, UIAlertButtonType.Yes, () => Next("saved"));
                break;
            case "saved" when frames >= 12:
                Require(screen.vm == null, "Yes unloads only after successful save");
                CheckReturn(screen);
                savedFiles = PersistenceTestData.Inventory(users);
                Require(!SameFiles(baselineFiles, savedFiles), "Yes writes disposable saves");
                // Force disk reload of the selected provider, not merely reuse the same FAMI.
                provider.InitSpecific(1);
                Require(provider.GetFamilyForHouse(lot).Budget == savedBudget, "Saved budget survives provider disk reload");
                Enter(screen, "saved-reload");
                break;
            case "saved-reload" when screen.vm?.Ready == true:
                screen.vm.SpeedMultiplier = 0;
                Require(BoughtObjectAt(screen, Report.SaveEdits!), "Saved purchased object survives FSOV reload");
                Require(FloorPattern(screen, Report.SaveEdits!) == Report.SaveEdits!.FloorPatternAfter, "Saved floor survives FSOV reload");
                Require(Math.Abs(Actor(screen).GetMotiveData(VMMotive.Hunger) - savedHunger) <= 4, "Saved motive survives FSOV reload");
                Require(Content.Get().WorldObjects.Get(avatarGuid).Resource.MainIff.Get<BCON>(MarkerID)?.Constants[0] == 1234,
                    "Saved dirty character marker survives reload");
                Require(provider.TypeAttributes.TypeAttributesByGUID[0xD0F00001][0] == 1234, "Saved neighborhood type attributes survive reload");
                Require(provider.Neighborhood.InventoryByID[InventoryID][0].Count == 1234, "Saved neighborhood inventory survives reload");
                Capture("saved-reloaded-lot.png");
                Report.LiveFirstTick = screen.vm.Scheduler.CurrentTickID;
                screen.vm.SpeedMultiplier = 1;
                Next("saved-live");
                break;
            case "saved-live" when screen.vm.Scheduler.CurrentTickID - Report.LiveFirstTick >= 1800:
                Report.LiveLastTick = screen.vm.Scheduler.CurrentTickID;
                Require(Report.LiveLastTick - Report.LiveFirstTick >= 1800, "Reloaded saved lot advances 1800 Live ticks");
                screen.vm.SpeedMultiplier = 0;
                Capture("saved-live.png");
                Next("open-failure");
                break;
            case "open-failure" when frames >= 2 && captures.Count == 0:
                screen.vm.TS1State.CurrentFamily.Budget -= 33;
                changedBudget = screen.vm.TS1State.CurrentFamily.Budget;
                sameVm = screen.vm;
                failureLock = new FileStream(Path.Combine(provider.UserPath, "Neighborhood.iff"), FileMode.Open,
                    FileAccess.Read, FileShare.None);
                screen.ReturnToNeighbourhood();
                Next("save-failure");
                break;
            case "save-failure" when ReadyAlert(screen, UIAlertButtonType.Yes):
                Click(screen, UIAlertButtonType.Yes, () => Next("failed-open"));
                break;
            case "failed-open" when frames >= 15:
                failureLock!.Dispose();
                failureLock = null;
                Next("error-visible");
                break;
            case "error-visible" when ReadyAlert(screen, UIAlertButtonType.OK):
                Require(ReferenceEquals(screen.vm, sameVm) && screen.vm.TS1State.CurrentFamily.Budget == changedBudget,
                    "Failed save keeps live VM and unsaved changes");
                Require(SameFiles(savedFiles, PersistenceTestData.Inventory(users)), "Failed save restores every previous on-disk file");
                Require(ReadyAlert(screen, UIAlertButtonType.OK), "Failed save presents explicit error dialog");
                Capture("save-failure-retained.png");
                Click(screen, UIAlertButtonType.OK, () => Next("error-closed"));
                break;
            case "error-closed" when frames >= 12 && ReadyAlert(screen, UIAlertButtonType.Cancel):
                Click(screen, UIAlertButtonType.Cancel, () => Next("failure-cancelled"));
                break;
            case "failure-cancelled" when frames >= 12:
                Require(ReferenceEquals(screen.vm, sameVm), "Cancel after failed save still retains VM");
                invalidFixturePath = Path.Combine(provider.UserPath, "Neighborhood.iff");
                invalidFixtureOriginal = File.ReadAllBytes(invalidFixturePath);
                liveNeighborhood = provider.MainResource;
                // Deliberately malformed authored input in the disposable external copy only.
                File.WriteAllBytes(invalidFixturePath, new byte[64]);
                screen.ReturnToNeighbourhood();
                Next("invalid-discard");
                break;
            case "invalid-discard" when ReadyAlert(screen, UIAlertButtonType.No):
                Click(screen, UIAlertButtonType.No, () => Next("invalid-discard-error"));
                break;
            case "invalid-discard-error" when ReadyAlert(screen, UIAlertButtonType.OK):
                RestoreInvalidFixture();
                Require(ReferenceEquals(screen.vm, sameVm) && screen.vm.TS1State.CurrentFamily.Budget == changedBudget,
                    "Invalid discard input keeps VM and unsaved changes");
                Require(ReferenceEquals(provider.MainResource, liveNeighborhood), "Invalid discard input keeps published provider state");
                Require(SameFiles(savedFiles, PersistenceTestData.Inventory(users)), "Invalid discard input makes no save writes beyond the restored test fixture");
                Require(ReadyAlert(screen, UIAlertButtonType.OK), "Invalid discard input presents explicit error dialog");
                Capture("discard-failure-retained.png");
                Click(screen, UIAlertButtonType.OK, () => Next("invalid-error-closed"));
                break;
            case "invalid-error-closed" when frames >= 12 && ReadyAlert(screen, UIAlertButtonType.Cancel):
                Click(screen, UIAlertButtonType.Cancel, () => Next("invalid-cancelled"));
                break;
            case "invalid-cancelled" when frames >= 12:
                Require(ReferenceEquals(screen.vm, sameVm), "Cancel after invalid discard input retains VM");
                screen.ReturnToNeighbourhood();
                Next("final-discard");
                break;
            case "final-discard" when ReadyAlert(screen, UIAlertButtonType.No):
                Click(screen, UIAlertButtonType.No, () => Next("final-return"));
                break;
            case "final-return" when frames >= 12 && !screen.GetChildren().OfType<UIMobileAlert>().Any():
                Require(provider.GetFamilyForHouse(lot).Budget == savedBudget, "Discard after failed save restores last successful save");
                Require(SameFiles(savedFiles, PersistenceTestData.Inventory(users)), "Final discard makes no extra save writes");
                CheckReturn(screen);
                Capture("persistence-complete.png");
                Report.Success = true;
                Next("passed");
                break;
        }
        Report.Phase = phase;
        Save();
    }

    private void BeginEdits(string next)
    {
        var path = Path.Combine(output, next);
        Directory.CreateDirectory(path);
        edits = new BuyBuildModeScenario(path, disposablePersistence: true);
        editsDirectory = next;
        Next(next);
    }

    private void Enter(TS1GameScreen screen, string next)
    {
        GameThread.NextUpdate(_ => screen.PlayHouse(lot, screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single()));
        Next(next);
    }

    private static VMAvatar Actor(TS1GameScreen screen, uint guid) => screen.vm.Entities.OfType<VMAvatar>().Single(x => x.Object.OBJ.GUID == guid);
    private VMAvatar Actor(TS1GameScreen screen) => Actor(screen, avatarGuid);
    private static bool BoughtObjectAt(TS1GameScreen screen, BuyBuildModeReport edit) => screen.vm.Entities
        .Any(x => x.Object.OBJ.GUID == edit.BuyCatalogItemGuid && x.Position.Level == 1
            && x.Position.TileX == edit.BuyTileX && x.Position.TileY == edit.BuyTileY);
    private static ushort FloorPattern(TS1GameScreen screen, BuyBuildModeReport edit) =>
        screen.vm.Context.Architecture.GetFloor((short)edit.FloorTileX, (short)edit.FloorTileY, 1).Pattern;

    private static UIMobileAlert? Alert(TS1GameScreen screen, UIAlertButtonType button) => screen.GetChildren()
        .OfType<UIMobileAlert>().LastOrDefault(x => x.ButtonMap.ContainsKey(button) && x.InterpolatedAnimation >= 1f);
    private static bool ReadyAlert(TS1GameScreen screen, UIAlertButtonType button) => Alert(screen, button) != null;
    private static void Click(TS1GameScreen screen, UIAlertButtonType type, Action after)
    {
        var alert = Alert(screen, type) ?? throw new InvalidOperationException("Expected dialog button: " + type);
        var button = alert.ButtonMap[type];
        var dispatch = typeof(UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;
        GameThread.NextUpdate(state =>
        {
            dispatch.Invoke(button, [UIMouseEventType.MouseDown, state]);
            dispatch.Invoke(button, [UIMouseEventType.MouseUp, state]);
            after();
        });
    }

    private void CheckReturn(TS1GameScreen screen)
    {
        RequirePath(Content.Get().Neighborhood.UserPath);
        Require(screen.TS1NeighPanel.CurrentMode == 4, "Return preserves selected region within UserData2");
        Require(screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Count() == 1, "Exactly one neighborhood switcher after return");
    }

    private void RequirePath(string path) => Require(Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
        .Equals(Path.Combine(users, "UserData2"), StringComparison.OrdinalIgnoreCase), "Current UserData2 identity retained", repeat: true);
    private void Require(bool passed, string name, bool repeat = false)
    {
        if (!repeat || !Report.Checks.Any(x => x.Name == name)) Report.Checks.Add(new(name, passed));
        if (!passed) { Save(); throw new InvalidOperationException("M8 persistence: " + name); }
    }
    private static bool SameFiles(Dictionary<string, string> before, Dictionary<string, string> after) =>
        before.Count == after.Count && before.All(x => after.TryGetValue(x.Key, out var hash) && hash == x.Value);
    private void Next(string next) { phase = next; frames = 0; }
    private void Capture(string name) => captures.Enqueue(name);
    public void Draw(Action<string> capture)
    {
        edits?.Draw(name => capture(Path.Combine(editsDirectory, name)));
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        Save();
    }
    private void RestoreInvalidFixture()
    {
        if (invalidFixtureOriginal == null) return;
        File.WriteAllBytes(invalidFixturePath!, invalidFixtureOriginal);
        invalidFixtureOriginal = null;
    }
    public void Cleanup()
    {
        failureLock?.Dispose();
        RestoreInvalidFixture();
    }
    private void Save() => File.WriteAllText(Path.Combine(output, "persistence.json"), JsonSerializer.Serialize(Report,
        new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class PersistenceReport
{
    public bool Success { get; set; }
    public string Phase { get; set; } = "select";
    public string DisposableUserRoot { get; set; } = "";
    public short Lot { get; set; }
    public uint LiveFirstTick { get; set; }
    public uint LiveLastTick { get; set; }
    public BuyBuildModeReport? DiscardEdits { get; set; }
    public BuyBuildModeReport? SaveEdits { get; set; }
    public List<PersistenceCheck> Checks { get; } = [];
    public List<string> Captures { get; } = [];
}

public sealed record PersistenceCheck(string Name, bool Passed);

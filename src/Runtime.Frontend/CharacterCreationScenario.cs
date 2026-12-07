using System.Reflection;
using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Utils;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Directed M9 test only. Program supplies verified disposable saves outside the checkout.
internal sealed class CharacterCreationScenario(string output, string users)
{
    private int frames;
    private ushort familyID;
    private short lot;
    private uint[] members = [];
    private uint firstTick;
    private string phase = "create";
    private readonly Queue<string> captures = new();
    public CharacterCreationReport Report { get; } = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        if (Report.Success) return;
        frames++;
        var provider = Content.Get().Neighborhood;
        switch (phase)
        {
            case "create" when frames >= 25:
                provider.InitSpecific(1);
                Require(CurrentUser(provider.UserPath, "UserData2"), "creation uses disposable UserData2");
                var resident = provider.MainResource.List<FAMI>().First(x => x.FamilyGUIDs.Length > 0).FamilyGUIDs[0];
                var appearance = Content.Get().WorldObjects.Get(resident).Resource.Get<STR>(200)
                    ?? throw new InvalidDataException("Resident body strings unavailable.");
                // Read valid appearance strings dynamically; no original strings/assets enter source or reports.
                SimTemplateCreateInfo Person(string name) => new("mafit", "lgt")
                {
                    Name = name, Bio = "Dayframe authored M9 test character",
                    BodyStringReplace = Enumerable.Range(0, appearance.Length).ToDictionary(x => x, x => appearance.GetString(x)),
                    PersonalityPoints = [500, 500, 500, 500, 500],
                    Child = appearance.GetString(0) == "child",
                    Gender = (short)(appearance.GetString(12) == "female" ? 1 : 0)
                };
                var family = SimitoneNeighbourGenerator.CreateFamily("Dayframe M9 Fixture", 2,
                    [Person("Fixture One"), Person("Fixture Two")]);
                familyID = family.ChunkID;
                members = family.FamilyGUIDs.ToArray();
                Require(members.Length == 2 && members.Distinct().Count() == 2, "real template creates two distinct family members");
                provider.InitSpecific(1);
                Require(provider.GetFamily(familyID).FamilyGUIDs.SequenceEqual(members), "new family survives provider reload");
                Require(members.All(guid => provider.GetNeighborIDForGUID(guid) is > 0
                    && Content.Get().WorldObjects.Get(guid).OBJ.GUID == guid), "reloaded characters resolve their own GUIDs and NBRS");
                provider.InitSpecific(0);
                Require(CurrentUser(provider.UserPath, "UserData")
                    && members.All(guid => provider.GetNeighborIDForGUID(guid) == null), "new family does not leak into another UserData");
                provider.InitSpecific(1);
                Require(provider.GetFamily(familyID).FamilyGUIDs.SequenceEqual(members), "return to UserData2 retains new family");
                // The existing move-in command is used, without replacing an occupied household.
                lot = Enumerable.Range(1, 10).Select(x => (short)x).First(x => provider.GetFamilyForHouse(x) == null
                    && File.Exists(provider.GetHousePath(x)) && provider.GetHouse(x)?.Get<SIMI>(1)?.PurchaseValue <= family.Budget);
                Report.Lot = lot;
                screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single().PopMode(4);
                GameThread.NextUpdate(_ => screen.MoveInAndPlay(lot, familyID,
                    screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single()));
                Next("loaded");
                break;
            case "loaded" when screen.vm?.Ready == true:
                Require(screen.vm.LoadErrors.Count == 0, "created household loads without lot errors");
                Require(members.All(guid => screen.vm.Entities.OfType<VMAvatar>().Any(x => x.Object.OBJ.GUID == guid)),
                    "both created Sims instantiate in the actual lot");
                Require(members.All(guid => NewActor(screen, guid).Position.Level > 0),
                    "created Sims have valid positions on the lot");
                screen.Frontend.MainPanel.SetMode(UIMainPanelMode.LIVE);
                screen.vm.Context.World.CenterTo(NewActor(screen, members[0]).WorldUI);
                firstTick = screen.vm.Scheduler.CurrentTickID;
                screen.vm.SpeedMultiplier = 1;
                Next("live");
                break;
            case "live" when screen.vm.Scheduler.CurrentTickID - firstTick >= 300:
                Report.LiveTicks = screen.vm.Scheduler.CurrentTickID - firstTick;
                Require(Report.LiveTicks >= 300, "created household advances at least 300 Live ticks");
                screen.vm.SpeedMultiplier = 0;
                captures.Enqueue("created-household-live.png");
                Next("save-open");
                break;
            case "save-open" when frames >= 3 && captures.Count == 0:
                screen.ReturnToNeighbourhood();
                Next("save");
                break;
            case "save" when Alert(screen)?.InterpolatedAnimation >= 1f:
                var button = Alert(screen)!.ButtonMap[UIAlertButtonType.Yes];
                var dispatch = typeof(UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)!;
                GameThread.NextUpdate(state =>
                {
                    dispatch.Invoke(button, [UIMouseEventType.MouseDown, state]);
                    dispatch.Invoke(button, [UIMouseEventType.MouseUp, state]);
                });
                Next("saved");
                break;
            case "saved" when screen.vm == null && frames >= 12:
                Require(screen.TS1NeighPanel.CurrentMode == 4, "created household returns to its selected region");
                provider.InitSpecific(1);
                Require(provider.GetFamilyForHouse(lot)?.ChunkID == familyID, "saved move-in survives provider reload");
                GameThread.NextUpdate(_ => screen.PlayHouse(lot, screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single()));
                Next("reloaded");
                break;
            case "reloaded" when screen.vm?.Ready == true && frames >= 30:
                screen.vm.SpeedMultiplier = 0;
                Require(CurrentUser(provider.UserPath, "UserData2"), "saved household retains UserData2");
                Require(members.All(guid => screen.vm.Entities.OfType<VMAvatar>().Any(x => x.Object.OBJ.GUID == guid)),
                    "both new Sims survive save and FSOV reload");
                Require(screen.vm.LoadErrors.Count == 0, "saved created household has no reload errors");
                Require(members.All(guid => NewActor(screen, guid).Position.Level > 0),
                    "reloaded created Sims have valid positions on the lot");
                screen.Frontend.MainPanel.SetMode(UIMainPanelMode.LIVE);
                screen.vm.Context.World.CenterTo(NewActor(screen, members[0]).WorldUI);
                Next("final-view");
                break;
            case "final-view" when frames >= 30:
                captures.Enqueue("created-household-reloaded.png");
                Report.Success = true;
                break;
        }
        Report.Phase = phase;
    }

    private static VMAvatar NewActor(TS1GameScreen screen, uint guid) => screen.vm.Entities.OfType<VMAvatar>()
        .Single(x => x.Object.OBJ.GUID == guid);
    private bool CurrentUser(string path, string name) => Path.GetFullPath(path).TrimEnd('/', '\\')
        .Equals(Path.Combine(users, name), StringComparison.OrdinalIgnoreCase);
    private static UIMobileAlert? Alert(TS1GameScreen screen) => screen.GetChildren().OfType<UIMobileAlert>()
        .FirstOrDefault(x => x.ButtonMap.ContainsKey(UIAlertButtonType.Yes));
    private void Require(bool value, string name)
    {
        Report.Checks.Add(new(name, value));
        if (!value) throw new InvalidOperationException("M9 character creation: " + name);
    }
    private void Next(string next) { phase = next; frames = 0; }
    public void Draw(Action<string> capture)
    {
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        File.WriteAllText(Path.Combine(output, "character-creation.json"), JsonSerializer.Serialize(Report,
            new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class CharacterCreationReport
{
    public bool Success { get; set; }
    public string Phase { get; set; } = "create";
    public short Lot { get; set; }
    public uint LiveTicks { get; set; }
    public List<PersistenceCheck> Checks { get; } = [];
    public List<string> Captures { get; } = [];
}

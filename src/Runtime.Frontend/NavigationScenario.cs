using System.Reflection;
using System.Text.Json;
using FSO.Common.Utils;
using FSO.Content;
using FSO.Files.Formats.IFF;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Directed host test: browse the real map, load a listed lot, and use the real ExitLot path.
// It never calls Save, creates a legacy session, or exports game resources.
internal sealed class NavigationScenario(string output)
{
    private readonly ushort[] regions = [4, 2, 3, 1, 7, 5, 2, 7, 5, 4];
    private int index;
    private int frames;
    private string phase = "select";
    private string? userPath;
    private NavigationCase? current;
    private readonly Queue<string> captures = new();
    public NavigationReport Report { get; } = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public static void RequireExternalOutput(string output)
    {
        var source = new DirectoryInfo(AppContext.BaseDirectory);
        while (source != null && !Directory.Exists(Path.Combine(source.FullName, ".git"))) source = source.Parent;
        if (source == null) throw new ArgumentException("Navigation tests require the source checkout to establish the isolation boundary.");
        var relative = Path.GetRelativePath(source.FullName, output);
        if (relative == "." || (!Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            throw new ArgumentException("Navigation test outputs must remain outside the source checkout.");
        for (var path = new DirectoryInfo(output); path != null; path = path.Parent)
            if (path.Exists && (path.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new ArgumentException("Navigation test output paths must not contain junctions or symbolic links.");
    }

    internal static ushort ReadMode(UINeighborhoodSelectionPanel panel) =>
        (ushort)(int)(typeof(UINeighborhoodSelectionPanel).GetField("Mode", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingFieldException("Neighborhood panel Mode")).GetValue(panel)!;

    public void Update(TS1GameScreen screen)
    {
        if (Report.Success) return;
        if (++frames > 1500) throw new TimeoutException($"Navigation timeout at {index}/{phase}.");
        var neighborhood = Content.Get().Neighborhood;
        userPath ??= neighborhood.UserPath;
        if (neighborhood.UserPath != userPath) throw new InvalidOperationException("Browsing changed the active UserData.");
        if (phase == "select" && frames >= 20)
        {
            if (index == 0) ValidateInputs(screen);
            current = new() { Region = regions[index] };
            Report.Cases.Add(current);
            Save();
            current.MapSequence = index == 6 ? [3, 7, current.Region] : [current.Region];
            foreach (var region in current.MapSequence) Switcher(screen).PopMode(region);
            current.ModeBefore = ReadMode(screen.TS1NeighPanel);
            current.ListedLots = screen.TS1NeighPanel.HousePositions.Keys.Order().ToArray();
            current.Lot = current.Region is 1 or 4 ? 5 : current.Region == 7 && current.ListedLots.Contains(90)
                ? 90 : current.ListedLots.First();
            if (index == 8)
            {
                current.Lot = 90;
                current.EntryFixture = "API boundary fixture: lot 90 under selected Studio map; not a natural map listing.";
            }
            captures.Enqueue($"region-{index}-{current.Region}-before.png");
            phase = "enter";
            frames = 0;
            Save();
        }
        else if (phase == "enter" && frames >= 10 && captures.Count == 0)
        {
            phase = "loading";
            frames = 0;
            GameThread.NextUpdate(_ => screen.PlayHouse((short)current!.Lot, Switcher(screen)));
        }
        else if (phase == "loading" && screen.vm?.Ready == true && frames >= 20)
        {
            if (screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Any())
                throw new InvalidOperationException("A map switcher remained installed in the lot.");
            current!.LoadedLot = screen.vm.GetGlobalValue(10);
            current.Entities = screen.vm.Entities.Count;
            current.LoadErrors = screen.vm.LoadErrors.Select(x => x.ToString()).ToArray();
            captures.Enqueue($"region-{index}-{current.Region}-lot.png");
            phase = "exit";
            frames = 0;
            Save();
        }
        else if (phase == "exit" && frames >= 10 && captures.Count == 0)
        {
            GameThread.NextUpdate(_ =>
            {
                if (index == regions.Length - 1)
                {
                    typeof(TS1GameScreen).GetMethod("VMLotSwitch", BindingFlags.Instance | BindingFlags.NonPublic)!
                        .Invoke(screen, [(uint)21]);
                    current!.PendingTripFixture = true;
                }
                screen.ExitLot();
                Switcher(screen); // Exactly one rebuilt navigation controller.
                current!.ModeAfter = ReadMode(screen.TS1NeighPanel);
                current.Unloaded = screen.vm == null && screen.LotControl == null;
                current.Success = current.ModeBefore == current.Region && current.ModeAfter == current.Region
                    && current.Unloaded && current.LoadedLot == current.Lot && current.LoadErrors.Length == 0;
                Save();
                if (!current.Success) throw new InvalidOperationException(
                    $"Region return failed: region={current.Region}, lot={current.Lot}, returned={current.ModeAfter}, loadErrors={current.LoadErrors.Length}.");
                phase = "returned";
                frames = 0;
            });
            phase = "exiting";
        }
        else if (phase == "returned" && frames >= 15)
        {
            captures.Enqueue($"region-{index}-{current!.Region}-returned.png");
            index++;
            frames = 0;
            phase = "select";
            if (index == regions.Length) { Report.Success = true; Save(); }
        }
    }

    private static UINeighbourhoodSwitcher Switcher(TS1GameScreen screen) =>
        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single();

    private void ValidateInputs(TS1GameScreen screen)
    {
        var panel = screen.TS1NeighPanel;
        foreach (ushort invalid in new ushort[] { 0, 6, 8, ushort.MaxValue })
        {
            ExpectUnchanged("invalid-mode-" + invalid, typeof(ArgumentOutOfRangeException), () => panel.PopulateScreen(invalid));
            panel.PopulateScreen(4);
        }
        var neighborhood = Content.Get().Neighborhood;
        var actualLocations = neighborhood.LotLocations;
        try
        {
            neighborhood.LotLocations = new IffFile(); // Empty synthetic location table; never written.
            ExpectUnchanged("missing-location-table", typeof(InvalidDataException), () => panel.PopulateScreen(4));
        }
        finally { neighborhood.LotLocations = actualLocations; }
        panel.PopulateScreen(4);
        Save();
        if (Report.InputValidation.Any(x => !x.Success))
            throw new InvalidOperationException("Invalid map input changed UI state or raised an unexpected exception; see navigation.json.");

        void ExpectUnchanged(string name, Type expected, Action action)
        {
            var children = panel.GetChildren().ToArray();
            var mode = ReadMode(panel);
            Exception? error = null;
            try { action(); } catch (Exception e) { error = e; }
            Report.InputValidation.Add(new(name, error?.GetType().Name, error?.GetType() == expected
                && ReadMode(panel) == mode && children.SequenceEqual(panel.GetChildren())));
        }
    }

    public void Draw(Action<string> capture)
    {
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        Save();
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "navigation.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class NavigationReport
{
    public bool Success { get; set; }
    public List<NavigationCase> Cases { get; } = [];
    public List<string> Captures { get; } = [];
    public List<NavigationInputCheck> InputValidation { get; } = [];
    public string PersistenceScope { get; } = "Direct ExitLot, no Save calls. Save/discard persistence requires separate synthetic fixtures.";
}

public sealed class NavigationCase
{
    public ushort Region { get; set; }
    public int Lot { get; set; }
    public ushort[] MapSequence { get; set; } = [];
    public string? EntryFixture { get; set; }
    public bool PendingTripFixture { get; set; }
    public int[] ListedLots { get; set; } = [];
    public ushort ModeBefore { get; set; }
    public ushort ModeAfter { get; set; }
    public short LoadedLot { get; set; }
    public int Entities { get; set; }
    public bool Unloaded { get; set; }
    public string[] LoadErrors { get; set; } = [];
    public bool Success { get; set; }
}

public sealed record NavigationInputCheck(string Name, string? Exception, bool Success);

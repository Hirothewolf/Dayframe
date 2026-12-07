using System.Reflection;
using FSO.Client.UI.Controls;
using FSO.Common;
using FSO.Common.Rendering.Framework.IO;
using FSO.Common.Utils;
using FSO.Content.TS1;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// DF-UI-02/06, in game, on disposable copies of UserData and UserData2 (PersistenceTestData). Drives the real UI:
// the neighbourhood screen's dedicated button (main map only; the options dialog no longer offers the switch) and
// the chooser. It switches to neighbourhood 2, checks what was loaded, switches back, and checks that no file of
// neighbourhood 1 changed during the round trip.
internal sealed class NeighbourhoodSwitchScenario
{
    private const int StartFrame = 100;
    private const int StepTimeoutFrames = 300;
    private const int TargetId = 1;

    public NeighbourhoodSwitchReport Report { get; } = new();
    public bool Finished { get; private set; }

    private int step;
    private int stepStartFrame;
    private Dictionary<string, (long Length, DateTime Written)>? userDataBefore;
    private List<TS1NeighborhoodEntry> catalog = [];
    private UINeighborhoodSelectionPanel? panelBefore;

    public void Update(TS1GameScreen screen, int neighbourhoodFrames)
    {
        if (Finished || neighbourhoodFrames < StartFrame) return;
        try
        {
            if (step > 0 && neighbourhoodFrames - stepStartFrame > StepTimeoutFrames)
                throw new TimeoutException($"Step {step} did not complete in {StepTimeoutFrames} frames.");
            Run(screen, neighbourhoodFrames);
        }
        catch (Exception e)
        {
            Report.Error = e.ToString();
            Finish();
        }
    }

    private void Run(TS1GameScreen screen, int frame)
    {
        var provider = FSO.Content.Content.Get().Neighborhood;
        switch (step)
        {
            case 0:
                userDataBefore = Manifest(Path.Combine(FSOEnvironment.UserDir, "UserData"));
                catalog = screen.AvailableNeighbourhoods();
                Report.Available = catalog.Select(e => TS1GameScreen.NeighbourhoodLabel(e, e.Id == provider.CurrentNeighborhoodID)).ToList();
                if (catalog.All(e => e.Id != TargetId)) throw new InvalidDataException("Neighbourhood 2 is not available in the disposable copy.");
                panelBefore = screen.TS1NeighPanel;
                var switcher = screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single();
                switcher.PopMode(2);
                Report.ButtonHiddenOnOtherMaps = switcher.NeighbourhoodBtn == null;
                switcher.PopMode(4);
                Report.ButtonOnMainMap = switcher.NeighbourhoodBtn != null;
                switcher.ShowOptionsDialog();
                Next(frame);
                break;
            case 1:
            {
                var options = screen.GetChildren().OfType<UIMobileAlert>().FirstOrDefault(a => a.InterpolatedAnimation >= 1f);
                if (options == null) return;
                var optionButtons = options.GetChildren().OfType<UIButton>().ToList();
                Report.OptionsWithoutSwitch = optionButtons.Count > 0
                    && !optionButtons.Any(b => b.Caption is "Change Neighborhood" or "Trocar vizinhança");
                Click(optionButtons.First());
                var neighbourhoodButton = screen.GetChildren().OfType<UINeighbourhoodSwitcher>().Single().NeighbourhoodBtn
                    ?? throw new InvalidOperationException("The main map has no neighbourhood button.");
                Click(neighbourhoodButton);
                Next(frame);
                break;
            }
            case 2:
            {
                // The chooser is a card grid (UINeighbourhoodChooserDialog), not an alert with buttons: read what it lists
                // and pick neighbourhood 2 as a click on its card does.
                var chooser = screen.GetChildren().OfType<UINeighbourhoodChooserDialog>().FirstOrDefault();
                if (chooser == null) return;
                Report.ChooserListed = chooser.Listed.Count;
                Report.ChooserListsCurrent = chooser.Listed.Any(e => e.Id == provider.CurrentNeighborhoodID);
                Report.ChooserLabels = chooser.Listed
                    .Select(e => TS1GameScreen.NeighbourhoodLabel(e, e.Id == provider.CurrentNeighborhoodID)).ToList();
                if (!chooser.Choose(TargetId)) throw new InvalidDataException("The chooser does not list neighbourhood 2.");
                Next(frame);
                break;
            }
            case 3:
                if (provider.CurrentNeighborhoodID != TargetId || screen.vm != null || ReferenceEquals(screen.TS1NeighPanel, panelBefore)) return;
                Report.SwitchedTo = provider.CurrentNeighborhoodID;
                Report.FamiliesInHousesExpected = catalog.Single(e => e.Id == TargetId).FamiliesInHouses;
                Report.FamiliesInHousesLoaded = provider.FamilyForHouse.Count(pair => pair.Key > 0);
                Report.PanelRebuilt = screen.GetChildren().Contains(screen.TS1NeighPanel);
                Report.CurrentRecordAfterSwitch = TS1NeighborhoodCatalog.ReadCurrent(FSOEnvironment.UserDir);
                Report.SwitchedBack = screen.SwitchNeighbourhood(0);
                Next(frame);
                break;
            case 4:
                Report.ReturnedTo = provider.CurrentNeighborhoodID;
                Report.CurrentRecordAtEnd = TS1NeighborhoodCatalog.ReadCurrent(FSOEnvironment.UserDir);
                var after = Manifest(Path.Combine(FSOEnvironment.UserDir, "UserData"));
                Report.ChangedUserDataFiles = userDataBefore!.Keys.Union(after.Keys)
                    .Where(path => !userDataBefore.TryGetValue(path, out var b) || !after.TryGetValue(path, out var a) || a != b)
                    .Order().ToList();
                Report.Success = Report.Error == null && Report.ButtonOnMainMap && Report.ButtonHiddenOnOtherMaps && Report.OptionsWithoutSwitch
                    && Report.ChooserListed == catalog.Count && Report.ChooserListsCurrent
                    && Report.SwitchedTo == TargetId && Report.FamiliesInHousesLoaded == Report.FamiliesInHousesExpected
                    && Report.PanelRebuilt && Report.CurrentRecordAfterSwitch == TargetId
                    && Report.SwitchedBack && Report.ReturnedTo == 0 && Report.CurrentRecordAtEnd == 0
                    && Report.ChangedUserDataFiles.Count == 0;
                Finish();
                break;
        }
    }

    private void Next(int frame)
    {
        step++;
        stepStartFrame = frame;
    }

    private void Finish() => Finished = true;

    /// <summary>Presses and releases the button through its real mouse handler, as the smoke notices do.</summary>
    private static void Click(UIButton button)
    {
        var dispatch = typeof(UIButton).GetMethod("OnMouseEvent", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMethodException("UIButton mouse dispatch is unavailable.");
        GameThread.NextUpdate(state =>
        {
            dispatch.Invoke(button, [UIMouseEventType.MouseDown, state]);
            dispatch.Invoke(button, [UIMouseEventType.MouseUp, state]);
        });
    }

    private static Dictionary<string, (long, DateTime)> Manifest(string folder)
        => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(folder, f.FullName), f => (f.Length, f.LastWriteTimeUtc), StringComparer.OrdinalIgnoreCase);
}

public sealed class NeighbourhoodSwitchReport
{
    public bool Success { get; set; }
    public List<string> Available { get; set; } = [];
    /// <summary>The neighbourhood button is on the main map.</summary>
    public bool ButtonOnMainMap { get; set; }
    /// <summary>The neighbourhood button is absent on Downtown.</summary>
    public bool ButtonHiddenOnOtherMaps { get; set; }
    /// <summary>The options dialog ("...") shows information only, without the switch.</summary>
    public bool OptionsWithoutSwitch { get; set; }
    /// <summary>Number of neighbourhoods listed by the chooser.</summary>
    public int ChooserListed { get; set; }
    /// <summary>True when the chooser lists the current neighbourhood.</summary>
    public bool ChooserListsCurrent { get; set; }
    public List<string> ChooserLabels { get; set; } = [];
    public int SwitchedTo { get; set; } = -1;
    public int FamiliesInHousesExpected { get; set; } = -1;
    public int FamiliesInHousesLoaded { get; set; } = -1;
    public bool PanelRebuilt { get; set; }
    public int CurrentRecordAfterSwitch { get; set; } = -1;
    public bool SwitchedBack { get; set; }
    public int ReturnedTo { get; set; } = -1;
    public int CurrentRecordAtEnd { get; set; } = -1;
    /// <summary>Files of neighbourhood 1 that differ after the round trip (path, size or write time). Must be empty.</summary>
    public List<string> ChangedUserDataFiles { get; set; } = [];
    public string? Error { get; set; }
}

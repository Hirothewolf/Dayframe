using System.Text.Json;
using FSO.Client;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Client.UI.Panels.LotControls;
using FSO.Common.Rendering.Framework.Model;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Panels.LiveSubpanels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// Exercises the real Buy/Build UI and command paths against the prepared in-memory household lot.
// Standalone runs never save. M8 may save only its authorized disposable external copy.
internal sealed class BuyBuildModeScenario(string output, bool disposablePersistence = false)
{
    public BuyBuildModeReport Report { get; } = new();
    public bool Finished => Report.Success || Report.Error != null;

    private int stage;
    private int waitFrames;
    private string? capturePending;
    private UILabel? label;
    private int initialEntities;
    private int initialBudget;
    private int initialArchitectureCommands;
    private string? buySubcategory;
    private int buyItemIndex = -1;
    private int buildToolIndex = -1;
    private ushort floorPattern;
    private int floorBudgetBefore;
    private int floorExpectedCost;
    private int buyBudgetBefore;
    private int buyExpectedCost;
    private int initialMatchingObjects;
    private FSO.SimAntics.Model.VMArchitectureCommand floorCommand;

    public void Update(TS1GameScreen screen)
    {
        if (Finished || capturePending != null) return;
        if (stage == 8) SampleFloorPipeline(screen.vm);
        if (waitFrames > 0)
        {
            waitFrames--;
            return;
        }

        try
        {
            var panel = screen.Frontend?.MainPanel ?? throw new InvalidOperationException("Lot frontend main panel is missing.");
            var vm = screen.vm;
            switch (stage)
            {
                case 0:
                    Report.BuildBuyEnabled = vm.Context.Architecture.BuildBuyEnabled;
                    Require(Report.BuildBuyEnabled, "The loaded residential lot has Build/Buy disabled.");
                    initialEntities = vm.Entities.Count;
                    initialBudget = vm.TS1State.CurrentFamily?.Budget ?? throw new InvalidOperationException("No current family budget is available.");
                    initialArchitectureCommands = vm.Context.Architecture.Commands.Count;
                    Report.InitialEntities = initialEntities;
                    Report.InitialBudget = initialBudget;
                    Report.InitialArchitectureCommands = initialArchitectureCommands;
                    var style = TextStyle.DefaultLabel.Clone();
                    style.Size = 18;
                    style.Color = Color.Yellow;
                    label = new UILabel { Position = new Vector2(20, 18), Size = new Vector2(1200, 36), CaptionStyle = style };
                    screen.Add(label);
                    panel.Open();
                    RequestMode(screen, UIMainPanelMode.BUY);
                    panel.Switcher_OnCategorySelect(0);
                    Report.Phase = "buy-mode";
                    QueueCapture("buy-mode.png");
                    waitFrames = 20;
                    stage = 1;
                    break;

                case 1:
                    Require(panel.Mode == UIMainPanelMode.BUY, "Buy mode did not become the selected main-panel mode.");
                    Require(screen.LotControl.World.State.BuildMode == 1, "Buy mode did not set the world BuildMode flag to 1.");
                    Require(!screen.LotControl.LiveMode, "Lot control remained in Live mode after entering Buy mode.");
                    Require(vm.SpeedMultiplier == -1, "Simulation did not pause in Buy mode.");
                    if (screen.Desktop && screen.Frontend.DesktopUCP != null)
                        Require(screen.Frontend.DesktopUCP.BuyButton.Selected, "Desktop mode toolbar did not select its Buy button.");
                    var buy = panel.SubPanel as UIBuyBrowsePanel ?? throw new InvalidOperationException("Buy category did not create a catalog panel.");
                    Require(buy.Mode == UICatalogMode.Normal && buy.Category == 0, "The residential object catalog opened with the wrong mode or category.");
                    Require(buy.FullCategory.Count > 0 && buy.ChoosingSub, "Buy catalog did not load seating entries and subcategories.");
                    var buyCategories = UIBuyBrowsePanel.Categories[0];
                    var buySubIndex = buy.SelButtons.FindIndex(button => !button.Disabled);
                    Require(buySubIndex >= 0, "No Buy seating subcategory is available.");
                    buySubcategory = buyCategories[buySubIndex].IconName;
                    buy.InitSubcategory(buyCategories[buySubIndex]);
                    var buyItems = buy.FilterCategory?.ToList() ?? [];
                    Report.BuyCatalogItems = buyItems.Count;
                    Require(buyItems.Count > 0, "The selected Buy subcategory has no catalog items.");
                    buyItemIndex = buyItems.FindIndex(item => item.Special == null && item.Item.GUID != 0
                        && item.Item.Price <= (uint)Math.Max(0, initialBudget));
                    Require(buyItemIndex >= 0, "No affordable, placeable object is available in the selected Buy subcategory.");
                    Report.BuySubcategory = buySubcategory;
                    Report.BuyCatalogItemName = !string.IsNullOrWhiteSpace(buyItems[buyItemIndex].Item.CatalogName)
                        ? buyItems[buyItemIndex].Item.CatalogName
                        : !string.IsNullOrWhiteSpace(buyItems[buyItemIndex].Item.Name)
                            ? buyItems[buyItemIndex].Item.Name
                            : $"Object 0x{buyItems[buyItemIndex].Item.GUID:X8}";
                    Report.BuyCatalogItemGuid = buyItems[buyItemIndex].Item.GUID;
                    Report.BuyCatalogItemPrice = (int)buyItems[buyItemIndex].Item.Price;
                    Report.Phase = "buy-catalog";
                    QueueCapture("buy-catalog.png");
                    waitFrames = 20;
                    stage = 2;
                    break;

                case 2:
                    var activeBuy = panel.SubPanel as UIBuyBrowsePanel ?? throw new InvalidOperationException("Buy catalog disappeared before item selection.");
                    var buyItemsReady = activeBuy.FilterCategory?.ToList() ?? [];
                    Require(buyItemIndex >= 0 && buyItemIndex < buyItemsReady.Count, "Selected Buy item is no longer present in the active catalog.");
                    activeBuy.Selected(buyItemIndex);
                    var holding = screen.LotControl.ObjectHolder.Holding;
                    Require(holding != null, "Selecting a Buy catalog item did not create an object preview.");
                    Require(holding!.Group.BaseObject.Object.OBJ.GUID == Report.BuyCatalogItemGuid,
                        "The Buy preview does not match the selected catalog item.");
                    Report.BuyPreviewCreated = true;
                    Report.Phase = "buy-preview";
                    QueueCapture("buy-preview.png");
                    waitFrames = 10;
                    stage = 3;
                    break;

                case 3:
                    panel.SetSubpanel(null); // real panel cleanup cancels the uncommitted preview
                    Require(screen.LotControl.ObjectHolder.Holding == null, "Leaving Buy mode left an uncommitted object held.");
                    Require(screen.LotControl.CustomControl == null, "Leaving Buy mode left a custom placement tool active.");
                    Require(vm.TS1State.CurrentFamily!.Budget == initialBudget, "Opening and cancelling the Buy preview changed household funds.");
                    RequestMode(screen, UIMainPanelMode.BUILD);
                    panel.Switcher_OnCategorySelect(0);
                    Report.Phase = "build-mode";
                    QueueCapture("build-mode.png");
                    waitFrames = 20;
                    stage = 4;
                    break;

                case 4:
                    Require(panel.Mode == UIMainPanelMode.BUILD, "Build mode did not become the selected main-panel mode.");
                    Require(screen.LotControl.World.State.BuildMode == 2, "Build mode did not set the world BuildMode flag to 2.");
                    Require(!screen.LotControl.LiveMode, "Lot control remained in Live mode after entering Build mode.");
                    Require(vm.SpeedMultiplier == -1, "Simulation did not pause in Build mode.");
                    var build = panel.SubPanel as UIBuyBrowsePanel ?? throw new InvalidOperationException("Build category did not create a catalog panel.");
                    Require(build.Mode == UICatalogMode.Build && build.Category == 0 && build.ChoosingSub,
                        "Build architecture catalog did not open with its subcategories.");
                    var floorCategory = UIBuyBrowsePanel.BuildCategories[0].FirstOrDefault(cat => cat.MaskBit == 16)
                        ?? throw new InvalidOperationException("Floor-pattern subcategory is not defined.");
                    build.InitSubcategory(floorCategory);
                    var buildItems = build.FilterCategory?.ToList() ?? [];
                    Report.BuildCatalogItems = buildItems.Count;
                    Require(buildItems.Count > 0, "Build floor catalog loaded no patterns.");
                    buildToolIndex = buildItems.FindIndex(item => item.Special?.Control.Name == "UIFloorPainter");
                    Require(buildToolIndex >= 0, "Build floor catalog did not expose a floor-painting tool.");
                    floorPattern = (ushort)buildItems[buildToolIndex].Special.ResID;
                    Report.FloorPatternId = floorPattern;
                    Report.FloorExistingTileCount = vm.Context.Architecture.Floors.Sum(level => level.Count(tile => tile.Pattern != 0));
                    Report.BuildToolSelectionName = buildItems[buildToolIndex].Special.Res.GetName(buildItems[buildToolIndex].Special.ResID);
                    Report.Phase = "build-catalog";
                    QueueCapture("build-catalog.png");
                    waitFrames = 20;
                    stage = 5;
                    break;

                case 5:
                    var activeBuild = panel.SubPanel as UIBuyBrowsePanel ?? throw new InvalidOperationException("Build catalog disappeared before tool selection.");
                    var buildItemsReady = activeBuild.FilterCategory?.ToList() ?? [];
                    Require(buildToolIndex >= 0 && buildToolIndex < buildItemsReady.Count, "Selected Build tool is no longer present in the active catalog.");
                    Require(buildItemsReady[buildToolIndex].Special?.Control.Name == "UIFloorPainter", "The selected Build catalog entry is no longer a floor tool.");
                    Report.BuildToolName = buildItemsReady[buildToolIndex].Special!.Control.Name;
                    activeBuild.Selected(buildToolIndex);
                    Require(screen.LotControl.CustomControl?.GetType().Name == Report.BuildToolName,
                        "Selecting a Build floor pattern did not activate the matching architecture tool.");
                    Report.BuildToolActivated = true;
                    Report.Phase = "build-tool";
                    QueueCapture("build-tool.png");
                    waitFrames = 10;
                    stage = 6;
                    break;

                case 6:
                    Require(screen.LotControl.CustomControl?.GetType().Name == "UIFloorPainter",
                        "The selected floor pattern did not leave UIFloorPainter active.");
                    FindFloorTarget(vm);
                    vm.Context.Architecture.Commands.Clear();
                    vm.Context.Architecture.Commands.Add(floorCommand);
                    Report.Phase = "build-floor-preview";
                    QueueCapture("build-floor-preview.png");
                    stage = 7;
                    break;

                case 7:
                    vm.Context.Architecture.Commands.Clear(); // remove the preview before forwarding the real architecture command
                    Report.VmTs1 = vm.TS1;
                    Report.VmMyUid = vm.MyUID;
                    Report.LocalAvatarPresent = vm.GetAvatarByPersist(vm.MyUID) != null;
                    var driver = ReadMember(vm, "Driver");
                    var globalLink = ReadMember(driver, "GlobalLink");
                    Report.DriverType = driver?.GetType().Name;
                    Report.GlobalLinkType = globalLink?.GetType().Name;
                    Report.ContextReadyBeforeFloor = vm.Context.Ready;
                    Report.SchedulerTickBeforeFloor = vm.Scheduler.CurrentTickID;
                    Report.DriverTickBeforeFloor = ReadUIntMember(driver, "CurrentTick") ?? 0;
                    Report.FloorCommandType = floorCommand.Type.ToString();
                    Report.FloorCommandX = floorCommand.x;
                    Report.FloorCommandY = floorCommand.y;
                    Report.FloorCommandX2 = floorCommand.x2;
                    Report.FloorCommandY2 = floorCommand.y2;
                    Report.FloorCommandLevel = floorCommand.level;
                    Report.BudgetBeforeFloorSend = vm.TS1State.CurrentFamily!.Budget;
                    Report.FloorSourcePrice = FSO.Content.Content.Get().WorldFloors.Entries[Report.FloorPatternBefore].Price;
                    Report.FloorTargetPrice = FSO.Content.Content.Get().WorldFloors.Entries[floorPattern].Price;
                    vm.SendCommand(new VMNetArchitectureCmd { Commands = [floorCommand] });
                    Report.FloorCommandSent = true;
                    Report.Phase = "build-floor-command-sent";
                    waitFrames = 60;
                    stage = 8;
                    break;

                case 8:
                    Report.FloorPatternAfter = vm.Context.Architecture.GetFloor((short)Report.FloorTileX, (short)Report.FloorTileY, 1).Pattern;
                    Report.BudgetAfterFloor = vm.TS1State.CurrentFamily!.Budget;
                    Report.FloorOperationApplied = Report.FloorPatternAfter == floorPattern;
                    Report.BuildOperationError = Report.FloorOperationApplied ? null
                        : $"The floor command did not apply: expected pattern {floorPattern}, found {Report.FloorPatternAfter}.";
                    RequireBudgetGlobals(vm, "after the floor");
                    var expectedBudgetAfterFloor = floorBudgetBefore - (Report.FloorOperationApplied ? floorExpectedCost : 0);
                    Require(Report.BudgetAfterFloor == expectedBudgetAfterFloor,
                        $"Floor painting changed household funds unexpectedly (before {floorBudgetBefore}, after {Report.BudgetAfterFloor}, expected {expectedBudgetAfterFloor}).");
                    Report.Phase = "build-floor-result";
                    QueueCapture("build-floor-result.png");
                    stage = 9;
                    break;

                case 9:
                    panel.SetSubpanel(null); // remove the transient brush preview after the completed operation
                    Require(screen.LotControl.CustomControl == null, "Leaving Build mode left the architecture tool active.");
                    RequestMode(screen, UIMainPanelMode.BUY);
                    panel.Switcher_OnCategorySelect(0);
                    Report.Phase = "buy-mode-for-placement";
                    waitFrames = 20;
                    stage = 10;
                    break;

                case 10:
                    Require(panel.Mode == UIMainPanelMode.BUY, "Buy mode could not be reopened after the Build operation.");
                    var placementBuyPanel = panel.SubPanel as UIBuyBrowsePanel
                        ?? throw new InvalidOperationException("The Buy catalog did not reopen for object placement.");
                    Require(placementBuyPanel.ChoosingSub, "The Buy catalog did not reopen at its category list.");
                    var placementCategories = UIBuyBrowsePanel.Categories[0];
                    var placementSubIndex = placementCategories.FindIndex(category => category.IconName == buySubcategory);
                    Require(placementSubIndex >= 0, "The previously tested Buy seating subcategory disappeared.");
                    placementBuyPanel.InitSubcategory(placementCategories[placementSubIndex]);
                    var placementItems = placementBuyPanel.FilterCategory?.ToList() ?? [];
                    buyItemIndex = placementItems.FindIndex(item => item.Item.GUID == Report.BuyCatalogItemGuid);
                    Require(buyItemIndex >= 0, "The selected chair is no longer present in the Buy catalog.");
                    Report.Phase = "buy-catalog-for-placement";
                    QueueCapture("buy-catalog-for-placement.png");
                    stage = 11;
                    break;

                case 11:
                    var placementPanel = panel.SubPanel as UIBuyBrowsePanel
                        ?? throw new InvalidOperationException("The Buy catalog disappeared before chair placement.");
                    placementPanel.Selected(buyItemIndex);
                    var placementHolder = screen.LotControl.ObjectHolder;
                    var placementHolding = placementHolder.Holding
                        ?? throw new InvalidOperationException("Selecting the chair did not create its placement preview.");
                    Require(placementHolding.Group.BaseObject.Object.OBJ.GUID == Report.BuyCatalogItemGuid,
                        "The placement preview does not match the selected chair.");
                    buyExpectedCost = placementHolding.Price;
                    buyBudgetBefore = vm.TS1State.CurrentFamily!.Budget;
                    Require(buyExpectedCost > 0 && buyExpectedCost <= buyBudgetBefore,
                        "The selected chair is not affordable at its final catalog price.");
                    initialMatchingObjects = CountObjectsAtGuid(vm, Report.BuyCatalogItemGuid);
                    var buyTarget = FindBuyTarget(vm, placementHolder);
                    Report.BuyTileX = buyTarget.X;
                    Report.BuyTileY = buyTarget.Y;
                    Report.BuyExpectedCost = buyExpectedCost;
                    placementHolding.Clicked = true;
                    placementHolder.MouseUp(new UpdateState());
                    Require(placementHolder.Holding == null,
                        "The real object placement click did not release the held chair preview.");
                    Report.BuyCommandSent = true;
                    Report.Phase = "buy-object-command-sent";
                    waitFrames = 60;
                    stage = 12;
                    break;

                case 12:
                    Report.BudgetAfterBuy = vm.TS1State.CurrentFamily!.Budget;
                    RequireBudgetGlobals(vm, "after the chair purchase");
                    Report.FinalEntities = vm.Entities.Count;
                    Report.FinalMatchingObjects = CountObjectsAtGuid(vm, Report.BuyCatalogItemGuid);
                    Report.BuyObjectPresentAtTarget = vm.Entities.OfType<VMGameObject>().Any(entity =>
                        entity.Object.OBJ.GUID == Report.BuyCatalogItemGuid
                        && entity.Position.Level == 1
                        && entity.Position.TileX == Report.BuyTileX
                        && entity.Position.TileY == Report.BuyTileY);
                    Require(Report.FinalEntities > initialEntities, "The real Buy operation did not add an object to the lot.");
                    Require(Report.BuyObjectPresentAtTarget, "The purchased chair was not found at its selected lot coordinates.");
                    Require(Report.FinalMatchingObjects == initialMatchingObjects + 1,
                        $"The purchased chair count did not increase by one (before {initialMatchingObjects}, after {Report.FinalMatchingObjects}).");
                    Require(Report.BudgetAfterBuy == buyBudgetBefore - buyExpectedCost,
                        $"The chair purchase changed household funds unexpectedly (before {buyBudgetBefore}, after {Report.BudgetAfterBuy}, expected cost {buyExpectedCost}).");
                    Report.Phase = "buy-object-placed";
                    QueueCapture("buy-object-placed.png");
                    stage = 13;
                    break;

                case 13:
                    panel.SetSubpanel(null); // buying can leave another preview ready for repeat placement
                    Require(screen.LotControl.ObjectHolder.Holding == null, "A repeated-placement preview remained after leaving Buy mode.");
                    RequestMode(screen, UIMainPanelMode.LIVE);
                    Report.Phase = "return-live";
                    waitFrames = 20;
                    stage = 14;
                    break;

                case 14:
                    Require(panel.Mode == UIMainPanelMode.LIVE, "The main panel did not return to Live mode.");
                    Require(screen.LotControl.World.State.BuildMode == 0, "Returning to Live mode did not clear the world BuildMode flag.");
                    Require(screen.LotControl.LiveMode, "Lot control did not return to Live mode.");
                    if (screen.Desktop && screen.Frontend.DesktopUCP != null)
                        Require(screen.Frontend.DesktopUCP.LiveButton.Selected, "Desktop mode toolbar did not select its Live button.");
                    Require(vm.SpeedMultiplier != -1, "Simulation remained paused after returning to Live mode.");
                    Require(screen.LotControl.ObjectHolder.Holding == null && screen.LotControl.CustomControl == null,
                        "A Buy preview or Build tool remained after returning to Live mode.");
                    Report.FinalBudget = vm.TS1State.CurrentFamily!.Budget;
                    RequireBudgetGlobals(vm, "at the end");
                    if (Environment.GetEnvironmentVariable("DAYFRAME_HUD_MONEY_CHECK") == "1" && screen.Desktop && screen.Frontend.DesktopUCP != null)
                    {
                        var ucp = screen.Frontend.DesktopUCP;
                        ucp.Update(new UpdateState());
                        var wantHud = "§" + Math.Min(Report.FinalBudget, 9999999).ToString("##,#0");
                        Console.WriteLine($"[hud-money-buybuild] visible={ucp.MoneyLabel.Visible}, caption='{ucp.MoneyLabel.Caption}', want='{wantHud}'");
                        Require(ucp.MoneyLabel.Visible && ucp.MoneyLabel.Caption == wantHud,
                            $"Desktop HUD money mismatch after buy/build (visible={ucp.MoneyLabel.Visible}, caption='{ucp.MoneyLabel.Caption}', expected '{wantHud}').");
                    }
                    var expectedFinalBudget = initialBudget - (Report.FloorOperationApplied ? floorExpectedCost : 0) - buyExpectedCost;
                    Require(Report.FinalBudget == expectedFinalBudget,
                        $"Final budget did not reflect only the completed floor and chair operations (expected {expectedFinalBudget}, found {Report.FinalBudget}).");
                    Report.FinalArchitectureCommands = vm.Context.Architecture.Commands.Count;
                    Require(Report.FinalArchitectureCommands == initialArchitectureCommands,
                        "A transient architecture preview remained after returning to Live mode.");
                    Report.FinalEntities = vm.Entities.Count;
                    // batch6 SOCIAL-01 B1.4-B1.7 & B4 (OBSERVED, 0x452199): without the non-original Thread.Interrupt latch,
                    // lot-load controllers sleep naturally and the blocking dialog pauses at tick 4 instead of tick 2.
                    // Returning to Live mode runs tick 4, where 36 off-lot controllers/tokens self-remove via primitive 18
                    // (Allow in Downtown/Vacation/Studio Only, 4106:main@3), dropping total entities (376 -> 340) as in --smoke/--food.
                    // Total entity count increase is checked while paused in stage 12; here verify the purchased object remains in Live mode.
                    Report.FinalMatchingObjects = CountObjectsAtGuid(vm, Report.BuyCatalogItemGuid);
                    Report.BuyObjectPresentAtTarget = vm.Entities.OfType<VMGameObject>().Any(entity =>
                        entity.Object.OBJ.GUID == Report.BuyCatalogItemGuid
                        && entity.Position.Level == 1
                        && entity.Position.TileX == Report.BuyTileX
                        && entity.Position.TileY == Report.BuyTileY);
                    Require(Report.BuyObjectPresentAtTarget && Report.FinalMatchingObjects == initialMatchingObjects + 1,
                        $"The purchased chair did not remain on the lot after returning to Live mode (present={Report.BuyObjectPresentAtTarget}, matching={Report.FinalMatchingObjects}, expected={initialMatchingObjects + 1}).");
                    Require(screen.LotControl.ObjectHolder.Holding == null, "An object preview is still held at the end of the mode test.");
                    Report.Phase = "passed";
                    QueueCapture("live-after.png");
                    stage = 15;
                    break;

                default:
                    break;
            }
        }
        catch (Exception error)
        {
            Report.Success = false;
            Report.Error = error.Message;
            Report.Phase = "failed";
            Save();
        }

        if (label != null) label.Caption = $"Teste Buy/Build | {Report.Phase} | "
            + (disposablePersistence ? "M8: cópia externa descartável" : "mudanças só nesta sessão; não salvar");
        Save();
    }

    public void Draw(Action<string> capture)
    {
        if (capturePending == null) return;
        var name = capturePending;
        capturePending = null;
        capture(name);
        Report.Captures.Add(name);
        if (stage == 15)
        {
            Report.Success = Report.FloorOperationApplied && Report.BuyObjectPresentAtTarget;
            Report.Error = Report.Success ? null : Report.BuildOperationError ?? "The Buy placement did not complete.";
            Report.Phase = Report.Success ? "passed" : "partial-failure";
        }
        Save();
    }

    private void QueueCapture(string name) => capturePending = name;

    private void SampleFloorPipeline(VM vm)
    {
        if (Report.FloorPipelineSamples.Count >= 8 && waitFrames % 10 != 0) return;
        var driver = ReadMember(vm, "Driver");
        var globalLink = ReadMember(driver, "GlobalLink");
        var driverQueue = ReadPrivateCount(driver, "QueuedCmds");
        var architectureQueue = ReadPrivateCount(globalLink, "ArchBuffer");
        var tile = vm.Context.Architecture.GetFloor((short)Report.FloorTileX, (short)Report.FloorTileY, 1).Pattern;
        var driverTick = ReadUIntMember(driver, "CurrentTick") ?? 0;
        var queued = ReadMember(driver, "QueuedCmds") as System.Collections.IEnumerable;
        var descriptions = queued?.Cast<object>().Select(value => ReadMember(value, "Command") ?? value)
            .Select(command => command.GetType().Name
                + (command is VMNetArchitectureCmd architecture ? ":" + string.Join("/", architecture.Commands.Select(x => $"{x.Type}:{x.pattern}")) : "")) ?? [];
        Report.FloorPipelineSamples.Add($"wait={waitFrames},driver={driverQueue},arch={architectureQueue},tile={tile},driverTick={driverTick},schedulerTick={vm.Scheduler.CurrentTickID},budget={vm.TS1State.CurrentFamily?.Budget},queue={string.Join(";", descriptions)}");
    }

    private static object? ReadMember(object? owner, string memberName)
    {
        if (owner == null) return null;
        var field = owner.GetType().GetField(memberName,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
        if (field != null) return field.GetValue(owner);
        return owner.GetType().GetProperty(memberName,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(owner);
    }

    private static int ReadPrivateCount(object? owner, string fieldName) =>
        ReadMember(owner, fieldName) is System.Collections.ICollection collection ? collection.Count : -1;

    private static uint? ReadUIntMember(object? owner, string memberName)
    {
        var value = ReadMember(owner, memberName);
        return value == null ? null : Convert.ToUInt32(value);
    }

    private void FindFloorTarget(VM vm)
    {
        var architecture = vm.Context.Architecture;
        var center = vm.GetAvatarByPersist(vm.MyUID)?.Position
            ?? vm.Entities.OfType<VMAvatar>().FirstOrDefault()?.Position
            ?? throw new InvalidOperationException("No avatar is available to anchor the floor test position.");
        var candidates = from x in Enumerable.Range(1, architecture.Width - 2)
                         from y in Enumerable.Range(1, architecture.Height - 2)
                         let oldPattern = architecture.GetFloor((short)x, (short)y, 1).Pattern
                         where oldPattern != 0 && oldPattern != floorPattern
                         orderby (x - center.TileX) * (x - center.TileX) + (y - center.TileY) * (y - center.TileY)
                         select (x, y, oldPattern);
        foreach (var candidate in candidates)
        {
            Report.FloorDifferentPatternTiles++;
            if (architecture.OutsideClip((short)candidate.x, (short)candidate.y, 1))
            { Report.FloorClippedCandidates++; continue; }
            var wall = architecture.GetWall((short)candidate.x, (short)candidate.y, 1);
            if ((byte)wall.Segments > 15) { Report.FloorDiagonalCandidates++; continue; }
            var pos = LotTilePos.FromBigTile((short)candidate.x, (short)candidate.y, 1);
            if (!vm.Context.CheckFloorValid(pos, new FloorTile { Pattern = floorPattern }))
            { Report.FloorInvalidCandidates++; continue; }
            if (vm.Context.ObjectQueries.GetObjectsAt(pos)?.Count > 0)
            { Report.FloorOccupiedCandidates++; continue; }
            var command = new FSO.SimAntics.Model.VMArchitectureCommand
            {
                Type = FSO.SimAntics.Model.VMArchitectureCommandType.FLOOR_RECT,
                x = candidate.x,
                y = candidate.y,
                level = 1,
                pattern = floorPattern,
                style = 0
            };
            var cost = architecture.SimulateCommands([command], true); // the UI preview runs transiently without requiring a command caller
            Report.FloorCostChecks++;
            Report.FloorLastTestCost = cost;
            if (cost > 0) Report.FloorPositiveCostCandidates++;
            else if (cost == 0) Report.FloorZeroCostCandidates++;
            else Report.FloorRefundCandidates++;
            if (cost > vm.TS1State.CurrentFamily!.Budget) continue;
            Report.FloorTileX = candidate.x;
            Report.FloorTileY = candidate.y;
            Report.FloorPatternBefore = candidate.oldPattern;
            Report.FloorPatternExpected = floorPattern;
            Report.FloorExpectedCost = cost;
            floorExpectedCost = cost;
            floorBudgetBefore = vm.TS1State.CurrentFamily.Budget;
            floorCommand = command;
            return;
        }
        throw new InvalidOperationException($"No unoccupied floor tile accepted pattern {floorPattern} at an affordable cost ({Report.FloorExistingTileCount} floor tiles, {Report.FloorDifferentPatternTiles} differing tiles, {Report.FloorDiagonalCandidates} diagonals, {Report.FloorInvalidCandidates} invalid by objects, {Report.FloorOccupiedCandidates} occupied candidates, {Report.FloorCostChecks} cost checks, {Report.FloorPositiveCostCandidates} positive costs, {Report.FloorZeroCostCandidates} zero costs, last cost {Report.FloorLastTestCost}).");
    }

    private Point FindBuyTarget(VM vm,
        Simitone.Client.UI.Panels.UIObjectHolder holder)
    {
        var center = vm.GetAvatarByPersist(vm.MyUID)?.Position
            ?? vm.Entities.OfType<VMAvatar>().FirstOrDefault()?.Position
            ?? throw new InvalidOperationException("No local avatar is available to anchor the chair placement.");
        var architecture = vm.Context.Architecture;
        var candidates = from x in Enumerable.Range(1, architecture.Width - 2)
                         from y in Enumerable.Range(1, architecture.Height - 2)
                         orderby (x - center.TileX) * (x - center.TileX) + (y - center.TileY) * (y - center.TileY)
                         select new Point(x, y);
        foreach (var tile in candidates)
        {
            holder.MoveSelected(new Vector2(tile.X, tile.Y), 1);
            if (holder.Holding?.CanPlace == FSO.SimAntics.Model.VMPlacementError.Success)
                return tile;
        }
        throw new InvalidOperationException("No legal chair placement was visible in the current lot viewport.");
    }

    private static int CountObjectsAtGuid(VM vm, uint guid) => vm.Entities.OfType<VMGameObject>()
        .Count(entity => entity.Object.OBJ.GUID == guid);

    private void RequestMode(TS1GameScreen screen, UIMainPanelMode mode)
    {
        if (screen.Desktop && screen.Frontend.DesktopUCP?.OnModeClick is { } onModeClick)
        {
            Require(!onModeClick(mode), "Desktop toolbar requested a mode-selection flow instead of applying the requested mode.");
            Report.ModeSwitchRoute = "DesktopUCP.OnModeClick";
        }
        else
        {
            screen.Frontend.MainPanel.SetMode(mode);
            Report.ModeSwitchRoute ??= "UIMainPanel.SetMode fallback";
        }
    }

    /// <summary>Patch 0068: after a change of the household funds by the real buy / build commit, globals 14/13 are budget / 10000 and % 10000.</summary>
    private void RequireBudgetGlobals(FSO.SimAntics.VM vm, string when)
    {
        var budget = vm.TS1State.CurrentFamily!.Budget;
        var g14 = vm.GetGlobalValue(14);
        var g13 = vm.GetGlobalValue(13);
        Console.WriteLine($"[budget-globals] {when}: funds {budget}, global 14 = {g14}, global 13 = {g13}, global 32 = {vm.GetGlobalValue(32)}");
        Require(vm.GetGlobalValue(32) == 0 && g14 == unchecked((short)(budget / 10000)) && g13 == unchecked((short)(budget % 10000)),
            $"Budget globals out of step {when}: funds {budget}, global 14 = {g14}, global 13 = {g13}, global 32 = {vm.GetGlobalValue(32)}.");
    }

    private void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        Report.ChecksPassed++;
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "buy-build-mode.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class BuyBuildModeReport
{
    public string Scenario { get; } = "Residential Buy and Build mode smoke";
    public bool Success { get; set; }
    public string Phase { get; set; } = "starting";
    public string? Error { get; set; }
    public bool BuildBuyEnabled { get; set; }
    public string? ModeSwitchRoute { get; set; }
    public int InitialEntities { get; set; }
    public int FinalEntities { get; set; }
    public int InitialBudget { get; set; }
    public int FinalBudget { get; set; }
    public int InitialArchitectureCommands { get; set; }
    public int FinalArchitectureCommands { get; set; }
    public int BuyCatalogItems { get; set; }
    public string? BuySubcategory { get; set; }
    public string? BuyCatalogItemName { get; set; }
    public uint BuyCatalogItemGuid { get; set; }
    public int BuyCatalogItemPrice { get; set; }
    public bool BuyPreviewCreated { get; set; }
    public int BuildCatalogItems { get; set; }
    public string? BuildToolName { get; set; }
    public string? BuildToolSelectionName { get; set; }
    public bool BuildToolActivated { get; set; }
    public bool FloorCommandSent { get; set; }
    public bool FloorOperationApplied { get; set; }
    public string? BuildOperationError { get; set; }
    public bool VmTs1 { get; set; }
    public uint VmMyUid { get; set; }
    public bool LocalAvatarPresent { get; set; }
    public string? DriverType { get; set; }
    public string? GlobalLinkType { get; set; }
    public bool ContextReadyBeforeFloor { get; set; }
    public uint SchedulerTickBeforeFloor { get; set; }
    public uint DriverTickBeforeFloor { get; set; }
    public string? FloorCommandType { get; set; }
    public int FloorCommandX { get; set; }
    public int FloorCommandY { get; set; }
    public int FloorCommandX2 { get; set; }
    public int FloorCommandY2 { get; set; }
    public sbyte FloorCommandLevel { get; set; }
    public List<string> FloorPipelineSamples { get; } = [];
    public ushort FloorPatternId { get; set; }
    public int FloorExistingTileCount { get; set; }
    public int FloorDifferentPatternTiles { get; set; }
    public int FloorOccupiedCandidates { get; set; }
    public int FloorClippedCandidates { get; set; }
    public int FloorDiagonalCandidates { get; set; }
    public int FloorInvalidCandidates { get; set; }
    public int FloorCostChecks { get; set; }
    public int FloorPositiveCostCandidates { get; set; }
    public int FloorZeroCostCandidates { get; set; }
    public int FloorRefundCandidates { get; set; }
    public int FloorLastTestCost { get; set; }
    public int FloorTileX { get; set; }
    public int FloorTileY { get; set; }
    public ushort FloorPatternBefore { get; set; }
    public ushort FloorPatternExpected { get; set; }
    public ushort FloorPatternAfter { get; set; }
    public int FloorExpectedCost { get; set; }
    public int BudgetBeforeFloorSend { get; set; }
    public int FloorSourcePrice { get; set; }
    public int FloorTargetPrice { get; set; }
    public int BudgetAfterFloor { get; set; }
    public bool BuyCommandSent { get; set; }
    public int BuyTileX { get; set; }
    public int BuyTileY { get; set; }
    public int BuyExpectedCost { get; set; }
    public int BudgetAfterBuy { get; set; }
    public int FinalMatchingObjects { get; set; }
    public bool BuyObjectPresentAtTarget { get; set; }
    public int ChecksPassed { get; set; }
    public List<string> Captures { get; } = [];
}

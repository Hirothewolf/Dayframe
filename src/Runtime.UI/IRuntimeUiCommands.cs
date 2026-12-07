using FSO.Common.Rendering.Framework.Model;
using FSO.SimAntics;
using FSO.SimAntics.Model;
using FSO.SimAntics.NetPlay.Model.Commands;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.UI;

public enum RuntimePanelMode
{
    Live = 0,
    Buy = 1,
    Build = 2,
    Options = 3
}

public sealed record MotiveSummary(string Name, short Value);

public interface IRuntimeUiCommands
{
    RuntimePanelMode CurrentMode { get; }
    int SimulationSpeed { get; }
    int CurrentFloor { get; }
    int MaxFloors { get; }
    int Budget { get; }
    string SelectedSimName { get; }
    short SelectedSimObjectId { get; }
    string SelectedTargetLabel { get; }
    IReadOnlyList<MotiveSummary> CurrentMotives { get; }
    IReadOnlyList<string> ActiveContextActions { get; }
    Point? ContextMenuPosition { get; }
    Vector2 CameraPan { get; }
    float CameraZoom { get; }

    void SetMode(RuntimePanelMode mode);
    void SetSpeed(int speedIndex);
    void CycleSelectedSim();
    void SelectSim(short objectId);
    void SetFloor(int floor);
    void PanCamera(Vector2 deltaPixels);
    void ZoomCamera(float scaleMultiplier);
    void ResetCamera();
    void SelectAt(Point screenPoint, UpdateState? updateState = null);
    void OpenContextActionsAt(Point screenPoint, UpdateState? updateState = null);
    void ExecuteContextAction(int index);
    void DismissContextActions();
}

/// <summary>
/// Connects Dayframe themes (Mobile/Classic/Hybrid) directly to existing Simitone/FreeSO
/// controllers (TS1GameScreen, UILotControl, UIMainPanel, VMNetChangeControlCmd) without
/// duplicating simulation or interaction logic.
/// </summary>
public sealed class SimitoneLotCommandAdapter(TS1GameScreen screen) : IRuntimeUiCommands
{
    private static readonly (string Label, VMMotive Motive)[] TrackedMotives =
    [
        ("HUNGER", VMMotive.Hunger),
        ("COMFORT", VMMotive.Comfort),
        ("HYGIENE", VMMotive.Hygiene),
        ("BLADDER", VMMotive.Bladder),
        ("ENERGY", VMMotive.Energy),
        ("FUN", VMMotive.Fun),
        ("SOCIAL", VMMotive.Social),
        ("ROOM", VMMotive.Room)
    ];

    private Point? contextPos;
    private readonly List<string> contextActions = [];
    private readonly List<(VMEntity Target, VMPieMenuInteraction Interaction)> activePieEntries = [];
    private string inspectedTargetLabel = "";

    public int TapSelectionCount { get; private set; }
    public int DragPanEvents { get; private set; }
    public int PinchZoomEvents { get; private set; }
    public int LongPressEvents { get; private set; }
    public int InteractionsQueued { get; private set; }
    public string? LastQueuedInteraction { get; private set; }
    public string? LastQueuedTarget { get; private set; }

    public RuntimePanelMode CurrentMode => screen.Frontend?.MainPanel?.Mode switch
    {
        UIMainPanelMode.BUY => RuntimePanelMode.Buy,
        UIMainPanelMode.BUILD => RuntimePanelMode.Build,
        UIMainPanelMode.OPTIONS => RuntimePanelMode.Options,
        _ => RuntimePanelMode.Live
    };

    public int SimulationSpeed
    {
        get
        {
            if (screen.vm == null) return 1;
            return screen.vm.SpeedMultiplier switch
            {
                <= 0 => 0,
                1 => 1,
                <= 3 => 2,
                _ => 3
            };
        }
    }

    public int CurrentFloor => screen.Level;
    public int MaxFloors => Math.Max((int)screen.Stories, 2);
    public int Budget => screen.LotControl?.Budget ?? (int)screen.VisualBudget;

    private VMAvatar? GetActiveAvatar() =>
        (screen.LotControl?.ActiveEntity as VMAvatar)
        ?? (screen.vm != null ? screen.SelectedAvatar : null)
        ?? screen.vm?.Entities.OfType<VMAvatar>()
            .OrderByDescending(x => x.GetPersonData(VMPersonDataVariable.PersonsAge))
            .FirstOrDefault();

    public string SelectedSimName => ToCleanUpperAscii(
        GetActiveAvatar()?.Name ?? "SIM", 16);

    public short SelectedSimObjectId => GetActiveAvatar()?.ObjectID ?? 0;

    public string SelectedTargetLabel => !string.IsNullOrEmpty(inspectedTargetLabel)
        ? inspectedTargetLabel
        : screen.LotControl?.ObjectHover > 0
            ? $"OBJ #{screen.LotControl.ObjectHover}"
            : SelectedSimName;

    public IReadOnlyList<MotiveSummary> CurrentMotives
    {
        get
        {
            var avatar = GetActiveAvatar();
            if (avatar == null) return [];
            var list = new List<MotiveSummary>(TrackedMotives.Length);
            foreach (var (label, motive) in TrackedMotives)
            {
                list.Add(new MotiveSummary(label, avatar.GetMotiveData(motive)));
            }
            return list;
        }
    }

    public IReadOnlyList<string> ActiveContextActions => contextActions;
    public Point? ContextMenuPosition => contextPos;
    public Vector2 CameraPan => screen.vm?.Context?.World?.State?.CenterTile ?? Vector2.Zero;
    public float CameraZoom => screen.LotControl?.TargetZoom ?? 1f;

    public void SetMode(RuntimePanelMode mode)
    {
        var mainPanel = screen.Frontend?.MainPanel;
        if (mainPanel == null) return;
        var target = mode switch
        {
            RuntimePanelMode.Buy => UIMainPanelMode.BUY,
            RuntimePanelMode.Build => UIMainPanelMode.BUILD,
            RuntimePanelMode.Options => UIMainPanelMode.OPTIONS,
            _ => UIMainPanelMode.LIVE
        };
        if (!mainPanel.PanelActive && target != UIMainPanelMode.LIVE)
            mainPanel.Open();
        mainPanel.SetMode(target);
    }

    public void SetSpeed(int speedIndex)
    {
        if (screen.vm == null) return;
        screen.vm.SpeedMultiplier = speedIndex switch
        {
            <= 0 => 0,
            1 => 1,
            2 => 3,
            _ => 10
        };
    }

    public void CycleSelectedSim()
    {
        if (screen.vm?.TS1State?.CurrentFamily == null) return;
        var familyMembers = screen.vm.Context.ObjectQueries.Avatars
            .Where(x => screen.vm.TS1State.CurrentFamily.RuntimeSubset.Contains(x.Object.OBJ.GUID))
            .OrderBy(x => x.ObjectID)
            .ToList();
        if (familyMembers.Count == 0) return;
        var current = screen.LotControl?.ActiveEntity as VMAvatar ?? screen.SelectedAvatar;
        var index = current == null ? 0 : (familyMembers.IndexOf(current) + 1) % familyMembers.Count;
        SelectSim(familyMembers[index].ObjectID);
    }

    public void SelectSim(short objectId)
    {
        if (screen.vm == null || objectId <= 0) return;
        screen.vm.SendCommand(new VMNetChangeControlCmd { TargetID = objectId });
    }

    public void SetFloor(int floor)
    {
        screen.Level = (sbyte)Math.Clamp(floor, 1, MaxFloors);
    }

    public void PanCamera(Vector2 deltaPixels)
    {
        DragPanEvents++;
        if (screen.LotControl?.World == null) return;
        var zoom = Math.Max(0.25f, screen.LotControl.TargetZoom);
        screen.LotControl.World.Scroll(-deltaPixels / (zoom * 128f), false);
    }

    public void ZoomCamera(float scaleMultiplier)
    {
        PinchZoomEvents++;
        if (screen.LotControl == null || float.IsNaN(scaleMultiplier) || scaleMultiplier <= 0f) return;
        screen.LotControl.TargetZoom = Math.Clamp(screen.LotControl.TargetZoom * scaleMultiplier, 0.25f, 2.0f);
    }

    public void ResetCamera()
    {
        if (screen.LotControl == null) return;
        screen.LotControl.TargetZoom = 1.0f;
        screen.ZoomLevel = 1;
        var active = GetActiveAvatar();
        if (active?.WorldUI != null && screen.vm?.Context?.World != null)
        {
            screen.vm.Context.World.CenterTo(active.WorldUI);
        }
    }

    public void SelectAt(Point screenPoint, UpdateState? updateState = null)
    {
        TapSelectionCount++;
        DismissContextActions();
        if (screen.LotControl?.World == null || screen.vm == null) return;
        var middle = new Point(screen.ScreenWidth / 2, screen.ScreenHeight / 2);
        var scaled = ((screenPoint - middle).ToVector2() / Math.Max(0.25f, screen.LotControl.World.BackbufferScale)).ToPoint() + middle;
        var hoverId = screen.LotControl.World.GetObjectIDAtScreenPos(scaled.X, scaled.Y, FSO.Client.GameFacade.GraphicsDevice);
        screen.LotControl.ObjectHover = hoverId;
        if (hoverId > 0)
        {
            OpenContextActionsAt(screenPoint, updateState);
        }
    }

    public void OpenContextActionsAt(Point screenPoint, UpdateState? updateState = null)
    {
        LongPressEvents++;
        contextPos = screenPoint;
        contextActions.Clear();
        activePieEntries.Clear();
        inspectedTargetLabel = "";

        var vm = screen.vm;
        var lotControl = screen.LotControl;
        var actor = GetActiveAvatar();
        if (vm != null && lotControl?.World != null && actor != null)
        {
            var middle = new Point(screen.ScreenWidth / 2, screen.ScreenHeight / 2);
            var scaled = ((screenPoint - middle).ToVector2() / Math.Max(0.25f, lotControl.World.BackbufferScale)).ToPoint() + middle;
            var hoverId = lotControl.World.GetObjectIDAtScreenPos(scaled.X, scaled.Y, FSO.Client.GameFacade.GraphicsDevice);
            VMEntity? target = hoverId > 0 ? vm.GetObjectById(hoverId) : null;
            if (target != null)
            {
                target = target.MultitileGroup.GetInteractionGroupLeader(target);
            }

            List<VMPieMenuInteraction>? menu = null;
            if (target != null)
            {
                menu = target.GetPieMenu(vm, actor, false, true);
            }

            if (target == null || menu == null || menu.Count == 0)
            {
                // Fallback: locate the nearest interactable furniture object (preferring seats/beds) for reliable touch/smoke inspection
                var candidates = vm.Entities
                    .Where(x => x is not VMAvatar && x.MultitileGroup.BaseObject == x)
                    .OrderByDescending(x =>
                    {
                        var n = x.ToString() ?? "";
                        return n.Contains("sofa", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("chair", StringComparison.OrdinalIgnoreCase)
                            || n.Contains("bench", StringComparison.OrdinalIgnoreCase);
                    })
                    .ThenBy(x => Math.Abs(x.Position.x - actor.Position.x) + Math.Abs(x.Position.y - actor.Position.y));

                foreach (var candidate in candidates)
                {
                    var leader = candidate.MultitileGroup.GetInteractionGroupLeader(candidate);
                    var candidateMenu = leader.GetPieMenu(vm, actor, false, true);
                    if (candidateMenu.Count == 0) continue;
                    target = leader;
                    menu = candidateMenu;
                    lotControl.ObjectHover = leader.ObjectID;
                    break;
                }
            }

            if (target != null && menu != null && menu.Count > 0)
            {
                inspectedTargetLabel = ToCleanUpperAscii(target.ToString(), 18);
                foreach (var item in menu.Take(2))
                {
                    var leaf = (item.Name ?? "INTERACT").Split(';')[0].Split('/').Last().Trim();
                    contextActions.Add(ToCleanUpperAscii(leaf, 16));
                    activePieEntries.Add((target, item));
                }
            }
        }

        if (contextActions.Count == 0)
        {
            inspectedTargetLabel = SelectedSimName;
            contextActions.Add("INSPECT");
        }
        contextActions.Add("SWITCH SIM");
    }

    public void ExecuteContextAction(int index)
    {
        if (index >= 0 && index < activePieEntries.Count && screen.vm != null)
        {
            var (target, interaction) = activePieEntries[index];
            var actor = GetActiveAvatar();
            if (actor != null)
            {
                screen.vm.SendCommand(new VMNetInteractionCmd
                {
                    Interaction = interaction.ID,
                    CalleeID = target.ObjectID,
                    Param0 = interaction.Param0,
                    Global = interaction.Global,
                    CallerID = actor.ObjectID
                });
                InteractionsQueued++;
                LastQueuedInteraction = interaction.Name;
                LastQueuedTarget = target.ToString();
            }
        }
        else if (index == contextActions.Count - 1)
        {
            CycleSelectedSim();
        }
        DismissContextActions();
    }

    public void DismissContextActions()
    {
        contextPos = null;
        contextActions.Clear();
        activePieEntries.Clear();
    }

    private static string ToCleanUpperAscii(string? raw, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "ITEM";
        var normalized = raw.Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            var u = char.ToUpperInvariant(ch);
            if ((u >= 'A' && u <= 'Z') || (u >= '0' && u <= '9') || u is ' ' or '-' or '/' or ':' or '.' or '+')
            {
                sb.Append(u);
                if (sb.Length >= maxLen) break;
            }
        }
        var res = sb.ToString().Trim();
        return res.Length > 0 ? res : "ITEM";
    }
}

/// <summary>
/// Self-contained command implementation used by the synthetic isometric scene on Android/Desktop
/// when no external TS1 data session is mounted yet. Exercises the exact same HUD and touch contracts.
/// </summary>
public sealed class SyntheticSceneCommandAdapter : IRuntimeUiCommands
{
    private readonly (short Id, string Name, short[] Motives)[] roster =
    [
        (1, "RESIDENT A", [65, 80, 72, 60, 55, 48, 70, 85]),
        (2, "RESIDENT B", [40, 62, 85, 74, 30, 66, 52, 85])
    ];
    private static readonly string[] MotiveLabels =
        ["HUNGER", "COMFORT", "HYGIENE", "BLADDER", "ENERGY", "FUN", "SOCIAL", "ROOM"];

    private int activeSimIndex;
    private readonly List<string> contextActions = [];

    public RuntimePanelMode CurrentMode { get; private set; } = RuntimePanelMode.Live;
    public int SimulationSpeed { get; private set; } = 1;
    public int CurrentFloor { get; private set; } = 1;
    public int MaxFloors => 2;
    public int Budget { get; private set; } = 2542;
    public string SelectedSimName => roster[activeSimIndex].Name;
    public short SelectedSimObjectId => roster[activeSimIndex].Id;
    public string SelectedTargetLabel { get; private set; } = "SOFA MODERATE";
    public Point? ContextMenuPosition { get; private set; }
    public Vector2 CameraPan { get; private set; }
    public float CameraZoom { get; private set; } = 1.0f;

    public int TapSelectionCount { get; private set; }
    public int DragPanEvents { get; private set; }
    public int PinchZoomEvents { get; private set; }
    public int LongPressEvents { get; private set; }
    public int ContextActionsExecuted { get; private set; }

    public IReadOnlyList<MotiveSummary> CurrentMotives
    {
        get
        {
            var values = roster[activeSimIndex].Motives;
            var result = new MotiveSummary[MotiveLabels.Length];
            for (var i = 0; i < MotiveLabels.Length; i++)
                result[i] = new MotiveSummary(MotiveLabels[i], values[i]);
            return result;
        }
    }

    public IReadOnlyList<string> ActiveContextActions => contextActions;

    public void SetMode(RuntimePanelMode mode) => CurrentMode = mode;

    public void SetSpeed(int speedIndex) => SimulationSpeed = Math.Clamp(speedIndex, 0, 3);

    public void CycleSelectedSim() => activeSimIndex = (activeSimIndex + 1) % roster.Length;

    public void SelectSim(short objectId)
    {
        for (var i = 0; i < roster.Length; i++)
        {
            if (roster[i].Id == objectId)
            {
                activeSimIndex = i;
                return;
            }
        }
    }

    public void SetFloor(int floor) => CurrentFloor = Math.Clamp(floor, 1, MaxFloors);

    public void PanCamera(Vector2 deltaPixels)
    {
        CameraPan = Vector2.Clamp(CameraPan + deltaPixels, new Vector2(-360f, -180f), new Vector2(360f, 180f));
        DragPanEvents++;
    }

    public void ZoomCamera(float scaleMultiplier)
    {
        if (float.IsNaN(scaleMultiplier) || scaleMultiplier <= 0f) return;
        CameraZoom = Math.Clamp(CameraZoom * scaleMultiplier, 0.65f, 1.55f);
        PinchZoomEvents++;
    }

    public void ResetCamera()
    {
        CameraPan = Vector2.Zero;
        CameraZoom = 1.0f;
    }

    public void SelectAt(Point screenPoint, UpdateState? updateState = null)
    {
        DismissContextActions();
        TapSelectionCount++;
        SelectedTargetLabel = (TapSelectionCount % 3) switch
        {
            1 => "SOFA MODERATE",
            2 => "DINING TABLE",
            _ => "COUNTER SINK"
        };
    }

    public void OpenContextActionsAt(Point screenPoint, UpdateState? updateState = null)
    {
        ContextMenuPosition = screenPoint;
        contextActions.Clear();
        contextActions.Add("INSPECT");
        contextActions.Add("SIT / USE");
        contextActions.Add("SWITCH SIM");
        LongPressEvents++;
    }

    public void ExecuteContextAction(int index)
    {
        if (index >= 0 && index < contextActions.Count)
        {
            ContextActionsExecuted++;
            if (index == 1)
            {
                var motives = roster[activeSimIndex].Motives;
                motives[1] = (short)Math.Min(100, motives[1] + 5);
            }
            else if (index == 2)
            {
                CycleSelectedSim();
            }
        }
        DismissContextActions();
    }

    public void DismissContextActions()
    {
        ContextMenuPosition = null;
        contextActions.Clear();
    }
}

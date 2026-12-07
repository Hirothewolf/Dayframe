using System.Runtime.CompilerServices;
using System.Text.Json;
using FSO.Client.UI.Controls;
using FSO.Client.UI.Framework;
using FSO.Common.Utils;
using FSO.LotView;
using FSO.SimAntics;
using FSO.SimAntics.Marshals;
using FSO.SimAntics.Model;
using Microsoft.Xna.Framework;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

internal sealed class TransitionScenario(string output)
{
    public TransitionReport Report { get; } = new();
    private VM? stoppedVm;
    private WeakReference<VM>? oldVm;
    private WeakReference<World>? oldWorld;
    private WeakReference<UILotControl>? oldControl;
    private WeakReference<VMEntity>[] oldEntities = [];
    private byte[]? snapshot;
    private uint stoppedTick;
    private int phaseFrames;
    private UILabel? label;
    private readonly Queue<string> captures = new();
    public bool Finished => Report.Success && captures.Count == 0;

    public void Update(TS1GameScreen screen)
    {
        if (Report.Success) return;
        if (Report.Phase == "waiting")
        {
            if (screen.vm?.Ready != true) return;
            var style = TextStyle.DefaultLabel.Clone();
            style.Size = 18;
            style.Color = Color.Yellow;
            label = new UILabel { Position = new Vector2(160, 20), Size = new Vector2(1050, 50), CaptionStyle = style };
            screen.Add(label);
            screen.LotControl.WallsMode = 0;
            Report.Phase = "before";
            phaseFrames = 0;
            captures.Enqueue("transition-before.png");
        }
        else if (Report.Phase == "before" && ++phaseFrames >= 30)
        {
            Report.Phase = "unloading";
            GameThread.NextUpdate(_ => SnapshotAndExit(screen));
        }
        else if (Report.Phase == "neighborhood")
        {
            if (screen.vm != null || screen.LotControl != null)
                Fail("Old lot is still installed in the screen after ExitLot.");
            if (stoppedVm?.Scheduler.CurrentTickID != stoppedTick)
                Fail("The old simulation advanced after ExitLot.");
            if (++phaseFrames == 30) captures.Enqueue("transition-neighborhood.png");
            if (phaseFrames >= 90 && Report.Captures.Contains("transition-neighborhood.png"))
            {
                Report.OldSimulationStopped = true;
                stoppedVm = null;
                Report.Phase = "reloading";
                GameThread.NextUpdate(_ => Restore(screen));
            }
        }
        else if (Report.Phase == "restored" && screen.vm?.Ready == true)
        {
            Report.NewSimulationTicks = screen.vm.Scheduler.CurrentTickID;
            if (++phaseFrames == 30) captures.Enqueue("transition-restored.png");
            if (phaseFrames >= 120 && Report.Captures.Contains("transition-restored.png"))
            {
                CollectOldReferences();
                Report.LoadErrors = screen.vm.LoadErrors.Select(x => x.ToString()).ToArray();
                Report.Success = Report.StatePreserved && Report.NewInstances && Report.OldSimulationStopped
                    && Report.OldEntitiesReused == 0 && Report.LoadErrors.Length == 0
                    && !Report.OldVmAlive && !Report.OldWorldAlive && !Report.OldControlAlive && Report.OldEntitiesAlive == 0;
                Report.Phase = Report.Success ? "passed" : "blocked";
                if (!Report.Success)
                    Report.Error = "Operational reload completed, but state/reference/collection assertions were not all satisfied; see transition.json.";
                captures.Enqueue("transition-after.png");
                Save();
                if (!Report.Success) throw new InvalidOperationException(Report.Error);
            }
        }
        if (label != null) label.Caption = $"M3 | Sair e reentrar no lote | {Report.Phase} | Estado preservado: {Report.StatePreserved}";
    }

    private void SnapshotAndExit(TS1GameScreen screen)
    {
        var vm = screen.vm;
        Report.Before = CaptureFamily(vm);
        Report.LotId = vm.GetGlobalValue(10);
        Report.EntityCountBefore = vm.Entities.Count;
        Report.ManagedBytesBefore = GC.GetTotalMemory(false);
        stoppedVm = vm;
        oldVm = new(vm);
        oldWorld = new(vm.Context.World);
        oldControl = new(screen.LotControl);
        oldEntities = vm.Entities.Select(x => new WeakReference<VMEntity>(x)).ToArray();
        stoppedTick = vm.Scheduler.CurrentTickID;
        Report.SnapshotTick = stoppedTick;
        // Marshal.Save contains shared motive objects. Bytes create an independent snapshot for the new VM.
        using (var bytes = new MemoryStream())
        {
            using (var writer = new BinaryWriter(bytes, System.Text.Encoding.UTF8, true)) vm.Save().SerializeInto(writer);
            snapshot = bytes.ToArray();
        }
        Report.SnapshotBytes = snapshot.Length;
        screen.ExitLot();
        Report.Phase = "neighborhood";
        phaseFrames = 0;
        Save();
    }

    private void Restore(TS1GameScreen screen)
    {
        var marshal = new VMMarshal();
        using (var reader = new BinaryReader(new MemoryStream(snapshot!))) marshal.Deserialize(reader);
        snapshot = null;
        screen.Remove(screen.TS1NeighPanel);
        foreach (var switcher in screen.GetChildren().OfType<UINeighbourhoodSwitcher>().ToArray()) screen.Remove(switcher);
        screen.InitializeLot(marshal);
        // Compare synchronously after native load, before the next simulation tick changes needs/positions normally.
        Report.After = CaptureFamily(screen.vm);
        Report.StatePreserved = JsonSerializer.Serialize(Report.Before) == JsonSerializer.Serialize(Report.After);
        Report.EntityCountAfter = screen.vm.Entities.Count;
        Report.NewInstances = !IsSame(oldVm, screen.vm) && !IsSame(oldWorld, screen.vm.Context.World) && !IsSame(oldControl, screen.LotControl);
        Report.OldEntitiesReused = screen.vm.Entities.Count(entity => oldEntities.Any(reference => IsSame(reference, entity)));
        screen.LotControl.WallsMode = 0;
        var actor = screen.vm.Entities.OfType<VMAvatar>().FirstOrDefault(x => x.Object.OBJ.GUID == Report.Before.First().Guid);
        if (actor != null) screen.vm.Context.World.CenterTo(actor.WorldUI);
        Report.Phase = "restored";
        phaseFrames = 0;
        Save();
        if (!Report.StatePreserved) Fail("Family motive/position/container snapshot differs immediately after the native reload.");
    }

    private static List<TransitionAvatar> CaptureFamily(VM vm) => vm.Entities.OfType<VMAvatar>()
        .Where(x => x.GetPersonData(VMPersonDataVariable.TS1FamilyNumber) == vm.TS1State.CurrentFamily.ChunkID)
        .OrderBy(x => x.Object.OBJ.GUID).Select(x => new TransitionAvatar(x.Object.OBJ.GUID, x.Name, x.ObjectID,
            x.Position.x, x.Position.y, x.Position.Level, x.Container?.ObjectID,
            Enumerable.Range(0, 16).Select(i => x.GetMotiveData((VMMotive)i)).ToArray())).ToList();

    private static bool IsSame<T>(WeakReference<T>? reference, T current) where T : class =>
        reference?.TryGetTarget(out var previous) == true && ReferenceEquals(previous, current);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void CollectOldReferences()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Report.ManagedBytesAfter = GC.GetTotalMemory(false);
        Report.OldVmAlive = oldVm?.TryGetTarget(out _) == true;
        Report.OldWorldAlive = oldWorld?.TryGetTarget(out _) == true;
        Report.OldControlAlive = oldControl?.TryGetTarget(out _) == true;
        Report.OldEntitiesAlive = oldEntities.Count(x => x.TryGetTarget(out _));
    }

    public void Draw(Action<string> capture)
    {
        if (captures.Count == 0) return;
        while (captures.TryDequeue(out var name)) { capture(name); Report.Captures.Add(name); }
        Save();
    }

    private void Fail(string error)
    {
        Report.Error = error;
        Report.Phase = "blocked";
        Save();
        throw new InvalidOperationException("M3 transition: " + error);
    }

    private void Save() => File.WriteAllText(Path.Combine(output, "transition.json"),
        JsonSerializer.Serialize(Report, new JsonSerializerOptions { WriteIndented = true }));
}

public sealed class TransitionReport
{
    public string Mode { get; } = "Residential lot -> neighborhood -> same lot, native in-memory restore; no disk save";
    public string Phase { get; set; } = "waiting";
    public bool Success { get; set; }
    public string? Error { get; set; }
    public int LotId { get; set; }
    public int SnapshotBytes { get; set; }
    public uint SnapshotTick { get; set; }
    public uint NewSimulationTicks { get; set; }
    public int EntityCountBefore { get; set; }
    public int EntityCountAfter { get; set; }
    public bool StatePreserved { get; set; }
    public bool NewInstances { get; set; }
    public bool OldSimulationStopped { get; set; }
    public int OldEntitiesReused { get; set; }
    public long ManagedBytesBefore { get; set; }
    public long ManagedBytesAfter { get; set; }
    public bool OldVmAlive { get; set; }
    public bool OldWorldAlive { get; set; }
    public bool OldControlAlive { get; set; }
    public int OldEntitiesAlive { get; set; }
    public string[] LoadErrors { get; set; } = [];
    public List<TransitionAvatar> Before { get; set; } = [];
    public List<TransitionAvatar> After { get; set; } = [];
    public List<string> Captures { get; } = [];
}

public sealed record TransitionAvatar(uint Guid, string Name, short ObjectId, short X, short Y, sbyte Level,
    short? Container, short[] Motives);

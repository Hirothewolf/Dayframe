using FSO.Content;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Model.TS1Platform;
using FSO.SimAntics.Primitives;

namespace RuntimeLab.Frontend;

// FIRE-T (NEXT-02 §1.3): opt-in part of --residents (DAYFRAME_FIRE_CHECK=1). Creates a Fire object next to a pet the way
// VMBurn does (CreateObjectInstance, no extra init, FirePercent untouched), then watches the pet and the nearest human for
// WatchTicks VM ticks. Pass: the fire exists, the pet ran the Fire's own code, no InfiniteLoop on any entity, no SimAntics
// error on the pet or the human. A pet that never runs the Fire's code makes the check inconclusive (Success=false).
// The Fire GUID is VMBurn.FIRE_GUID; it is accepted only when it resolves to an OBJD labelled "Fire" in this install.
// Never saves.
internal sealed class FireCheck
{
    private const int SettleTicks = 60;
    private static readonly int WatchTicks = int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_FIRE_WATCH"), out var w) && w > 0 ? w : 900;
    private static readonly (int dx, int dy)[] Neighbours = [(0, -1), (1, 0), (0, 1), (-1, 0), (1, -1), (1, 1), (-1, 1), (-1, -1)]; // N, E, S, W, NE, SE, SW, NW
    private readonly List<VMFailureReport> reports = [];
    private uint startTick, fireTick;
    private uint guid;
    private VMAvatar? pet, human;
    private readonly HashSet<string> petRoutines = [], humanRoutines = [];

    public FireCheckReport Report { get; } = new();
    public bool Done => Report.Finished;

    public FireCheck()
    {
        VMThread.SimulationFailure += r => { lock (reports) reports.Add(r); };
    }

    public void Update(VM vm)
    {
        if (Report.Finished) return;
        var now = vm.Scheduler.CurrentTickID;
        if (startTick == 0)
        {
            startTick = now;
            guid = VMBurn.FIRE_GUID;
            Report.FireGuid = guid.ToString("X8");
            var obj = Content.Get().WorldObjects.Get(guid);
            Report.FireObjdLabel = obj?.OBJ?.ChunkLabel;
            if (obj?.OBJ == null || !string.Equals(obj.OBJ.ChunkLabel, "Fire", StringComparison.OrdinalIgnoreCase))
            {
                Fail($"fire object GUID 0x{guid:X8} does not resolve to an OBJD labelled Fire in TS1 (label: {obj?.OBJ?.ChunkLabel ?? "no object"})");
            }
            return;
        }
        if (fireTick == 0)
        {
            if (now - startTick < SettleTicks) return;
            CreateFire(vm, now);
            return;
        }

        Observe(pet!, now, petRoutines, isPet: true);
        if (human != null) Observe(human, now, humanRoutines, isPet: false);
        if (now - fireTick >= (uint)WatchTicks) Finish(vm, now);
    }

    private void CreateFire(VM vm, uint now)
    {
        pet = vm.Entities.OfType<VMAvatar>()
            .Where(a => TS1AnimationActor.IsPet(a) && !a.Dead && a.Position != LotTilePos.OUT_OF_WORLD && a.Thread != null && a.Thread.Stack.Count > 0)
            .OrderBy(a => a.ObjectID).FirstOrDefault();
        if (pet == null) { Fail("no pet on the lot"); return; }
        var pp = pet.Position;
        human = vm.Entities.OfType<VMAvatar>()
            .Where(a => !TS1AnimationActor.IsPet(a) && !a.Dead && a.Position != LotTilePos.OUT_OF_WORLD && a.Position.Level == pp.Level)
            .OrderBy(a => Dist(a.Position, pp)).ThenBy(a => a.ObjectID).FirstOrDefault();
        Report.Pet = $"{pet.Name} id {pet.ObjectID}";
        Report.PetTile = $"{pp.TileX},{pp.TileY},{pp.Level}";
        if (human != null)
        {
            Report.Human = $"{human.Name} id {human.ObjectID}";
            Report.HumanDistanceTiles = Math.Round(Dist(human.Position, pp), 2);
        }
        Report.FirePercentAtCreation = vm.Context.Clock.FirePercent;

        var arch = vm.Context.Architecture;
        foreach (var (dx, dy) in Neighbours)
        {
            int x = pp.TileX + dx, y = pp.TileY + dy;
            if (x < 1 || y < 1 || x >= arch.Width - 1 || y >= arch.Height - 1) continue;
            var pos = LotTilePos.FromBigTile((short)x, (short)y, pp.Level);
            var room = vm.Context.GetRoomAt(pos);
            if (room < vm.Context.RoomInfo.Length && vm.Context.RoomInfo[room].Room.IsPool) continue;
            var group = vm.Context.CreateObjectInstance(guid, pos, Direction.NORTH);
            if (group == null) { Fail($"CreateObjectInstance(0x{guid:X8}) returned null"); return; }
            if (group.Objects.Count > 0 && group.Objects[0].Position != LotTilePos.OUT_OF_WORLD)
            {
                var fire = group.Objects[0];
                Report.FireCreated = true;
                Report.FireId = fire.ObjectID;
                Report.FireTile = $"{x},{y},{pp.Level}";
                Report.FireTick = (int)(now - startTick);
                fireTick = now;
                lock (reports) reports.Clear();
                Console.WriteLine($"[fire-check] fire id {fire.ObjectID} at {Report.FireTile} next to {Report.Pet}; human {Report.Human ?? "none"}");
                return;
            }
            Report.TilesRejected++;
            group.Delete(vm.Context);
        }
        Fail("no free tile next to the pet");
    }

    private void Observe(VMAvatar a, uint now, HashSet<string> routines, bool isPet)
    {
        if (a.Dead || a.Thread == null) return;
        bool ran = false;
        foreach (var f in a.Thread.Stack)
        {
            if (f?.CodeOwner?.OBJ?.GUID != guid) continue;
            ran = true;
            routines.Add($"{f.Routine?.Rti?.Name ?? "?"} (0x{f.Routine?.ID ?? 0:X4})");
        }
        if (!ran) return;
        if (isPet) { Report.PetRanFireCode = true; Report.PetFirstFireCodeTick ??= (int)(now - fireTick); Report.PetFireCodeFrames++; }
        else { Report.HumanRanFireCode = true; Report.HumanFirstFireCodeTick ??= (int)(now - fireTick); Report.HumanFireCodeFrames++; }
    }

    private void Finish(VM vm, uint now)
    {
        List<VMFailureReport> all;
        lock (reports) all = reports.ToList();
        var loops = all.Where(r => r.Kind == VMFailureKind.InfiniteLoop).ToList();
        Report.InfiniteLoopAll = loops.Count;
        Report.InfiniteLoops = loops.Take(8).Select(r => $"tick +{(int)(r.Tick - fireTick)} {r.Entity?.Name} id {r.Entity?.ObjectID}: {r.Message} @ {r.ExceptionSite}").ToList();
        Report.PetErrors = all.Count(r => r.Severity == VMFailureSeverity.Error && r.Entity?.ObjectID == pet!.ObjectID);
        Report.HumanErrors = human == null ? 0 : all.Count(r => r.Severity == VMFailureSeverity.Error && r.Entity?.ObjectID == human.ObjectID);
        Report.AllErrors = all.Count(r => r.Severity == VMFailureSeverity.Error);
        Report.ErrorKinds = all.Where(r => r.Severity == VMFailureSeverity.Error).Select(r => $"{r.Entity?.Name}: {r.Kind}: {r.Message}").Distinct().Take(8).ToList();
        Report.PetRoutines = petRoutines.OrderBy(s => s).ToList();
        Report.HumanRoutines = humanRoutines.OrderBy(s => s).ToList();
        Report.PetGone = pet!.Dead || !vm.Entities.Contains(pet);
        Report.HumanGone = human != null && (human.Dead || !vm.Entities.Contains(human));
        Report.FireObjectsAtEnd = vm.Entities.Count(e => !e.Dead && e.Object?.OBJ?.GUID == guid);
        Report.FirePercentAtEnd = vm.Context.Clock.FirePercent;
        Report.TicksWatched = (int)(now - fireTick);
        Report.Success = Report.FireCreated && Report.PetRanFireCode && Report.InfiniteLoopAll == 0 && Report.PetErrors == 0 && Report.HumanErrors == 0;
        if (!Report.PetRanFireCode) Report.Detail = "inconclusive: the pet never ran the Fire's code";
        Report.Finished = true;
        Console.WriteLine($"[fire-check] done: success={Report.Success} petRanFire={Report.PetRanFireCode} loops={Report.InfiniteLoopAll} petErrors={Report.PetErrors} humanErrors={Report.HumanErrors}");
    }

    private void Fail(string detail)
    {
        Report.Detail = detail;
        Report.Success = false;
        Report.Finished = true;
        Console.WriteLine($"[fire-check] FAILED: {detail}");
    }

    private static double Dist(LotTilePos a, LotTilePos b)
    {
        double dx = a.TileX - b.TileX, dy = a.TileY - b.TileY;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}

public sealed class FireCheckReport
{
    public bool Success { get; set; }
    public bool Finished { get; set; }
    public string? Detail { get; set; }
    public string FireGuid { get; set; } = "";
    public string? FireObjdLabel { get; set; }
    public bool FireCreated { get; set; }
    public short FireId { get; set; }
    public string FireTile { get; set; } = "";
    public int FireTick { get; set; }
    public int TilesRejected { get; set; }
    public int FirePercentAtCreation { get; set; }
    public int FirePercentAtEnd { get; set; }
    public int FireObjectsAtEnd { get; set; }
    public string Pet { get; set; } = "";
    public string PetTile { get; set; } = "";
    public string? Human { get; set; }
    public double HumanDistanceTiles { get; set; }
    public int TicksWatched { get; set; }
    public bool PetRanFireCode { get; set; }
    public int? PetFirstFireCodeTick { get; set; }
    public int PetFireCodeFrames { get; set; }
    public List<string> PetRoutines { get; set; } = [];
    public bool HumanRanFireCode { get; set; }
    public int? HumanFirstFireCodeTick { get; set; }
    public int HumanFireCodeFrames { get; set; }
    public List<string> HumanRoutines { get; set; } = [];
    public int InfiniteLoopAll { get; set; }
    public List<string> InfiniteLoops { get; set; } = [];
    public int PetErrors { get; set; }
    public int HumanErrors { get; set; }
    public int AllErrors { get; set; }
    public List<string> ErrorKinds { get; set; } = [];
    public bool PetGone { get; set; }
    public bool HumanGone { get; set; }
}

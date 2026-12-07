using System.Collections;
using System.Reflection;
using System.Text;
using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Engine.Diagnostics;
using FSO.SimAntics.Entities;
using FSO.SimAntics.Model;

namespace RuntimeLab.Frontend;

// Diagnosis aid (IMPL-15), opt-in: DAYFRAME_BREAKPOINT_DUMP=1 (default off).
// When a SimAntics failure of kind Breakpoint is reported, writes <OUT>/breakpoint-dump.txt for the failing thread's top frame:
// the StackObject and the entity in Local[0] (position, tile, OUT_OF_WORLD, dead, multitile group), the object lists
// VMObjectQueries.GetObjectsAt returns for their positions, and every entity whose tile list disagrees with its own Position.
// VMThread raises SimulationFailure inside its catch block before Entity.Reset, so the stack and the object state are the ones
// the breakpoint saw. Reflection reads the private TileToObjects index. The listener runs on the simulation thread.
internal static class BreakpointDump
{
    private const int MaxDumps = 5;
    private const int MaxMismatches = 50;
    private static int dumps;

    public static bool Enabled { get; } =
        Environment.GetEnvironmentVariable("DAYFRAME_BREAKPOINT_DUMP")?.Trim().ToLowerInvariant() is "1" or "true";

    public static void Capture(VM? vm, VMFailureReport failure, string output)
    {
        if (!Enabled || vm == null || failure.Kind != VMFailureKind.Breakpoint || failure.CheckTree || dumps >= MaxDumps) return;
        dumps++;
        var text = new StringBuilder();
        try { Build(text, vm, failure); }
        catch (Exception e) { text.AppendLine("DUMP FAILED: " + e); }
        File.AppendAllText(Path.Combine(output, "breakpoint-dump.txt"), text.ToString());
    }

    private static void Build(StringBuilder text, VM vm, VMFailureReport failure)
    {
        var queries = vm.Context.ObjectQueries;
        var tileMap = (IDictionary)typeof(VMObjectQueries)
            .GetField("TileToObjects", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(queries)!;
        var getOffset = typeof(VMObjectQueries).GetMethod("GetOffest", BindingFlags.NonPublic | BindingFlags.Instance)!;
        int Offset(LotTilePos pos) => (int)getOffset.Invoke(queries, [pos])!;

        text.AppendLine($"=== Breakpoint dump, tick {failure.Tick}, sim time {failure.SimTime} ===");
        text.AppendLine($"report: {failure.Summary()}");
        var entity = vm.GetObjectById(failure.Entity?.ObjectID ?? 0);
        var thread = entity?.Thread;
        text.AppendLine($"capture time: inside the SimulationFailure event, which VMThread raises from its catch block (ReportCaught) before Entity.Reset; thread entity {Describe(entity)} dead={entity?.Dead}, stack depth {thread?.Stack.Count}");
        var frame = thread?.Stack.LastOrDefault();
        if (frame == null) { text.AppendLine("no top frame (stack already empty): state is post-reset"); return; }
        text.AppendLine($"top frame: routine {frame.Routine?.ID:X4} ({FSO.SimAntics.Engine.Diagnostics.VMInstructionDescriber.RoutineLabel(frame.Routine)}) node {frame.InstructionPointer}, StackObjectID {frame.StackObjectID}, Locals [{string.Join(",", frame.Locals ?? [])}]");
        text.AppendLine($"architecture: {vm.Context.Architecture.Width} x {vm.Context.Architecture.Height}; tile-list keys: {tileMap.Count}");
        text.AppendLine();

        short local0 = frame.Locals is { Length: > 0 } ? frame.Locals[0] : (short)0;
        var subjects = new List<(string Label, short Id, VMEntity? Entity)>
        {
            ("StackObject (frame.StackObject)", frame.StackObject?.ObjectID ?? 0, frame.StackObject),
            ("StackObject by id (VM.GetObjectById(StackObjectID))", frame.StackObjectID, vm.GetObjectById(frame.StackObjectID)),
            ("Local[0] entity", local0, vm.GetObjectById(local0)),
        };
        foreach (var (label, id, ent) in subjects)
        {
            text.AppendLine($"--- {label}: id {id}");
            if (ent == null) { text.AppendLine("  entity: null (not in VM.ObjectsById)"); continue; }
            DescribeEntity(text, ent, Offset, queries, tileMap);
        }

        // Snap/placement result left on the failing entity (VMSnap writes PrimitiveResult/PrimitiveResultID on a failed move),
        // and what stands on the 8 tiles around it (a failed snap targets one of them).
        if (entity != null)
        {
            var resultId = entity.GetValue(VMStackObjectVariable.PrimitiveResultID);
            var blocker = vm.GetObjectById(resultId);
            text.AppendLine($"--- failing entity primitive result: PrimitiveResult {entity.GetValue(VMStackObjectVariable.PrimitiveResult)}, PrimitiveResultID {resultId} -> {Describe(blocker)} GUID {blocker?.Object?.OBJ?.GUID:X8} pos {(blocker == null ? "-" : Pos(blocker.Position))} dead={blocker?.Dead}");
            var at = entity.Position;
            text.AppendLine($"--- objects on the 8 tiles around {Describe(entity)} tile ({at.TileX},{at.TileY},{at.Level}), direction {entity.Direction}");
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    var tile = LotTilePos.FromBigTile((short)(at.TileX + dx), (short)(at.TileY + dy), at.Level);
                    var here = vm.Entities.Where(e => e.Position != LotTilePos.OUT_OF_WORLD && e.Position.TileX == tile.TileX && e.Position.TileY == tile.TileY && e.Position.Level == tile.Level).ToList();
                    var arch = vm.Context.Architecture;
                    var a = new Microsoft.Xna.Framework.Point(tile.TileX, tile.TileY);
                    var b = new Microsoft.Xna.Framework.Point(at.TileX, at.TileY);
                    var placeTile = new LotTilePos((short)(at.x + dx * 16), (short)(at.y + dy * 16), at.Level);
                    var valid = entity.PositionValid(placeTile, Direction.NORTH, vm.Context, VMPlaceRequestFlags.AcceptSlots | VMPlaceRequestFlags.AllAvatarsSolid);
                    text.AppendLine($"  ({tile.TileX},{tile.TileY}) dx={dx} dy={dy}: wall tile->here {arch.RaycastWall(a, b, at.Level)}, here->tile {arch.RaycastWall(b, a, at.Level)}; outOfBounds {vm.Context.IsOutOfBounds(placeTile)}; room {vm.Context.GetRoomAt(placeTile)} (here {vm.Context.GetRoomAt(at)}); PositionValid {valid.Status} {Describe(valid.Object)}; objects: {string.Join("; ", here.Select(e => $"{Describe(e)} GUID {e.Object?.OBJ?.GUID:X8} dead={e.Dead}"))}");
                }
        }

        // Every entity whose own Position maps to the same tile, whatever list it is registered in.
        text.AppendLine();
        foreach (var key in subjects.Where(s => s.Entity != null).Select(s => Offset(s.Entity!.Position)).Distinct().ToList())
        {
            text.AppendLine($"--- all VM.Entities whose own Position maps to tile key {key}");
            foreach (var other in vm.Entities.Where(e => Offset(e.Position) == key))
                text.AppendLine($"  {Describe(other)} pos {Pos(other.Position)} dead={other.Dead} container={other.Container?.ObjectID} inOwnList={queries.GetObjectsAt(other.Position)?.Contains(other)}");
        }

        text.AppendLine();
        int mismatches = 0, total = 0, deadInList = 0, notInOwnList = 0, duplicates = 0;
        var lines = new List<string>();
        foreach (DictionaryEntry kv in tileMap)
        {
            int key = (int)kv.Key;
            var list = (List<VMEntity>)kv.Value!;
            if (list.Distinct().Count() != list.Count) duplicates++;
            foreach (var ent in list)
            {
                total++;
                if (ent.Dead) deadInList++;
                int own = Offset(ent.Position);
                if (own == key) continue;
                mismatches++;
                if (mismatches <= MaxMismatches)
                    lines.Add($"  list key {key} holds {Describe(ent)} pos {Pos(ent.Position)} (own key {own}) dead={ent.Dead} container={ent.Container?.ObjectID}");
            }
        }
        foreach (var ent in vm.Entities)
        {
            if (ent.Position == LotTilePos.OUT_OF_WORLD) continue;
            var list = queries.GetObjectsAt(ent.Position);
            if (list != null && list.Contains(ent)) continue;
            notInOwnList++;
            if (notInOwnList <= MaxMismatches)
                lines.Add($"  NOT IN OWN LIST: {Describe(ent)} pos {Pos(ent.Position)} (key {Offset(ent.Position)}) dead={ent.Dead} container={ent.Container?.ObjectID} list={(list == null ? "null" : list.Count.ToString())}");
        }
        text.AppendLine($"--- TileToObjects scan: {tileMap.Count} lists, {total} entries, {mismatches} entries under a key that differs from their own Position, {deadInList} dead entries, {duplicates} lists with duplicates; {notInOwnList} placed entities missing from their own tile list (details capped at {MaxMismatches} each)");
        foreach (var line in lines) text.AppendLine(line);
        text.AppendLine();
    }

    private static void DescribeEntity(StringBuilder text, VMEntity ent, Func<LotTilePos, int> offset, VMObjectQueries queries, IDictionary tileMap)
    {
        var pos = ent.Position;
        text.AppendLine($"  {Describe(ent)} GUID {ent.Object?.OBJ?.GUID:X8}");
        text.AppendLine($"  Position raw x={pos.x} y={pos.y} level={pos.Level}; tile ({pos.TileX},{pos.TileY},{pos.Level}); key {offset(pos)}; OUT_OF_WORLD={pos == LotTilePos.OUT_OF_WORLD}; Dead={ent.Dead}; Container={ent.Container?.ObjectID}");
        var group = ent.MultitileGroup;
        text.AppendLine($"  MultitileGroup: {(group == null ? "null" : $"base {group.BaseObject?.ObjectID}, {group.Objects.Count} parts [{string.Join(", ", group.Objects.Take(8).Select(o => $"{o.ObjectID}@{Pos(o.Position)}"))}]")}");
        var list = queries.GetObjectsAt(pos);
        text.AppendLine($"  GetObjectsAt(Position): {(list == null ? "null" : $"{list.Count} entries")}; contains self: {list?.Contains(ent)}; key present in TileToObjects: {tileMap.Contains(offset(pos))}");
        if (list != null)
            foreach (var other in list.Take(40))
                text.AppendLine($"    - {Describe(other)} pos {Pos(other.Position)} dead={other.Dead}");
        // Is the entity registered under any key at all?
        var keys = new List<int>();
        foreach (DictionaryEntry kv in tileMap)
            if (((List<VMEntity>)kv.Value!).Contains(ent)) keys.Add((int)kv.Key);
        text.AppendLine($"  tile-list keys that contain this entity: [{string.Join(",", keys)}]");
    }

    private static string Describe(VMEntity? e) => e == null ? "null" : $"#{e.ObjectID} \"{e.Name}\"";
    private static string Pos(LotTilePos p) => $"({p.x},{p.y},L{p.Level})";
}

namespace RuntimeLab.Frontend;

internal readonly record struct VisitorReferenceCounts(int QueueReferences, int StackReferences)
{
    public bool HasReferences => QueueReferences != 0 || StackReferences != 0;
}

internal static class VisitorReferenceGuard
{
    public static VisitorReferenceCounts Count(short visitorObjectId,
        IEnumerable<short> queueObjectIds, IEnumerable<short> stackObjectIds) => new(
            queueObjectIds.Count(x => x == visitorObjectId),
            stackObjectIds.Count(x => x == visitorObjectId));
}

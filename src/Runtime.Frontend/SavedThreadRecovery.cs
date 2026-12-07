using FSO.SimAntics.Engine;

namespace RuntimeLab.Frontend;

internal static class SavedThreadRecovery
{
    // DF-TSK-03 (ROUTE-01 RF-03): routing frames are checked too. A routing frame carries its parent's routine and node,
    // and a child frame returns into it through that routine, so it needs a resolvable routine like any BHAV frame.
    // Direct-control frames (FreeSO only, unreachable in TS1) still need no BHAV.
    public static bool NeedsReset(IEnumerable<VMStackFrame>? frames) => frames != null && frames.Any(frame =>
        frame is not VMDirectControlFrame
        && (frame.Routine?.Instructions == null || frame.InstructionPointer >= frame.Routine.Instructions.Length));
}

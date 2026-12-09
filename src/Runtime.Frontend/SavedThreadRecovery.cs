using FSO.SimAntics.Engine;

namespace RuntimeLab.Frontend;

internal static class SavedThreadRecovery
{
    // DF-TSK-03 (ROUTE-01 RF-03): routing frames are checked too. A routing frame carries its parent's routine and node,
    // and a child frame returns into it through that routine, so it needs a resolvable routine like any BHAV frame.
    // Direct-control frames (FreeSO only, unreachable in TS1) still need no BHAV.
    public static bool NeedsReset(IEnumerable<VMStackFrame>? frames) => frames != null && frames.Any(NeedsFrameReset);

    private static bool NeedsFrameReset(VMStackFrame frame) => frame is not VMDirectControlFrame
        && (frame.Routine?.Instructions == null || frame.InstructionPointer >= frame.Routine.Instructions.Length);

    /// <summary>
    /// SPEC-BETA2 W6: true when every invalid frame of the stack is invalid because its code owner is absent from the
    /// installed content (removed custom content), with no save schema mismatch involved. The stack has at least one
    /// invalid frame (see <see cref="NeedsReset"/>); the cause marker comes from the early validation in
    /// VMStackFrame.Load.
    /// </summary>
    public static bool OnlyOwnerMissing(IEnumerable<VMStackFrame>? frames) => frames != null
        && frames.Where(frame => frame is not VMDirectControlFrame && NeedsFrameReset(frame))
                 .All(frame => frame.SavedRoutineOwnerMissing);
}
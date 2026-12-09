namespace RuntimeLab.Frontend;

public sealed class FrontendReport
{
    public NpcExpansionReport? NpcExpansion { get; set; }
    public CharacterCreationReport? CharacterCreation { get; set; }
    public PersistenceReport? Persistence { get; set; }
    public NavigationReport? Navigation { get; set; }
    public string Milestone { get; set; } = "M2 neighborhood and lot frontend";
    public InteractionReport? Interaction { get; set; }
    public NeedInteractionReport? NeedInteraction { get; set; }
    public FoodInteractionReport? FoodInteraction { get; set; }
    public SocialInteractionReport? SocialInteraction { get; set; }
    public TransitionReport? Transition { get; set; }
    public BuyBuildModeReport? BuyBuildMode { get; set; }
    public string? SessionId { get; set; }
    /// <summary>FS-02: started with DAYFRAME_DEBUG_OBJECTS=1 (the original game's debug_objects option).</summary>
    public bool DebugObjects { get; set; }
    public bool Success { get; set; }
    public bool CleanShutdown { get; set; }
    public bool NeighborhoodDrawn { get; set; }
    public bool LotDrawn { get; set; }
    public bool FinalLotDrawn { get; set; }
    // DF-UI-01: --smoke opens the Options panel (one button per icon in Content/uigraphics) and returns to Live.
    public bool OptionsPanelOpened { get; set; }
    // Text of alerts left open and unacknowledged for 300 frames (a modal alert can stop the simulation).
    public List<string> UnhandledDialogs { get; set; } = [];
    // Opt-in (DAYFRAME_VM_STALL_PROBE=<seconds>): path of vm-stall.txt when the VM tick stopped advancing on the lot.
    public string? VmStallProbe { get; set; }
    public FramePerfReport? Perf { get; set; }
    // DF-FAME-01: --fame runs the real Generic TS1 Calls 34/36 on a Sim of the lot.
    public FameScenarioReport? Fame { get; set; }
    // DF-VM-DIAG-01: --vm-diagnostics makes six synthetic routines fail and checks each report.
    public VmDiagnosticsReport? VmDiagnostics { get; set; }
    // DF-UI-02: --switch-neighbourhood drives the neighbourhood chooser on disposable saves.
    public NeighbourhoodSwitchReport? NeighbourhoodSwitch { get; set; }
    // DF-PET-01: --pets loads a pet household on disposable saves and checks that pets never receive human animations.
    public PetScenarioReport? Pets { get; set; }
    // DF-SAVE-04 / TP-03: --residents runs the lot in DAYFRAME_LOT for 2 game days and checks its residents stay residents.
    public ResidentsScenarioReport? Residents { get; set; }
    // --travel: the real phone travel path (pie entry, dialogs, lot selector, lot switch) through the Simitone UI.
    public TravelScenarioReport? Travel { get; set; }
    public bool VmReady { get; set; }
    public int Frames { get; set; }
    public int Entities { get; set; }
    public int LotId { get; set; }
    public int RleImagesDecoded { get; set; }
    public int Avatars { get; set; }
    public uint FirstTick { get; set; }
    public uint LastTick { get; set; }
    public int ReadyFrames { get; set; }
    public int AvatarsMoved { get; set; }
    public List<string> InformationalDialogsAcknowledged { get; } = [];
    public string[] LoadErrors { get; set; } = [];
    // DF-VM-DIAG-01: errors reset an object; warnings are silent recoveries (first report of each site).
    // Full reports: vm-failures.txt and vm-failures.jsonl in the output directory.
    public List<string> SimulationErrors { get; } = [];
    public int SimulationErrorCount { get; set; }
    public List<string> SimulationWarnings { get; } = [];
    public int SimulationWarningCount { get; set; }
    public string? SimulationFailureLog { get; set; }
    public List<string> CompatibilityWarnings { get; } = [];
    // SPEC-BETA2 W6: objects reinitialized on the last lot load because a saved routine could not be resumed.
    // ReinitializedByVersionMismatch is the subset caused by a save schema mismatch (clean saves must report zero of
    // these); resets caused by removed custom content are silent and only counted in ReinitializedCount.
    public int ReinitializedCount { get; set; }
    public int ReinitializedByVersionMismatch { get; set; }
    public bool HostRecoveryApplied => CompatibilityWarnings.Count != 0;
    public bool SaveCompatibilityValidated => false;
    public string Stage { get; set; } = "startup";
    public string? Error { get; set; }
    /// <summary>DF-INIT-01: result of the TS1 content check run before FreeSO's Content.Init.</summary>
    public RuntimeLab.Storage.Ts1ContentPreflightResult? ContentPreflight { get; set; }
    public string[] LoadedAssemblies { get; set; } = [];
    public string[] ForbiddenAssemblies { get; set; } = [];
    public string Limit { get; } = "Private legacy frontend on isolated session copies. No save compatibility, audio, Android or performance certification.";
}

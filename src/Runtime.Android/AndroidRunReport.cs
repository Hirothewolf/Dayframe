namespace RuntimeLab.AndroidHost;

public sealed class AndroidRunReport
{
    public string Milestone { get; set; } = "M5 - Android ARM64 host & Mobile theme foundation";
    public string PublicBrand { get; set; } = "Dayframe";
    public string ApplicationId { get; set; } = "org.dayframe.lsr";
    public string Backend { get; set; } = "MonoGame.Framework.Android 3.8.4";
    public string ProcessArchitecture { get; set; } = "";
    public string DeviceModel { get; set; } = "";
    public string DeviceHardware { get; set; } = "";
    public string AndroidRelease { get; set; } = "";
    public int SdkInt { get; set; }
    public string ActiveTheme { get; set; } = "Mobile";
    /// <summary>SPEC-BETA2: "MinMaxEmulated" when FSOEnvironment.DisableMinMaxBlend is active (GLES has no native
    /// Min/Max blend and the lightmap passes use additive approximations), otherwise "Native".</summary>
    public string BlendMode { get; set; } = "Native";
    public string[] SupportedThemes { get; set; } = ["Mobile", "Classic", "Hybrid"];
    public bool SmokeMode { get; set; }
    public bool WorldMode { get; set; }
    public string Stage { get; set; } = "synthetic";
    public bool Success { get; set; }
    public bool CleanShutdown { get; set; }
    public bool IffValuesVerified { get; set; }
    public bool BmpRleVerified { get; set; }
    public bool TouchGesturesVerified { get; set; }
    public bool PauseResumeVerified { get; set; }
    public bool SafeAreaApplied { get; set; }
    public bool GameContentInitialized { get; set; }
    public bool NeighborhoodDrawn { get; set; }
    public int LotId { get; set; }
    public bool LotDrawn { get; set; }
    public bool VmReady { get; set; }
    public int Entities { get; set; }
    public int Avatars { get; set; }
    public int AvatarsMoved { get; set; }
    public uint FirstTick { get; set; }
    public uint LastTick { get; set; }
    public int ReadyFrames { get; set; }
    public int RleImagesDecoded { get; set; }
    public int InteractionsQueued { get; set; }
    public string? QueuedInteractionName { get; set; }
    public string? QueuedTargetName { get; set; }
    public int SimulationErrorCount { get; set; }
    public List<string> SimulationErrors { get; set; } = [];
    public List<string> CompatibilityWarnings { get; set; } = [];
    // SPEC-BETA2 W6: objects reinitialized on the last lot load because a saved routine could not be resumed.
    // ReinitializedByVersionMismatch is the subset caused by a save schema mismatch (clean saves must report zero of
    // these); resets caused by removed custom content are silent and only counted in ReinitializedCount.
    public int ReinitializedCount { get; set; }
    public int ReinitializedByVersionMismatch { get; set; }
    public List<string> LoadErrors { get; set; } = [];
    public bool PreflightOk { get; set; }
    public List<string> PreflightIssues { get; set; } = [];
    public string? FallbackReason { get; set; }
    public int TargetFps { get; set; } = 30;
    public double MeasuredFps { get; set; }
    public int Frames { get; set; }
    public int Updates { get; set; }
    public int LifecycleResumes { get; set; }
    public int LifecyclePauses { get; set; }
    public int TapSelectionCount { get; set; }
    public int DragPanEvents { get; set; }
    public int PinchZoomEvents { get; set; }
    public int LongPressEvents { get; set; }
    public string ActivePanelMode { get; set; } = "Live";
    public int SimulationSpeed { get; set; } = 1;
    public string SelectedSimName { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public float DpiScale { get; set; } = 1.0f;
    public int[] SafeAreaInsetsPx { get; set; } = [0, 0, 0, 0];
    public string Adapter { get; set; } = "";
    public string Interpreter { get; set; } = "";
    public string FrontendAssembly { get; set; } = "";
    public string[] LoadedAssemblies { get; set; } = [];
    public string[] ForbiddenAssemblies { get; set; } = [];
    public string? Error { get; set; }

    public static bool IsForbidden(string name) =>
        name == "FSO.Client" ||
        name == "FSO.IDE" ||
        name == "FSO.Windows" ||
        name == "Simitone" ||
        name == "FSO.Content.TSO" ||
        name.StartsWith("FSO.Server", StringComparison.Ordinal) ||
        name.StartsWith("FSO.SimAntics.JIT", StringComparison.Ordinal);
}

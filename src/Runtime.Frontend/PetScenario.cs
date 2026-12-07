using FSO.Common.Utils;
using FSO.Content;
using FSO.Content.TS1;
using FSO.Files.Formats.IFF.Chunks;
using FSO.SimAntics;
using FSO.SimAntics.Engine;
using FSO.SimAntics.Engine.Primitives;
using FSO.SimAntics.Engine.Scopes;
using FSO.SimAntics.Model;
using FSO.SimAntics.Model.TS1Platform;
using FSO.SimAntics.Primitives;
using Simitone.Client.UI.Panels;
using Simitone.Client.UI.Screens;

namespace RuntimeLab.Frontend;

// DF-PET-01 (EXP-01 §6B, SCOPE-02 P1..P5): in-game verification on disposable saves (never saves).
// Loads an Unleashed pet household lot (Lot 56: 4 cats; falls back to Lot 76: 3 dogs, or any occupied pet lot),
// runs >= 3,000 simulation ticks, samples every pet avatar's active animations and carry animation every tick,
// exercises route-failure feedback (Misc 83 with shared VMAnimateSimOperand cache), posture-1 reset, and slot-0 carry,
// and verifies that zero human animations (a*/c*/f*) ever play on pets.
internal sealed class PetScenario
{
    private const int DefaultTargetTicks = 3050;

    // DAYFRAME_PETS_TICKS lengthens the run (43200 = one game day at 30 ticks per game minute). Default unchanged.
    // FrontendGame scales its wall-time limit with this value.
    internal static int TargetTicks { get; } =
        int.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_PETS_TICKS"), out var ticks) && ticks >= DefaultTargetTicks
            ? ticks : DefaultTargetTicks;
    private string phase = "neighborhood";
    private int frames;
    private uint startTick;
    private uint lastSampledTick;
    private bool syntheticExercised;
    private readonly Queue<string> captures = new();
    private readonly HashSet<string> petAnimations = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> humanAnimationsOnPets = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> humanWalkTableEntriesOnPets = new(StringComparer.OrdinalIgnoreCase);

    // M3 telemetry: distinct queued actions already seen running on a pet (reference identity), and the lists reported.
    private readonly HashSet<VMQueuedAction> seenActions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<string> interactionsWithoutSpeciesFlag = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> interactionsSkipPermissions = new(StringComparer.OrdinalIgnoreCase);

    public PetScenarioReport Report { get; } = new();
    public bool Finished => Report.Finished && captures.Count == 0;

    private readonly string output;
    private VM? currentVm;

    public PetScenario(string output)
    {
        this.output = output;
        // Counts every SimAntics failure of this run (same events the frontend logs in vm-failures.txt).
        VMThread.SimulationFailure += OnSimulationFailure;
    }

    private void OnSimulationFailure(FSO.SimAntics.Engine.Diagnostics.VMFailureReport failure)
    {
        if (Report.Finished) return;
        BreakpointDump.Capture(currentVm, failure, output); // IMPL-15, opt-in (DAYFRAME_BREAKPOINT_DUMP=1)
        if (failure.Severity == FSO.SimAntics.Engine.Diagnostics.VMFailureSeverity.Error) Report.SimulationErrorCount++;
        if (failure.Kind == FSO.SimAntics.Engine.Diagnostics.VMFailureKind.InfiniteLoop)
        {
            Report.InfiniteLoopCount++;
            if (Report.InfiniteLoops.Count < 16) Report.InfiniteLoops.Add($"{failure.Entity?.Name} id {failure.Entity?.ObjectID}: {failure.Message}");
        }
    }

    // M3: interactions a pet is running (Queue[0..ActiveQueueBlock]) whose TTAB flags do not allow its species,
    // mirroring VMThread.CheckTS1Action. FSOSkipPermissions (set by Push Interaction and CSR actions) is listed separately.
    private void SampleInteractions(VMAvatar pet)
    {
        var thread = pet.Thread;
        if (thread?.Queue == null) return;
        int last = Math.Min(thread.ActiveQueueBlock, thread.Queue.Count - 1);
        for (int i = 0; i <= last; i++)
        {
            var action = thread.Queue[i];
            if (action == null || !seenActions.Add(action)) continue;
            Report.PetInteractionsRun++;
            bool speciesFlag = action.Flags.HasFlag(pet.IsCat ? TTABFlags.TS1AllowCats : TTABFlags.TS1AllowDogs);
            if (speciesFlag) continue;
            bool skip = action.Flags.HasFlag(TTABFlags.FSOSkipPermissions);
            string source = skip ? $"pushed/skip-permissions (priority {action.Priority})"
                : action.Priority == (short)VMQueuePriority.Autonomous ? "autonomy"
                : action.Priority == (short)VMQueuePriority.UserDriven ? "user"
                : $"priority {action.Priority}";
            string species = pet.IsCat ? "cat" : "dog";
            string entry = $"{pet.Name} ({species}) / {action.Callee?.Name} (id {action.Callee?.ObjectID}) / \"{action.Name}\" / flags {action.Flags} / {source} / tick +{Report.TicksObserved}";
            (skip ? interactionsSkipPermissions : interactionsWithoutSpeciesFlag).Add(entry);
        }
    }

    public void Update(TS1GameScreen screen)
    {
        if (Report.Finished) return;
        frames++;
        if (screen.vm != null) currentVm = screen.vm;
        try
        {
            switch (phase)
            {
                case "neighborhood" when screen.vm == null && frames >= 80:
                {
                    var provider = Content.Get().Neighborhood;
                    short targetLot = ChoosePetLot(provider);
                    Report.LotId = targetLot;
                    GameThread.NextUpdate(_ => screen.PlayHouse(targetLot,
                        screen.GetChildren().OfType<UINeighbourhoodSwitcher>().FirstOrDefault()));
                    phase = "loading-lot";
                    frames = 0;
                    break;
                }
                case "loading-lot" when screen.vm?.Ready == true && frames >= 30:
                {
                    var vm = screen.vm;
                    startTick = vm.Scheduler.CurrentTickID;
                    lastSampledTick = startTick;
                    vm.SpeedMultiplier = 3;
                    SamplePets(vm, checkWalkTables: true);
                    captures.Enqueue("pets-lot-initial.png");
                    phase = "observe";
                    break;
                }
                case "observe" when screen.vm?.Ready == true:
                {
                    var vm = screen.vm;
                    if (vm.SpeedMultiplier < 1) vm.SpeedMultiplier = 3;
                    uint now = vm.Scheduler.CurrentTickID;
                    if (now != lastSampledTick)
                    {
                        lastSampledTick = now;
                        Report.TicksObserved = (int)(now - startTick);
                        if (!syntheticExercised && Report.TicksObserved >= 60)
                        {
                            syntheticExercised = true;
                            ExercisePetAnimationPaths(vm);
                        }
                        SamplePets(vm, checkWalkTables: false);
                    }
                    if (Report.TicksObserved >= TargetTicks)
                    {
                        captures.Enqueue("pets-lot-final.png");
                        FinalizeReport();
                    }
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Report.Error = e.ToString();
            FinalizeReport();
        }
    }

    public void Draw(Action<string> capture)
    {
        while (captures.Count > 0)
            capture(captures.Dequeue());
    }

    private static short ChoosePetLot(TS1NeighborhoodProvider provider)
    {
        var famis = provider.MainResource.List<FAMI>() ?? [];
        // DAYFRAME_PETS_LOT picks the lot for this run (76 has the dogs). It must be occupied.
        if (short.TryParse(Environment.GetEnvironmentVariable("DAYFRAME_PETS_LOT"), out var requested))
        {
            if (!famis.Any(f => f.HouseNumber == requested && f.FamilyGUIDs.Length > 0))
                throw new InvalidDataException($"DAYFRAME_PETS_LOT={requested}: no family lives on that lot.");
            return requested;
        }
        foreach (short preferred in new short[] { 56, 76 })
        {
            if (famis.Any(f => f.HouseNumber == preferred && f.FamilyGUIDs.Length > 0))
                return preferred;
        }
        var first = famis.Where(f => f.HouseNumber > 0 && f.HouseNumber < 90 && f.FamilyGUIDs.Length > 0)
            .OrderByDescending(f => f.HouseNumber)
            .FirstOrDefault() ?? throw new InvalidDataException("No occupied residential lot found.");
        return (short)first.HouseNumber;
    }

    private void SamplePets(VM vm, bool checkWalkTables)
    {
        var pets = vm.Entities.OfType<VMAvatar>().Where(TS1AnimationActor.IsPet).ToList();
        if (pets.Count > Report.PetCount) Report.PetCount = pets.Count;
        foreach (var pet in pets)
        {
            var desc = $"{pet.Name} (obj={pet.ObjectID}, body={pet.BodyType}, skel={pet.Avatar?.Skeleton?.Name})";
            if (!Report.Pets.Contains(desc)) Report.Pets.Add(desc);
            if (checkWalkTables)
            {
                for (int i = 0; i < pet.WalkAnimations.Length; i++)
                {
                    var entry = pet.WalkAnimations[i];
                    if (!string.IsNullOrEmpty(entry) && !TS1AnimationActor.IsCompatible(pet, entry))
                        humanWalkTableEntriesOnPets.Add($"{pet.Name}.WalkAnimations[{i}]={entry}");
                }
                for (int i = 0; i < pet.SwimAnimations.Length; i++)
                {
                    var entry = pet.SwimAnimations[i];
                    if (!string.IsNullOrEmpty(entry) && !TS1AnimationActor.IsCompatible(pet, entry))
                        humanWalkTableEntriesOnPets.Add($"{pet.Name}.SwimAnimations[{i}]={entry}");
                }
            }
            SampleInteractions(pet);
            foreach (var state in pet.Animations)
            {
                var animName = state?.Anim?.Name;
                if (string.IsNullOrEmpty(animName)) continue;
                if (TS1AnimationActor.IsCompatible(pet, state!.Anim))
                    petAnimations.Add(animName);
                else
                    humanAnimationsOnPets.Add($"{pet.Name}:{animName}");
            }
            var carryName = pet.CarryAnimationState?.Anim?.Name;
            if (!string.IsNullOrEmpty(carryName))
            {
                if (TS1AnimationActor.IsCompatible(pet, pet.CarryAnimationState!.Anim))
                    petAnimations.Add(carryName);
                else
                    humanAnimationsOnPets.Add($"{pet.Name}:carry:{carryName}");
            }
        }
    }

    private void ExercisePetAnimationPaths(VM vm)
    {
        var pets = vm.Entities.OfType<VMAvatar>().Where(TS1AnimationActor.IsPet).ToList();
        var human = vm.Entities.OfType<VMAvatar>().FirstOrDefault(a => !TS1AnimationActor.IsPet(a));
        if (pets.Count == 0) return;
        var pet = pets[0];
        var savedAnims = pet.Animations.ToList();
        var savedCarry = pet.CarryAnimationState;
        short savedPosture = pet.GetPersonData(VMPersonDataVariable.Posture);
        var savedSlot0 = pet.GetSlot(0);
        try
        {
            var animateSim = new VMAnimateSim();
            var sharedRouteFailOp = new VMAnimateSimOperand { AnimationID = 83, Source = VMAnimationScope.Misc };
            if (human != null)
            {
                var humanSavedAnims = human.Animations.ToList();
                var humanFrame = new VMStackFrame { Thread = human.Thread, Caller = human, Callee = human, CodeOwner = human.Object };
                animateSim.Execute(humanFrame, sharedRouteFailOp);
                human.Animations.Clear();
                human.Animations.AddRange(humanSavedAnims);
            }
            var petFrame = new VMStackFrame { Thread = pet.Thread, Caller = pet, Callee = pet, CodeOwner = pet.Object };
            var routeExit = animateSim.Execute(petFrame, sharedRouteFailOp);
            // IMPL-07 (patch 0031): a rejected human animation on a pet takes the true exit one tick later
            // (GOTO_TRUE_NEXT_TICK), like any avatar with no animation; a same-tick GOTO_TRUE never yields in a looping tree.
            // CONTINUE_NEXT_TICK is also accepted: the pet then plays its own compatible walk entry 37 and waits.
            Report.RouteFailureExit = routeExit.ToString();
            Report.RouteFailureReturnedTrue = routeExit == VMPrimitiveExitCode.GOTO_TRUE_NEXT_TICK
                || routeExit == VMPrimitiveExitCode.CONTINUE_NEXT_TICK;
            SamplePets(vm, checkWalkTables: false);

            pet.SetPersonData(VMPersonDataVariable.Posture, 1);
            animateSim.Execute(petFrame, new VMAnimateSimOperand { AnimationID = 0 });
            SamplePets(vm, checkWalkTables: false);

            if (savedSlot0 == null)
            {
                var prop = vm.Entities.OfType<VMGameObject>().FirstOrDefault(o => o.Container == null);
                if (prop != null)
                {
                    var prevPos = prop.Position;
                    pet.PlaceInSlot(prop, 0, false, vm.Context);
                    SamplePets(vm, checkWalkTables: false);
                    pet.ClearSlot(0);
                    prop.Position = prevPos;
                }
            }
        }
        finally
        {
            pet.SetPersonData(VMPersonDataVariable.Posture, savedPosture);
            pet.Animations.Clear();
            pet.Animations.AddRange(savedAnims);
            pet.CarryAnimationState = savedCarry;
        }
    }

    private void FinalizeReport()
    {
        Report.PetAnimationsObserved = petAnimations.Order().ToList();
        Report.HumanAnimationsOnPets = humanAnimationsOnPets.Order().ToList();
        Report.HumanWalkTableEntriesOnPets = humanWalkTableEntriesOnPets.Order().ToList();
        VMThread.SimulationFailure -= OnSimulationFailure;
        Report.PetInteractionsWithoutSpeciesFlag = interactionsWithoutSpeciesFlag.Order().ToList();
        Report.PetInteractionsWithoutSpeciesFlagCount = Report.PetInteractionsWithoutSpeciesFlag.Count;
        Report.PetInteractionsSkipPermissionsNoSpeciesFlag = interactionsSkipPermissions.Order().ToList();
        Report.PetInteractionsSkipPermissionsNoSpeciesFlagCount = Report.PetInteractionsSkipPermissionsNoSpeciesFlag.Count;
        Report.Success = Report.Error == null
            && Report.PetCount > 0
            && Report.TicksObserved >= 3000
            && Report.RouteFailureReturnedTrue
            && Report.PetAnimationsObserved.Count > 0
            && Report.HumanAnimationsOnPets.Count == 0
            && Report.HumanWalkTableEntriesOnPets.Count == 0;
        Report.Finished = true;
    }
}

public sealed class PetScenarioReport
{
    public bool Success { get; set; }
    public bool Finished { get; set; }
    public short LotId { get; set; }
    public int PetCount { get; set; }
    public int TicksObserved { get; set; }
    public bool RouteFailureReturnedTrue { get; set; }
    public string? RouteFailureExit { get; set; }
    public List<string> Pets { get; set; } = [];
    public List<string> PetAnimationsObserved { get; set; } = [];
    public List<string> HumanAnimationsOnPets { get; set; } = [];
    public List<string> HumanWalkTableEntriesOnPets { get; set; } = [];
    // M3 telemetry (IMPL-13): telemetry only, not part of Success.
    public int PetInteractionsRun { get; set; }
    public int PetInteractionsWithoutSpeciesFlagCount { get; set; }
    public List<string> PetInteractionsWithoutSpeciesFlag { get; set; } = [];
    public int PetInteractionsSkipPermissionsNoSpeciesFlagCount { get; set; }
    public List<string> PetInteractionsSkipPermissionsNoSpeciesFlag { get; set; } = [];
    public int InfiniteLoopCount { get; set; }
    public List<string> InfiniteLoops { get; set; } = [];
    public int SimulationErrorCount { get; set; }
    public string? Error { get; set; }
}

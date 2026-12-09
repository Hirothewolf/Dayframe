using System;
using FSO.Content;
using FSO.SimAntics.Marshals.Threads;

namespace FSO.SimAntics.Engine
{
    public enum VMSpecialResult
    {
        Normal,
        Interaction,
        Retry
    }

    /// <summary>
    /// Holds information about the execution of a routine
    /// </summary>
    public class VMStackFrame
    {
        public VMStackFrame() { }

        /** Thread executing this routine **/
        public VMThread Thread;

        /** Routine that this context relates to **/
        public VMRoutine Routine;
        
        /** Current instruction **/
        public byte InstructionPointer;

        /// <summary>
        /// SPEC-BETA2 W6: early validation marker. Set by <see cref="Load"/> when a saved frame's routine cannot be
        /// resumed (unresolved routine, or instruction pointer past the end of it). Hosts read it before the
        /// SavedThreadsLoaded hook decides the reset policy, so an invalid frame is never handed to the interpreter.
        /// </summary>
        public bool SavedRoutineInvalid { get; private set; }

        /// <summary>
        /// SPEC-BETA2 W6: true when <see cref="SavedRoutineInvalid"/> is caused by the frame's code owner being absent
        /// from the installed content (for example custom content the player removed), as opposed to a routine id or
        /// instruction pointer that no longer matches the current save schema.
        /// </summary>
        public bool SavedRoutineOwnerMissing { get; private set; }

        /** The object who executed this behavior **/
        public VMEntity Caller;

        /** The object the code is running on **/
        public VMEntity Callee;

        /// <summary>TS1 (docs batch4 FIRE-and-callee 2.1): the object a cross-object tree was pushed on by name (Run Tree By Name, destination 2), the record of the callee vector this frame stands for. Not saved: it only serves the unwinding of a deleted object (VMThread.TS1CalleeRecords).</summary>
        public VMEntity TS1RecordCallee;

        /** An object selected by the code to perform operations on. **/
        public VMEntity StackObject
        {
            get { return _StackObject; }
            set {
                _StackObject = value;
                _StackObjectID = value?.ObjectID ?? 0;
            }
        }
        public short StackObjectID
        {
            get { return _StackObjectID; }
            set
            {
                _StackObjectID = value;
                _StackObject = VM.GetObjectById(value);
            }
        }

        private VMEntity _StackObject;
        public short _StackObjectID;

        /** 
         * Normally, returning true or false from a stack frame goes to the corresponding node on the parent frame.
         * This works differently for interactions, and for TS1 loaded trees. (no routing frames, needs to rerun the route primitive)
         */
        public VMSpecialResult SpecialResult;
        
        /** Indicates that the current stack frame is part of an action tree.
         ** Set by "idle for input, allow push", when an interaction is selected.
         ** Used to stop recursive interactions, is only false when within "main".
         **/
        public bool ActionTree;

        /** TS1 (SPEC C-ANIM 12): synthetic events Animate Sim already returned for a missing animation at the node MissingAnimNode of this call
         ** (0 = none under way). Per call, so another call or an early exit cannot corrupt it; saved with the frame (marshal version 39). **/
        public byte MissingAnimEventsRun;
        public byte MissingAnimNode;

        /// <summary>TS1 (C-FX 2): transient step state (0..2) for Special Effect (prim 35) across its 2 yield ticks; not saved.</summary>
        public byte SpecialEffectStep;
        public byte SpecialEffectNode;

        /** Used to get strings and other resources (for primitives) from the code owner, as it may not be the callee but instead a semiglobal or global. **/
        public GameIffResource ScopeResource {
            get
            {
                return CodeOwner.Resource;
            }
        }

        public GameObject CodeOwner;
        /**
         * Routine locals
         */
        public short[] Locals;

        /**
         * Arguments
         */
        public short[] Args;

        public GameObjectResource CallerPrivate
        {
            get
            {
                return Caller.Object.Resource;
            }
        }

        public GameObjectResource CalleePrivate
        {
            get
            {
                return Callee.Object.Resource;
            }
        }

        public GameObjectResource StackObjPrivate
        {
            get
            {
                return StackObject.Object.Resource;
            }
        }

        public GameGlobal Global
        {
            get
            {
                return Thread.Context.Globals;
            }
        }

        public VM VM
        {
            get
            {
                return Thread.Context.VM;
            }
        }

        /** Utilities **/
        public VMInstruction GetCurrentInstruction(){
            return Routine.Instructions[InstructionPointer];
        }
        public T GetCurrentOperand<T>(){
            return (T)GetCurrentInstruction().Operand;
        }

        #region VM Marshalling Functions
        public virtual VMStackFrameMarshal Save()
        {
            return new VMStackFrameMarshal
            {
                RoutineID = Routine?.ID ?? 0,
                InstructionPointer = InstructionPointer,
                Caller = (Caller == null) ? (short)0 : Caller.ObjectID,
                Callee = (Callee == null) ? (short)0 : Callee.ObjectID,
                StackObject = StackObjectID,
                CodeOwnerGUID = CodeOwner.OBJ.GUID,
                Locals = (short[])Locals?.Clone(),
                Args = (short[])Args?.Clone(),
                SpecialResult = SpecialResult,
                ActionTree = ActionTree,
                MissingAnimEventsRun = MissingAnimEventsRun,
                MissingAnimNode = MissingAnimNode,
            };
        }

        public virtual void Load(VMStackFrameMarshal input, VMContext context)
        {
            if (input.InstructionPointer > byte.MaxValue)
                throw new System.IO.InvalidDataException($"Saved instruction pointer {input.InstructionPointer} exceeds the supported maximum {byte.MaxValue}.");

            CodeOwner = FSO.Content.Content.Get().WorldObjects.Get(input.CodeOwnerGUID);

            Routine = null;
            if (input.RoutineID >= 8192) Routine = (VMRoutine)CodeOwner?.Resource?.SemiGlobal?.GetRoutine(input.RoutineID); // unresolved code owner: Routine stays null (DF-SAVE-04)
            else if (input.RoutineID >= 4096) Routine = (VMRoutine)CodeOwner?.Resource?.GetRoutine(input.RoutineID);
            else Routine = (VMRoutine)Global.Resource.GetRoutine(input.RoutineID);

            InstructionPointer = (byte)input.InstructionPointer;
            // SPEC-BETA2 W6: early validation, before any SavedThreadsLoaded hook runs. Distinguish a missing code
            // owner (removed custom content) from a routine id / instruction pointer that no longer resolves against
            // the installed schema; the hosts use this to pick a silent reset versus a reported one.
            SavedRoutineInvalid = Routine?.Instructions == null || InstructionPointer >= Routine.Instructions.Length;
            SavedRoutineOwnerMissing = SavedRoutineInvalid && input.RoutineID >= 4096 && CodeOwner?.Resource == null;
            Caller = context.VM.GetObjectById(input.Caller);
            Callee = context.VM.GetObjectById(input.Callee);
            StackObjectID = input.StackObject;
            if (Routine != null && input.Locals != null && Routine.Locals > input.Locals.Length)
            {
                Locals = new short[Routine.Locals];
                Array.Copy(input.Locals, Locals, input.Locals.Length);
            }
            else
            {
                Locals = input.Locals;
            }
            Args = input.Args;
            SpecialResult = input.SpecialResult;
            ActionTree = input.ActionTree;
            MissingAnimEventsRun = input.MissingAnimEventsRun;
            MissingAnimNode = input.MissingAnimNode;
        }

        public VMStackFrame(VMStackFrameMarshal input, VMContext context, VMThread thread)
        {
            Thread = thread;
            Load(input, context);  
        }
        #endregion
    }
}

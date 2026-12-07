using System.IO;

namespace FSO.SimAntics.NetPlay.Model.Commands
{
    public class VMNetChangeControlCmd : VMNetCommandBodyAbstract
    {
        public short TargetID;

        public override bool Execute(VM vm, VMAvatar caller)
        {
            //switch this client's controlled sim to another
            //only used for TS1.

            //not suitable for networking right now. If you want to do anything weird with ts1 multiplayer, needs these additions:
            // - block stealing sims controlled by others
            // - block assuming control of npcs (this is enforced by simitone ui)
            // - multiplayer handling of "selected sim" global

            var target = vm.GetObjectById(TargetID);
            if (target == null || target is VMGameObject) return false;

            if (caller != null && caller.PersistID == ActorUID)
            {
                //relinquish previous control
                vm.Context.ObjectQueries.RemoveAvatarPersist(caller.PersistID);
                caller.PersistID = 0;
            }

            target.PersistID = ActorUID;
            vm.Context.ObjectQueries.RegisterAvatarPersist((VMAvatar)target, target.PersistID);
            vm.SetGlobalValue(3, target.ObjectID);

            // Dayframe (FORK-01q): do not centre the camera on a Sim who is away at work/school (PersonData 87,
            // Behavior.iff STR# 200 'Is Person at Work/School') or hidden (ObjectData 34, not drawn), e.g. still
            // parked in the carpool/school bus on the lot. Selection itself is unchanged; the camera stays put.
            bool away = target is VMAvatar ava &&
                (ava.GetPersonData(FSO.SimAntics.Model.VMPersonDataVariable.TS1AtWorkSchool) != 0 ||
                 target.GetValue(FSO.SimAntics.Model.VMStackObjectVariable.Hidden) != 0);
            if (VM.UseWorld && !away)
            {
                vm.Context.World.CenterTo(target.WorldUI);
            }

            return true;
        }

        public override bool Verify(VM vm, VMAvatar caller)
        {
            return vm.TS1;
        }

        #region VMSerializable Members

        public override void SerializeInto(BinaryWriter writer)
        {
            base.SerializeInto(writer);
            writer.Write(TargetID);
        }

        public override void Deserialize(BinaryReader reader)
        {
            base.Deserialize(reader);
            TargetID = reader.ReadInt16();
        }

        #endregion
    }
}

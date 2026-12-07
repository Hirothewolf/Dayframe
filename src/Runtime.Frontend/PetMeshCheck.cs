using FSO.LotView.Model;
using FSO.SimAntics;
using FSO.SimAntics.Entities;
using FSO.SimAntics.NetPlay.Drivers;
using FSO.SimAntics.Model;
using FSO.Client;

namespace RuntimeLab.Frontend;

// Diagnosis aid, opt-in: DAYFRAME_PETMESH_CHECK=1 (default off). Runs once on the neighbourhood screen.
// The pet template TemplateCat.iff (GUID 7BEA0977) has the "kat" skeleton but the Labrador body (b000dog_lab). FreeSO binds a
// cached mesh to the first skeleton it meets and never again. This check creates the Labrador Bisteca (964F9418), then the
// cat template, then Bisteca again, the way the house panel creates family members, and counts the Labrador body vertices
// whose bone index differs from the dog skeleton's index for their binding bone.
internal static class PetMeshCheck
{
    public static bool Enabled { get; } = Environment.GetEnvironmentVariable("DAYFRAME_PETMESH_CHECK") == "1";

    public static void Run()
    {
        var world = new FSO.LotView.World(GameFacade.GraphicsDevice);
        world.Initialize(GameFacade.Scenes);
        var context = new VMContext(world);
        var vm = new VM(context, new VMServerDriver(new FSO.SimAntics.Engine.TSOTransaction.VMTS1GlobalLinkStub()), new FSO.SimAntics.Model.VMNullHeadlineProvider());
        vm.Init();
        var blueprint = new FSO.LotView.Model.Blueprint(1, 1);
        context.Blueprint = blueprint;
        context.Architecture = new VMArchitecture(1, 1, blueprint, vm.Context);

        Report(vm, 0x964F9418, "Labrador first");
        Report(vm, 0x7BEA0977, "cat template");
        Report(vm, 0x964F9418, "Labrador after the cat template");
    }

    private static void Report(VM vm, uint guid, string label)
    {
        var ent = vm.Context.CreateObjectInstance(guid, LotTilePos.OUT_OF_WORLD, Direction.NORTH, true)?.BaseObject as VMAvatar;
        if (ent == null) { Console.WriteLine($"[pet-mesh] {label}: no avatar for {guid:X8}"); return; }
        var skel = ent.Avatar.Skeleton;
        int checkedVerts = 0, wrong = 0;
        foreach (var inst in ent.Avatar.Bindings)
        {
            var mesh = inst.Mesh;
            if (mesh?.BoneBindings == null) continue;
            foreach (var binding in mesh.BoneBindings)
            {
                var bone = skel.GetBone(binding.BoneName);
                for (int i = 0; i < binding.RealVertexCount; i++)
                {
                    checkedVerts++;
                    if (bone == null || (int)mesh.VertexBuffer[binding.FirstRealVertex + i].Parameters.X != bone.Index) wrong++;
                }
            }
        }
        Console.WriteLine($"[pet-mesh] {label}: {guid:X8} skeleton bones {skel.Bones.Length}, body/head vertices {checkedVerts}, bound to a wrong bone {wrong}");
    }
}

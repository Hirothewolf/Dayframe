using System;
using FSO.Vitaboy;

namespace FSO.SimAntics.Model.TS1Platform
{
    public enum TS1ActorKind : byte
    {
        Adult,
        Child,
        Dog,
        Cat
    }

    public static class TS1AnimationActor
    {
        public static TS1ActorKind KindOf(VMAvatar avatar)
        {
            if (avatar == null) return TS1ActorKind.Adult;
            switch (avatar.BodyType)
            {
                case VMAvatarType.Child: return TS1ActorKind.Child;
                case VMAvatarType.Dog: return TS1ActorKind.Dog;
                case VMAvatarType.Cat: return TS1ActorKind.Cat;
                default:
                    var skel = avatar.Avatar?.Skeleton?.Name;
                    if (!string.IsNullOrEmpty(skel))
                    {
                        if (skel.Equals("dog", StringComparison.OrdinalIgnoreCase)) return TS1ActorKind.Dog;
                        if (skel.Equals("kat", StringComparison.OrdinalIgnoreCase) || skel.Equals("cat", StringComparison.OrdinalIgnoreCase)) return TS1ActorKind.Cat;
                        if (skel.Equals("child", StringComparison.OrdinalIgnoreCase)) return TS1ActorKind.Child;
                    }
                    if (avatar.IsDog) return TS1ActorKind.Dog;
                    if (avatar.IsCat) return TS1ActorKind.Cat;
                    if (avatar.IsChild) return TS1ActorKind.Child;
                    return TS1ActorKind.Adult;
            }
        }

        public static bool IsPet(VMAvatar avatar)
        {
            var kind = KindOf(avatar);
            return kind == TS1ActorKind.Dog || kind == TS1ActorKind.Cat;
        }

        public static char? ActorCode(string animName)
        {
            if (string.IsNullOrWhiteSpace(animName)) return null;
            var name = animName.Trim();
            if (name.EndsWith(".anim", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 5);
            if (name.Length == 0 || name.Equals("Stop", StringComparison.OrdinalIgnoreCase))
                return null;
            if (name.StartsWith("xskill-", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(7);
            if (name.Length >= 4 && name[1] == '2' && name[3] == '-')
                return char.ToLowerInvariant(name[0]);
            if (name.Length >= 2 && name[1] == '-')
                return char.ToLowerInvariant(name[0]);
            return null;
        }

        public static bool IsCompatible(VMAvatar avatar, string animName)
        {
            if (string.IsNullOrWhiteSpace(animName)) return false;
            if (!IsPet(avatar)) return true;
            var code = ActorCode(animName);
            return code == 'd' || code == 'k';
        }

        public static bool IsCompatible(VMAvatar avatar, Animation anim)
        {
            return anim != null && IsCompatible(avatar, anim.Name);
        }
    }
}

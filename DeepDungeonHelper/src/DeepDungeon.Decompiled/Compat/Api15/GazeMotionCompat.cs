#nullable enable
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using BossMod;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control.MoveControl;

namespace DeepDungeon.Fsd.Dalamud;

// Use the same interpolation target as the installed BMR FaceDirection path,
// only on the verified API 15 layout, never as a general player rotation hook.
internal static unsafe class GazeMotionCompat
{
    private static readonly int Target = Resolve();
    internal static bool Available => Target != 0;

    private static int Resolve()
    {
        try
        {
            var module = typeof(Actor).Assembly;
            static int Offset(Type t, string name) => t.GetField(name, BindingFlags.Public | BindingFlags.Instance)
                ?.GetCustomAttribute<FieldOffsetAttribute>()?.Value ?? throw new MissingFieldException(name);
            Type move = module.GetType("BossMod.PlayerMove", true)!;
            Type container = module.GetType("BossMod.MoveContainer", true)!;
            Type state = module.GetType("BossMod.MoveContainer+InterpolationState", true)!;
            int offset = checked(Offset(move, "Move") + Offset(container, "Interpolation") + Offset(state, "DesiredRotation"));
            if (offset != 0x3C0 || Offset(state,"OriginalRotation") != 0x14 ||
                Offset(state,"RotationInterpolationInProgress") != 0x40 ||
                state.GetField("DesiredRotation")?.FieldType != typeof(float) ||
                sizeof(Character) != 0x2370 || sizeof(MoveController) != 0x440 ||
                Offset(typeof(Character), nameof(Character.MoveController)) != 0x1F0 ||
                Offset(typeof(MoveController), nameof(MoveController.OwnerObject)) != 0x3E0)
                return 0;
            return offset;
        }
        catch (Exception) { return 0; } // the supported AutoFace API remains available
    }

    private static float* Get(nint address)
    {
        if (Target == 0 || address == 0) return null;
        var actor = (Character*)address;
        if ((nint)actor->MoveController.OwnerObject != address) return null;
        var desired = (float*)((byte*)actor + Target);
        if (!float.IsFinite(*desired) || MathF.Abs(*desired) > MathF.PI + .01f ||
            !float.IsFinite(desired[1]) || MathF.Abs(desired[1]) > MathF.PI + .01f ||
            ((byte*)desired)[0x30] > 1) return null;
        return desired;
    }

    internal static float? Read(nint address)
    {
        var value = Get(address);
        return value == null ? null : *value;
    }

    internal static bool Correct(nint address, float observed, float heading)
    {
        var value = Get(address);
        if (value == null || !float.IsFinite(heading) || MathF.Abs(heading) > MathF.PI + .01f ||
            !float.IsFinite(observed) || *value != observed) return false;
        // Do not change original rotation, interpolation flags or any translation input.
        *value = heading;
        return true;
    }
}

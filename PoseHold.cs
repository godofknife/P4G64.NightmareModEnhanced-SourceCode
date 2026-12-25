// Fixes a hang with effects that hold the cast pose (skill 380 and others using that effect).
// The action waits for the caster to be idle (0x1400C7ED0), but only Kunino-sagiri ever gets released.
// Once the motion is over the unit is set back to one shot and returns to idle.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class PoseHold
{
    [Function(CallingConventions.Microsoft)] public delegate int Wait(nint* par);

    const int Grace = 60;                                  // about 1 s: an effect that releases the pose itself stays untouched
    static IHook<Wait>? _hook;
    static readonly Dictionary<nint, int> _held = new();
    static IAsmHook? _start;

    public static void Start()
    {
        Mod.Scan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0B 33 C0 80 B9 A2 00 00 00 01 77 1D F6 81 98 00 00 00 02 0F B7 D0 74 07",
            "WaitIdle", a => _hook = Mod.Hooks.CreateHook<Wait>(Update, a).Activate());
        nint cb = (nint)(delegate* unmanaged<nint, void>)&NoLength;
        // rdi = unit, ebx = length, eax = random; the 7 replaced bytes: xor edx, edx / mov rcx, rdi / div ebx
        Mod.Scan("0F BF D8 E8 ?? ?? ?? ?? 33 D2 48 8B CF F7 F3 48 8B 5C 24 30 48 83 C4 20 5F E9", "RandomStartFrame", a =>
            _start = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64", "test ebx, ebx", "jnz nmHasLength",
                "mov rcx, rdi", "sub rsp, 0x20", $"mov rax, {cb}", "call rax", "add rsp, 0x20",
                "xor eax, eax", "mov ebx, 1",
                "nmHasLength:", "xor edx, edx", "mov rcx, rdi", "div ebx",
            }, a + 8, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
    }

    [UnmanagedCallersOnly]
    static void NoLength(nint unit) =>
        Mod.Info($"unit start: {*(ushort*)(unit + 0xA4)} has no length for idle motion {*(ushort*)(unit + 0xC2A)} (motions {*(ushort*)(unit + 0xC34)}), starts at frame 0");

    static int Update(nint* par)
    {
        int done = _hook!.OriginalFunction(par);
        nint unit = *par;
        if (done != 0) { _held.Remove(unit); return done; }
        nint model = *(nint*)(unit + 0xC60), stats = *(nint*)(unit + 0xCF0);
        if ((*(byte*)(unit + 0x98) & 2) == 0 || *(ushort*)(unit + 0xC2C) != 2 || model == 0 || *(byte*)(model + 0x42A) != 1
            || stats == 0 || *(ushort*)(stats + 8) == 0) return done;
        int n = _held[unit] = _held.GetValueOrDefault(unit) + 1;
        if (n < Grace) return done;
        _held.Remove(unit);
        *(ushort*)(unit + 0xC2C) = 0;
        Mod.Info($"pose hold: unit {*(ushort*)(unit + 0xA4)} released from motion {*(ushort*)(unit + 0xC2A)}");
        return done;
    }
}

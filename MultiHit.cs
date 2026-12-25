// Multi hit skills roll hit / miss for every hit instead of once.
// The hit count is at [rsp+0x40] at 0x14009C7B8. Every extra hit gets its own evade roll and the misses are taken off.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class MultiHit
{
    [Function(CallingConventions.Microsoft)] public delegate ushort Evade(nint atk, nint tgt, ushort skill, int flags);

    static Evade? _evade;
    static IAsmHook? _hook;

    public static void Start()
    {
        if (!Mod.Cfg.MultiHitPerHit) return;
        Mod.Scan("0F B6 44 2A 13 0F B6 5C 2A 14 88 44 24 40 3A C3 73 28 E8 ?? ?? ?? ?? 44 0F B6 4C 24 40", "HitCount", a =>
        {
            nint site = a + 0x3A, evadeCall = a - 0x1C0;
            if (*(uint*)site != 0x249C8B48 || *(uint*)(site + 4) != 0x98 || *(byte*)evadeCall != 0xE8)
            { Mod.Error("multi-hit: resolver layout differs, off"); return; }
            _evade = Mod.Hooks.CreateWrapper<Evade>(Mod.RipTarget(evadeCall + 1), out _);
            nint cb = (nint)(delegate* unmanaged<nint, nint, int, void>)&Extra;
            _hook = Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rax", "push rcx", "push rdx", "push r8", "push r9", "push r10", "push r11",
                "sub rsp, 0x88",                       // 7 pushes (56) + 0x88 = 0xC0: keeps 16-byte alignment
                "movdqu [rsp + 0x20], xmm0", "movdqu [rsp + 0x30], xmm1", "movdqu [rsp + 0x40], xmm2",
                "movdqu [rsp + 0x50], xmm3", "movdqu [rsp + 0x60], xmm4", "movdqu [rsp + 0x70], xmm5",
                "lea rcx, [rsp + 0xC0]",               // resolver frame
                "mov rdx, r15",
                "movzx r8d, r14w",
                $"mov rax, {cb}",
                "call rax",
                "movdqu xmm0, [rsp + 0x20]", "movdqu xmm1, [rsp + 0x30]", "movdqu xmm2, [rsp + 0x40]",
                "movdqu xmm3, [rsp + 0x50]", "movdqu xmm4, [rsp + 0x60]", "movdqu xmm5, [rsp + 0x70]",
                "add rsp, 0x88",
                "pop r11", "pop r10", "pop r9", "pop r8", "pop rdx", "pop rcx", "pop rax",
            }, site, AsmHookBehaviour.ExecuteFirst).Activate();
        });
    }

    [UnmanagedCallersOnly]
    static void Extra(nint frame, nint atk, int first)
    {
        try
        {
            if (first != 1 || atk == 0) return;
            byte count = *(byte*)(frame + 0x40);
            if (count <= 1) return;
            nint tgt = *(nint*)(frame + 0xA8);
            if (tgt == 0) return;
            ushort skill = *(ushort*)(frame + 0x44);
            int flags = *(int*)(frame + 0x64);
            byte* save = stackalloc byte[0x40];
            Buffer.MemoryCopy((void*)tgt, save, 0x40, 0x40);
            int hits = 1;
            for (int i = 1; i < count; i++)
            {
                ushort r = _evade!(atk, tgt, skill, flags);
                Buffer.MemoryCopy(save, (void*)tgt, 0x40, 0x40);
                if (r == 1) hits++;
            }
            *(byte*)(frame + 0x40) = (byte)hits;
            Mod.Debug($"multi-hit skill 0x{skill:X}: {hits}/{count}");
        }
        catch (Exception e) { Mod.Error("multi-hit: " + e.Message); }
    }
}

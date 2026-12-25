// Enemy skills lose a flat 30 on every hit, so 5-7 hit skills ended up doing 1 damage per hit.
// Each hit now keeps at least a third.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class EnemyMultiHit
{
    static IAsmHook? _phys, _magic;

    public static void Start()
    {
        if (!Mod.Cfg.EnemyMultiHitFloor) return;
        // Both scans are registered here: one inside the other's callback would never run.
        nint phys = 0, magic = 0;
        void Install()
        {
            if (phys == 0 || magic == 0) return;
            // physical: +0x1D movzx edx, [skill id]; -0x154 mov rdx, [skill data table]
            if (*(ushort*)(phys + 0x1D) != 0xB70F || *(byte*)(phys + 0x1F) != 0x15 || (*(uint*)(phys - 0x154) & 0xFFFFFF) != 0x158B48)
            { Mod.Error("enemy multi-hit: damage code layout differs, off"); return; }
            nint id = Mod.RipTarget(phys + 0x20), tbl = Mod.RipTarget(phys - 0x151);
            _phys = Hook(phys + 4, id, tbl);
            _magic = Hook(magic + 8, id, tbl);
        }
        // mulss xmm6, xmm7; subss xmm6, xmm8 (30); comiss ...
        Mod.Scan("F3 0F 59 F7 F3 41 0F 5C F0 44 0F 2F D6 44 0F 28 54 24 20 72 08", "EnemySkillDamage", a => { phys = a; Install(); });
        // movd xmm0, ecx; cvtdq2ps xmm0, xmm0 = 7 bytes, between the level factor and the subtraction
        Mod.Scan("48 0F BF CA 0F BF 0C 48 66 0F 6E C1 0F 5B C0 F3 0F 58 F0 F3 0F 5C 35", "EnemyMagicDamage", a => { magic = a; Install(); });
    }

    static IAsmHook Hook(nint site, nint id, nint tbl) => Mod.Hooks.CreateAsmHook(new[]
    {
        "use64",
        "push rax", "push rcx",
        $"mov rax, {id}", "movzx eax, word [rax]",
        "imul rcx, rax, 0x2C",
        $"mov rax, {tbl}", "mov rax, [rax]",
        "cmp byte [rax + rcx + 0x14], 1",          // max hits
        "jbe emh_done",
        "mov eax, 0x3EAAAAAB", "movd xmm1, eax", "mulss xmm1, xmm6",   // x / 3
        "mov eax, 0x41F00000", "movd xmm2, eax", "addss xmm1, xmm2",   // + 30
        "maxss xmm6, xmm1",
        "emh_done:",
        "pop rcx", "pop rax",
    }, site, AsmHookBehaviour.ExecuteFirst).Activate();
}

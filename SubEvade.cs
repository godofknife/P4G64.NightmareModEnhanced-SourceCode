// Evade / Dodge Wind and Ice don't work on Earth and Water skills.
// Those run as Wind and Ice in the engine. For them the evade roll jumps to its "no passive" spot, 0x1400D4B7E.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;

namespace p4g64.nightmare;

static unsafe class SubEvade
{
    const int Water = 2, Earth = 3;     // SubAffinity.Subs index
    static readonly List<IAsmHook> Hooks = new();
    static byte* _tbl;                    // skill id -> 1 Earth, 2 Water, 0 other

    public static void Start()
    {
        if (!Mod.Cfg.StrictElementEvade) return;
        _tbl = (byte*)Marshal.AllocHGlobal(0x10000);
        new Span<byte>(_tbl, 0x10000).Clear();
        int n = 0;
        foreach (ushort s in SubAffinity.SkillsOf(Earth)) { _tbl[s] = 1; n++; }
        foreach (ushort s in SubAffinity.SkillsOf(Water)) { _tbl[s] = 2; n++; }
        if (n == 0) { Mod.Info("strict element evade: no Earth / Water skills listed, off"); return; }
        Mod.Info($"strict element evade: {n} Earth / Water skills skip Evade / Dodge Wind / Ice");
        // wind: mov edx,0x203; mov rcx,rbx; call has-passive; test; je; movss; mov r14d,0x1203; jmp; mov edx,0x202 ... je rel32 (no passive)
        Site("BA 03 02 00 00 48 8B CB E8 ?? ?? ?? ?? 85 C0 74 13 F3 0F 10 35 ?? ?? ?? ?? 41 BE 03 12 00 00 E9 ?? ?? ?? ?? BA 02 02 00 00 48 8B CB E8 ?? ?? ?? ?? 85 C0 0F 84",
            "EvadeWindPassive", 1, a => Mod.RipTarget(a + 0x35));
        // ice: same shape, 0x200 check ends with a short je (rel8 at +0x34)
        Site("BA 01 02 00 00 48 8B CB E8 ?? ?? ?? ?? 85 C0 74 13 F3 0F 10 35 ?? ?? ?? ?? 41 BE 01 12 00 00 E9 ?? ?? ?? ?? BA 00 02 00 00 48 8B CB E8 ?? ?? ?? ?? 85 C0 74",
            "EvadeIcePassive", 2, a => a + 0x35 + *(sbyte*)(a + 0x34));
    }

    static void Site(string pattern, string name, int kind, Func<nint, nint> noPassive) =>
        Mod.Scan(pattern, name, a =>
        {
            nint target = noPassive(a);
            // both sites must leave to the same "no element passive" spot (test r15b, 0x3C = 41 F6 C7 3C)
            if (*(uint*)target != 0x3CC7F641) { Mod.Error($"strict element evade: {name} target 0x{target:X} differs, off"); return; }
            Hooks.Add(Mod.Hooks.CreateAsmHook(new[]
            {
                "use64",
                "push rcx", "push rax",
                $"mov rcx, {(nint)_tbl}",
                "movzx eax, bp",
                $"cmp byte [rcx + rax], {kind}",
                "pop rax", "pop rcx",
                $"jne nmEv{kind}Out",
                // leave to the "no passive" spot: push target, ret (rax kept)
                "sub rsp, 8", "push rax", $"mov rax, {target}", "mov [rsp + 8], rax", "pop rax", "ret",
                $"nmEv{kind}Out:",
            }, a, AsmHookBehaviour.ExecuteFirst).Activate());
        });
}

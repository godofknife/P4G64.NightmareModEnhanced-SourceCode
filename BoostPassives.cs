// Boost / Amp for every damage type.
// Fire 519 / 520, Ice 521 / 522, Elec 523 / 524, Wind 525 / 526, Water 931 / 932, Earth 933 / 934, Slash 935 / 938,
// Strike 936 / 939, Pierce 937 / 940, all physical 941 / 942, Light 943 / 944, Dark 945 / 946
// One Boost and one Amp can stack (1.15 x 1.30). Two of the same tier don't. Ice / Wind don't cover Water / Earth.
using System.Runtime.InteropServices;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class BoostPassives
{
    [Function(CallingConventions.Microsoft)] public delegate int HasSkill(nint stats, int skill);
    [Function(CallingConventions.Microsoft)] public delegate ushort Count(nint stats, ushort effect);

    const int PhysBoost = 941, PhysAmp = 942;
    const float Gear = 1.35f;
    // game element 1-4, 6 Light, 7 Dark
    static readonly (int Boost, int Amp)[] Element = { default, (519, 520), (521, 522), (523, 524), (525, 526), default, (943, 944), (945, 946) };
    // SubAffinity.Subs order: Slash, Pierce, Water, Earth
    static readonly (int Boost, int Amp)[] Sub = { (935, 938), (937, 940), (931, 932), (933, 934) };
    static readonly (int Boost, int Amp) Strike = (936, 939);

    static HasSkill? _has;
    static Count? _count;
    static readonly List<IAsmHook> _hooks = new();

    public static void Start()
    {
        nint cb = (nint)(delegate* unmanaged<nint, int, int, float>)&Factor;
        string[] call = { "mov rcx, rsi", "movzx edx, word [rsp + 0x120]", "movsx r8d, bp", $"mov rax, {cb}", "call rax" };
        for (int el = 1; el <= 4; el++)
        {
            int boost = Element[el].Boost, amp = Element[el].Amp, e = el;
            Mod.Scan($"BA {boost & 0xFF:X2} 02 00 00 48 8B CE E8 ?? ?? ?? ?? 85 C0 75 10 8D 50 {0x43 + el:X2} 48 8B CE E8 ?? ?? ?? ?? 66 85 C0 74 08 " +
                     $"F3 0F 59 35 ?? ?? ?? ?? BA {amp & 0xFF:X2} 02 00 00 48 8B CE E8 ?? ?? ?? ?? 85 C0 74 08 F3 0F 59 35 ?? ?? ?? ?? 48 8B 05",
                $"BoostBlock {el}", a =>
                {
                    _has ??= Mod.Hooks.CreateWrapper<HasSkill>(Mod.RipTarget(a + 9), out _);
                    _count ??= Mod.Hooks.CreateWrapper<Count>(Mod.RipTarget(a + 0x18), out _);
                    _hooks.Add(Mod.Hooks.CreateAsmHook(new[] { "use64" }.Concat(call).Concat(new[]
                        { "mulss xmm6, xmm0", $"mov rax, {a + 0x42}", "jmp rax" }).ToArray(), a, AsmHookBehaviour.DoNotExecuteOriginal).Activate());
                });
        }
        Mod.Scan("BA 29 02 00 00 49 8B CE E8 ?? ?? ?? ?? F3 0F 10 35", "BoostNoBlock", a =>
            _hooks.Add(Mod.Hooks.CreateAsmHook(new[] { "use64", "test ebp, ebp", "jz nmBoostGo", "lea eax, [rbp - 6]", "cmp eax, 1", "ja nmBoostDone", "nmBoostGo:" }.Concat(call).Concat(new[]
                { "mulss xmm7, xmm0", "nmBoostDone:" }).ToArray(), a, AsmHookBehaviour.ExecuteFirst).Activate()));
    }

    [UnmanagedCallersOnly]
    static float Factor(nint atk, int skill, int el)
    {
        try
        {
            if (_has == null || _count == null || atk == 0 || el < 0 || el > 7 || el == 5) return 1f;
            int sub = skill == 0 ? SubAffinity.BasicSub(atk) : SubAffinity.SubOfSkill((ushort)skill);
            if (sub >= 0 && SubAffinity.Subs[sub].Parent != el) sub = -1;
            var (boost, amp) = sub >= 0 ? Sub[sub] : el == 0 ? Strike : Element[el];
            bool b = _has(atk, boost) != 0 || (el == 0 && _has(atk, PhysBoost) != 0);
            bool a = _has(atk, amp) != 0 || (el == 0 && _has(atk, PhysAmp) != 0);
            bool g = el is > 0 and < 5 && _count(atk, (ushort)(0x43 + el)) != 0;
            float f = (b ? 1f + Mod.Cfg.BoostPercent / 100f : 1f) * (a ? 1f + Mod.Cfg.AmpPercent / 100f : 1f) * (g ? Gear : 1f);
            if (f != 1f) Mod.Debug($"boost: skill {skill} element {el} sub {sub} boost {b} amp {a} gear {g} = x{f:0.###}");
            return f;
        }
        catch (Exception e) { Mod.Error("boost passives: " + e.Message); return 1f; }
    }
}

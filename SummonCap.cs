// Limits the number of living enemies (MaxEnemies). Extra summons turn into a normal attack.
// Hooks AI_SUMMON, AI_SUMMONTWO, AI_USE_SUMMON_SKILL and SetAction 0x1400697F0.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.Enums;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SummonCap
{
    [Function(CallingConventions.Microsoft)] public delegate int Command();
    [Function(CallingConventions.Microsoft)] public delegate nint SetActionFn(nint ctx, nint action, ushort code);

    static IHook<Command>? _one, _two, _skill;
    static IHook<SetActionFn>? _set;
    static Command? _attack;
    static nint _script, _target;       // *(_script)+0x258 = unit that decides; *(_target) = "default target" function

    public static void Start()
    {
        if (Mod.Cfg.MaxEnemies <= 0) return;
        const string Head = "40 53 48 83 EC 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 33 C9 48 8B 98 58 02 00 00 ";
        Mod.Scan(Head + "C7 83 AC 00 00 00 0A 00 11 01 E8 ?? ?? ?? ?? 33 D2 66 89 83 B6 00 00 00", "AiSummon", a =>
        {
            if (*(ushort*)(a + 0x4C) != 0x15FF) { Mod.Error("summon cap: layout differs, off"); return; }
            _script = Mod.RipTarget(a + 0x15);
            _target = Mod.RipTarget(a + 0x4E);
            _one = Mod.Hooks.CreateHook<Command>(() => Run(_one!, 1), a).Activate();
        });
        Mod.Scan(Head + "C7 83 AC 00 00 00 0A 00 11 01 E8 ?? ?? ?? ?? B9 01 00 00 00 66 89 83 B6 00 00 00", "AiSummonTwo",
            a => _two = Mod.Hooks.CreateHook<Command>(() => Run(_two!, 2), a).Activate());
        Mod.Scan(Head + "E8 ?? ?? ?? ?? 66 89 83 AE 00 00 00 B8 0A 00 00 00 66 89 83 AC 00 00 00", "AiSummonSkill",
            a => _skill = Mod.Hooks.CreateHook<Command>(() => Run(_skill!, 3), a).Activate());
        Mod.Scan("48 83 EC 28 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 41 B8 00 80 00 00 48 8B 88 58 02 00 00 48 8D 51 48 E8", "AiAttack",
            a => _attack = Mod.Hooks.CreateWrapper<Command>(a, out _));
        Mod.Scan("48 89 5C 24 18 56 57 41 54 41 55 41 56 48 83 EC 40 4C 8B E9 41 0F B7 F0", "SetAction (summon cap)",
            a => _set = Mod.Hooks.CreateHook<SetActionFn>(SetAction, a).Activate());
    }

    static int Living()
    {
        nint g = BossRules.CurrentG();
        int n = 0;
        for (nint c = g == 0 ? 0 : *(nint*)(g + 0x1C0); c != 0; c = *(nint*)(c + 0x520))
        {
            if ((*(int*)(c + 0x20) & 9) != 9) continue;
            nint u = *(nint*)(c + 0x38);
            if (u == 0 || *(byte*)(u + 0xA2) != 1) continue;
            nint s = *(nint*)(u + 0xCF0);
            if (s != 0 && (*(uint*)(s + 0xC) & 0x80000) == 0) n++;
        }
        return n;
    }

    static int Run(IHook<Command> hook, int slots)
    {
        if (_script == 0) return hook.OriginalFunction();
        nint unit = *(nint*)(*(nint*)_script + 0x258);
        int free = Mod.Cfg.MaxEnemies - Living();
        if (free <= 0 && _attack != null)
        {
            int r = _attack();
            ((delegate* unmanaged<nint, int, int>)(*(nint*)_target))(unit, 0);
            Mod.Debug("summon cap: battle is full, normal attack instead");
            return r;
        }
        int res = hook.OriginalFunction();
        ushort* id = (ushort*)(unit + 0xB6);
        for (int k = Math.Max(free, 0); k < slots; k++)
            if (id[k] != 0) { Mod.Debug($"summon cap: unit {id[k]} left out"); id[k] = 0; }
        return res;
    }

    static nint SetAction(nint ctx, nint action, ushort code)
    {
        if (code >> 12 == 1 && Living() >= Mod.Cfg.MaxEnemies) code = 0x8000;
        return _set!.OriginalFunction(ctx, action, code);
    }
}

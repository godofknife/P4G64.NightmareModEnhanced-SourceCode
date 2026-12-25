// Skills with special rules from NightmareSettings.json: pierce, Light / Dark break, Zombie.
// ExecuteAction 0x14009C0E0(ctx): +0xAE skill, +0xAA target count, +0x48 targets.
// Affinity 0x1400D35B0: low 16 bits %, bit 24 Null, 25 Repel, 26 Drain, 27 Weak, 28 Resist.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class SkillRules
{
    [Function(CallingConventions.Microsoft)] public delegate nint ExecAction(nint ctx);
    [Function(CallingConventions.Microsoft)] public delegate uint Affinity(nint stats, short element);
    [Function(CallingConventions.Microsoft)] public delegate uint AilmentRoll(ushort skill, nint atk, nint tgt, uint flags);
    [Function(CallingConventions.Microsoft)] public delegate int Damage(ushort skill, nint atk, nint tgt, ushort a4, ushort a5, ushort a6, int flags, byte kind);
    [Function(CallingConventions.Microsoft)] public delegate int HasSkill(nint stats, int skill);

    static IHook<ExecAction>? _exec;
    static IHook<Affinity>? _aff;
    static IHook<AilmentRoll>? _ail;
    static IHook<Damage>? _dmg;
    static HasSkill? _has;

    static HashSet<int> _pierce = new(), _piercePassive = new(), _lightBreak = new(), _darkBreak = new(), _zombie = new();
    static nint _curStats;    // actor stats while its action runs
    static int _curSkill = -1;
    static bool _curPierce;
    static nint _battle;      // G of the battle the counters belong to
    // per target stats: [2] zombie (remaining own actions); [0] / [1] unused since ElementFx
    static readonly Dictionary<nint, int[]> _fx = new();

    public static void Start()
    {
        var c = Mod.Cfg;
        _pierce = new(c.PierceSkills); _piercePassive = new(c.PiercePassives);
        _lightBreak = new(c.LightBreakSkills); _darkBreak = new(c.DarkBreakSkills); _zombie = new(c.ZombieSkills);
        ElementFx.Init(_lightBreak, _darkBreak);   // built-in Break / Cover skills 759-774: module always on

        Mod.Scan("48 89 5C 24 20 56 57 41 55 41 56 41 57 48 81 EC 70 01 00 00 0F 29 B4 24 60 01 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 30 01 00 00 4C 8B E9",
            "ExecuteAction", a => _exec = Mod.Hooks.CreateHook<ExecAction>(Exec, a).Activate());
        Mod.Scan("48 89 5C 24 18 55 57 41 54 41 56 41 57 48 83 EC 20 48 8B F9 44 0F BF F2 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 45 33 FF 41 8B EE",
            "AffinityGetter", a => _aff = Mod.Hooks.CreateHook<Affinity>(Aff, a).Activate());
        // HasSkill from the call at hit roll +0x180 (same pattern MagicCrit uses).
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 41 0F B7 D9 45 0F B7 F8 4C 8B E2",
            "HitRoll (HasSkill)", a => { if (*(byte*)(a + 0x180) == 0xE8) _has = Mod.Hooks.CreateWrapper<HasSkill>(Mod.RipTarget(a + 0x181), out _); });
        // Formula healing items (hpEff == 2, e.g. Healing River -> Media): let Divine Grace and 95-105% variance apply.
        Mod.Scan("85 FF 7F 03 41 8B FD 44 84 AC 24 50 01 00 00 0F 85 85 FE FF FF BA 2E 02 00 00 48 8B CE E8 A2 DF FF FF 85 C0",
            "HealItemVariance", a =>
            {
                if (*(ushort*)(a + 15) == 0x850F)
                {
                    Mod.WriteBytes(a + 15, new byte[] { 0x90, 0x90, 0x90, 0x90, 0x90, 0x90 });
                    Mod.Info("heal items: formula healing items use Divine Grace and variance");
                }
                else Mod.Error("heal items: variance branch layout differs, off");
            });
        if (_zombie.Count > 0)
        {
            Mod.Scan("66 89 4C 24 08 53 55 56 41 54 41 57 48 81 EC 80 00 00 00 0F B7 D9 45 8B E1 48 8D 0D", "AilmentRoll (zombie)",
                a => _ail = Mod.Hooks.CreateHook<AilmentRoll>(Ail, a).Activate());
            Mod.Scan("48 8B C4 66 44 89 48 20 66 89 48 08 53 57 41 54 41 55 48 81 EC F8 00 00 00 48 89 68 10 48 8D 0D", "DamageCalc",
                a => _dmg = Mod.Hooks.CreateHook<Damage>(Dmg, a).Activate());
        }
    }

    static nint StatsOf(nint ctx)
    {
        if (ctx == 0) return 0;
        nint unit = *(nint*)(ctx + 0x38);
        return unit == 0 ? 0 : *(nint*)(unit + 0xCF0);
    }

    static void CheckBattle()
    {
        nint g = BossRules.CurrentG();
        if (g != _battle) { _fx.Clear(); _battle = g; }
    }

    static nint Exec(nint ctx)
    {
        nint prevStats = _curStats; int prevSkill = _curSkill; bool prevPierce = _curPierce;
        int skill = -1;
        try
        {
            CheckBattle();
            _curStats = StatsOf(ctx);
            skill = *(ushort*)(ctx + 0xAE);
            _curSkill = skill;
            GameOverLog.Action(_curStats, skill);
            _curPierce = _pierce.Contains(skill) || (_has != null && _curStats != 0 && _piercePassive.Any(p => _has(_curStats, p) != 0));
            if (_curStats != 0 && _fx.TryGetValue(_curStats, out var t))
                for (int i = 0; i < t.Length; i++) if (t[i] > 0) t[i]--;
            ElementFx.Tick(_curStats);
        }
        catch (Exception e) { Mod.Error("skill rules (exec): " + e.Message); }

        nint r = _exec!.OriginalFunction(ctx);

        try
        {
            if (ElementFx.IsFxSkill(skill))
            {
                int n = *(ushort*)(ctx + 0xAA);
                for (int i = 0; i < n && i < 16; i++)
                    ElementFx.Mark(skill, StatsOf(*(nint*)(ctx + 0x48 + i * 8)), Mod.Cfg.BreakTurns);
            }
        }
        catch (Exception e) { Mod.Error("skill rules (break): " + e.Message); }
        _curStats = prevStats; _curSkill = prevSkill; _curPierce = prevPierce;
        return r;
    }

    static int[] Fx(nint st)
    {
        if (!_fx.TryGetValue(st, out var t)) _fx[st] = t = new int[3];
        return t;
    }

    // Battle retry (same G): zombie / pierce counters start fresh.
    public static void ResetBattle() => _fx.Clear();

    static bool Active(nint st, int slot) => _fx.TryGetValue(st, out var t) && t[slot] > 0;

    static uint Broken(uint r) => (r & 0x17000000) == 0 ? r : (r & 0xE8FF0000) | 0x64;

    static uint Aff(nint stats, short el)
    {
        uint r = _aff!.OriginalFunction(stats, el);
        if (stats == 0) return r;
        if (_curSkill >= 0 && _curPierce && stats != _curStats && (r & 0x17000000) != 0) return Broken(r);
        int e = ElementFx.OfGameElement(el);   // Light / Dark Break + Cover
        return e < 0 ? r : ElementFx.Apply(stats, e, r);
    }

    static uint Ail(ushort skill, nint atk, nint tgt, uint flags)
    {
        uint r = _ail!.OriginalFunction(skill, atk, tgt, flags);
        if (!_zombie.Contains(skill) || tgt == 0) return r;
        try
        {
            CheckBattle();
            if (r != 0)
            {
                Fx(tgt)[2] = Mod.Cfg.ZombieTurns;
                Mod.Debug($"zombie on 0x{tgt:X} for {Mod.Cfg.ZombieTurns}");
            }
        }
        catch (Exception e) { Mod.Error("skill rules (zombie): " + e.Message); }
        return 0;
    }

    static int Dmg(ushort skill, nint atk, nint tgt, ushort a4, ushort a5, ushort a6, int flags, byte kind)
    {
        int r = _dmg!.OriginalFunction(skill, atk, tgt, a4, a5, a6, flags, kind);
        // the calc returns -damage, +heal (0x1400D1B31: neg ebx, cmovle heal)
        if (r > 0 && kind == 1 && tgt != 0 && Active(tgt, 2))
        {
            Mod.Debug($"zombie: heal {r} -> damage");
            return -r;
        }
        return r;
    }
}

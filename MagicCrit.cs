// Magic can crit. The hit roll 0x1400D4E40 only rolls crits for physical skills.
// Chance is byte +0x29 of the skill, 0 = never. Sharp Student and Apt Pupil work like they do for physical.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class MagicCrit
{
    [Function(CallingConventions.Microsoft)] public delegate int HitRoll(nint atk, nint tgt, ushort skill, ushort kind);
    [Function(CallingConventions.Microsoft)] public delegate short GetElement(nint atk, ushort skill);
    [Function(CallingConventions.Microsoft)] public delegate int HasSkill(nint stats, int skill);

    static IHook<HitRoll>? _hook;
    static GetElement? _elem;
    static HasSkill? _has;
    static nint _tblPtr;

    public static void Start()
    {
        if (!Mod.Cfg.MagicCrit) return;
        Mod.Scan("48 89 5C 24 08 48 89 6C 24 10 48 89 74 24 18 57 41 54 41 55 41 56 41 57 48 83 EC 40 48 8B F1 0F 29 74 24 30 48 8D 0D ?? ?? ?? ?? 41 0F B7 D9 45 0F B7 F8 4C 8B E2",
            "HitRoll", a =>
            {
                if (*(byte*)(a + 0x86) != 0xE8 || *(byte*)(a + 0x171) != 0xE8 || *(byte*)(a + 0x180) != 0xE8 || *(ushort*)(a + 0xAC) != 0x8B4C)
                { Mod.Error("magic crit: hit roll layout differs, off"); return; }
                _elem = Mod.Hooks.CreateWrapper<GetElement>(Mod.RipTarget(a + 0x87), out _);
                _has = Mod.Hooks.CreateWrapper<HasSkill>(Mod.RipTarget(a + 0x181), out _);
                _tblPtr = Mod.RipTarget(a + 0xAF);
                _hook = Mod.Hooks.CreateHook<HitRoll>(Hook, a).Activate();
            });
    }

    static int Hook(nint atk, nint tgt, ushort skill, ushort kind)
    {
        int r = _hook!.OriginalFunction(atk, tgt, skill, kind);
        // 1 plain, 2 crit, 4 Weak, 8 Resist (0x1400D4E40). Like the physical path: Weak never crits, Resist can.
        if ((r != 1 && r != 8) || atk == 0 || tgt == 0) return r;
        try
        {
            nint tbl = *(nint*)_tblPtr;
            if (tbl == 0 || !SkillExpand.IsActive(skill)) return r;
            byte* e = (byte*)(tbl + skill * 0x2C);
            if (e[5] != 2) return r;
            int el = _elem!(atk, skill);
            if (el < 1 || el > 5) return r;
            // The chance is the skill's own crit byte (+0x29, in %); every magic attack is set to 1
            // in SKILL.TBL / NewSkills.xlsx. 0 = this skill never crits (drains, story skills).
            int chance = e[0x29];
            if (chance == 0) return r;
            if (_has!(tgt, 0x226) != 0) chance /= 2;
            if (_has(atk, 0x227) != 0) chance *= 2;
            chance = Math.Clamp(chance, 1, 100);
            if (Random.Shared.Next(100) < chance)
            {
                Mod.Debug($"magic crit skill 0x{skill:X} el {el} chance {chance}");
                return 2;
            }
        }
        catch (Exception ex) { Mod.Error("magic crit: " + ex.Message); }
        return r;
    }
}

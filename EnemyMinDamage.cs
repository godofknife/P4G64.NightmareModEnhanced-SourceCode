// Every enemy hit does at least EnemyMinDamage. Null / Repel / Drain, SP damage and skills that leave 1 HP don't count.
// Also off for Shadow Yosuke, Shadow Chie, the tutorial Hablerie and Yukiko's Castle.
// Encounters 37-85 are the castle, 514 is Shadow Yukiko (258) and 811 the mini-boss (310), those two keep it.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class EnemyMinDamage
{
    [Function(CallingConventions.Microsoft)] public delegate int Damage(nint skill, nint atk, nint tgt, nint a4, nint a5, nint a6, nint flags, nint kind);
    static IHook<Damage>? _hook;
    static nint _table;                          // -> skill rows, 0x2C each

    public static void Start()
    {
        if (Mod.Cfg.EnemyMinDamage <= 0) return;
        Mod.Scan("48 8B C4 66 44 89 48 20 66 89 48 08 53 57 41 54 41 55 48 81 EC F8 00 00 00 48 89 68 10 48 8D 0D", "DamageCalc (enemy minimum)", a =>
        {
            if ((*(uint*)(a + 0x61) & 0xFFFFFF) != 0x158B48) { Mod.Error("enemy minimum damage: layout differs, off"); return; }
            _table = Mod.RipTarget(a + 0x64);    // mov rdx, [skill table]
            _hook = Mod.Hooks.CreateHook<Damage>(Calc, a).Activate();
        });
    }

    static int Calc(nint skill, nint atk, nint tgt, nint a4, nint a5, nint a6, nint flags, nint kind)
    {
        int r = _hook!.OriginalFunction(skill, atk, tgt, a4, a5, a6, flags, kind);
        if (r >= 0 || (byte)kind != 1 || atk == 0 || tgt == 0) return r;
        if ((*(ushort*)atk & 4) == 0 || (*(ushort*)tgt & 4) != 0) return r;      // enemy -> party only
        ushort foe = *(ushort*)(atk + 4);
        if (foe is 256 or 257 or 268) return r;                                  // early fights
        if (foe is not (258 or 310) && BossRules.EncounterId() is >= 37 and <= 85 or 514 or 811) return r;   // Yukiko's Castle
        byte* row = *(byte**)_table + (ushort)skill * 0x2C;
        if (row[0x15] == 3) return r;
        return Math.Min(r, -Mod.Cfg.EnemyMinDamage);
    }
}

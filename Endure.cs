// HP after Endure (EndureHp). The game's revive 0x14009DDB0 leaves 1 HP, we raise it afterwards.
// Mitsuo (262 / 271) has to stay at 1 or the fight hangs. Same for the scripted boss endures 0x251 / 0x252.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class Endure
{
    [Function(CallingConventions.Microsoft)] public delegate void Revive(nint ctx, int survive);
    [Function(CallingConventions.Microsoft)] public delegate ushort GetMaxHp(nint stats);

    static IHook<Revive>? _hook;
    static GetMaxHp? _maxHp;

    public static void Start()
    {
        if (Mod.Cfg.EndureHp <= 1) return;
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 20 48 8B F9 8B DA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 57 38 B9 FF FD 00 00", "Revive",
            a => _hook = Mod.Hooks.CreateHook<Revive>(Hook, a).Activate());
        // End-of-battle recovery loop: "test r15, r15; je; mov rcx, [rsi+0xCF0]; call GetMaxHP".
        Mod.Scan("4D 85 FF 74 ?? 48 8B 8E F0 0C 00 00 E8", "GetMaxHP", a => _maxHp = Mod.Hooks.CreateWrapper<GetMaxHp>(Mod.RipTarget(a + 13), out _));
    }

    public static int MaxHp(nint stats) => _maxHp == null ? 0 : _maxHp(stats);

    static void Hook(nint ctx, int survive)
    {
        _hook!.OriginalFunction(ctx, survive);
        if (survive != 1 || _maxHp == null) return;
        try
        {
            nint unit = *(nint*)(ctx + 0x38);
            nint stats = *(nint*)(unit + 0xCF0);
            if (stats == 0 || *(ushort*)(stats + 8) != 1) return;
            ushort skill = *(ushort*)(ctx + 0x498);
            if (skill is 0x251 or 0x252) return;
            if (*(byte*)(unit + 0xA2) == 1 && Mod.Cfg.EndureVanillaUnits.Contains(*(ushort*)(unit + 0xA4))) return;
            int hp = Math.Min(Mod.Cfg.EndureHp, _maxHp(stats));
            if (hp > 1) *(ushort*)(stats + 8) = (ushort)hp;
            Mod.Debug($"endure unit {*(ushort*)(unit + 0xA4)} side {*(byte*)(unit + 0xA2)} skill 0x{skill:X} -> {hp} HP");
        }
        catch (Exception e) { Mod.Error("endure: " + e.Message); }
    }
}

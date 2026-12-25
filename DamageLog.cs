// Debug only: logs every damage calc call (0x1400D1910).
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
namespace p4g64.nightmare;
static unsafe class DamageLog
{
    [Function(CallingConventions.Microsoft)] public delegate int Damage(nint skill, nint atk, nint tgt, nint a4, nint a5, nint a6, nint flags, nint kind);
    static IHook<Damage>? _hook;

    public static void Start()
    {
        if (!Mod.Cfg.Debug) return;
        Mod.Scan("48 8B C4 66 44 89 48 20 66 89 48 08 53 57 41 54 41 55 48 81 EC F8 00 00 00 48 89 68 10 48 8D 0D", "DamageCalc (log)",
            a => _hook = Mod.Hooks.CreateHook<Damage>(Hook, a).Activate());
    }

    static int Hook(nint skill, nint atk, nint tgt, nint a4, nint a5, nint a6, nint flags, nint kind)
    {
        int r = _hook!.OriginalFunction(skill, atk, tgt, a4, a5, a6, flags, kind);
        try
        {
            string Side(nint s) => s == 0 ? "-" : (*(ushort*)s & 4) != 0 ? "enemy" : "party";
            Mod.Debug($"dmg skill {(ushort)skill} ({Side(atk)} -> {Side(tgt)}) a4 {(ushort)a4} a5 0x{(ushort)a5:X} " +
                      $"hit {(ushort)a6} flags 0x{(uint)flags:X} kind {(byte)kind} = {r}");
        }
        catch (Exception e) { Mod.Error("damage log: " + e.Message); }
        return r;
    }
}

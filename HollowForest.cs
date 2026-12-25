// Protects the inventory in the Hollow Forest.
// FUNCTION_009A (enter) and 009B (leave) both swap the inventory with a stash. If one of them runs twice in a row the
// items end up on the wrong side, so the second call is ignored. The stash's count for item 0 stores which side we're on.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class HollowForest
{
    [Function(CallingConventions.Microsoft)] public delegate nint ScriptFn();
    const byte In = 0xA5, Out = 0x5A;
    static IHook<ScriptFn>? _in, _out;
    static nint* _stash;
    static bool _inThisSession;

    public static void Start()
    {
        if (!Mod.Cfg.HollowForestGuard) return;
        Mod.Scan("48 81 EC B8 0A 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 A0 0A 00 00 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 15 ?? ?? ?? ?? 48 8D 4C 24 20 41 B8 7C 0A 00 00",
            "HollowSwapIn (9A)", a =>
            {
                _stash = (nint*)Mod.RipTarget(a + 0x28);
                _in = Mod.Hooks.CreateHook<ScriptFn>(SwapIn, a).Activate();
            });
        Mod.Scan("40 53 48 81 EC B0 0A 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 A0 0A 00 00 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 1D ?? ?? ?? ?? 48 8D 4C 24 20 E8",
            "HollowSwapOut (9B)", a => _out = Mod.Hooks.CreateHook<ScriptFn>(SwapOut, a).Activate());
    }

    static byte* Stash => _stash == null || *_stash == 0 ? null : (byte*)*_stash;

    static nint SwapIn()
    {
        byte* s = Stash;
        if (s != null && s[0] == In) { Mod.Info("Hollow Forest: inventory already swapped in, second swap skipped (items kept safe)"); return 1; }
        if (s != null) s[0] = 0;
        nint r = _in!.OriginalFunction();
        s = Stash;
        if (s != null) s[0] = In;
        _inThisSession = true;
        Mod.Info("Hollow Forest: main inventory stashed");
        return r;
    }

    static nint SwapOut()
    {
        byte* s = Stash;
        if (s != null && s[0] == Out) { Mod.Info("Hollow Forest: already swapped back, second swap skipped (items kept safe)"); return 1; }
        // A save without the marker (made before this guard) swapped the inventory on a dungeon exit and hid the
        // player's items in the stash. Unmarked state: give back only after a swap-in seen in this session.
        if (s != null && s[0] != In && !_inThisSession) { Mod.Info("Hollow Forest: swap-out skipped (no swap-in recorded, items kept safe)"); s[0] = Out; return 1; }
        if (s != null) s[0] = 0;
        nint r = _out!.OriginalFunction();
        s = Stash;
        if (s != null) s[0] = Out;
        Mod.Info("Hollow Forest: main inventory given back");
        return r;
    }
}

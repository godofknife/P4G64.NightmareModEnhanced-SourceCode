// Change party in dungeons from the Teddie / Rise menu. The menu is in field.flow.
// RM_PARTY(32512) from the script reloads the follower models. Not started at the moment, see Mod.cs.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class PartySwap
{
    [Function(CallingConventions.Microsoft)] public delegate int ScriptFn();
    [Function(CallingConventions.Microsoft)] public delegate long GetArg(int index);
    [Function(CallingConventions.Microsoft)] public delegate nint Reload();

    const int Signal = 32512;
    static IHook<ScriptFn>? _rm;
    static GetArg? _arg;
    static Reload? _reload;

    public static void Start()
    {
        if (!Mod.Cfg.PartySwap) return;
        Mod.Scan("48 89 5C 24 08 57 48 83 EC 50 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 48 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 0F B7 50 04 0F B7 08 E8",
            "ReloadPartyModel", a => _reload = Mod.Hooks.CreateWrapper<Reload>(a, out _));
        Mod.Scan("48 89 5C 24 08 48 89 74 24 10 57 48 83 EC 20 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 4C 8B 0D ?? ?? ?? ?? 33 F6 BF 04 00 00 00",
            "RM_PARTY", a =>
            {
                if (*(byte*)(a + 0x37) != 0xE8) { Mod.Error("party swap: RM_PARTY layout differs, off"); return; }
                _arg = Mod.Hooks.CreateWrapper<GetArg>(a + 0x3C + *(int*)(a + 0x38), out _);
                _rm = Mod.Hooks.CreateHook<ScriptFn>(Rm, a).Activate();
            });
    }

    static int _pending;   // frames to wait before the reload (the script finishes and closes its window first)

    static int Rm()
    {
        if (_arg != null && _reload != null && (int)_arg(0) == Signal)
        {
            _pending = 2;
            Mod.Debug("party swap: reload requested");
            return 1;
        }
        return _rm!.OriginalFunction();
    }

    // Called once per frame from the BattleSpeed frame-loop hook (outside any process update).
    public static void FrameTick()
    {
        if (_pending == 0 || --_pending > 0) return;
        try { Mod.Debug("party swap: reload party model..."); nint p = _reload!(); Mod.Debug($"party swap: reload party model -> {p:X}"); }
        catch (Exception e) { Mod.Error("party swap: " + e.Message); }
    }
}

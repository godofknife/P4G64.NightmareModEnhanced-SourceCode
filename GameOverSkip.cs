// Skips the Velvet Room scene after a game over.
// The script plays it with CALL_EVENT(450, 2, 0), returning 1 right away ends it.
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;

namespace p4g64.nightmare;

static unsafe class GameOverSkip
{
    [Function(CallingConventions.Microsoft)] public delegate int CmdFn();
    [Function(CallingConventions.Microsoft)] public delegate int ArgFn(int i);
    static IHook<CmdFn>? _callEvent;
    static ArgFn? _arg;

    public static void Start()
    {
        if (!Mod.Cfg.GameOverSkipVelvetRoom) return;
        Mod.Scan("40 53 48 83 EC 70 0F 29 74 24 60 0F 29 7C 24 50 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 40 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 33 DB F3 0F 10 B0 24 02 00 00 F3 0F 10 B8 1C 02 00 00",
            "CALL_EVENT (game over skip)", a =>
            {
                if (*(byte*)(a + 0x9F) != 0xE8) { Mod.Error("game over skip: CALL_EVENT layout differs, off"); return; }
                _arg = Mod.Hooks.CreateWrapper<ArgFn>(Mod.RipTarget(a + 0xA0), out _);
                _callEvent = Mod.Hooks.CreateHook<CmdFn>(CallEvent, a).Activate();
            });
    }

    static int CallEvent()
    {
        try
        {
            if (_arg!(0) == 450 && _arg(1) == 2) { Mod.Trace("game over: Velvet Room event skipped"); return 1; }
        }
        catch (Exception e) { Mod.Error("game over skip: " + e.Message); }
        return _callEvent!.OriginalFunction();
    }
}

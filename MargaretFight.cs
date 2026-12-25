// Margaret can be fought without New Game+. scheduler_03 checks flag 4200.
namespace p4g64.nightmare;

static unsafe class MargaretFight
{
    const int Flag = 4200;
    static byte** _flags;

    public static void Start() =>
        Mod.Scan("4C 8B 1D ?? ?? ?? ?? BB C0 15 00 00 66 90", "ScriptFlags (Margaret)", a => _flags = (byte**)Mod.RipTarget(a + 3));

    public static void FrameTick()
    {
        if (_flags == null || *_flags == null) return;
        byte* b = *_flags + Flag / 8; byte m = 1 << (Flag % 8);
        if (Mod.Cfg.MargaretFirstPlaythrough) *b &= (byte)~m; else *b |= m;
    }
}

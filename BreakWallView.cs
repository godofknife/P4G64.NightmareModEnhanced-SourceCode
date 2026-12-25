// Makes Analysis show active Breaks and Walls. The panel reads the raw table, so it misses the battle counters
// at stats +0x20..+0x23 (signed 4 bit, 1-7 = turns left).
// Break: Null / Repel / Drain / Resist become neutral. Wall: weak or neutral becomes resist.
namespace p4g64.nightmare;

static unsafe class BreakWallView
{
    static int Nib(nint stats, int off, bool hi)
    {
        int b = *(byte*)(stats + off), n = hi ? b >> 4 : b & 0xF;
        return n <= 7 ? n : n - 15;
    }

    public static uint Apply(nint stats, short el, uint r)
    {
        if (stats == 0 || el < 1 || el > 4) return r;
        (int bo, bool bh, int wo, bool wh) = el switch
        {
            1 => (0x20, false, 0x22, false),
            2 => (0x20, true, 0x22, true),
            3 => (0x21, true, 0x23, false),
            _ => (0x21, false, 0x23, true),
        };
        if (Nib(stats, bo, bh) > 0 && (r & 0x17000000) != 0) r = (r & 0xE8FF0000) | 0x64;
        if (Nib(stats, wo, wh) > 0 && ((r & 0x08000000) != 0 || (r & 0xFF000000) == 0)) r = (r & 0xFF0000) | 0x10000032;
        return r;
    }

    // Self-check of the rule, run once at start (Mod.cs); throws on a wrong result.
    // Break / Wall counter bytes of a parent element (Ice +0x20 hi / +0x22 hi, Wind +0x21 lo / +0x23 hi).
    static (int bo, byte bm, int wo, byte wm) Slots(short el) => el switch
    {
        2 => (0x20, 0xF0, 0x22, 0xF0),
        4 => (0x21, 0x0F, 0x23, 0xF0),
        _ => (0, 0, 0, 0),
    };

    // Clear the parent element's Break / Wall counters; cnt keeps both bytes for Unmask.
    public static bool Mask(nint stats, short el, out ushort cnt)
    {
        cnt = 0;
        var (bo, bm, wo, wm) = Slots(el);
        if (stats == 0 || bm == 0) return false;
        cnt = (ushort)(*(byte*)(stats + bo) | *(byte*)(stats + wo) << 8);
        *(byte*)(stats + bo) &= (byte)~bm;
        *(byte*)(stats + wo) &= (byte)~wm;
        return true;
    }

    // Put back the two counter bytes Mask cleared (same el).
    public static void Unmask(nint stats, short el, ushort cnt)
    {
        var (bo, bm, wo, _) = Slots(el);
        if (stats == 0 || bm == 0) return;
        *(byte*)(stats + bo) = (byte)cnt;
        *(byte*)(stats + wo) = (byte)(cnt >> 8);
    }

    static void Check(bool ok) { if (!ok) throw new Exception("break/wall view self-test failed"); }

    public static void SelfTest()
    {
        byte* s = stackalloc byte[0x30];
        for (int i = 0; i < 0x30; i++) s[i] = 0;
        nint p = (nint)s;
        Check(Apply(p, 4, 0x10000032) == 0x10000032);          // no break: Resist stays
        s[0x21] = 0x03;                                                                   // Wind Break 3 turns
        Check(Apply(p, 4, 0x10000032) == 0x64);                // Resist -> neutral
        Check(Apply(p, 3, 0x10000032) == 0x10000032);          // Elec untouched
        s[0x21] = 0; s[0x22] = 0x02;                                                      // Red Wall 2 turns
        Check(Apply(p, 1, 0x0800007D) == 0x10000032);          // Weak -> Resist
        Check(Apply(p, 1, 0x01000000) == 0x01000000);          // Null stays
        s[0x21] = 0x53; s[0x23] = 0x24;                                                   // Elec/Wind break, Wind/Elec wall
        Check(Mask(p, 4, out ushort c) && s[0x21] == 0x50 && s[0x23] == 0x04);           // Wind cleared, Elec kept
        Unmask(p, 4, c);
        Check(s[0x21] == 0x53 && s[0x23] == 0x24);
    }
}
